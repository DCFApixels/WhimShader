using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using H = DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL;

namespace DCFApixels.WhimShader
{
    // ShaderLab exposes an HDR color as the raw uniform. SG 17.7's PropertyNode
    // inserts LinearToSRGB in Gamma projects, even for a direct uniform read.
    [Serializable]
    internal sealed class WhimRawColorPropertyNode : PropertyNode, IGeneratesBodyCode
    {
        internal override bool ExposeToSearcher => false;

        void IGeneratesBodyCode.GenerateNodeCode(ShaderStringBuilder sb, GenerationMode mode)
        {
            if (property is ColorShaderProperty { colorMode: ColorMode.HDR } && !owner.isSubGraph && !property.isConnectionTestable)
                sb.AppendLine($"$precision4 {GetVariableNameForSlot(OutputSlotId)} = {property.GetHLSLVariableName(false, mode)};");
            else base.GenerateNodeCode(sb, mode);
        }
    }

    internal sealed partial class WhimShaderLabImport
    {
        sealed class Stage
        {
            internal string body;
            internal readonly WhimFunctionDraft draft;
            internal readonly List<(int port, SlotReference source)> inputs = new();
            internal readonly List<(int port, AbstractMaterialNode target)> outputs = new();
            internal Stage(string title) => draft = new WhimFunctionDraft { title = title, ports = new() };

            internal void Input(string name, string type, SlotReference source)
            {
                if (draft.ports.Any(p => p.name == name)) return;
                int id = draft.ports.Count;
                draft.ports.Add(new WhimFunctionPort { id = id, type = type, name = name, direction = SlotType.Input });
                inputs.Add((id, source));
            }

            internal int Output(string name, int width, params AbstractMaterialNode[] targets)
            {
                int id = draft.ports.Count;
                draft.ports.Add(new WhimFunctionPort { id = id, type = VectorType(width), name = name, direction = SlotType.Output });
                foreach (var target in targets) outputs.Add((id, target));
                return id;
            }
        }

        BlockNode Block(BlockFieldDescriptor descriptor) => graph.GetNodes<BlockNode>().Single(n => n.descriptor == descriptor);

        void Link(SlotReference source, SlotReference target)
        {
            if (!WhimShaderStages.Compatible(source.slot, target.slot) || graph.Connect(source, target) == null)
                throw new FormatException($"Cannot connect {source.node.name} to {target.node.name} in this shader stage.");
        }

        SlotReference Source(string key, Func<AbstractMaterialNode> create)
        {
            if (!sources.TryGetValue(key, out var slot))
            {
                var node = create();
                graph.AddNode(node);
                if (node is PropertyNode pn) pn.property = properties[key];
                slot = node.GetSlotReference(0);
                sources.Add(key, slot);
            }
            return slot;
        }

        static GeometryNode ObjectSpace(GeometryNode node)
        {
            var options = node.spacePopup;
            options.selectedEntry = (int)CoordinateSpace.Object;
            node.spacePopup = options;
            return node;
        }

        void BindInputs(Stage stage, H.FunctionDefinitionNode f, bool vertex)
        {
            foreach (var (name, semantic, width) in Inputs(f))
            {
                if (vertex && semantic is "NORMAL" or "NORMAL0" or "POSITION" or "POSITION0")
                {
                    // Only the untouched mesh attribute corresponds to the native
                    // world-space node. A displaced position stays in the body.
                    string member = @"\b" + Regex.Escape(name).Replace(@"\.", @"\s*\.\s*");
                    bool normal = semantic.StartsWith("NORMAL", StringComparison.Ordinal);
                    string transform = normal ? "TransformObjectToWorldNormal" : "TransformObjectToWorld";
                    string world = normal ? "WSI_WorldNormal" : "WSI_WorldPosition";
                    if (!Regex.IsMatch(stage.body, member + @"\b(?:\s*\.\s*\w+)?\s*[-+*/]?="))
                    {
                        string mapped = Regex.Replace(stage.body, @"\b" + transform + @"\s*\(\s*" + member +
                            @"(?:\s*\.\s*xyz)?\s*\)", world);
                        if (mapped != stage.body)
                        {
                            stage.Input(world, "Float3", Source("vertex:" + world, () =>
                                normal ? new NormalVectorNode() : new PositionNode()));
                            stage.body = mapped;
                        }
                    }
                }
                string id = "WSI_In_" + semantic;
                string rewritten = ReplaceName(stage.body, name, id);
                if (rewritten == stage.body) continue;
                if (string.IsNullOrEmpty(semantic)) throw new FormatException("Missing input semantic on " + name);
                SlotReference src;
                if (semantic == "SV_ISFRONTFACE" && !vertex)
                {
                    stage.body = rewritten;
                    stage.Input(id, "Boolean", Source("fragment:face", () => new IsFrontFaceNode()));
                    continue;
                }
                if (!vertex)
                {
                    if (!varyings.TryGetValue(semantic, out var varying) || varying.width != width)
                        throw new FormatException($"No matching vertex output for {name} ({semantic}).");
                    src = varying.source;
                }
                else
                {
                    if (semantic is "TANGENT" or "TANGENT0" && width == 4 &&
                        Regex.IsMatch(rewritten, @"\b" + id + @"\b(?!\s*\.\s*[xyzrgb]{1,4}\b)"))
                        throw new FormatException("TANGENT.w requires a manual bitangent sign. Use tangent.xyz for the tangent vector.");
                    src = Source("vertex:" + semantic, () => semantic switch
                    {
                        "POSITION" or "POSITION0" => ObjectSpace(new PositionNode()),
                        "NORMAL" or "NORMAL0" => ObjectSpace(new NormalVectorNode()),
                        "TANGENT" or "TANGENT0" => ObjectSpace(new TangentVectorNode()),
                        "SV_VERTEXID" => new VertexIDNode(),
                        "SV_INSTANCEID" => new InstanceIDNode(),
                        "COLOR" or "COLOR0" => new VertexColorNode(),
                        _ when Regex.IsMatch(semantic, @"^TEXCOORD[0-3]$") =>
                            new UVNode { uvChannel = (UVChannel)(semantic.Last() - '0') },
                        _ => throw new FormatException($"Unsupported vertex input {name} ({semantic}).")
                    });
                    if (semantic is "SV_VERTEXID" or "SV_INSTANCEID")
                    {
                        rewritten = ReplaceName(rewritten, id, "((uint)" + id + ")");
                        report.review.Add(semantic + " uses a float graph input. Large integer IDs may lose precision.");
                    }
                }
                stage.body = rewritten;
                stage.Input(id, VectorType(width), src);
            }
        }

