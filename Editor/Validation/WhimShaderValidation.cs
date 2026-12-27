using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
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
        public static object Run() => Run(null);
        public static object RunChecked(string monitor)
        {
            using var guard = new ValidationMemoryGuard(monitor, 30);
            return Run(guard);
        }

        static object Run(ValidationMemoryGuard guard)
        {
            var checks = new List<string>();
            var graph = WhimShaderURP.CreateGraph();
            var owner = graph.owner;
            try
            {
                var root = graph.GetNodes<BlockNode>().First(n => n.descriptor == WhimSurfaceBlocks.Color);
                var vertex = graph.GetNodes<BlockNode>().First(n => n.descriptor == BlockFields.VertexDescription.Position);
                var value = new Vector1Node();
                value.FindInputSlot<Vector1MaterialSlot>(Vector1Node.InputSlotXId).value = .25f;
                graph.AddNode(value);
                graph.Connect(value.GetSlotReference(Vector1Node.OutputSlotId), root.GetSlotReference(0));
                graph.Connect(value.GetSlotReference(Vector1Node.OutputSlotId), vertex.GetSlotReference(0));
                graph.ValidateGraph();
                AssertNoGraphErrors(graph, "Shared vertex/fragment branch"); checks.Add("Shared vertex/fragment branch");
                guard?.Check();
                string source = new Generator(graph, graph.outputNode, GenerationMode.ForReals, "WhimShader/Validation", humanReadable: true).generatedShader;
                guard?.Check();
                if (!source.Contains("VertexDescriptionFunction") || !source.Contains("SurfaceDescriptionFunction") || !source.Contains("ShadowCaster"))
                    throw new Exception("Generated shader is missing stage/pass functions.");
                checks.Add("ShaderLab contains vertex, fragment and shadow passes");
                string json = MultiJson.Serialize(graph);
                guard?.Check();
                var reopened = new GraphData { messageManager = new MessageManager() };
                MultiJson.Deserialize(reopened, json); reopened.OnEnable();
                try
                {
                    reopened.ValidateGraph();
                    if (graph.edges.Count() != reopened.edges.Count() || graph.GetNodes<AbstractMaterialNode>().Count() != reopened.GetNodes<AbstractMaterialNode>().Count())
                        throw new Exception("Graph roundtrip changed nodes or edges.");
                }
                finally { reopened.OnDisable(); }
                guard?.Check();
                checks.Add("Native graph serialization roundtrip");
                var derivative = new DDXNode(); graph.AddNode(derivative);
                graph.Connect(value.GetSlotReference(0), derivative.GetSlotReference(0));
                var invalid = graph.Connect(derivative.GetSlotReference(1), vertex.GetSlotReference(0));
                graph.ValidateGraph();
                if (!HasErrors(graph)) throw new Exception("DDX in a vertex branch was not rejected.");
                checks.Add("Fragment-only dependency rejected in Vertex");
                graph.RemoveEdge(invalid); graph.ValidateGraph();
                AssertNoGraphErrors(graph, "Reconnect diagnostics");
                checks.Add("Old stage diagnostics clear after disconnection");
                var layout = new ShaderGraphWorkspaceLayout(); layout.Reset(); layout.Validate();
                var kinds = layout.treeNodes.SelectMany(n => n.tabs).ToArray();
                var expected = (ShaderGraphPanelKind[])Enum.GetValues(typeof(ShaderGraphPanelKind));
                if (kinds.Length != expected.Length || !new HashSet<ShaderGraphPanelKind>(kinds).SetEquals(expected))
                    throw new Exception("Workspace defaults must include each panel exactly once.");
                bool PairedSettings(ShaderGraphWorkspaceLayout workspace) => workspace.treeNodes.Any(n =>
                    n.tabs.SequenceEqual(new[] { ShaderGraphPanelKind.ShaderSettings, ShaderGraphPanelKind.NodeSettings }) &&
                    n.selected == ShaderGraphPanelKind.ShaderSettings);
                if (!PairedSettings(layout)) throw new Exception("Default settings panel must open Shader Settings first.");
                checks.Add("Docking defaults and settings tabs");
                layout.Reset(expected.Where(kind => kind != ShaderGraphPanelKind.NodeSettings));
                var retained = layout.treeNodes.Single(n => n.tabs.Contains(ShaderGraphPanelKind.Inspector));
                retained.selected = ShaderGraphPanelKind.Inspector;
                layout.hosts[0].placement.bounds.width = 345;
                layout.Validate();
                layout.Validate();
                if (!PairedSettings(layout) || layout.Find(retained.id)?.selected != ShaderGraphPanelKind.Inspector ||
                    layout.hosts[0].placement.bounds.width != 345 ||
                    layout.treeNodes.SelectMany(n => n.tabs).Count(k => k == ShaderGraphPanelKind.NodeSettings) != 1)
                    throw new Exception("Adding Node Settings modified or duplicated existing workspace panels.");
                checks.Add("Node Settings upgrades a saved four-panel workspace once");
                var settings = layout.treeNodes.Single(n => n.tabs.Contains(ShaderGraphPanelKind.NodeSettings));
                settings.selected = ShaderGraphPanelKind.NodeSettings;
                var reopenedLayout = JsonUtility.FromJson<ShaderGraphWorkspaceLayout>(JsonUtility.ToJson(layout));
                reopenedLayout.Validate();
                if (reopenedLayout.Find(settings.id)?.selected != ShaderGraphPanelKind.NodeSettings)
                    throw new Exception("Opening a saved workspace changed the selected settings tab.");
                checks.Add("Reopening preserves a manually selected Node Settings tab");
                settings.tabs.Remove(ShaderGraphPanelKind.ShaderSettings);
                retained.tabs.Add(ShaderGraphPanelKind.ShaderSettings);
                var detached = JsonUtility.FromJson<ShaderGraphWorkspaceLayout>(JsonUtility.ToJson(layout));
                detached.Validate();
                if (detached.Find(settings.id).tabs.Count != 1 || !detached.Find(retained.id).tabs.Contains(ShaderGraphPanelKind.ShaderSettings))
                    throw new Exception("Manually detached tabs must stay separate.");
                checks.Add("Manual settings layout survives reopening");
                guard?.Check();
                ValidateReroute(graph, root, checks, guard);
                ValidateRouteTypes(checks, guard);
                ValidateInheritedPreviews(checks, guard);
                guard?.Check();
                ValidateInterpolators(checks, guard);
                ValidatePassSwitch(checks, guard);
                guard?.Check();
                ValidateLightingSources(guard);
                checks.Add("Lighting direction and camera input in node, explicit-output and final previews");
                guard?.Check();
                return new { passed = checks.Count, checks, shaderCharacters = source.Length };
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        static void ValidateInheritedPreviews(List<string> checks, ValidationMemoryGuard guard)
        {
            var graph = WhimShaderURP.CreateGraph(false);
            var modes = new WhimShaderPreviewModes();
            void Check(AbstractMaterialNode node, WhimShaderPreviewMode expected, string label)
            {
                guard?.Check();
                modes.Clear();
                var actual = modes.Resolve(node);
                if (actual != expected) throw new Exception($"{label} expected {expected}, got {actual}");
                checks.Add(label);
            }
            try
            {
                var uv = new UVNode();
                var normal = new NormalVectorNode();
                var pbr = new UnityPBRNode();
                var route = new WhimShaderRerouteNode();
                var pass = new WhimShaderPassSwitchNode();
                var split = new SplitNode();
                var mix = new AddNode();
                foreach (var node in new AbstractMaterialNode[] { uv, normal, pbr, route, pass, split, mix })
                    graph.AddNode(node);
                Check(pbr, WhimShaderPreviewMode.ThreeD, "Unity PBR has a native 3D preference");
                if (!route.Insert(uv.FindOutputSlot<MaterialSlot>(0), 0) ||
                    !route.Insert(normal.FindOutputSlot<MaterialSlot>(0), 1))
                    throw new Exception("Cannot set up the preview Reroute.");
                graph.Connect(route.Out.slotReference, pass.GetSlotReference(WhimShaderPassSwitchNode.Default));
                var shadow = pass.AddPass(2);
                graph.Connect(normal.GetSlotReference(0), pass.GetSlotReference(shadow.id));
                graph.Connect(pass.GetSlotReference(WhimShaderPassSwitchNode.Output),
                    split.GetInputSlots<MaterialSlot>().Single().slotReference);
                var inputs = mix.GetInputSlots<MaterialSlot>().ToArray();
                graph.Connect(uv.GetSlotReference(0), inputs[0].slotReference);
                graph.Connect(split.GetOutputSlots<MaterialSlot>().First().slotReference, inputs[1].slotReference);
                graph.ValidateGraph();
                Check(mix, WhimShaderPreviewMode.Flat, "Ignore parked Reroute and Shadow Caster inputs");
                string before = MultiJson.Serialize(graph);
                route.Select(route.Inputs.Single(s => s.id != route.Selected).id);
                graph.ValidateGraph();
                Check(mix, WhimShaderPreviewMode.ThreeD, "3D wins at a mixed input through Reroute, Pass Switch and Split");
                var forward = pass.AddPass(1);
                graph.Connect(uv.GetSlotReference(0), pass.GetSlotReference(forward.id));
                graph.ValidateGraph();
                Check(mix, WhimShaderPreviewMode.Flat, "Forward overrides the 3D default");
                graph.RemoveEdge(graph.GetEdges(pass.GetSlotReference(forward.id)).Single());
                graph.ValidateGraph();
                Check(mix, WhimShaderPreviewMode.ThreeD, "Unconnected Forward falls back to Default");
                string after = MultiJson.Serialize(graph);
                string id = mix.objectId;
                void Restore(string json, WhimShaderPreviewMode expected, string label)
                {
                    graph.ClearChanges();
                    var snapshot = new GraphData();
                    MultiJson.Deserialize(snapshot, json);
                    graph.owner.graphDataStore.Dispatch(new HandleUndoRedoAction { newGraphData = snapshot });
                    graph.ValidateGraph();
                    var restored = graph.GetNodeFromId(id);
                    if (WhimShaderNodePresentationMetadata.Read(restored).mode != WhimShaderPreviewMode.Inherit)
                        throw new Exception("Resolved mode was persisted as an override.");
                    Check(restored, expected, label);
                }
                Restore(before, WhimShaderPreviewMode.Flat, "Undo restores inherited Image");
                Restore(after, WhimShaderPreviewMode.ThreeD, "Redo restores inherited 3D");
            }
            finally { UnityEngine.Object.DestroyImmediate(graph.owner); }
        }

        static void ValidateInterpolators(List<string> checks, ValidationMemoryGuard guard)
        {
            var graph = WhimShaderURP.CreateGraph(false);
            try
            {
                var vertex = graph.vertexContext.blocks.Single().value.FindInputSlot<MaterialSlot>(0);
                var color = graph.GetNodes<BlockNode>().Single(b => b.descriptor == WhimSurfaceBlocks.Color);
                var bridge = new WhimVertexToFragmentNode();
                var ddx = new DDXNode();
                var id = new VertexIDNode();
                graph.AddNode(bridge);
                graph.AddNode(ddx);
                graph.AddNode(id);
                var input = bridge.FindInputSlot<MaterialSlot>(WhimVertexToFragmentNode.Input);
                var output = bridge.FindOutputSlot<MaterialSlot>(WhimVertexToFragmentNode.Output);
                if (WhimShaderStages.Compatible(ddx.GetOutputSlots<MaterialSlot>().Single(), input) ||
                    WhimShaderStages.Compatible(output, vertex) ||
                    !WhimShaderStages.Compatible(id.GetOutputSlots<MaterialSlot>().Single(), input))
                    throw new Exception("Invalid Vertex To Fragment stage constraints.");
                graph.Connect(output.slotReference, color.GetSlotReference(0));
                graph.Connect(id.GetSlotReference(0), input.slotReference);
                graph.ValidateGraph();
                AssertNoGraphErrors(graph, "Vertex ID via Vertex To Fragment");
                checks.Add("Vertex ID crosses the stage boundary, DDX and backwards links are rejected");

                WhimShaderStages.Prepare(graph);
                var reader = graph.GetNodes<CustomInterpolatorNode>().Single();
                var declaration = reader.e_targetBlockNode;
                if (declaration.GetInputNodeFromSlot(0) != id || color.GetInputNodeFromSlot(0) != reader)
                    throw new Exception("Legacy migration lost the producer or consumer.");
                int width = 0;
                foreach (var node in new AbstractMaterialNode[] { id, new Vector2Node(), new Vector3Node(), new Vector4Node() })
                {
                    guard?.Check();
                    declaration.customWidth = (BlockNode.CustomBlockType)(++width);
                    input = declaration.FindInputSlot<MaterialSlot>(0);
                    if (node != id)
                    {
                        graph.AddNode(node);
                        graph.Connect(node.GetOutputSlots<MaterialSlot>().Single().slotReference, input.slotReference);
                    }
                    if (reader.FindOutputSlot<MaterialSlot>(0).concreteValueType.GetChannelCount() != width)
                        throw new Exception("Wrong Vertex To Fragment width " + width);
                    declaration.customInterpolation = width switch
                    {
                        1 => BlockNode.CustomInterpolationType.NoInterpolation,
                        2 => BlockNode.CustomInterpolationType.NoPerspective,
                        _ => BlockNode.CustomInterpolationType.Linear
                    };
                    if (width == 4) continue;
                    var source = WhimShaderRerouteNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                        "WhimShader/Interpolation", true).generatedShader;
                    if (!source.Contains("IN." + declaration.customName) || width == 1 && !source.Contains("nointerpolation") ||
                        width == 2 && !source.Contains("noperspective"))
                        throw new Exception("Missing interpolator or qualifier at width " + width);
                }
                checks.Add("Migrated interpolators preserve links and support Float through Vector4 and all interpolation modes");
                var normal = WhimSurfaceSubTarget.EnsureBlock(graph, BlockFields.VertexDescription.Normal);
                var baked = WhimSurfaceSubTarget.EnsureBlock(graph, WhimSurfaceBlocks.BakedAlbedo);
                WhimSurfaceSubTarget.SyncOutputs(graph);
                if (!normal.isActive || !baked.isActive ||
                    WhimShaderWindow.AvailableOutputs(graph.vertexContext).Any(e => e.title.Last() == "Normal"))
                    throw new Exception("Optional outputs were lost or duplicated.");
                checks.Add("Manually added vertex and baking outputs remain active and unique");
            }
            finally { UnityEngine.Object.DestroyImmediate(graph.owner); }
        }

        static void ValidateReroute(GraphData graph, BlockNode root, List<string> checks, ValidationMemoryGuard guard)
        {
            var sw = new WhimShaderRerouteNode();
            var sine = new SineNode();
            var cosine = new CosineNode();
            var uv = new UVNode();
            graph.AddNode(sw); graph.AddNode(sine); graph.AddNode(cosine); graph.AddNode(uv);
            var a = sine.GetOutputSlots<MaterialSlot>().Single();
            var b = cosine.GetOutputSlots<MaterialSlot>().Single();
            var vector = uv.GetOutputSlots<MaterialSlot>().Single();
            if (!sw.Insert(a, 0) || !sw.Insert(b, 0) || !sw.Insert(vector, 1))
                throw new Exception("Reroute rejected an input.");
            var output = sw.FindOutputSlot<MaterialSlot>(WhimShaderRerouteNode.Output);
            graph.Connect(output.slotReference, root.GetSlotReference(0));
            var ids = sw.Inputs.Select(s => s.id).ToArray();
            if (ids.Length != 3 || ids[2] != sw.Selected || output.concreteValueType != ConcreteSlotValueType.Vector1)
                throw new Exception("Inserting before the selection changed its position, type or identity.");
            void CheckBranch(string enabled, string parked)
            {
                guard?.Check();
                using (new WhimShaderRerouteNode.ActiveInputs(graph))
                    if (sw.GetInputSlots<MaterialSlot>().Single().id != sw.Selected ||
                        sw.GetOutputSlots<MaterialSlot>().Single() != output)
                        throw new Exception("Inactive Reroute inputs leaked into the output list.");
                var source = WhimShaderRerouteNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                    "WhimShader/ValidationReroute", humanReadable: true).generatedShader;
                if (!source.Contains(enabled) || source.Contains(parked))
                    throw new Exception("Reroute source did not isolate " + enabled);
                if (!sw.Inputs.Select(s => s.id).SequenceEqual(ids) || sw.Inputs.Any(s => !s.isConnected))
                    throw new Exception("Generating a shader changed Reroute ports or edges.");
                AssertNoGraphErrors(graph, "Reroute selection");
            }
            CheckBranch("Unity_Sine", "Unity_Cosine");
            if (sw.CanInsert(output)) throw new Exception("Reroute accepted a self-cycle.");
            var view = new RedirectNodeView();
            try
            {
                // An unattached native node, with no window, preview manager or GPU surfaces.
                view.ConnectToData(sw, null);
                using var binding = new WhimShaderRerouteView(view, sw);
                binding.Refresh();
                var choices = view.Query<WhimShaderRerouteView.Choice>().ToList();
                if (choices.Count != 3 || choices.Count(c => c.ClassListContains("whimshader-selected")) != 1)
                    throw new Exception("Reroute should show one radio per wire with one selected.");
                var press = new WhimShaderRerouteView.Press();
                var center = new Vector2(24, 12);
                press.Begin(choices[0], center);
                if (press.Release(center) != choices[0] || press.Release(center) != null)
                    throw new Exception("A stationary Reroute release must select its row exactly once.");
                press.Begin(choices[0], center);
                press.Move(center + Vector2.right);
                press.Move(center);
                if (press.Release(center) != null)
                    throw new Exception("A drag returning to the original point activated the Reroute.");
                checks.Add("Reroute release distinguishes clicks from drags, including returning to the origin");
                if (binding.InsertionAt(new Vector2(0, 12)) != -1 || binding.InsertionAt(new Vector2(-25, 12)) != -1 ||
                    binding.InsertionAt(new Vector2(24, -4)) != 0 || binding.InsertionAt(new Vector2(24, 76)) != 3 ||
                    binding.InsertionAt(center) != 1 || binding.InsertionAt(new Vector2(-4, 24)) != 1)
                    throw new Exception("Reroute did not distinguish wire replacement from insertion.");
                binding.ShowGap(binding.InsertionAt(center));
                if (view.Q("reroute-gap") == null || sw.Inputs.Count != 3 || sw.Selected != ids[2])
                    throw new Exception("Showing an insertion gap changed the model.");
                if (binding.InsertionAt(new Vector2(10, 24)) != 1 || binding.InsertionAt(new Vector2(0, 36)) != -1 || binding.InsertionAt(new Vector2(0, 60)) != -1)
                    throw new Exception("The virtual connector moved or captured an existing socket.");
                binding.HideGap();
                if (view.Q("reroute-gap") != null || view.inputContainer.childCount != 3)
                    throw new Exception("Cancelled Reroute insertion left an empty row.");
                binding.ShowGap(binding.InsertionAt(new Vector2(24, 48)));
                int dropped = binding.InsertionAt(new Vector2(10, 48));
                binding.HideGap();
                if (dropped != 2 || !sw.Insert(a, dropped) || sw.Selected != ids[2] ||
                    sw.Inputs.Count != 4 || !sw.Inputs.Where((_, i) => i != dropped).Select(s => s.id).SequenceEqual(ids))
                    throw new Exception("Inserting at the virtual connector replaced a real connection.");
                view.OnModified(ModificationScope.Topological);
                binding.Refresh();
                if (view.inputContainer.childCount != 4 || view.Query<WhimShaderRerouteView.Choice>().ToList().Count != 4)
                    throw new Exception("Reroute did not replace the insertion hint with a connected row.");
                graph.RemoveEdge(graph.GetEdges(sw.Inputs[dropped].slotReference).Single());
                sw.Compact();
                checks.Add("Reroute hit regions, virtual connector and insertion between existing wires");
            }
            finally { view.Dispose(); }
            checks.Add("Reroute radio rows and cancelled insertion in a detached native node view");
            sw.Select(ids[1]);
            if (output.concreteValueType != ConcreteSlotValueType.Vector4)
                throw new Exception("Reroute did not follow a vector selection.");
            sw.Select(ids[0]);
            ids = sw.Inputs.Select(s => s.id).ToArray();
            if (sw.GetInputNodeFromSlot(ids[0]) != cosine || sw.GetInputNodeFromSlot(ids[1]) != uv ||
                sw.GetInputNodeFromSlot(ids[2]) != sine || sw.Selected != ids[0])
                throw new Exception("Selecting a different source changed the visible row order.");
            CheckBranch("Unity_Cosine", "Unity_Sine");
            checks.Add("Reroute insertion, scalar/vector typing and active branch only in ShaderLab");
            guard?.Check();
            var before = MultiJson.Serialize(graph);
            var reopened = new GraphData { messageManager = new MessageManager() };
            MultiJson.Deserialize(reopened, before);
            reopened.OnEnable();
            try
            {
                reopened.ValidateGraph();
                var copy = reopened.GetNodes<WhimShaderRerouteNode>().Single();
                if (copy.Selected != sw.Selected || !copy.Inputs.Select(s => s.id).SequenceEqual(ids) ||
                    !copy.Inputs.Select(s => copy.GetInputNodeFromSlot(s.id).objectId)
                        .SequenceEqual(ids.Select(id => sw.GetInputNodeFromSlot(id).objectId)))
                    throw new Exception("Reroute selection, ports or connections changed on reopen.");
                AssertNoGraphErrors(reopened, "Reopened Reroute");
            }
            finally { reopened.OnDisable(); }
            checks.Add("Reroute selection, order and connections survive graph roundtrip");
            graph.Connect(a.slotReference, sw.GetSlotReference(ids[0]));
            sw.Compact();
            if (sw.Selected != ids[0] || sw.GetInputNodeFromSlot(ids[0]) != sine || sw.Inputs.Count != 3)
                throw new Exception("Replacing a Reroute wire changed the selection or row count.");
            graph.RemoveEdge(graph.GetEdges(sw.GetSlotReference(ids[0])).Single());
            sw.Compact();
            if (sw.GetInputNodeFromSlot(sw.Selected) != uv || sw.Inputs.Count != 2 || output.concreteValueType != ConcreteSlotValueType.Vector4)
                throw new Exception("Disconnecting the active Reroute input did not select the nearest row.");
            graph.RemoveEdges(sw.Inputs.SelectMany(slot => graph.GetEdges(slot.slotReference)).ToArray());
            sw.Compact();
            if (sw.Inputs.Count != 1 || sw.Inputs[0].isConnected || !sw.Insert(b, 0) || sw.Inputs.Count != 1)
                throw new Exception("Empty Reroute did not reuse its last input.");
            AssertNoGraphErrors(graph, "Reroute reconnection");
            checks.Add("Reroute replacement, nearest fallback and reuse of the last row");
            guard?.Check();
            // Exercise the native restore path without changing the user's global Undo stack.
            var after = MultiJson.Serialize(graph);
            int last = sw.Selected;
            var originalPosition = sw.drawState.position.position;
            using (var detached = new RedirectNodeView())
            {
                detached.ConnectToData(sw, null);
                using var binding = new WhimShaderRerouteView(detached, sw);
                binding.InsertBranch(a, 0);
            }
            var prepended = MultiJson.Serialize(graph);
            void Restore(string json, int selection, int count, Vector2 position)
            {
                graph.ClearChanges();
                var snapshot = new GraphData();
                MultiJson.Deserialize(snapshot, json);
                graph.owner.graphDataStore.Dispatch(new HandleUndoRedoAction { newGraphData = snapshot });
                var current = graph.GetNodes<WhimShaderRerouteNode>().Single();
                if (current.drawState.position.position != position)
                    throw new Exception("Reroute history lost its position after inserting above.");
                if (current.Selected != selection || current.Inputs.Count != count ||
                    current.Inputs.Any(s => !s.isConnected) || current.GetInputNodeFromSlot(selection) is not CosineNode)
                    throw new Exception("Reroute history lost an input or selection.");
                AssertNoGraphErrors(graph, "Reroute history");
            }
            Restore(before, ids[0], 3, originalPosition);
            Restore(after, last, 1, originalPosition);
            Restore(prepended, last, 2, originalPosition - new Vector2(0, 24));
            Restore(after, last, 1, originalPosition);
            checks.Add("Reroute prepending restores the node position and connections together");
            checks.Add("Reroute before/after snapshots restored via Shader Graph's Undo/Redo action");
        }

        static void ValidateRouteTypes(List<string> checks, ValidationMemoryGuard guard)
        {
            var graph = WhimShaderURP.CreateGraph();
            try
            {
                MaterialSlot Source(AbstractMaterialNode node)
                {
                    graph.AddNode(node);
                    return node.GetOutputSlots<MaterialSlot>().First();
                }
                var texture = Source(new Texture2DAssetNode());
                var tex3D = Source(new Texture3DAssetNode());
                var sampler = Source(new SamplerStateNode());
                var matrix2 = Source(new Matrix2Node());
                var matrix4 = Source(new Matrix4Node());
                var sample = new SampleTexture2DNode();
                graph.AddNode(sample);
                foreach (var slot in new[] { texture, tex3D, sampler, matrix2, matrix4, Source(new Matrix3Node()),
                    Source(new BooleanNode()), Source(new Texture2DArrayAssetNode()), Source(new CubemapAssetNode()),
                    Source(new GradientNode()) })
                {
                    guard?.Check();
                    var route = new WhimShaderRerouteNode();
                    graph.AddNode(route);
                    if (!route.Insert(slot, 0) || !route.Insert(slot, 1) || route.Out.concreteValueType != slot.concreteValueType)
                        throw new Exception("Wrong route type for " + slot.concreteValueType + ": " + route.Out.concreteValueType);
                    route.Select(route.Inputs[1].id);
                    if (route.Out.concreteValueType != slot.concreteValueType ||
                        route.GetOutputForSlot(route.Out.slotReference, slot.concreteValueType, GenerationMode.ForReals) !=
                        slot.owner.GetOutputForSlot(slot.slotReference, slot.concreteValueType, GenerationMode.ForReals))
                        throw new Exception("Wrong forwarded value for " + slot.concreteValueType);
                    if (slot == texture)
                    {
                        if (route.CanInsert(tex3D) || route.CanInsert(sampler))
                            throw new Exception("Reroute accepted incompatible resources.");
                        graph.Connect(route.Out.slotReference, sample.GetInputSlots<MaterialSlot>()
                            .Single(i => i.concreteValueType == ConcreteSlotValueType.Texture2D).slotReference);
                    }
                    if (slot == matrix4)
                    {
                        var consumer = new Matrix4Node();
                        consumer.AddSlot(new Matrix4MaterialSlot(101, "Matrix", "Matrix", SlotType.Input));
                        graph.AddNode(consumer);
                        graph.Connect(route.Out.slotReference, consumer.GetSlotReference(101));
                        if (route.CanInsert(matrix2)) throw new Exception("Incompatible alternative for a 4x4 matrix consumer.");
                    }
                }
                checks.Add("Reroute typed resources, Boolean, matrices and incompatible alternatives");
                var color = graph.GetNodes<BlockNode>().First(n => n.descriptor == WhimSurfaceBlocks.Color);
                graph.Connect(sample.GetOutputSlots<MaterialSlot>().First().slotReference, color.GetSlotReference(0));
                graph.ValidateGraph();
                AssertNoGraphErrors(graph, "Typed reroutes");
                string source = WhimShaderRerouteNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                    "WhimShader/RerouteResources", humanReadable: true).generatedShader;
                if (!source.Contains("SAMPLE_TEXTURE2D") || source.Contains("ERROR_TYPE"))
                    throw new Exception("A routed texture did not reach Sample Texture 2D.");
                checks.Add("Reroute Texture2D in generated ShaderLab");

                MaterialSlot VirtualTexture(string name)
                {
                    var property = new VirtualTextureShaderProperty { displayName = name };
                    graph.AddGraphInput(property);
                    var node = new PropertyNode();
                    graph.AddNode(node);
                    node.property = property;
                    return node.GetOutputSlots<MaterialSlot>().Single();
                }
                var vt1 = VirtualTexture("VirtualTextureA");
                var vt2 = VirtualTexture("VirtualTextureB");
                var vtRoute = WhimShaderRerouteNode.ForPort(vt1);
                var vtSample = new SampleVirtualTextureNode();
                graph.AddNode(vtRoute);
                graph.AddNode(vtSample);
                vtRoute.Insert(vt1, 0);
                vtRoute.Insert(vt2, 1);
                graph.Connect(vtRoute.Out.slotReference, vtSample.GetSlotReference(SampleVirtualTextureNode.VirtualTextureInputId));
                var first = vtSample.GetSlotProperty(SampleVirtualTextureNode.VirtualTextureInputId);
                vtRoute.Select(vtRoute.Inputs[1].id);
                if (first != ((PropertyNode)vt1.owner).property ||
                    vtSample.GetSlotProperty(SampleVirtualTextureNode.VirtualTextureInputId) != ((PropertyNode)vt2.owner).property)
                    throw new Exception("Virtual texture lookup lost its selected property.");
                checks.Add("Sample Virtual Texture follows the selected property through Reroute");
            }
            finally { UnityEngine.Object.DestroyImmediate(graph.owner); }
        }

        public static object CreateSmokeGraph()
        {
            const string folder = "Assets/WhimShaderValidation";
            if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder("Assets", "WhimShaderValidation");
            string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/Smoke.whimshader");
            var graph = WhimShaderURP.CreateGraph();
            var root = graph.GetNodes<BlockNode>().First(n => n.descriptor == WhimSurfaceBlocks.Color);
            var uv = new UVNode(); graph.AddNode(uv);
            var draw = uv.drawState; draw.position = new Rect(-400, 550, 0, 0); uv.drawState = draw;
            graph.Connect(uv.GetSlotReference(0), root.GetSlotReference(0));
            WhimShaderWindow.WriteAtomic(path, MultiJson.Serialize(graph));
            UnityEngine.Object.DestroyImmediate(graph.owner);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            if (shader == null) throw new Exception("Graph importer did not produce a Shader asset.");
            var errors = ShaderUtil.GetShaderMessages(shader).Where(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error).Select(m => m.message).ToArray();
            if (errors.Length > 0) throw new Exception(string.Join("\n", errors));
            WhimShaderWindow.Open(path);
            return new { path, shader = shader.name, messages = ShaderUtil.GetShaderMessages(shader).Select(m => m.message).ToArray() };
        }

        static bool HasErrors(GraphData graph) => graph.messageManager.HasSeverity(_ => true, UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error);
        static void AssertNoGraphErrors(GraphData graph, string context)
        {
            if (HasErrors(graph)) throw new Exception(context + " produced graph errors.");
        }
    }
}
