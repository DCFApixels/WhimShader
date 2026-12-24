using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.Graphing.Util;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderValidation
    {
        public static object CheckPassSwitch(string monitor)
        {
            using var guard = new ValidationMemoryGuard(monitor, 30);
            var checks = new List<string>();
            var compiled = new List<string>();
            ValidatePassSwitch(checks, guard, compiled);
            return new { passed = true, checks, compiled, graphicsAPI = SystemInfo.graphicsDeviceType.ToString() };
        }

        static void ValidatePassSwitch(List<string> checks, ValidationMemoryGuard guard, List<string> compiled = null)
        {
            var graph = WhimShaderURP.CreateGraph(false);
            var owner = graph.owner;
            try
            {
                if (graph.vertexContext.blocks.Count != 1 || graph.fragmentContext.blocks.Count != 2 ||
                    !WhimShaderWindow.AvailableOutputs(graph.vertexContext).Select(e => e.title.Last()).ToHashSet()
                        .SetEquals(new[] { "Normal", "Tangent", "Geometry", "Custom Interpolator", WhimSurfaceSubTarget.Motion.displayName }) ||
                    WhimShaderWindow.AvailableOutputs(graph.fragmentContext).Count() != 5)
                    throw new Exception("Compact output defaults or available blocks are incorrect.");
                checks.Add("Compact Vertex and Fragment stacks and supported optional outputs");
                var urp = graph.activeTargets.OfType<UniversalTarget>().Single();
                var clip = BlockFields.SurfaceDescription.AlphaClipThreshold;
                urp.alphaClip = true;
                WhimSurfaceSubTarget.SyncOutputs(graph);
                var threshold = graph.GetNodes<BlockNode>().Single(b => b.descriptor == clip);
                urp.alphaClip = false;
                WhimSurfaceSubTarget.SyncOutputs(graph, true);
                if (graph.GetNodes<BlockNode>().Any(b => b.descriptor == clip))
                    throw new Exception("Unused threshold remained after disabling clipping.");
                urp.alphaClip = true;
                WhimSurfaceSubTarget.SyncOutputs(graph);
                threshold = graph.GetNodes<BlockNode>().Single(b => b.descriptor == clip);
                threshold.FindInputSlot<Vector1MaterialSlot>(0).value = .375f;
                urp.alphaClip = false;
                WhimSurfaceSubTarget.SyncOutputs(graph, true);
                if (graph.GetNodeFromId(threshold.objectId) != threshold)
                    throw new Exception("Disabling clipping removed an edited threshold.");
                graph.RemoveNode(threshold);
                checks.Add("Alpha clipping adds its threshold, hides unused defaults and preserves edits");
                // The node's own thumbnail runs a different generator path from
                // the material. Reproduce adding a single empty pass on the canvas.
                var loose = new WhimShaderPassSwitchNode();
                graph.AddNode(loose);
                loose.AddPass(2);
                CheckPassNodePreview(loose, WhimShaderPassSwitchNode.Default, compiled != null, guard);
                graph.RemoveNode(loose);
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
                        throw new Exception("Could not connect " + input.Label(graph));
                }

                Bind(2, new CosineNode());
                Bind(8, new AbsoluteNode());
                Bind(16, new FloorNode());
                Bind(32, new CeilingNode());
                Bind(64, new FractionNode());
                Bind(128, new NegateNode());
                node.AddPass(1); // Empty explicit Forward still uses Default.

                // A second switch on Alpha must affect only the shadow silhouette,
                // even though ShadowCaster and DepthOnly share their vertex input.
                var mask = ConfigurePassAlpha(graph, true);
                var wire = graph.GetEdges(mask.GetSlotReference(mask.Selected(2))).Single();
                if (!WhimVertexToFragmentNode.CanInsert(wire) ||
                    WhimVertexToFragmentNode.CanInsert(graph.GetEdges(vertex.GetSlotReference(0)).Single()))
                    throw new Exception("Vertex To Fragment menu allowed the wrong stages.");
                var bridge = WhimShaderWindow.InsertVertexToFragment(graph, wire, Vector2.zero);
                if (bridge == null || bridge.GetInputNodeFromSlot(0) is not OneMinusNode ||
                    mask.GetInputNodeFromSlot(mask.Selected(2)) != bridge ||
                    mask.GetInputNodeFromSlot(mask.Selected(4)) is not UVNode ||
                    bridge.FindOutputSlot<MaterialSlot>(1).concreteValueType != ConcreteSlotValueType.Vector4)
                    throw new Exception("Vertex To Fragment lost a branch or its width.");
                graph.ValidateGraph();
                AssertNoGraphErrors(graph, "Pass Switch");
                var after = MultiJson.Serialize(graph);
                guard?.Check();
                var source = WhimShaderRerouteNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                    "WhimShader/ValidationPassSwitch", humanReadable: true).generatedShader;
                guard?.Check();
                if (graph.GetNodes<CustomInterpolatorNode>().Any() || graph.vertexContext.blocks.Count != 1 ||
                    graph.GetNodes<WhimVertexToFragmentNode>().Single() != bridge)
                    throw new Exception("Generation leaked temporary interpolators.");
                var expected = new Dictionary<string, string>
                {
                    ["UniversalForwardOnly"] = "Sine", ["ShadowCaster"] = "Cosine", ["DepthOnly"] = "Cosine",
                    ["DepthNormalsOnly"] = "Absolute", ["MotionVectors"] = "Floor", ["Meta"] = "Ceiling",
                    ["SceneSelectionPass"] = "Fraction", ["Picking"] = "Negate"
                };
                var modes = Regex.Matches(source,
                    @"\bName\s+""([^""]+)""\s+Tags\s*\{\s*""LightMode""\s*=\s*""([^""]+)""");
                var found = new Dictionary<string, string>();
                for (int i = 0; i < modes.Count; i++)
                {
                    var mode = modes[i].Groups[2].Value;
                    if (!expected.TryGetValue(mode, out var only)) continue;
                    int end = i + 1 < modes.Count ? modes[i + 1].Index : source.Length;
                    var pass = source.Substring(modes[i].Index, end - modes[i].Index);
                    foreach (var marker in expected.Values.Distinct())
                        if (pass.Contains("Unity_" + marker + "_") != (marker == only))
                            throw new Exception($"Pass Switch {mode} expected only {only}, mismatch for {marker}.");
                    if (pass.Contains("Unity_OneMinus_") != (mode == "ShadowCaster"))
                        throw new Exception($"Pass Switch {mode} selected the wrong alpha mask.");
                    if (pass.Contains("IN.WhimVarying_") != (mode == "ShadowCaster"))
                        throw new Exception("Unexpected Vertex To Fragment read in " + mode);
                    found.Add(mode, modes[i].Groups[1].Value);
                }
                if (found.Count != expected.Count)
                    throw new Exception("Missing pass: " + string.Join(", ", expected.Keys.Except(found.Keys)));
                AssertNoGraphErrors(graph, "Per-pass source generation");
                checks.Add("Pass Switch isolates all eight standard URP passes in generated ShaderLab");
                checks.Add("Vertex To Fragment passes UV4 only through the shadow override and preserves fan-out");
                checks.Add("Shadow Caster alone inverts Alpha, independently of the shared vertex override");
                if (compiled != null) CompilePassSwitch(source, found, compiled, guard);

                Bind(1, new UVNode());
                if (node.FindOutputSlot<MaterialSlot>(0).concreteValueType != ConcreteSlotValueType.Vector1)
                    throw new Exception("An override changed the type of Default.");
                CheckPassNodePreview(node, node.For(1).id, compiled != null, guard);
                node.Remove(node.For(1));
                CheckPassNodePreview(node, WhimShaderPassSwitchNode.Default, compiled != null, guard);
                checks.Add("Pass Switch node preview uses Out when detached, with Forward, and after its removal");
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
                if (graph.GetNodes<WhimVertexToFragmentNode>().Any() || graph.GetNodes<WhimShaderPassSwitchNode>().Any() || position.GetInputNodeFromSlot(0) is not SineNode)
                    throw new Exception("Pass Switch undo did not restore the original connection.");
                Restore(after);
                var copy = graph.GetNodes<WhimShaderPassSwitchNode>().Single(n => n.objectId == node.objectId);
                var maskCopy = graph.GetNodes<WhimShaderPassSwitchNode>().Single(n => n.objectId == mask.objectId);
                if (maskCopy.GetInputNodeFromSlot(maskCopy.Selected(2)) is not WhimVertexToFragmentNode restored ||
                    restored.objectId != bridge.objectId || restored.GetInputNodeFromSlot(0) is not OneMinusNode ||
                    maskCopy.GetInputNodeFromSlot(maskCopy.Selected(4)) is not UVNode ||
                    graph.GetNodes<BlockNode>().Single(n => n.descriptor == BlockFields.SurfaceDescription.Alpha).GetInputNodeFromSlot(0) != maskCopy)
                    throw new Exception("Pass Switch redo lost the shadow alpha override.");
                if (copy.Rows.Count != 7 || copy.For(4)?.id != shadow.id || copy.For(2) != copy.For(4) ||
                    copy.GetInputNodeFromSlot(shadow.id) is not CosineNode || copy.GetInputNodeFromSlot(copy.Selected(1)) is not SineNode ||
                    graph.GetNodes<BlockNode>().Single(n => n.descriptor == BlockFields.VertexDescription.Position).GetInputNodeFromSlot(0) != copy)
                    throw new Exception("Pass Switch redo lost branch assignments or wires.");
                checks.Add("Pass Switch serialized rows and connections restored via Shader Graph Undo/Redo");
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        static void CheckPassNodePreview(WhimShaderPassSwitchNode node, int expectedInput, bool compile, ValidationMemoryGuard guard)
        {
            guard?.Check();
            var graph = node.owner;
            var before = node.GetInputSlots<MaterialSlot>().ToArray();
            using (WhimShaderPassSwitchNode.Generation.Begin(graph, GenerationMode.Preview))
            {
                if (node.GetInputSlots<MaterialSlot>().Single().id != expectedInput ||
                    node.GetOutputSlots<MaterialSlot>().Single().id != WhimShaderPassSwitchNode.Output)
                    throw new Exception("Inactive Pass Switch inputs leaked into node preview ports.");
            }
            // Use the native first-output remap (no explicit agent output override).
            var generated = WhimShaderRerouteNode.Generate(graph, node, GenerationMode.Preview,
                "Hidden/WhimShader/Validation/PassSwitchNode");
            var source = WhimShaderPreviewSource.Prepare(generated.generatedShader, node, null);
            if (!before.SequenceEqual(node.GetInputSlots<MaterialSlot>()))
                throw new Exception("Pass Switch node preview changed its input ports.");
            if (!compile) return;
            guard.Check();
            var shader = ShaderUtil.CreateShaderAsset(source, false);
            Material material = null;
            try
            {
                shader.hideFlags = HideFlags.HideAndDontSave;
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                WhimShaderURPValidation.CompilePass(material, 0, "Pass Switch node preview");
            }
            finally
            {
                if (material != null) UnityEngine.Object.DestroyImmediate(material);
                UnityEngine.Object.DestroyImmediate(shader);
            }
        }

        internal static WhimShaderPassSwitchNode ConfigurePassAlpha(GraphData graph, bool invertShadow)
        {
            graph.activeTargets.OfType<UniversalTarget>().Single().alphaClip = true;
            var alpha = graph.GetNodes<BlockNode>().Single(n => n.descriptor == BlockFields.SurfaceDescription.Alpha);
            WhimSurfaceSubTarget.SyncOutputs(graph);
            graph.GetNodes<BlockNode>().Single(n => n.descriptor == BlockFields.SurfaceDescription.AlphaClipThreshold)
                .FindInputSlot<Vector1MaterialSlot>(0).value = .5f;
            var uv = new UVNode();
            graph.AddNode(uv);
            var uvOut = uv.GetSlotReference(UVNode.OutputSlotId);
            if (graph.Connect(uvOut, alpha.GetSlotReference(0)) == null)
                throw new Exception("Could not connect the default alpha mask.");
            if (!invertShadow) return null;
            var invert = new OneMinusNode();
            graph.AddNode(invert);
            graph.Connect(uvOut, invert.GetSlotReference(0));
            var mask = WhimShaderWindow.InsertPassSwitch(graph, alpha.FindInputSlot<MaterialSlot>(0), 2, Vector2.zero);
            if (mask == null || graph.Connect(invert.GetSlotReference(1), mask.GetSlotReference(mask.For(2).id)) == null)
                throw new Exception("Could not override shadow alpha.");
            return mask;
        }

        // Keep Graph source-only. Compile one in-memory shader only on explicit request.
        static void CompilePassSwitch(string source, Dictionary<string, string> passNames, List<string> compiled, ValidationMemoryGuard guard)
        {
            guard.Check();
            var shader = ShaderUtil.CreateShaderAsset(source, false);
            if (shader == null) throw new Exception("Could not create the Pass Switch shader.");
            Material material = null;
            try
            {
                shader.hideFlags = HideFlags.HideAndDontSave;
                material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
                // FindPassTagValue uppercases built-in tags such as ShadowCaster on DX12.
                var indices = new HashSet<int>();
                var tag = new ShaderTagId("LightMode");
                foreach (var (mode, name) in passNames)
                {
                    guard.Check();
                    int i = material.FindPass(name);
                    if (i < 0 || !indices.Add(i))
                        throw new Exception($"Missing or duplicate pass {name} ({mode}). Material passes: " +
                            string.Join(", ", Enumerable.Range(0, material.passCount).Select(material.GetPassName)));
                    WhimShaderURPValidation.CompilePass(material, i, mode);
                    var reported = shader.FindPassTagValue(i, tag).name;
                    if (!string.Equals(mode, reported, StringComparison.OrdinalIgnoreCase))
                        throw new Exception($"Expected {mode} on {name}, got '{reported}'.");
                    compiled.Add($"{mode} [{i}: {material.GetPassName(i)}]");
                }
                guard.Check();
            }
            finally
            {
                if (material != null) UnityEngine.Object.DestroyImmediate(material);
                UnityEngine.Object.DestroyImmediate(shader);
            }
        }
    }
}
