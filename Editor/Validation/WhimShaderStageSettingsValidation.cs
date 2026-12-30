using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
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
            var declaration = WhimInterpolators.Declare(Graph, "SurfaceUV", 4);
            var varying = WhimInterpolators.Read(declaration, UnityEngine.Vector2.zero);
            var ribbon = new WhimAddRibbonNode();
            foreach (var node in new AbstractMaterialNode[] { route, normal, sink, uv, ribbon })
                Graph.AddNode(node, usePreviewPref: false);
            var color = Graph.GetNodes<BlockNode>().Single(b => b.descriptor == WhimSurfaceBlocks.Color);
            Graph.Connect(normal.GetSlotReference(0), route.GetSlotReference(shadow));
            Graph.Connect(route.GetSlotReference(PassSwitch.Output), sink.GetSlotReference(0));
            Graph.Connect(uv.GetSlotReference(0), declaration.GetSlotReference(0));
            Graph.Connect(varying.GetSlotReference(0), color.GetSlotReference(0));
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
            CustomInterpolatorNode Varying() => Graph.GetNodes<CustomInterpolatorNode>().Single(n => n.FindOutputSlot<MaterialSlot>(0).isConnected);
            BlockNode Declaration() => Varying().e_targetBlockNode;
            WhimGeometrySlot Source() => WhimGeometryStack.Block(Graph).FindInputSlot<WhimGeometrySlot>(0);
            string Generated() => WhimShaderRerouteNode.Generate(Graph, null, GenerationMode.ForReals,
                "Hidden/WhimShader/Settings").generatedShader;

            await SelectNode(route);
            var preview = Field<Foldout>("node-preview-settings");
            Check(!preview.value && preview.Q<DropdownField>("switch-preview-pass") != null,
                "Preview pass is grouped with the other preview settings");
            preview.value = true;
            Check(Choice("switch-preview-pass").value == "Auto (Forward)" && Choice("switch-pass-" + custom.id).value == "Default",
                "Auto follows Forward and custom pass is unassigned");
            Choice("switch-pass-" + custom.id).index = 1;
            await Layout();
            Check(route.For(custom)?.id == shadow && route.Selected(custom) == shadow, "custom and shadow share a wired input");
            Choice("switch-preview-pass").value = "Custom · " + custom.name;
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
            Check(Info("stage") == "Fragment" && Info("passes") == "Forward, OutlineTest",
                "reader is fragment only in passes reading Color");
            var pill = editor.graphView.Query<MaterialNodeView>().ToList().Single(v => v.node == Varying());
            // Graph zoom affects worldBound. Compare the unscaled row against the native 24px port.
            Check(pill.layout.height is > 0 and <= 36 && pill.Q<Label>("type").text == "SurfaceUV",
                "compact reader with interpolator name, height " + pill.layout.height);
            Check(nodePalette.Entries().Any(e => e.content.text == "SurfaceUV") &&
                CreateNodeSearchTree().Any(e => e.content.text == "SurfaceUV"), "named reader in Nodes and Create Node");
            ShowInterpolator(Declaration());
            await Layout();
            Check(editor.graphView.selection.OfType<MaterialNodeView>().Any(v => v.node == Declaration()), "Show in Vertex");
            EnumField Setting<T>() => nodeSettings.Query<EnumField>().ToList().Single(f => f.value is T);
            Setting<BlockNode.CustomInterpolationType>().value = BlockNode.CustomInterpolationType.NoPerspective;
            await Layout();
            bool Wired() => Declaration().GetInputNodeFromSlot(0) is UVNode && Varying().FindOutputSlot<MaterialSlot>(0).isConnected;
            History("Change Block Type", () => Setting<BlockNode.CustomBlockType>().value = BlockNode.CustomBlockType.Vector2,
                () => (int)Declaration().customWidth == 4 && Wired(), () => (int)Declaration().customWidth == 2 && Wired());
            await Layout();
            var source = Generated();
            Check(source.Contains("IN.SurfaceUV") && source.Contains("noperspective"), "named interpolation in ShaderLab");
            await Inspect(Varying());
            Check(Info("outputs") == "Vector2", "fixed width is resolved after Undo/Redo");
            await Inspect(Graph.GetNodes<UVNode>().Single());
            Check(Info("stage") == "Vertex" && Info("passes") == "Forward, OutlineTest",
                "reader reaches the vertex source through its named block");
            History("Create Interpolator Reader", () => CreateReader(Declaration()),
                () => Graph.GetNodes<CustomInterpolatorNode>().Count() == 1 && Wired(),
                () => Graph.GetNodes<CustomInterpolatorNode>().Count(r => r.e_targetBlockNode == Declaration()) == 2 && Wired());
            await Layout();
            await SelectNode(Declaration());
            var nameField = nodeSettings.Query<TextField>().ToList().Single(t => t.value == "SurfaceUV");
            nameField.Focus();
            nameField.value = "PetalUV";
            nameField.Blur();
            await Layout();
            Check(Graph.GetNodes<CustomInterpolatorNode>().All(n => n.customBlockNodeName == "PetalUV") &&
                nodePalette.Entries().Any(e => e.content.text == "PetalUV") &&
                !nodePalette.Entries().Any(e => e.content.text == "SurfaceUV") && Generated().Contains("IN.PetalUV"),
                "rename refreshes both readers, Nodes and generated shader");
            ShowGeometrySettings(Source());
            await Layout();
            Check(Field<Foldout>("geometry-settings-0").value, "Geometry shortcut selects and reveals the source");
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
            var vertex = editor.graphView.Query<ContextView>().ToList().Single(v => v.contextData == Graph.vertexContext);
            var menu = PrepareCreateNode(new NodeCreationContext { target = vertex }, null);
            var entry = (SearchTreeEntry)menu.children.Single(c => c.text == "Custom Interpolator").data;
            Check(CreateNodeChoice(entry.userData, UnityEngine.Vector2.zero, vertex), "Vertex add declaration");
            await Layout();
            var fresh = Graph.GetNodes<BlockNode>().Single(b => b.isCustomBlock && b.customName != "PetalUV");
            var item = ReaderChoice(fresh);
            Check(item != null && nodePalette.choices.Contains(item) && CreateNodeChoice(item, UnityEngine.Vector2.zero),
                "Vertex drag resolves the same reader as the palette");
            await Layout();
            Check(Graph.GetNodes<CustomInterpolatorNode>().Single(r => r.e_targetBlockNode == fresh)
                .FindOutputSlot<MaterialSlot>(0).stageCapability == ShaderStageCapability.Fragment, "reader is fragment-only");
            await ValidatePills(Declaration(), Layout, Check);
            Check(previewService.RawRenderCount == 0 && previewService.ShaderBuildCount == 0, "no GPU preview work");
            return new { passed = checks.Count, checks };
        }

        async Task ValidatePills(BlockNode declaration, Func<Task> layout, Action<bool, string> check)
        {
            // Match both the text and slot type to catch differences in intrinsic width, too.
            var property = new Vector2ShaderProperty { displayName = declaration.customName };
            Graph.AddGraphInput(property);
            var parameter = new PropertyNode();
            Graph.AddNode(parameter, usePreviewPref: false);
            parameter.property = property;
            Graph.ValidateGraph();
            var canvas = editor.graphView;
            canvas.ClearSelection();
            await layout();
            var reference = canvas.Query<PropertyNodeView>().ToList().Single(v => v.node == parameter);
            var reader = canvas.Query<MaterialNodeView>().ToList().Single(v => v.node is CustomInterpolatorNode r &&
                r.e_targetBlockNode == declaration && !r.FindOutputSlot<MaterialSlot>(0).isConnected);

            void Compare(VisualElement other, string state)
            {
                var image = reference.Q("node-border").resolvedStyle.backgroundImage.texture;
                check(image != null && other.Q<Pill>("pill") != null &&
                    other.Q("node-border").resolvedStyle.backgroundImage.texture == image &&
                    other.Q("output").resolvedStyle.backgroundColor.a == 0, state + " native pill and transparent outlet");
                check(reference.layout.size == other.layout.size && reference.layout.height > 0,
                    $"{state} pill {other.layout.size} vs {reference.layout.size}");
                foreach (string id in new[] { "selection-border", "node-border", "top", "output", "port-label", "type", "port-metadata", "connector" })
                {
                    var a = reference.Q(id);
                    var b = other.Q(id);
                    var x = a.resolvedStyle;
                    var y = b.resolvedStyle;
                    if (a.layout != b.layout || x.backgroundColor != y.backgroundColor || x.borderTopLeftRadius != y.borderTopLeftRadius ||
                        x.borderTopColor != y.borderTopColor || x.borderTopWidth != y.borderTopWidth || x.fontSize != y.fontSize ||
                        x.unityBackgroundImageTintColor != y.unityBackgroundImageTintColor || x.color != y.color || x.opacity != y.opacity)
                        throw new InvalidOperationException($"{state} #{id} differs: {a.layout} vs {b.layout}, {x.backgroundColor} vs {y.backgroundColor}");
                }
                check(other.Q<Label>("type").text == property.displayName && other.Q<Label>("port-metadata").text == "2",
                    state + " matching name, type, connector and selection");
            }

            Compare(reader, "Idle");
            foreach (VisualElement element in new VisualElement[] { reference, reader })
            {
                using var enter = MouseEnterEvent.GetPooled();
                enter.target = element;
                element.SendEvent(enter);
            }
            await layout();
            Compare(reader, "Hover");
            var hover = reader.Q("selection-border").resolvedStyle;
            check(reader.ClassListContains(WhimShaderPill.HighlightClass) && reference.ClassListContains(WhimShaderPill.HighlightClass) &&
                hover.backgroundColor.a > 0 && hover.borderTopWidth > 0,
                $"hover fill {hover.backgroundColor} outline {hover.borderTopWidth} reader {reader.ClassListContains(WhimShaderPill.HighlightClass)} parameter {reference.ClassListContains(WhimShaderPill.HighlightClass)}");
            foreach (VisualElement element in new VisualElement[] { reference, reader })
            {
                using var leave = MouseLeaveEvent.GetPooled();
                leave.target = element;
                element.SendEvent(leave);
            }
            canvas.AddToSelection(reference);
            canvas.AddToSelection(reader);
            await layout();
            Compare(reader, "Selected");
            check(reader.selected && reference.selected && !reader.ClassListContains(WhimShaderPill.HighlightClass) &&
                !reference.ClassListContains(WhimShaderPill.HighlightClass), "selection independent of hover");
            canvas.ClearSelection();
            await layout();
            var choices = nodePalette.Entries().Select(e => e.userData).OfType<CatalogChoice>();
            var parameterChoice = choices.First(c => c.entry.node is PropertyNode p && p.property == property);
            using var ghost = new PaletteDragPreview(this);
            foreach (var choice in new[] { parameterChoice, ReaderChoice(declaration) })
            {
                ghost.Begin(new NodePaletteDragData { palette = nodePalette, graph = Graph, choice = choice }, canvas.worldBound.center);
                await layout();
                check(ghost.View?.panel != null, "detached pill mounted");
                Compare(ghost.View, "Drag " + choice.entry.node.GetType().Name);
                ghost.Clear();
            }
        }
    }
}