        void TextureTransform(Stage stage, string texture)
        {
            string scale = "WSI_Scale" + texture, offset = "WSI_Offset" + texture;
            string transform = texture + "_ST";
            stage.body = Regex.Replace(stage.body, @"\bTRANSFORM_TEX\s*\(\s*([\w.]+)\s*,\s*" + Regex.Escape(texture) + @"\s*\)",
                m => "(" + m.Groups[1].Value + " * " + scale + " + " + offset + ")");
            stage.body = ReplaceName(stage.body, transform + ".xy", scale);
            stage.body = ReplaceName(stage.body, transform + ".zw", offset);
            if (!Uses(stage.body, scale) && !Uses(stage.body, offset)) return;
            string key = "transform:" + texture;
            if (!sources.TryGetValue(key, out var source))
            {
                var node = new SplitTextureTransformNode();
                graph.AddNode(node);
                Link(Source(texture, () => new PropertyNode()), node.GetSlotReference(0));
                sources.Add(key, source = node.GetSlotReference(1));
            }
            if (Uses(stage.body, scale)) stage.Input(scale, "Float2", source);
            if (Uses(stage.body, offset)) stage.Input(offset, "Float2", source.node.GetSlotReference(2));
        }

        void BindGlobals(Stage stage, bool helper = false)
        {
            BindConstants(stage, helper);
            if (report.fullscreen) BindBlitSamples(stage);
            if (report.mode == ImportMode.BakeVariant)
                foreach (var pair in stateValues)
                    stage.body = ReplaceName(stage.body, pair.Key, "(" + pair.Value + ".0)");
            foreach (var name in keywordControls)
                if (Uses(stage.body, name)) throw new FormatException("Keyword control " + name + " is also used as a numeric uniform.");
            string time = "WSI_Time";
            foreach (var (field, expression) in new[] { ("_Time.x", "(WSI_Time * 0.05)"), ("_Time.y", time),
                ("_Time.z", "(WSI_Time * 2.0)"), ("_Time.w", "(WSI_Time * 3.0)"), ("_TimeParameters.x", time) })
                stage.body = ReplaceName(stage.body, field, expression);
            if (Uses(stage.body, time)) stage.Input(time, "Float", Source("time", () => new TimeNode()));

            foreach (var (uniform, prop) in properties)
            {
                string id = "WSI_P" + uniform;
                if (prop is Texture2DShaderProperty)
                {
                    TextureTransform(stage, uniform);
                    string name = Regex.Escape(uniform);
                    stage.body = Regex.Replace(stage.body, @"\btex2D\s*\(\s*" + name + @"\s*,",
                        _ => $"SAMPLE_TEXTURE2D({id}.tex, {id}.samplerstate,");
                    stage.body = Regex.Replace(stage.body, @"\b(SAMPLE_TEXTURE2D(?:_LOD)?)\s*\(\s*" + name +
                        @"\s*,\s*sampler" + name + @"\s*,", m => $"{m.Groups[1].Value}({id}.tex, {id}.samplerstate,");
                    if (Uses(stage.body, uniform + "_ST") || Uses(stage.body, "sampler" + uniform))
                        throw new FormatException("Unsupported sampler or texture transform for " + uniform);
                    stage.body = ReplaceName(stage.body, uniform, id);
                }
                else stage.body = ReplaceName(stage.body, uniform, id);
                if (Uses(stage.body, id))
                {
                    string type = prop switch { Texture2DShaderProperty => "Texture2D", Vector1ShaderProperty => "Float", _ => "Float4" };
                    stage.Input(id, type, Source(uniform, () => prop is ColorShaderProperty { colorMode: ColorMode.HDR }
                        ? new WhimRawColorPropertyNode() : new PropertyNode()));
                }
            }
            if (Uses(stage.body, "TRANSFORM_TEX") || Uses(stage.body, "tex2D"))
                throw new FormatException("Texture sampling requires a declared 2D property and a supported UV expression.");
        }

