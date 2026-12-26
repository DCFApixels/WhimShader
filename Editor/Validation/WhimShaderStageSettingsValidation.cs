using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine.UIElements;
using PassSwitch = DCFApixels.WhimShader.WhimShaderPassSwitchNode;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckStageSettings(string monitor) =>
            CheckGraphView(monitor, "Stage Settings", host => host.ValidateStageSettings());

        async Task<object> ValidateStageSettings()
        {
            var checks = new List<string>();
            void Check(bool ok, string label)
            {
                validationGuard.Check();
                if (!ok) throw new InvalidOperationException(label + " after " + string.Join(", ", checks));
                checks.Add(label);
            }
            async Task Layout()
            {
                validationGuard.Check();
                SyncEdit();
                Repaint();
                await Task.Delay(150);
                validationGuard.Check();
            }
            async Task SelectNode(AbstractMaterialNode node)
            {
                var view = editor.graphView.Query<MaterialNodeView>().ToList().Single(v => v.node == node);
                editor.graphView.ClearSelection();
                editor.graphView.AddToSelection(view);
                await Layout();
            }
            // Only move the Undo cursor inside a synchronous, verified group owned by this fixture.
            void History(string title, Action edit, Func<bool> before, Func<bool> after)
            {
                validationGuard.Check();
                Undo.IncrementCurrentGroup();
                edit();
                Undo.FlushUndoRecordObjects();
                Check(after() && Undo.GetCurrentGroupName() == title, title + " registered");
                Undo.IncrementCurrentGroup();
                Undo.PerformUndo();
                FlushHistory();
                Check(before(), "Undo " + title);
                Undo.PerformRedo();
                FlushHistory();
                Check(after(), "Redo " + title);
            }

            var custom = WhimCustomPass.Add(WhimCustomPass.Target(Graph).customPasses);
            var route = new PassSwitch();
            int shadow = route.AddPass(2).id;
            var normal = new NormalVectorNode();
            var sink = new SineNode();
            var uv = new UVNode();
            var varying = new WhimVertexToFragmentNode();
            var ribbon = new WhimAddRibbonNode();
            foreach (var node in new AbstractMaterialNode[] { route, normal, sink, uv, varying, ribbon })
                Graph.AddNode(node, usePreviewPref: false);
            var color = Graph.GetNodes<BlockNode>().Single(b => b.descriptor == WhimSurfaceBlocks.Color);
            Graph.Connect(normal.GetSlotReference(0), route.GetSlotReference(shadow));
            Graph.Connect(route.GetSlotReference(PassSwitch.Output), sink.GetSlotReference(0));
            Graph.Connect(uv.GetSlotReference(0), varying.GetSlotReference(0));
            Graph.Connect(varying.GetSlotReference(1), color.GetSlotReference(0));
            Graph.Connect(ribbon.GetSlotReference(0), WhimGeometryStack.Ensure(Graph).slotReference);
            Graph.ValidateGraph();
            CreateGUI();
            await Layout();
            var tab = nodeSettings.GetFirstAncestorOfType<Tab>();
            tab.GetFirstAncestorOfType<TabView>().activeTab = tab;
            var panel = tab.GetFirstAncestorOfType<ShaderGraphFloatingPanel>();
            panel.Placement.bounds.width = 232;
            panel.Place();
            T Field<T>(string id) where T : VisualElement => nodeSettings.Q<T>(id) ??
                throw new InvalidOperationException("Missing " + id + " after " + string.Join(", ", checks));
            DropdownField Choice(string name) => Field<DropdownField>(name);
            string Info(string name) => Field<Label>("node-info-" + name).text;
            async Task Inspect(AbstractMaterialNode node)
            {
                await SelectNode(node);
                Field<Foldout>("node-information").value = true;
                await Layout();
            }
            PassSwitch Switch() => Graph.GetNodes<PassSwitch>().Single(n => !n.Geometry);
            WhimVertexToFragmentNode Varying() => Graph.GetNodes<WhimVertexToFragmentNode>().Single();
            WhimGeometrySlot Source() => WhimGeometryStack.Block(Graph).FindInputSlot<WhimGeometrySlot>(0);
            string Generated() => WhimShaderRerouteNode.Generate(Graph, null, GenerationMode.ForReals,
                "Hidden/WhimShader/Settings").generatedShader;

            await SelectNode(route);
            Check(Choice("switch-preview-pass").value == "Forward" && Choice("switch-pass-" + custom.id).value == "Default",
                "Forward and unassigned custom pass");
            Choice("switch-pass-" + custom.id).index = 1;
            await Layout();
            Check(route.For(custom)?.id == shadow && route.Selected(custom) == shadow, "custom and shadow share a wired input");
            Choice("switch-preview-pass").index = PassSwitch.StandardChoices.Length;
            await Layout();
            Check(route.PreviewInput == shadow && previewService.EffectiveMode(sink) == WhimShaderPreviewMode.ThreeD,
                "custom pass propagates to downstream node previews");
            using (PassSwitch.Generation.Begin(Graph, GenerationMode.Preview))
                Check(route.GetInputSlots<MaterialSlot>().Single().id == shadow, "node preview selects custom branch");
            using (PassSwitch.Generation.Begin(Graph, GenerationMode.Preview, final: true))
                Check(route.GetInputSlots<MaterialSlot>().Single().id == PassSwitch.Default, "final preview still uses Forward");
            Field<Foldout>("switch-inputs").value = false;
            custom.Rename(WhimCustomPass.Target(Graph).customPasses, "OutlineTest");
            route.RefreshLabels();
            OnCustomPassChanged();
            await Layout();
            Check(Choice("switch-preview-pass").value.Contains("OutlineTest") && route.PreviewInput == shadow &&
                !Field<Foldout>("switch-inputs").value, "rename keeps preview pass identity and collapsed inputs");
            Field<Foldout>("switch-inputs").value = true;
            Choice("switch-pass-4").value = "New Input";
            await Layout();
            Check(route.For(4) != null && route.Selected(4) == PassSwitch.Default, "empty override uses Default");
            History("Assign Pass Input", () => Choice("switch-pass-4").index = 1,
                () => Switch().Rows.Count == 2 && Switch().Selected(4) == PassSwitch.Default,
                () => Switch().Rows.Count == 1 && Switch().Selected(4) == shadow);
            await Layout();
            await Inspect(Varying());
            Check(Info("stage") == "Vertex, Fragment" && Info("passes") == "Forward, OutlineTest",
                "interpolator crosses both stages only in passes reading Color");
            Field<TextField>("varying-name").value = "Surface UV";
            await Layout();
            Check(!Varying().VaryingName.Contains(" "), "sanitize interpolator name");
            Field<TextField>("varying-name").value = "SurfaceUV";
            await Layout();
            Field<EnumField>("varying-interpolation").value = BlockNode.CustomInterpolationType.NoPerspective;
            await Layout();
            bool Wired() => Varying().GetInputNodeFromSlot(0) is UVNode && Varying().FindOutputSlot<MaterialSlot>(1).isConnected;
            History("Change Interpolator Type", () => Choice("varying-type").index = 2,
                () => Varying().FixedWidth == 0 && Wired(), () => Varying().FixedWidth == 2 && Wired());
            await Layout();
            var source = Generated();
            Check(source.Contains("IN.SurfaceUV") && source.Contains("noperspective"), "named interpolation in ShaderLab");
            await Inspect(Varying());
            Check(Info("outputs") == "Vector2", "fixed width is resolved after Undo/Redo");
            void Submit(string name)
            {
                var button = Field<Button>(name);
                using var submit = NavigationSubmitEvent.GetPooled();
                submit.target = button;
                button.SendEvent(submit);
            }
            History("Expose in Vertex", () => Submit("expose-in-vertex"), Wired,
                () => Graph.GetNodes<CustomInterpolatorNode>().Any(n => n.e_targetBlockNode?.customName == "SurfaceUV"));
            await Layout();
            await Inspect(Graph.GetNodes<CustomInterpolatorNode>().Single());
            Check(Info("stage") == "Fragment" && Info("passes") == "Forward, OutlineTest",
                "exposed reader is fragment only");
            await Inspect(Graph.GetNodes<UVNode>().Single());
            Check(Info("stage") == "Vertex" && Info("passes") == "Forward, OutlineTest",
                "reader reaches the vertex source through its named block");
            await SelectNode(Graph.GetNodes<CustomInterpolatorNode>().Single());
            Submit("inline-interpolator");
            await Layout();
            Check(Wired() && Varying().FixedWidth == 2 && Varying().VaryingName == "SurfaceUV", "inline preserves type, name and wires");
            await SelectNode(WhimGeometryStack.Block(Graph));
            Check(Field<Label>("geometry-vertices").text == "8 / 24", "source shows generator vertex bound");
            History("Change Geometry Copies", () => Choice("geometry-copies").index = 1,
                () => Source().copies == WhimCopies.One, () => Source().copies == WhimCopies.Two);
            await Layout();
            await SelectNode(Graph.GetNodes<WhimAddRibbonNode>().Single());
            Check(Field<Label>("geometry-vertices").text == "16 / 24" && Generated().Contains("#define WHIM_COPIES 2"),
                "generator and source use the same count and program");
            Field<EnumField>("geometry-primitive").value = WhimPrimitive.Point;
            await Layout();
            Check(Source().primitive == WhimPrimitive.Point && Generated().Contains("#define WHIM_INPUT point"), "input primitive reaches shader");
            Choice("geometry-copies").index = 3;
            await Layout();
            Check(Field<Label>("geometry-info").text.Contains("32 vertices"), "over-limit message includes copies");
            Choice("geometry-copies").index = 1;
            await Layout();
            Check(Field<Label>("geometry-vertices").text == "16 / 24", "corrected geometry budget clears warning");
            var geoSwitch = InsertPassSwitch(Graph, Source(), 2, UnityEngine.Vector2.zero);
            var line = new WhimAddLineNode();
            Graph.AddNode(line);
            var branch = geoSwitch.FindInputSlot<WhimGeometrySlot>(geoSwitch.For(2).id);
            branch.stream = WhimStream.LineStrip;
            Graph.Connect(line.GetSlotReference(0), branch.slotReference);
            Graph.ValidateGraph();
            await Layout();
            await SelectNode(geoSwitch);
            var shadowGroup = Field<Foldout>("geometry-settings-" + branch.id);
            var mainGroup = Field<Foldout>("geometry-settings-" + PassSwitch.Default);
            Check(shadowGroup.Q<EnumField>("geometry-stream").value.Equals(WhimStream.LineStrip) &&
                mainGroup.Q<EnumField>("geometry-stream").value.Equals(WhimStream.TriangleStrip) &&
                shadowGroup.Q<Label>("geometry-vertices").text == "4 / 24" &&
                mainGroup.Q<Label>("geometry-vertices").text == "16 / 24", "geometry pass settings and budgets stay independent");
            var viewport = nodeSettings.contentViewport.worldBound;
            Check(nodeSettings.Query<DropdownField>().ToList().Where(f => f.worldBound.width > 0).All(f =>
                f.worldBound.xMax <= viewport.xMax + 1 && f.worldBound.xMin >= viewport.xMin - 1), "fields fit narrow panel");
            var activeCustom = WhimCustomPass.Target(Graph).customPasses.Single();
            geoSwitch.AddPass(activeCustom);
            await Layout();
            var activeRibbon = Graph.GetNodes<WhimAddRibbonNode>().Single();
            await Inspect(activeRibbon);
            Check(Info("stage") == "Geometry" && Info("outputs") == "Geometry" && Info("preview") == "None" &&
                Info("passes").Contains("OutlineTest") && !Info("passes").Contains("Shadow Caster"),
                "empty custom geometry override inherits the default generator");
            viewport = nodeSettings.contentViewport.worldBound;
            Check(Field<Foldout>("node-information").Query<Label>().ToList().Where(l => l.name?.StartsWith("node-info-") == true)
                .All(l => l.worldBound.width > 0 && l.worldBound.xMin >= viewport.xMin - 1 && l.worldBound.xMax <= viewport.xMax + 1),
                "Information fits narrow panel");
            geoSwitch.Assign(activeCustom, branch.id);
            await Layout();
            Check(!Info("passes").Contains("OutlineTest"), "moving a pass updates a selected upstream generator");
            await Inspect(line);
            Check(Info("stage") == "Geometry" && Info("passes") == "Shadow Caster, OutlineTest",
                "only the passes sharing the line input use it");
            activeCustom.Rename(WhimCustomPass.Target(Graph).customPasses, "Gold Rim");
            geoSwitch.RefreshLabels();
            OnCustomPassChanged();
            await Layout();
            Check(Info("passes") == "Shadow Caster, Gold Rim", "renamed pass refreshes without reselection");
            var mesh = new WhimSourceMeshNode();
            Graph.AddNode(mesh);
            Graph.Connect(mesh.GetSlotReference(0), branch.slotReference);
            Graph.ValidateGraph();
            await Layout();
            Check(Info("stage") == "Unused" && Info("passes") == "None", "disconnected generator loses usage");
            await Inspect(mesh);
            Check(Info("stage") == "Source Mesh (bypass)" && Info("passes") == "Shadow Caster, Gold Rim",
                "mesh bypass does not claim a geometry shader");
            Check(previewService.RawRenderCount == 0 && previewService.ShaderBuildCount == 0, "no GPU preview work");
            return new { passed = checks.Count, checks };
        }
    }
}
