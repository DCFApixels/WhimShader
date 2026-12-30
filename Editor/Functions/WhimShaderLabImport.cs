using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.Rendering;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.Common;
using Lab = DCFApixels.WhimShader.Vendor.UnityShaderParser.ShaderLab;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    // A conversion owns only temporary GraphObjects. The UI keeps a serialized
    // snapshot so reviewing or discarding a report cannot change an asset.
    internal sealed partial class WhimShaderLabImport
    {
        internal enum ImportMode { PreserveKeywords, BakeVariant }

        internal sealed class Report
        {
            internal string shader, json, error, generatedShader;
            internal bool nativeGraph, fullscreen;
            internal int nodeCount, parameterCount, keywordCount;
            internal bool hasKeywordOptions, hasStateOptions, suggestBake;
            internal ImportMode mode;
            internal readonly List<VariantGroup> keywords = new();
            internal readonly Dictionary<string, string> stateBindings = new();
            internal readonly Dictionary<string, string> dependencies = new(StringComparer.Ordinal);
            internal readonly List<string> converted = new(), retained = new(), review = new();
            internal bool Ready => json != null && error == null;

            internal FormatException SuggestBake(string message)
            {
                suggestBake = hasKeywordOptions && mode == ImportMode.PreserveKeywords;
                return new FormatException(message);
            }

            internal string Details()
            {
                return (shader ?? "ShaderLab") + Section("Converted", converted) + Section("Kept in Custom Function", retained);
            }

            static string Section(string title, List<string> rows) =>
                rows.Count == 0 ? "" : "\n\n" + title + "\n• " + string.Join("\n• ", rows);

            internal string Summary() => (shader ?? "ShaderLab") +
                (Ready ? "\nReady to create a new graph." : "\nImport stopped\n" + error)
                + Section("Converted", converted) + Section("Kept in Custom Function", retained) + Section("Review", review);
        }

        readonly Report report = new();
        Material material;
        readonly Dictionary<string, Lab.ShaderPropertyNode> declarations = new(StringComparer.Ordinal);
        readonly Dictionary<string, AbstractShaderProperty> properties = new(StringComparer.Ordinal);
        GraphData graph;

        internal static Report Convert(string source, Action checkpoint = null, string sourcePath = null,
            Func<string, string> readInclude = null, ImportMode mode = ImportMode.PreserveKeywords, Material material = null)
        {
            var import = new WhimShaderLabImport { material = material };
            import.report.mode = mode;
            try
            {
                if (IsShaderGraph(sourcePath)) import.BuildShaderGraph(source, sourcePath, checkpoint);
                else import.Build(source, checkpoint, sourcePath, readInclude);
            }
            catch (Exception e) when (e is not OutOfMemoryException && e is not OperationCanceledException)
            {
                import.report.error = e.Message;
            }
            finally { if (import.graph != null) Object.DestroyImmediate(import.graph.owner); }
            return import.report;
        }

        void Build(string source, Action checkpoint, string sourcePath, Func<string, string> readInclude)
        {
            if (string.IsNullOrWhiteSpace(source) || source.Length > 262144)
                throw new FormatException("Select a non-empty shader up to 256K characters.");
            checkpoint?.Invoke();
            var shader = ShaderParser.ParseUnityShader(source, new Lab.ShaderLabParserConfig
                { ParseEmbeddedHLSL = false, IncludeProgramBlockPreamble = false }, out var errors);
            if (shader == null || errors.Count != 0)
                throw new FormatException("ShaderLab parsing failed. " + string.Join("\n", errors.Take(4).Select(e => e.Text)));
            report.shader = shader.Name;
            if (material != null && (material.shader == null || material.shader.name != shader.Name))
                throw new FormatException("Select a material using the source shader.");
            if (shader.SubShaders.Count != 1)
                throw new FormatException("Expected one SubShader. Multiple platform variants require manual selection.");
            var sub = shader.SubShaders.Single();
            var programs = SelectPasses(sub);
            var explicitTags = programs.Where(p => p.rank == 0).Select(p => p.mode)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (shader.Properties.Count > 128) throw new FormatException("Too many shader properties (maximum 128).");
            if (!string.IsNullOrEmpty(shader.CustomEditor)) report.review.Add("The shader's custom inspector is replaced by WhimShader.");
            if (!string.IsNullOrEmpty(shader.Fallback)) report.review.Add("Fallback " + shader.Fallback + " is omitted.");

            report.fullscreen = programs.Any(p => IsBlitProgram(p.pass.ProgramBlocks.Single().FullCode));
            if (report.fullscreen && (programs.Count != 1 || sub.Passes.Count != 1))
                throw new FormatException("Import one fullscreen blit pass at a time. Split mixed or multipass shaders first.");
            graph = report.fullscreen ? WhimFullscreen.Create(withSource: false) : WhimShaderURP.CreateGraph(withPbr: false);
            foreach (var property in shader.Properties)
                if (!declarations.TryAdd(property.Uniform, property))
                    throw new FormatException("Duplicate property " + property.Uniform);
            report.converted.Add((report.mode == ImportMode.PreserveKeywords ? "Preserve Keywords" : "Bake Variant") +
                " · " + (material != null ? material.name : "shader defaults"));
            CollectKeywords(programs);
            if (report.fullscreen) FullscreenSettings(sub.Commands.Concat(programs[0].pass.Commands));
            else
            {
                CollectStates(sub, programs);
                Settings(sub.Commands.Concat(programs[0].pass.Commands));
            }
            foreach (var property in shader.Properties)
                if (!keywordControls.Contains(property.Uniform) &&
                    (report.mode == ImportMode.PreserveKeywords || !stateValues.ContainsKey(property.Uniform))) AddProperty(property);
            foreach (var program in programs)
            {
                checkpoint?.Invoke();
                current = program;
                structs.Clear();
                varyings.Clear();
                try
                {
                    if (program != programs[0]) ImportSettings(sub, program, explicitTags);
                    ReadVariants(program, sourcePath, readInclude, checkpoint);
                }
                catch (FormatException e) { throw new FormatException(program.description + " · " + e.Message, e); }
            }
            WirePasses(programs);
            if (graph.keywords.Any()) graph.OnKeywordChanged();
            Validate();
            foreach (var stage in stages)
            {
                checkpoint?.Invoke();
                var fn = (WhimShaderCustomFunctionNode)graph.GetNodeFromId(stage.id);
                GraphData expanded;
                try { expanded = WhimShaderExpansion.Prepare(fn); }
                catch (FormatException ex)
                {
                    report.retained.Add($"{stage.title} stays editable as HLSL. {ex.Message}");
                    continue;
                }
                Object.DestroyImmediate(graph.owner);
                graph = expanded;
                report.converted.Add(stage.title + " expanded to graph nodes.");
            }
            foreach (var fn in graph.GetNodes<WhimShaderCustomFunctionNode>())
                if (!stages.Any(s => s.id == fn.objectId)) report.retained.Add(fn.appliedTitle);
            if (report.retained.Count > 0) report.review.Add("Check the remaining HLSL and its dependencies in the generated shader.");
            var moving = graph.GetNodes<AbstractMaterialNode>().Where(WhimShaderArrangement.Visible)
                .Where(n => n is not BlockNode).Select(n => n.objectId).ToHashSet();
            WhimShaderArrangement.Arrange(graph, moving, all: true);
            Finish(checkpoint);
        }

        void Finish(Action checkpoint)
        {
            Validate();
            checkpoint?.Invoke();
            var generated = WhimShaderRerouteNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                "Hidden/WhimShader/ImportPreview", true).generatedShader;
            if (string.IsNullOrWhiteSpace(generated)) throw new FormatException("ShaderLab generation failed.");
            Validate();
            report.review.Add(report.fullscreen
                ? "Use a URP Full Screen Pass Renderer Feature with pass 0. Enable Fetch Color Buffer for Blit Source."
                : "Whim Surface uses URP fog, exposure and alpha handling. Compare the result in your scene.");
            report.nodeCount = graph.GetNodes<AbstractMaterialNode>().Count(n =>
                n is not BlockNode && WhimShaderArrangement.Visible(n));
            report.parameterCount = graph.properties.Count();
            report.keywordCount = graph.keywords.Count();
            report.json = MultiJson.Serialize(graph);
            report.generatedShader = generated;
            var details = report.converted.Distinct().ToList();
            report.converted.Clear();
            report.converted.AddRange(details);
            var notes = report.review.Distinct().ToList();
            report.review.Clear();
            report.review.AddRange(notes);
        }

        List<ProgramPass> SelectPasses(Lab.SubShaderNode sub)
        {
            var candidates = new List<ProgramPass>();
            for (int i = 0; i < sub.Passes.Count; ++i)
            {
                if (sub.Passes[i] is not Lab.ShaderCodePassNode pass || pass.ProgramBlocks.Count != 1)
                    throw new FormatException("Expected one vertex/fragment program per pass. Resolve UsePass, GrabPass and empty passes first.");
                string name = pass.Commands.OfType<Lab.ShaderLabCommandNameNode>().LastOrDefault()?.Name;
                string mode = pass.Commands.OfType<Lab.ShaderLabCommandTagsNode>().SelectMany(t => t.Tags)
                    .LastOrDefault(p => p.Key == "LightMode").Value;
                int rank = mode switch
                {
                    "UniversalForward" or "UniversalForwardOnly" => 2,
                    null or "" or "SRPDefaultUnlit" or "Always" => 1,
                    _ => 0
                };
                candidates.Add(new ProgramPass { pass = pass, rank = rank, name = name, mode = mode, index = i + 1 });
            }
            if (sub.ProgramBlocks.Count > 0 || !candidates.Any(c => c.rank > 0))
                throw new FormatException("No suitable URP forward or untagged color pass was found.");
            int best = candidates.Max(c => c.rank);
            if (candidates.Count(c => c.rank == best) > 1 && candidates.Any(c => c.rank == best && !string.IsNullOrEmpty(c.mode)))
                throw new FormatException("Ambiguous color passes: " +
                    string.Join(", ", candidates.Where(c => c.rank == best).Select(c => c.description)));
            var selected = candidates.First(c => c.rank == best);
            report.converted.Add(selected.description);
            var result = new List<ProgramPass> { selected };
            foreach (var item in candidates.Where(c => c != selected))
            {
                if (item.rank == 0 && WhimCustomPass.IsReserved(item.mode))
                    report.review.Add(item.description + " is a built-in pass. Its source was skipped. Check the generated URP passes.");
                else result.Add(item);
            }
            return result;
        }

        void Validate()
        {
            graph.ValidateGraph();
            if (graph.messageManager.HasSeverity(_ => true, ShaderCompilerMessageSeverity.Error))
                throw new FormatException(string.Join("\n", graph.messageManager.ErrorStrings(_ => true)));
        }

        void Settings(IEnumerable<Lab.ShaderLabCommandNode> commands)
        {
            var target = graph.activeTargets.OfType<UniversalTarget>().Single();
            target.allowMaterialOverride = false;
            target.castShadows = target.receiveShadows = false;
            target.renderFace = RenderFace.Front;
            target.zWriteControl = ZWriteControl.ForceEnabled;
            target.zTestMode = ZTestMode.LEqual;
            target.surfaceType = SurfaceType.Opaque;
            foreach (var command in commands)
            {
                switch (command)
                {
                    case Lab.ShaderLabCommandTagsNode tags:
                        foreach (var tag in tags.Tags)
                        {
                            if (tag.Key == "LightMode" && tag.Value is not ("SRPDefaultUnlit" or "UniversalForward" or "UniversalForwardOnly" or "Always"))
                                throw new FormatException("Unsupported LightMode " + tag.Value);
                            if (tag.Key == "RenderPipeline" && tag.Value != "UniversalPipeline")
                                throw new FormatException("Only URP or untagged passes are supported.");
                            if (tag.Key is not ("LightMode" or "RenderPipeline"))
                                report.review.Add($"Check tag {tag.Key} = {tag.Value}. URP generates the output tags.");
                        }
                        break;
                    case Lab.ShaderLabCommandCullNode c when !c.Mode.IsPropertyReference:
                        target.renderFace = c.Mode.Value switch
                        {
                            Lab.CullMode.Off => RenderFace.Both, Lab.CullMode.Front => RenderFace.Back, _ => RenderFace.Front
                        };
                        break;
                    case Lab.ShaderLabCommandZWriteNode w when !w.Enabled.IsPropertyReference:
                        target.zWriteControl = w.Enabled.Value ? ZWriteControl.ForceEnabled : ZWriteControl.ForceDisabled;
                        break;
                    case Lab.ShaderLabCommandZTestNode z when !z.Mode.IsPropertyReference:
                        target.zTestMode = z.Mode.Value == Lab.ComparisonMode.Off ? ZTestMode.Disabled :
                            (ZTestMode)Enum.Parse(typeof(ZTestMode), z.Mode.Value.ToString());
                        break;
                    case Lab.ShaderLabCommandBlendNode b:
                        if (b.RenderTarget != 0 || b.SourceFactorRGB?.IsPropertyReference == true ||
                            b.DestinationFactorRGB?.IsPropertyReference == true)
                            throw new FormatException("Per-target and property-driven Blend require manual conversion.");
                        string pair = b.Enabled ? $"{b.SourceFactorRGB} {b.DestinationFactorRGB}" : "Off";
                        target.surfaceType = pair is "Off" or "One Zero" ? SurfaceType.Opaque : SurfaceType.Transparent;
                        bool exact = !string.IsNullOrEmpty(WhimCustomPass.Target(graph).importedStates.blend);
                        target.alphaMode = pair switch
                        {
                            "Off" or "One Zero" or "SrcAlpha OneMinusSrcAlpha" => AlphaMode.Alpha,
                            "One OneMinusSrcAlpha" when !exact => AlphaMode.Premultiply,
                            "SrcAlpha One" => AlphaMode.Additive,
                            "DstColor Zero" when !exact => AlphaMode.Multiply,
                            _ when exact => AlphaMode.Alpha,
                            _ => throw new FormatException("Unsupported Blend " + pair)
                        };
                        if (exact) report.converted.Add("Exact Blend · " + WhimCustomPass.Target(graph).importedStates.blend);
                        if (target.alphaMode is AlphaMode.Premultiply or AlphaMode.Multiply)
                            report.review.Add("Check the RGB output. URP applies alpha modulation for this blend mode.");
                        break;
                    case Lab.ShaderLabCommandNameNode or Lab.ShaderLabCommandLodNode or Lab.ShaderLabCommandAlphaToMaskNode: break;
                    case Lab.ShaderLabCommandLightingNode lighting when !lighting.Enabled.IsPropertyReference && !lighting.Enabled.Value: break;
                    default: throw new FormatException("Unsupported or property-driven state " +
                        command.GetType().Name.Replace("ShaderLabCommand", "").Replace("Node", ""));
                }
            }
            graph.UpdateActiveBlocks(graph.GetActiveBlocksForAllActiveTargets());
            report.converted.Add($"URP · {target.surfaceType} · {target.alphaMode} · render {target.renderFace} faces · ZWrite {target.zWriteControl} · ZTest {target.zTestMode}");
        }

        void AddProperty(Lab.ShaderPropertyNode p)
        {
            bool Has(string key) => p.Attributes.Any(a => a.Equals(key, StringComparison.OrdinalIgnoreCase));
            AbstractShaderProperty prop;
            switch (p.Value)
            {
                case Lab.ShaderPropertyValueFloatNode f:
                    var number = new Vector1ShaderProperty { value = f.Number };
                    if (p.RangeMinMax is { } range)
                    {
                        number.floatType = FloatType.Slider;
                        number.rangeValues = new Vector2(range.Min, range.Max);
                    }
                    else if (p.Kind == Lab.ShaderPropertyKind.Int) number.floatType = FloatType.Integer;
                    prop = number;
                    break;
                case Lab.ShaderPropertyValueIntegerNode i:
                    prop = new Vector1ShaderProperty { floatType = FloatType.Integer, value = i.Number };
                    if (p.Kind == Lab.ShaderPropertyKind.Integer) report.review.Add(p.Uniform + " uses a float-backed integer field.");
                    break;
                case Lab.ShaderPropertyValueVectorNode v:
                    prop = new Vector4ShaderProperty { value = new Vector4(v.Vector.x, v.Vector.y, v.Vector.z, v.Vector.w) };
                    break;
                case Lab.ShaderPropertyValueColorNode c:
                    prop = new ColorShaderProperty { value = new Color(c.Color.r, c.Color.g, c.Color.b, c.HasAlphaChannel ? c.Color.a : 1),
                        colorMode = Has("HDR") ? ColorMode.HDR : ColorMode.Default, isMainColor = Has("MainColor") };
                    break;
                case Lab.ShaderPropertyValueTextureNode tex when p.Kind == Lab.ShaderPropertyKind.Texture2D:
                    var texture = new Texture2DShaderProperty { useTilingAndOffset = !Has("NoScaleOffset"), isMainTexture = Has("MainTexture") };
                    texture.defaultType = tex.TextureName.ToLowerInvariant() switch
                    {
                        "" or "white" => Texture2DShaderProperty.DefaultType.White,
                        "black" => Texture2DShaderProperty.DefaultType.Black,
                        "gray" or "grey" => Texture2DShaderProperty.DefaultType.Grey,
                        "bump" => Texture2DShaderProperty.DefaultType.NormalMap,
                        "red" => Texture2DShaderProperty.DefaultType.Red,
                        "lineargray" or "lineargrey" => Texture2DShaderProperty.DefaultType.LinearGrey,
                        _ => throw new FormatException("Unknown texture default on " + p.Uniform)
                    };
                    prop = texture;
                    break;
                default: throw new FormatException($"Unsupported property {p.Uniform} ({p.Kind}).");
            }
            foreach (var a in p.Attributes)
                if (a is not ("HDR" or "MainColor" or "MainTexture" or "NoScaleOffset" or "HideInInspector"))
                    report.review.Add($"Attribute [{a}] on {p.Uniform} requires manual setup.");
            prop.displayName = p.Name;
            prop.overrideReferenceName = report.stateBindings.TryGetValue(p.Uniform, out var mapped) ? mapped : p.Uniform;
            if (mapped != null && prop is Vector1ShaderProperty state) state.value = stateValues[p.Uniform];
            prop.generatePropertyBlock = true;
            prop.hidden = mapped == null && Has("HideInInspector");
            if (!properties.TryAdd(p.Uniform, prop)) throw new FormatException("Duplicate property " + p.Uniform);
            graph.AddGraphInput(prop);
            if (prop.referenceName != (mapped ?? p.Uniform)) throw new FormatException("Cannot preserve reference " + p.Uniform);
            report.converted.Add($"{p.Name} ({p.Uniform}) · {p.Kind}");
        }
    }
}