        static string Signature(WhimFunctionPort p)
        {
            string type = p.type == "Texture2D" ? "UnityTexture2D" :
                WhimShaderFunctions.CreateSlot(p).concreteValueType.ToShaderString("float");
            return (p.direction == SlotType.Output ? "out " : "") + type + " " + p.name;
        }

        // A Source helper cannot capture material uniforms. Thread its global
        // inputs through the call chain, preserving the declaration order.
        void BindHelpers(Stage stage, H.FunctionDefinitionNode[] helpers)
        {
            var draft = stage.draft;
            var reachable = new HashSet<string>();
            string body = stage.body;
            void Visit(string text, int depth)
            {
                if (depth > 12) throw new FormatException("Helper call depth exceeds 12.");
                foreach (var helper in helpers)
                {
                    string name = helper.Name.GetName();
                    if (Uses(text, name) && reachable.Add(name))
                    {
                        var matches = helpers.Where(f => f.Name.GetName() == name).ToArray();
                        if (matches.Length != 1) throw new FormatException("Ambiguous helper overload " + name);
                        Visit(Text(helper.Body), depth + 1);
                    }
                }
            }
            if (helpers.Length > 64) throw new FormatException("Too many helper definitions.");
            Visit(body, 0);
            if (reachable.Count == 0) return;
            var definitions = new List<(string name, string text)>();
            foreach (var helper in helpers.Where(f => reachable.Contains(f.Name.GetName())))
            {
                stage.body = Text(helper);
                BindGlobals(stage, helper: true);
                if (Regex.IsMatch(stage.body, @"\b(clip|discard)\b"))
                    throw new FormatException("Move helper clipping to the fragment entry.");
                definitions.Add((helper.Name.GetName(), stage.body));
            }
            var globals = draft.ports.Where(p => p.direction == SlotType.Input &&
                definitions.Any(d => Uses(d.text, p.name))).ToArray();
            string signature = string.Join(", ", globals.Select(Signature));
            string arguments = string.Join(", ", globals.Select(p => p.name));
            string prefix = current.Prefix + variantPrefix + (stage.outputs.Any(o => o.target is BlockNode b &&
                b.descriptor == BlockFields.VertexDescription.Position) ? "Vertex_" : "Fragment_");
            string Rewrite(string text, string declaration = null)
            {
                foreach (string name in reachable)
                {
                    text = Regex.Replace(text, @"\b" + Regex.Escape(name) + @"\s*\(\s*(void\s*(?=\)))?", m =>
                    {
                        string extra = declaration == name ? signature : arguments;
                        declaration = declaration == name ? null : declaration;
                        bool more = text[m.Index + m.Length] != ')';
                        return prefix + "Helper_" + name + "(" + extra + (extra.Length > 0 && more ? ", " : "");
                    });
                }
                return text;
            }
            stage.body = Rewrite(body);
            draft.entry = prefix + "Main";
            draft.mode = WhimFunctionSource.Source;
            draft.code = string.Join("\n", definitions.Select(d => Rewrite(d.text, d.name))) +
                "\nvoid " + draft.entry + "(" + string.Join(", ", draft.ports.Select(Signature)) +
                ")\n{\n" + stage.body + "\n}";
            WhimShaderFunctions.DiscoverPorts(draft);
            report.converted.Add(draft.title + " helpers · " + string.Join(", ", definitions.Select(d => d.name)));
        }

        WhimShaderCustomFunctionNode Emit(Stage stage, H.FunctionDefinitionNode[] helpers)
        {
            var draft = stage.draft;
            BindGlobals(stage);
            if (Regex.IsMatch(stage.body, @"\b(return|discard|clip)\b"))
                throw new FormatException(draft.title + " uses early returns or nested clipping. Use a top-level scalar clip or if (condition) discard.");
            foreach (var port in draft.ports.Where(p => p.direction == SlotType.Output))
                if (!Uses(stage.body, port.name)) throw new FormatException("Missing assignment to " + port.name);
            draft.code = stage.body;
            BindHelpers(stage, helpers);
            var fn = new WhimShaderCustomFunctionNode { precision = Precision.Single };
            fn.ApplyUnchecked(draft);
            graph.AddNode(fn);
            foreach (var (port, source) in stage.inputs) Link(source, fn.GetSlotReference(port));
            foreach (var (port, target) in stage.outputs)
            {
                if (target is BlockNode block)
                    current.outputs.Add(block, fn.GetSlotReference(port));
                else Link(fn.GetSlotReference(port), target.GetSlotReference(0));
            }
            stages.Add((fn.objectId, draft.title));
            return fn;
        }
    }
}
