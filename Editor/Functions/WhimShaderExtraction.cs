using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor.Graphing;
using UnityEditor.Rendering;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    // Work exclusively on a clone. Both boundary discovery and native shader
    // generation must succeed before the window registers a single Undo edit.
    internal sealed partial class WhimShaderExtraction
    {
        readonly GraphData graph;
        readonly HashSet<AbstractMaterialNode> selected;
        readonly List<AbstractMaterialNode> order = new();
        readonly Dictionary<SlotReference, WhimFunctionPort> inputs = new();
        readonly Dictionary<SlotReference, WhimFunctionPort> outputs = new();
        readonly List<IEdge> outgoing = new();
        readonly List<IEdge> incoming = new();
        readonly List<IEdge> untouched = new();
        readonly WhimFunctionDraft draft = new() { ports = new() };
        readonly WhimShaderCustomFunctionNode function = new();
        readonly HashSet<string> names = new(StringComparer.Ordinal);
        readonly Dictionary<string, string> variables = new(StringComparer.Ordinal);
        readonly Dictionary<AbstractMaterialNode, ConcretePrecision> precisions = new();
        ShaderStageCapability stage = ShaderStageCapability.All;

        // Graph inputs and nodes with live graph/asset state keep their identity.
        // Their output slots become the parameters of the extracted function.
        internal static bool CanExtract(AbstractMaterialNode node)
        {
            if (node == null || !node.canDeleteNode || !WhimShaderArrangement.Visible(node) ||
                node is BlockNode or PropertyNode or KeywordNode or DropdownNode or SubGraphNode or
                    SubGraphOutputNode or WhimShaderPassSwitchNode or WhimLightingNode or SwitchNode) return false;
            if (node is CustomFunctionNode)
                return node is WhimShaderCustomFunctionNode custom && custom.draft.mode == WhimFunctionSource.Body;
            if (node is WhimShaderRerouteNode route) return route.Inputs.Count == 1;
            return node is IGeneratesBodyCode && (node.GetInputSlots<MaterialSlot>().Any() ||
                node is ConstantNode or BooleanNode or ColorNode or IntegerNode or SliderNode or Matrix2Node or Matrix3Node or Matrix4Node);
        }

        internal static GraphData Prepare(GraphData original, IEnumerable<string> ids)
        {
            var copy = WhimShaderApi.Clone(original);
            try
            {
                var conversion = new WhimShaderExtraction(copy, ids);
                conversion.Build();
                return copy;
            }
            catch { Object.DestroyImmediate(copy.owner); throw; }
        }

        WhimShaderExtraction(GraphData graph, IEnumerable<string> ids)
        {
            this.graph = graph;
            selected = new HashSet<AbstractMaterialNode>();
            foreach (var id in ids)
            {
                var node = graph.GetNodeFromId(id) ?? throw new FormatException("Selection changed. Select the nodes again.");
                if (!CanExtract(node)) continue;
                if (node is WhimShaderCustomFunctionNode custom)
                {
                    if (custom.functionBody != custom.draft.code || !string.IsNullOrEmpty(custom.appliedInclude) ||
                        !string.IsNullOrEmpty(custom.appliedSource) || custom.draft.DisplayTitle != custom.appliedTitle ||
                        custom.draft.ports.Count != node.GetSlots<MaterialSlot>().Count() ||
                        custom.draft.ports.Any(p => !WhimShaderExpansion.Matches(custom, p)))
                        throw new FormatException("Compile the selected Custom Function edits before converting.");
                }
                selected.Add(node);
                precisions[node] = node.concretePrecision;
            }
            if (selected.Count == 0 || selected.All(n => n is WhimShaderRerouteNode))
                throw new FormatException("Select at least one calculation to convert.");
            if (selected.Count == 1 && selected.First() is CustomFunctionNode)
                throw new FormatException("This is already a Custom Function.");
        }

        void Build()
        {
            var sorted = selected.OrderBy(n => n.drawState.position.x).ThenBy(n => n.drawState.position.y)
                .ThenBy(n => n.objectId, StringComparer.Ordinal).ToArray();
            var visited = new HashSet<AbstractMaterialNode>();
            void Visit(AbstractMaterialNode node)
            {
                if (!visited.Add(node)) return;
                foreach (var slot in node.GetInputSlots<MaterialSlot>().OrderBy(s => s.id))
                {
                    var upstream = node.GetInputNodeFromSlot(slot.id);
                    if (upstream != null && selected.Contains(upstream)) Visit(upstream);
                }
                order.Add(node);
            }
            foreach (var node in sorted) Visit(node);
            var first = sorted[0];
            function.group = selected.All(n => n.group == first.group) ? first.group : null;
            var draw = first.drawState;
            draw.expanded = true;
            draw.position = new Rect(new Vector2(first.drawState.position.x, sorted.Min(n => n.drawState.position.y)), Vector2.zero);
            function.drawState = draw;
            function.previewExpanded = selected.Any(n => n.previewExpanded);
            if (function.group != null && !string.IsNullOrWhiteSpace(function.group.title))
                draft.title = function.group.title;

            MaterializeDefaults();
            Boundaries();
            CheckPaths();
            var proxy = BindArguments();
            WriteCode();
            draft.requiredStage = stage;
            function.ApplyUnchecked(draft);
            graph.AddNode(function, false);
            foreach (var input in inputs)
                Link(input.Key, function.GetSlotReference(input.Value.id));
            foreach (var edge in outgoing)
                Link(function.GetSlotReference(outputs[edge.outputSlot].id), edge.inputSlot);
            TransferMetadata();

            if (proxy != null) selected.Add(proxy);
            var remove = graph.edges.Where(e => selected.Contains(e.inputSlot.node) || selected.Contains(e.outputSlot.node)).ToArray();
            graph.RemoveElements(selected.ToArray(), remove, Array.Empty<GroupData>(), Array.Empty<StickyNoteData>());
            graph.ValidateGraph();
            if (graph.messageManager.HasSeverity(_ => true, ShaderCompilerMessageSeverity.Error))
                throw new FormatException(string.Join("\n", graph.messageManager.ErrorStrings(_ => true)));
            foreach (var edge in untouched)
                if (!graph.GetEdges(edge.inputSlot).Any(e => e.outputSlot.Equals(edge.outputSlot)))
                    throw new FormatException("Shader Graph could not preserve all external connections.");
        }

        void Link(SlotReference from, SlotReference to)
        {
            if (!from.slot.IsCompatibleWith(to.slot) || !WhimShaderStages.Compatible(from.slot, to.slot))
                throw new FormatException($"Incompatible type or shader stage between {from.node.name} and {to.node.name}.");
            untouched.Add(graph.Connect(from, to) ?? throw new FormatException("Shader Graph refused a boundary wire."));
        }

        void MaterializeDefaults()
        {
            // GetSlotValue would otherwise emit IN.uvN or a texture property
            // owned by the deleted node, neither of which exists in a function.
            var uvs = new Dictionary<UVChannel, UVNode>();
            int index = 0;
            void Place(AbstractMaterialNode node)
            {
                var draw = node.drawState;
                draw.position = new Rect(function.drawState.position.position + new Vector2(-300, 200 * index++), Vector2.zero);
                node.drawState = draw;
                node.group = function.group;
                node.previewExpanded = false;
                graph.AddNode(node, false);
            }
            foreach (var slot in order.SelectMany(n => n.GetInputSlots<MaterialSlot>()).Where(s => !s.isConnected).ToArray())
            {
                AbstractMaterialNode input;
                if (slot is UVMaterialSlot uv)
                {
                    if (!uvs.TryGetValue(uv.channel, out var node))
                    {
                        node = new UVNode { uvChannel = uv.channel };
                        uvs.Add(uv.channel, node);
                        Place(node);
                    }
                    input = node;
                }
                else
                {
                    // An empty Texture2DAssetNode always falls back to white.
                    // Do not silently replace a black or normal-map fallback.
                    input = slot switch
                    {
                        Texture2DInputMaterialSlot t when t.texture == null &&
                            t.defaultType != Texture2DShaderProperty.DefaultType.White =>
                            throw new FormatException($"Connect {slot.displayName} explicitly to preserve its {t.defaultType} default."),
                        Texture2DInputMaterialSlot t => new Texture2DAssetNode { texture = t.texture },
                        Texture2DArrayInputMaterialSlot t => new Texture2DArrayAssetNode { texture = t.textureArray },
                        Texture3DInputMaterialSlot t when t.texture == null || t.texture is Texture3D =>
                            new Texture3DAssetNode { texture = (Texture3D)t.texture },
                        Texture3DInputMaterialSlot _ => throw new FormatException($"Connect {slot.displayName} explicitly before converting."),
                        CubemapInputMaterialSlot t => new CubemapAssetNode { cubemap = t.cubemap },
                        _ => null
                    };
                    if (input == null) continue;
                    Place(input);
                }
                if (graph.Connect(input.GetSlotReference(0), slot.slotReference) == null)
                    throw new FormatException($"Unable to preserve the default {slot.displayName}.");
            }
        }

        void Boundaries()
        {
            foreach (var e in graph.edges)
            {
                bool a = selected.Contains(e.outputSlot.node), b = selected.Contains(e.inputSlot.node);
                if (a && !b) outgoing.Add(e);
                if (!a && b) incoming.Add(e);
                if (!a && !b) untouched.Add(e);
            }
            var sources = incoming.Select(e => e.outputSlot).Distinct().OrderBy(s => s.node.drawState.position.y)
                .ThenBy(s => s.node.objectId, StringComparer.Ordinal).ThenBy(s => s.slotId).ToArray();
            foreach (var s in sources) inputs.Add(s, Port(s, SlotType.Input, sources.Length == 1 ? "In" : "In_" + Label(s)));

            var exported = new List<SlotReference>();
            foreach (var node in order)
            {
                var slots = node.GetOutputSlots<MaterialSlot>().OrderBy(s => s.id).ToArray();
                bool terminal = !slots.Any(s => s.isConnected);
                foreach (var slot in slots)
                {
                    stage &= slot.stageCapability;
                    if (terminal || outgoing.Any(e => e.outputSlot.Equals(slot.slotReference))) exported.Add(slot.slotReference);
                }
            }
            if (stage == ShaderStageCapability.None) throw new FormatException("Select calculations from compatible shader stages.");
            foreach (var s in exported)
                outputs.Add(s, Port(s, SlotType.Output, exported.Count == 1 ? "Out" : "Out_" + Label(s)));
            WhimShaderFunctions.ValidatePorts(draft);
        }

        static string Label(SlotReference s)
        {
            var label = s.slot.shaderOutputName;
            return string.IsNullOrEmpty(label) || label == "Out" ? s.node.name : label;
        }

        string Name(string hint)
        {
            string stem = Regex.Replace(hint, "[^a-zA-Z0-9_]", "");
            if (stem.Length > 48) stem = stem.Substring(0, 48);
            string result = stem;
            int id = 2;
            while (!names.Add(result)) result = stem + id++;
            return result;
        }

        WhimFunctionPort Port(SlotReference slot, SlotType direction, string hint)
        {
            var type = slot.slot.concreteValueType;
            string hlsl = type == ConcreteSlotValueType.Boolean ? "bool" : type.ToShaderString("float");
            var port = new WhimFunctionPort { id = draft.ports.Count, name = Name(hint), type = WhimShaderFunctions.PortType(hlsl), direction = direction };
            draft.ports.Add(port);
            return port;
        }

        void CheckPaths()
        {
            // A -> outside -> B becomes a self-dependency if A and B collapse.
            var downstream = graph.edges.ToLookup(e => e.outputSlot.node, e => e.inputSlot.node);
            var pending = new Queue<AbstractMaterialNode>(outgoing.Select(e => e.inputSlot.node));
            var visited = new HashSet<AbstractMaterialNode>();
            while (pending.Count > 0)
            {
                var node = pending.Dequeue();
                if (!visited.Add(node)) continue;
                foreach (var next in downstream[node])
                {
                    if (selected.Contains(next))
                        throw new FormatException($"Conversion would create a cycle through {node.name}. Include the intermediate calculation or narrow the selection.");
                    pending.Enqueue(next);
                }
            }
        }

        // Give native generators real typed source slots with unambiguous names.
        // SG still performs all the usual truncation, padding and scalar splats.
        WhimShaderCustomFunctionNode BindArguments()
        {
            if (inputs.Count == 0) return null;
            var proxy = new WhimShaderCustomFunctionNode();
            var signature = new WhimFunctionDraft { ports = inputs.Values.Select(p => new WhimFunctionPort
                { id = p.id, type = p.type, name = p.name, direction = SlotType.Output }).ToList() };
            proxy.ApplyPrepared(signature, "// Temporary input bindings");
            graph.AddNode(proxy, false);
            foreach (var port in signature.ports) variables.Add(proxy.GetVariableNameForSlot(port.id), port.name);
            foreach (var e in incoming)
                if (graph.Connect(proxy.GetSlotReference(inputs[e.outputSlot].id), e.inputSlot) == null)
                    throw new FormatException("Failed to resolve an external input.");
            return proxy;
        }

        void TransferMetadata()
        {
            var metadata = graph.GetNodes<WhimShaderNodePresentationMetadata>().FirstOrDefault();
            if (metadata == null) return;
            var ids = new HashSet<string>(selected.Select(n => n.objectId));
            foreach (var alias in metadata.authoringNames.Where(a => ids.Contains(a.nodeId))) alias.nodeId = function.objectId;
            var previous = metadata.previews.Where(e => e != null && ids.Contains(e.nodeId)).ToList();
            metadata.previews.RemoveAll(previous.Contains);
            foreach (var pair in outputs)
            {
                var preview = previous.FirstOrDefault(e => e.nodeId == pair.Key.node.objectId &&
                    e.settings.outputSlotId == pair.Key.slotId);
                if (preview == null) continue;
                preview.nodeId = function.objectId;
                preview.settings.outputSlotId = pair.Value.id;
                metadata.previews.Add(preview);
                break;
            }
        }
    }
}
