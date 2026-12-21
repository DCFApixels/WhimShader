using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor.Graphing;
using UnityEditor.Graphing.Util;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderValidation
    {
        static void ValidatePassSwitch(List<string> checks, ValidationMemoryGuard guard)
        {
            var graph = WhimShaderURP.CreateGraph(false);
            var owner = graph.owner;
            try
            {
                var vertex = graph.GetNodes<BlockNode>().Single(n => n.descriptor == BlockFields.VertexDescription.Position);
                var color = graph.GetNodes<BlockNode>().Single(n => n.descriptor == WhimSurfaceBlocks.Color);
                var sine = new SineNode();
                graph.AddNode(sine);
                var original = sine.GetOutputSlots<MaterialSlot>().Single();
                graph.Connect(original.slotReference, vertex.GetSlotReference(0));
                graph.Connect(original.slotReference, color.GetSlotReference(0));
                var before = MultiJson.Serialize(graph);

                var menu = new DropdownMenu();
                WhimShaderPassSwitchNode node = null;
                WhimShaderWindow.InsertPassActions(menu, flag => node = WhimShaderWindow.InsertPassSwitch(
                    graph, vertex.FindInputSlot<MaterialSlot>(0), flag, Vector2.zero));
                menu.MenuItems().OfType<DropdownMenuAction>().Single(a => a.name == "Insert Pass Switch/Shadow Caster").Execute();
                if (node == null || vertex.GetInputNodeFromSlot(0) != node || color.GetInputNodeFromSlot(0) != sine ||
                    node.GetInputNodeFromSlot(WhimShaderPassSwitchNode.Default) != sine || node.Selected(2) != WhimShaderPassSwitchNode.Default)
                    throw new Exception("Pass Switch insertion lost Default, fan-out or disconnected fallback.");
                var shadow = node.Rows.Single();
                node.Toggle(shadow, 4);
                if (node.For(4) != shadow || node.AddPass(4) != null) throw new Exception("Overlapping pass assignments.");
                checks.Add("Pass Switch port action, fan-out, empty fallback and grouped inputs");

                void Bind(int flag, AbstractMaterialNode branch)
                {
                    var input = node.For(flag) ?? node.AddPass(flag);
                    graph.AddNode(branch);
                    var output = branch.GetOutputSlots<MaterialSlot>().Single();
                    if (graph.Connect(output.slotReference, node.GetSlotReference(input.id)) == null)
                        throw new Exception("Could not connect " + input.Label);
                }

                Bind(2, new CosineNode());
                Bind(8, new AbsoluteNode());
                Bind(16, new FloorNode());
                Bind(32, new CeilingNode());
                Bind(64, new FractionNode());
                Bind(128, new NegateNode());
                node.AddPass(1); // Empty explicit Forward still uses Default.
                graph.ValidateGraph();
                AssertNoGraphErrors(graph, "Pass Switch");
                var after = MultiJson.Serialize(graph);
                guard?.Check();
                var source = WhimShaderSwitcherNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                    "WhimShader/ValidationPassSwitch", humanReadable: true).generatedShader;
                guard?.Check();
                var expected = new Dictionary<string, string>
                {
                    ["UniversalForwardOnly"] = "Sine", ["ShadowCaster"] = "Cosine", ["DepthOnly"] = "Cosine",
                    ["DepthNormalsOnly"] = "Absolute", ["MotionVectors"] = "Floor", ["Meta"] = "Ceiling",
                    ["SceneSelectionPass"] = "Fraction", ["Picking"] = "Negate"
                };
                var modes = Regex.Matches(source, "\"LightMode\"\\s*=\\s*\"([^\"]+)\"");
                var found = new HashSet<string>();
                for (int i = 0; i < modes.Count; i++)
                {
                    var mode = modes[i].Groups[1].Value;
                    if (!expected.TryGetValue(mode, out var only)) continue;
                    int end = i + 1 < modes.Count ? modes[i + 1].Index : source.Length;
                    var pass = source.Substring(modes[i].Index, end - modes[i].Index);
                    foreach (var marker in expected.Values.Distinct())
                        if (pass.Contains("Unity_" + marker + "_") != (marker == only))
                            throw new Exception($"Pass Switch {mode} expected only {only}, mismatch for {marker}.");
                    found.Add(mode);
                }
                if (found.Count != expected.Count)
                    throw new Exception("Missing pass: " + string.Join(", ", expected.Keys.Except(found)));
                AssertNoGraphErrors(graph, "Per-pass source generation");
                checks.Add("Pass Switch isolates all eight standard URP passes in generated ShaderLab");

                Bind(1, new UVNode());
                if (node.FindOutputSlot<MaterialSlot>(0).concreteValueType != ConcreteSlotValueType.Vector1)
                    throw new Exception("An override changed the type of Default.");
                using (WhimShaderPassSwitchNode.Generation.Begin(graph, GenerationMode.Preview))
                    if (node.GetInputSlots<MaterialSlot>().Single().id != node.For(1).id)
                        throw new Exception("Pass Switch preview did not follow Forward.");
                node.Remove(node.For(1));
                if (node.GetInputSlots<MaterialSlot>().Count() != node.Rows.Count + 1 ||
                    node.GetInputNodeFromSlot(shadow.id) is not CosineNode || node.Selected(1) != WhimShaderPassSwitchNode.Default)
                    throw new Exception("Pass Switch changed other ports when deleting a connected input.");
                checks.Add("Pass Switch preview selection, type stability, removal and restoration of inputs");
                guard?.Check();

                void Restore(string json)
                {
                    graph.ClearChanges();
                    var snapshot = new GraphData();
                    MultiJson.Deserialize(snapshot, json);
                    graph.owner.graphDataStore.Dispatch(new HandleUndoRedoAction { newGraphData = snapshot });
                    AssertNoGraphErrors(graph, "Pass Switch history");
                }

                Restore(before);
                var position = graph.GetNodes<BlockNode>().Single(n => n.descriptor == BlockFields.VertexDescription.Position);
                if (graph.GetNodes<WhimShaderPassSwitchNode>().Any() || position.GetInputNodeFromSlot(0) is not SineNode)
                    throw new Exception("Pass Switch undo did not restore the original connection.");
                Restore(after);
                var copy = graph.GetNodes<WhimShaderPassSwitchNode>().Single();
                if (copy.Rows.Count != 7 || copy.For(4)?.id != shadow.id || copy.For(2) != copy.For(4) ||
                    copy.GetInputNodeFromSlot(shadow.id) is not CosineNode || copy.GetInputNodeFromSlot(copy.Selected(1)) is not SineNode ||
                    graph.GetNodes<BlockNode>().Single(n => n.descriptor == BlockFields.VertexDescription.Position).GetInputNodeFromSlot(0) != copy)
                    throw new Exception("Pass Switch redo lost branch assignments or wires.");
                checks.Add("Pass Switch serialized rows and connections restored via Shader Graph Undo/Redo");
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }
    }
}
