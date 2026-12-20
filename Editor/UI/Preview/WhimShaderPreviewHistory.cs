// Adapted from WhimTex ShaderGraphPreviewState.cs.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.ShaderGraph.Serialization;

namespace DCFApixels.WhimShader
{
    // Compare only the two sides of a native history restore. No serialization on
    // ordinary edits or idle frames. Entry.dependencies already contains the full
    // upstream closure, so a shared parent needs just one local stamp per side.
    internal sealed class WhimShaderPreviewHistory
    {
        readonly Dictionary<string, (string code, string value)> local = new();
        readonly ILookup<AbstractMaterialNode, Edge> inputs;
        readonly string globals;

        internal static bool Numeric(AbstractShaderProperty property) =>
            property is Vector1ShaderProperty or Vector2ShaderProperty or Vector3ShaderProperty or
                Vector4ShaderProperty or ColorShaderProperty or BooleanShaderProperty;

        internal static string Contract(AbstractShaderProperty property)
        {
            var data = JObject.Parse(property.Serialize());
            if (Numeric(property)) data.Remove("m_Value");
            return data.ToString(Formatting.None);
        }

        internal static WhimShaderPreviewHistory Capture(GraphData graph)
        {
            // External includes, assets, implicit interpolators and keywords can
            // change the program independently of the ordinary incoming wires.
            if (graph.isSubGraph || graph.keywords.Any() || graph.dropdowns.Any() ||
                graph.properties.Any(p => !Numeric(p)) ||
                graph.GetNodes<AbstractMaterialNode>().Any(n => n is SubGraphNode or CustomFunctionNode or
                    BlockNode { isCustomBlock: true })) return null;
            return new WhimShaderPreviewHistory(graph);
        }

        WhimShaderPreviewHistory(GraphData graph)
        {
            inputs = graph.edges.ToLookup(e => e.inputSlot.node);
            // Retain precision, contexts, target options and declaration order.
            var root = JObject.Parse(graph.Serialize());
            root.Remove("m_Nodes");
            root.Remove("m_Edges");
            root["targets"] = new JArray(graph.activeTargets.Select(target => MultiJson.Serialize(target)));
            root["contracts"] = new JArray(graph.properties.Select(Contract));
            globals = root.ToString(Formatting.None);
        }

        internal void Remember(IEnumerable<AbstractMaterialNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (local.ContainsKey(node.objectId)) continue;
                var data = JObject.Parse(node.Serialize());
                data.Remove("m_DrawState");
                data.Remove("m_PreviewExpanded");
                data.Remove("m_Group");
                data["active"] = node.isActive;
                data["valid"] = node.isValid;
                var slots = new List<MaterialSlot>();
                node.GetSlots(slots);
                data["slots"] = new JArray(slots.Select(s =>
                    new JArray((int)s.concreteValueType, s.Serialize())));
                data["links"] = new JArray(inputs[node].Select(e =>
                    new JArray(e.inputSlot.slotId, e.outputSlot.node.objectId, e.outputSlot.slotId)));
                var value = node is PropertyNode property ? property.property?.Serialize() : null;
                local.Add(node.objectId, (data.ToString(Formatting.None), value));
            }
        }

        internal bool Match(WhimShaderPreviewHistory previous, HashSet<AbstractMaterialNode> nodes,
            HashSet<string> oldNodes, out bool values)
        {
            values = true;
            if (globals != previous.globals || nodes.Count != oldNodes.Count) return false;
            Remember(nodes);
            foreach (var node in nodes)
            {
                var stamp = local[node.objectId];
                if (!oldNodes.Contains(node.objectId) || !previous.local.TryGetValue(node.objectId, out var old) || old.code != stamp.code) return false;
                values &= stamp.value == old.value;
            }
            return true;
        }
    }
}
