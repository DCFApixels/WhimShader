using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEditor;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderLabImport
    {
        internal sealed class VariantGroup
        {
            internal string pragma;
            internal string[] options;
            internal int selected;
            internal ShaderKeyword keyword;

            internal int ActiveIndex(Material source)
            {
                int index = -1;
                for (int i = 0; i < options.Length; i++)
                {
                    if (options[i] == "" || !source.IsKeywordEnabled(options[i])) continue;
                    if (index >= 0) throw new FormatException("Conflicting material keywords in " + pragma);
                    index = i;
                }
                return index < 0 ? 0 : index;
            }

            internal void Apply(Material target, bool converted, int index)
            {
                if (converted && keyword == null) return;
                for (int i = 0; i < options.Length; ++i)
                {
                    if (options[i] == "") continue;
                    if (i == index) target.EnableKeyword(options[i]);
                    else target.DisableKeyword(options[i]);
                }
                if (converted && keyword.generatePropertyBlock)
                    target.SetFloat(PropertyName(keyword), index);
            }
        }

        readonly HashSet<string> keywordControls = new();
        readonly Dictionary<string, BlockNode> varyingBlocks = new();
        readonly Dictionary<string, Dictionary<BlockNode, SlotReference>> stageCache = new();
        string variantPrefix;
        const int VariantLimit = 16;

        static string PropertyName(ShaderKeyword keyword) =>
            keyword.keywordType == KeywordType.Boolean && keyword.referenceName.EndsWith("_ON", StringComparison.Ordinal)
                ? keyword.referenceName.Substring(0, keyword.referenceName.Length - 3) : keyword.referenceName;

        void CollectKeywords(List<ProgramPass> programs)
        {
            var groups = new Dictionary<string, VariantGroup>();
            int permutations = 1;
            foreach (var program in programs)
            {
                string source = Regex.Replace(program.pass.ProgramBlocks.Single().FullCode, @"/\*[\s\S]*?\*/|//[^\r\n]*", " ");
                foreach (Match m in Regex.Matches(source,
                    @"(?m)^[ \t]*#[ \t]*pragma[ \t]+((?:shader_feature|multi_compile)(?:_local)?(?:_fragment|_vertex)?)\b([^\r\n]*)"))
                {
                    string directive = m.Groups[1].Value;
                    var args = Regex.Split(m.Value.Substring(m.Value.IndexOf(directive, StringComparison.Ordinal)).Trim(), @"\s+");
                    if (LightingPragma(args)) continue;
                    report.hasKeywordOptions = true;
                    string pragma = string.Join(" ", args);
                    if (!groups.TryGetValue(pragma, out var group))
                    {
                        var options = args.Skip(1).Select(s => s is "_" or "__" ? "" : s).ToList();
                        if (options.Count == 1 && directive.StartsWith("shader_feature", StringComparison.Ordinal))
                            options.Insert(0, "");
                        if (options.Count < 2 || options.Distinct().Count() != options.Count ||
                            options.Any(s => s != "" && !Regex.IsMatch(s, @"^[A-Za-z_]\w*$")))
                            throw new FormatException("Invalid #pragma " + pragma);
                        if (options.Remove("")) options.Insert(0, "");
                        if (options.Any(s => s.Length > 0 && groups.Values.Any(g => g.options.Contains(s))))
                            throw new FormatException("Inconsistent keyword groups in #pragma " + pragma);
                        group = new VariantGroup { pragma = pragma, options = options.ToArray() };
                        if (report.mode == ImportMode.PreserveKeywords)
                        {
                            if (permutations > VariantLimit / options.Count)
                                throw report.SuggestBake($"More than {VariantLimit} keyword variants. Use Bake Variant for the selected material or shader defaults.");
                            permutations *= options.Count;
                        }
                        RegisterKeyword(group, directive);
                        groups.Add(pragma, group);
                        report.keywords.Add(group);
                    }
                    if (!program.groups.Contains(group)) program.groups.Add(group);
                }
            }
        }

        void RegisterKeyword(VariantGroup group, string directive)
        {
            bool toggle = group.options.Length == 2 && group.options[0].Length == 0;
            var names = group.options.Where(s => s.Length != 0).ToArray();
            string root = names[0];
            if (!toggle)
            {
                int cut = root.LastIndexOf('_');
                while (cut > 0 && names.Any(n => !n.StartsWith(root.Substring(0, cut + 1), StringComparison.Ordinal)))
                    cut = root.LastIndexOf('_', cut - 1);
                root = cut < 1 ? "" : root.Substring(0, cut);
            }
            string control = null;
            int defaultIndex = 0;
            foreach (var p in declarations.Values)
            {
                foreach (string attr in p.Attributes)
                {
                    var match = Regex.Match(attr, @"^Toggle(Off)?(?:\(\s*(\w+)\s*\))?$", RegexOptions.IgnoreCase);
                    if (toggle && match.Success)
                    {
                        bool invert = match.Groups[1].Success;
                        string symbol = match.Groups[2].Success ? match.Groups[2].Value :
                            p.Uniform.ToUpperInvariant() + (invert ? "_OFF" : "_ON");
                        if (symbol != root) continue;
                        defaultIndex = (NumericProperty(p.Uniform, "Toggle", false) != 0) != invert ? 1 : 0;
                    }
                    else if (!toggle && attr.StartsWith("KeywordEnum(", StringComparison.OrdinalIgnoreCase) &&
                             p.Uniform.ToUpperInvariant() == root)
                    {
                        defaultIndex = (int)NumericProperty(p.Uniform, "KeywordEnum", false);
                        if (defaultIndex < 0 || defaultIndex >= group.options.Length)
                            throw new FormatException("Invalid KeywordEnum index on " + p.Uniform);
                    }
                    else continue;
                    control = p.Uniform;
                    keywordControls.Add(control);
                }
            }
            group.selected = material == null ? defaultIndex : group.ActiveIndex(material);
            string selected = group.options[group.selected];
            if (report.mode == ImportMode.PreserveKeywords)
            {
                if (root == "" || group.options.Length > KeywordNode.k_MaxEnumEntries)
                    throw report.SuggestBake("Use Bake Variant for keyword groups without a common prefix or with more than eight entries. " + group.pragma);
                var keyword = group.keyword = new ShaderKeyword(toggle ? KeywordType.Boolean : KeywordType.Enum)
                {
                    displayName = control == null ? ObjectNames.NicifyVariableName(root.TrimStart('_')) : declarations[control].Name,
                    overrideReferenceName = root,
                    keywordScope = directive.Contains("_local") ? KeywordScope.Local : KeywordScope.Global,
                    keywordDefinition = directive.StartsWith("shader_feature", StringComparison.Ordinal) ?
                        KeywordDefinition.ShaderFeature : KeywordDefinition.MultiCompile,
                    keywordStages = directive.EndsWith("_fragment", StringComparison.Ordinal) ? KeywordShaderStage.Fragment :
                        directive.EndsWith("_vertex", StringComparison.Ordinal) ? KeywordShaderStage.Vertex : KeywordShaderStage.All,
                    IsShaderBuildSettingsCompatible = false,
                    generatePropertyBlock = true,
                    value = group.selected
                };
                if (!toggle)
                    keyword.entries = group.options.Select((s, i) =>
                    {
                        string suffix = s == "" ? "" : s.Substring(root.Length + 1);
                        return new KeywordEntry(i + 1, s == "" ? "None" : ObjectNames.NicifyVariableName(suffix), suffix);
                    }).ToList();
                string property = PropertyName(keyword);
                if (declarations.ContainsKey(property) && !keywordControls.Contains(property))
                    throw report.SuggestBake($"Keyword property {property} conflicts with a shader property. Use Bake Variant.");
                graph.AddGraphInput(keyword);
                if (keyword.referenceName != root) throw new FormatException("Cannot preserve keyword symbol " + root);
                if (control != null && control != property)
                    report.review.Add($"Keyword control {control} becomes {property}. The shader symbols are unchanged.");
            }
            report.converted.Add(group.pragma + " · " + (selected.Length == 0 ? "Off" : selected));
        }

        // A pass can share an identical vertex or fragment stage across permutations.
        // Cache the output sockets, never objects from a previously imported graph.
        void BindVariantStage(string key, Action emit)
        {
            var outputs = current.outputs;
            if (!stageCache.TryGetValue(key, out var stage))
            {
                current.outputs = stage = new Dictionary<BlockNode, SlotReference>();
                emit();
                stageCache.Add(key, stage);
                current.outputs = outputs;
            }
            foreach (var pair in stage) outputs.Add(pair.Key, pair.Value);
        }

        void ReadVariants(ProgramPass program, string path, Func<string, string> readInclude, Action checkpoint)
        {
            stageCache.Clear();
            varyingBlocks.Clear();
            var groups = program.groups;
            string source = program.pass.ProgramBlocks.Single().FullCode;
            var values = new int[groups.Count];
            var leaves = new List<Dictionary<BlockNode, SlotReference>>();
            void Visit(int level)
            {
                if (level < groups.Count)
                {
                    if (report.mode == ImportMode.BakeVariant)
                    {
                        values[level] = groups[level].selected;
                        Visit(level + 1);
                    }
                    else for (int i = 0; i < groups[level].options.Length; i++)
                    {
                        values[level] = i;
                        Visit(level + 1);
                    }
                    return;
                }
                checkpoint?.Invoke();
                var defines = groups.Select((group, i) => group.options[values[i]]).Where(s => s != "").ToArray();
                string header = string.Concat(defines.Select(s => "#define " + s + " 1\n"));
                variantPrefix = leaves.Count == 0 ? "" : "V" + leaves.Count + "_";
                structs.Clear();
                program.outputs = new Dictionary<BlockNode, SlotReference>();
                try { ReadProgram(header + source, path, readInclude); }
                catch (FormatException e) when (groups.Count != 0)
                {
                    throw new FormatException("Variant " + (defines.Length == 0 ? "Off" : string.Join(", ", defines)) + " · " + e.Message, e);
                }
                leaves.Add(program.outputs);
            }
            Visit(0);
            program.outputs = new Dictionary<BlockNode, SlotReference>();
            foreach (var block in leaves.SelectMany(d => d.Keys).Distinct())
            {
                int next = 0;
                SlotReference Route(int level)
                {
                    if (leaves.Count == 1 || level == groups.Count)
                    {
                        if (leaves[next++].TryGetValue(block, out var value)) return value;
                        if (!block.isCustomBlock && block.descriptor != BlockFields.SurfaceDescription.AlphaClipThreshold)
                            throw new FormatException("Missing variant output " + block.name);
                        var constant = new Vector1Node();
                        constant.FindInputSlot<Vector1MaterialSlot>(Vector1Node.InputSlotXId).value = block.isCustomBlock ? 0 : -65504;
                        graph.AddNode(constant);
                        return constant.GetSlotReference(Vector1Node.OutputSlotId);
                    }
                    var keyword = groups[level].keyword;
                    var choices = groups[level].options.Select(_ => Route(level + 1)).ToArray();
                    if (choices.All(c => c.Equals(choices[0]))) return choices[0];
                    var node = new KeywordNode { keyword = keyword };
                    graph.AddNode(node);
                    for (int i = 0; i < choices.Length; i++)
                    {
                        int port = keyword.keywordType == KeywordType.Boolean ? (i == 0 ? 2 : 1) : keyword.entries[i].id;
                        Link(choices[i], node.GetSlotReference(port));
                    }
                    return node.GetSlotReference(KeywordNode.OutputSlotId);
                }
                var socket = Route(0);
                if (block.isCustomBlock) Link(socket, block.GetSlotReference(0));
                else program.outputs.Add(block, socket);
            }
            stageCache.Clear();
        }
    }
}
