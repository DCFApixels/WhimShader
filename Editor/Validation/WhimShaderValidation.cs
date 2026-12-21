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
                if (kinds.Length != 4 || kinds.Distinct().Count() != 4 || !kinds.Contains(ShaderGraphPanelKind.ShaderSettings))
                    throw new Exception("Workspace defaults do not contain all four panels exactly once.");
                checks.Add("Docking defaults and Shader Settings tab");
                guard?.Check();
                ValidateSwitcher(graph, root, checks, guard);
                guard?.Check();
                ValidatePassSwitch(checks, guard);
                guard?.Check();
                ValidateLightingSources(guard);
                checks.Add("Lighting direction and camera input in node, explicit-output and final previews");
                guard?.Check();
                return new { passed = checks.Count, checks, shaderCharacters = source.Length };
            }
            finally { UnityEngine.Object.DestroyImmediate(owner); }
        }

        static void ValidateSwitcher(GraphData graph, BlockNode root, List<string> checks, ValidationMemoryGuard guard)
        {
            var sw = new WhimShaderSwitcherNode();
            var sine = new SineNode();
            var cosine = new CosineNode();
            var uv = new UVNode();
            graph.AddNode(sw); graph.AddNode(sine); graph.AddNode(cosine); graph.AddNode(uv);
            var a = sine.GetOutputSlots<MaterialSlot>().Single();
            var b = cosine.GetOutputSlots<MaterialSlot>().Single();
            var vector = uv.GetOutputSlots<MaterialSlot>().Single();
            if (!sw.Insert(a, 0) || !sw.Insert(b, 0) || !sw.Insert(vector, 1))
                throw new Exception("Switcher rejected an input.");
            var output = sw.FindOutputSlot<MaterialSlot>(WhimShaderSwitcherNode.Output);
            graph.Connect(output.slotReference, root.GetSlotReference(0));
            var ids = sw.Inputs.Select(s => s.id).ToArray();
            if (ids.Length != 3 || ids[2] != sw.Selected || output.concreteValueType != ConcreteSlotValueType.Vector1)
                throw new Exception("Inserting before the selection changed its position, type or identity.");
            void CheckBranch(string enabled, string parked)
            {
                guard?.Check();
                var source = WhimShaderSwitcherNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                    "WhimShader/ValidationSwitcher", humanReadable: true).generatedShader;
                if (!source.Contains(enabled) || source.Contains(parked))
                    throw new Exception("Switcher source did not isolate " + enabled);
                if (!sw.Inputs.Select(s => s.id).SequenceEqual(ids) || sw.Inputs.Any(s => !s.isConnected))
                    throw new Exception("Generating a shader changed Switcher ports or edges.");
                AssertNoGraphErrors(graph, "Switcher selection");
            }
            CheckBranch("Unity_Sine", "Unity_Cosine");
            if (sw.CanInsert(output)) throw new Exception("Switcher accepted a self-cycle.");
            var view = new MaterialNodeView();
            try
            {
                // An unattached native node, with no window, preview manager or GPU surfaces.
                view.Initialize(sw, null, null, null);
                using var binding = new WhimShaderSwitcherView(view, sw);
                binding.Refresh();
                var choices = view.inputContainer.Query<WhimShaderSwitcherView.Choice>().ToList();
                if (choices.Count != 3 || choices.Count(c => c.ClassListContains("whimshader-selected")) != 1)
                    throw new Exception("Switcher should show one radio per wire with one selected.");
                var press = new WhimShaderSwitcherView.Press();
                var center = new Vector2(24, 12);
                press.Begin(choices[0], center);
                if (press.Release(center) != choices[0] || press.Release(center) != null)
                    throw new Exception("A stationary Switcher release must select its row exactly once.");
                press.Begin(choices[0], center);
                press.Move(center + Vector2.right);
                press.Move(center);
                if (press.Release(center) != null)
                    throw new Exception("A drag returning to the original point activated the Switcher.");
                checks.Add("Switcher release distinguishes clicks from drags, including returning to the origin");
                if (binding.InsertionAt(new Vector2(0, 12)) != -1 || binding.InsertionAt(new Vector2(-25, 12)) != -1 ||
                    binding.InsertionAt(new Vector2(24, -4)) != 0 || binding.InsertionAt(new Vector2(24, 76)) != 3 ||
                    binding.InsertionAt(center) != 1 || binding.InsertionAt(new Vector2(-4, 24)) != 1)
                    throw new Exception("Switcher did not distinguish wire replacement from insertion.");
                binding.ShowGap(binding.InsertionAt(center));
                if (view.inputContainer.Q("switcher-gap") == null || sw.Inputs.Count != 3 || sw.Selected != ids[2])
                    throw new Exception("Showing an insertion gap changed the model.");
                if (binding.InsertionAt(new Vector2(0, 36)) != 1 || binding.InsertionAt(new Vector2(0, 60)) != -1)
                    throw new Exception("The virtual connector moved or captured an existing socket.");
                binding.HideGap();
                if (view.inputContainer.Q("switcher-gap") != null || view.inputContainer.childCount != 3)
                    throw new Exception("Cancelled Switcher insertion left an empty row.");
                binding.ShowGap(binding.InsertionAt(new Vector2(24, 48)));
                int dropped = binding.InsertionAt(new Vector2(0, 60));
                binding.HideGap();
                if (dropped != 2 || !sw.Insert(a, dropped) || sw.Selected != ids[2] ||
                    sw.Inputs.Count != 4 || !sw.Inputs.Where((_, i) => i != dropped).Select(s => s.id).SequenceEqual(ids))
                    throw new Exception("Inserting at the virtual connector replaced a real connection.");
                view.OnModified(ModificationScope.Topological);
                binding.Refresh();
                if (view.inputContainer.childCount != 4 || view.inputContainer.Query<WhimShaderSwitcherView.Choice>().ToList().Count != 4)
                    throw new Exception("Switcher did not replace the insertion hint with a connected row.");
                graph.RemoveEdge(graph.GetEdges(sw.Inputs[dropped].slotReference).Single());
                sw.Compact();
                checks.Add("Switcher hit regions, virtual connector and insertion between existing wires");
            }
            finally { view.Dispose(); }
            checks.Add("Switcher radio rows and cancelled insertion in a detached native node view");
            sw.Select(ids[1]);
            if (output.concreteValueType != ConcreteSlotValueType.Vector4)
                throw new Exception("Switcher did not follow a vector selection.");
            sw.Select(ids[0]);
            CheckBranch("Unity_Cosine", "Unity_Sine");
            checks.Add("Switcher insertion, scalar/vector typing and active branch only in ShaderLab");
            guard?.Check();
            var before = MultiJson.Serialize(graph);
            var reopened = new GraphData { messageManager = new MessageManager() };
            MultiJson.Deserialize(reopened, before);
            reopened.OnEnable();
            try
            {
                reopened.ValidateGraph();
                var copy = reopened.GetNodes<WhimShaderSwitcherNode>().Single();
                if (copy.Selected != sw.Selected || !copy.Inputs.Select(s => s.id).SequenceEqual(ids) ||
                    !copy.Inputs.Select(s => copy.GetInputNodeFromSlot(s.id).objectId)
                        .SequenceEqual(ids.Select(id => sw.GetInputNodeFromSlot(id).objectId)))
                    throw new Exception("Switcher selection, ports or connections changed on reopen.");
                AssertNoGraphErrors(reopened, "Reopened Switcher");
            }
            finally { reopened.OnDisable(); }
            checks.Add("Switcher selection, order and connections survive graph roundtrip");
            graph.Connect(a.slotReference, sw.GetSlotReference(ids[0]));
            sw.Compact();
            if (sw.Selected != ids[0] || sw.GetInputNodeFromSlot(ids[0]) != sine || sw.Inputs.Count != 3)
                throw new Exception("Replacing a Switcher wire changed the selection or row count.");
            graph.RemoveEdge(graph.GetEdges(sw.GetSlotReference(ids[0])).Single());
            sw.Compact();
            if (sw.Selected != ids[1] || sw.Inputs.Count != 2 || output.concreteValueType != ConcreteSlotValueType.Vector4)
                throw new Exception("Disconnecting the active Switcher input did not select the nearest row.");
            graph.RemoveEdges(sw.Inputs.SelectMany(slot => graph.GetEdges(slot.slotReference)).ToArray());
            sw.Compact();
            if (sw.Inputs.Count != 1 || sw.Inputs[0].isConnected || !sw.Insert(b, 0) || sw.Inputs.Count != 1)
                throw new Exception("Empty Switcher did not reuse its last input.");
            AssertNoGraphErrors(graph, "Switcher reconnection");
            checks.Add("Switcher replacement, nearest fallback and reuse of the last row");
            guard?.Check();
            // Exercise the native restore path without changing the user's global Undo stack.
            var after = MultiJson.Serialize(graph);
            int last = sw.Selected;
            void Restore(string json, int selection, int count)
            {
                graph.ClearChanges();
                var snapshot = new GraphData();
                MultiJson.Deserialize(snapshot, json);
                graph.owner.graphDataStore.Dispatch(new HandleUndoRedoAction { newGraphData = snapshot });
                var current = graph.GetNodes<WhimShaderSwitcherNode>().Single();
                if (current.Selected != selection || current.Inputs.Count != count ||
                    current.Inputs.Any(s => !s.isConnected) || current.GetInputNodeFromSlot(selection) is not CosineNode)
                    throw new Exception("Switcher history lost an input or selection.");
                AssertNoGraphErrors(graph, "Switcher history");
            }
            Restore(before, ids[0], 3);
            Restore(after, last, 1);
            checks.Add("Switcher before/after snapshots restored via Shader Graph's Undo/Redo action");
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
