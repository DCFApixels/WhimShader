using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using FloatField = UnityEngine.UIElements.FloatField;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckNodeSettings(string monitor) =>
            CheckGraphView(monitor, "Node Settings", host => host.CheckNodeSettingsView());

        async Task<object> CheckNodeSettingsView()
        {
            var checks = new List<string>();
            void Verify(bool ok, string message)
            {
                if (!ok) throw new InvalidOperationException("Node Settings: " + message);
                checks.Add(message);
            }
            async Task Layout()
            {
                validationGuard.Check();
                nextUpdate = nextEdit = 0;
                Update();
                Repaint();
                await Task.Delay(180);
                validationGuard.Check();
            }

            var add = new AddNode { previewExpanded = true };
            var sine = new SineNode { previewExpanded = false };
            var normal = new NormalVectorNode { previewExpanded = false };
            var combine = new CombineNode { previewExpanded = true };
            Graph.AddNode(add, usePreviewPref: false);
            Graph.AddNode(sine, usePreviewPref: false);
            Graph.AddNode(normal, usePreviewPref: false);
            Graph.AddNode(combine, usePreviewPref: false);
            Graph.Connect(add.GetOutputSlots<MaterialSlot>().Single().slotReference, sine.GetSlotReference(0));
            var finalBefore = WhimShaderNodePresentationMetadata.ReadFinal(Graph);
            Graph.ValidateGraph();
            CreateGUI();
            await Layout();
            var canvas = editor.graphView;
            var panel = nodeSettings.GetFirstAncestorOfType<ShaderGraphFloatingPanel>();
            var tab = nodeSettings.GetFirstAncestorOfType<Tab>();
            var shaderTab = settingsPanel.GetFirstAncestorOfType<Tab>();
            var tabs = tab.GetFirstAncestorOfType<TabView>();
            Verify(shaderTab.GetFirstAncestorOfType<TabView>() == tabs && tabs.activeTab == shaderTab &&
                settingsPanel.worldBound.height > 0, "settings share a panel with Shader Settings active by default");
            tabs.activeTab = tab;
            var fields = nodeSettings.Q("NodeSettingsContainer");
            var hint = nodeSettings.Q("node-settings-empty");
            var a = canvas.nodes.OfType<MaterialNodeView>().Single(v => v.node == add);
            var b = canvas.nodes.OfType<MaterialNodeView>().Single(v => v.node == sine);
            var c = canvas.nodes.OfType<MaterialNodeView>().Single(v => v.node == combine);
            List<DropdownField> Previews() => fields.Query<DropdownField>("node-settings-preview").ToList();
            canvas.ClearSelection();
            await Layout();
            Verify(tabs.activeTab == tab && tab.label == "Node Settings" && panel.Bounds.width > 0 && nodeSettings.worldBound.height > 0 &&
                parameterPanel.Inspector.Q("NodeSettingsContainer") == null, "dedicated visible tab");
            Verify(hint.resolvedStyle.display == DisplayStyle.Flex && fields.childCount == 0, "empty selection hint");
            Verify(settingsPanel.Q("GraphSettingsContainer") != null, "graph options retained under Shader Settings");

            canvas.AddToSelection(a);
            await Layout();
            Foldout Info() => fields.Q<Foldout>("node-information");
            Foldout Preview() => fields.Q<Foldout>("node-preview-settings");
            Foldout Advanced() => fields.Q<Foldout>("node-advanced");
            Verify(!Preview().value && !Advanced().value && Advanced().Q<EnumField>() != null &&
                Preview().Q<DropdownField>("node-settings-preview") != null &&
                Preview().parent.IndexOf(Preview()) < Preview().parent.IndexOf(Advanced()) &&
                Advanced().parent.IndexOf(Advanced()) < Advanced().parent.IndexOf(Info()),
                "Preview, Advanced and Information start closed in order");
            Preview().value = true;
            string Read(string id) => Info().Q<Label>("node-info-" + id)?.text;
            Verify(Info() is { value: false, childCount: 0 }, "Information starts closed without building rows");
            Info().value = true;
            await Layout();
            Verify(Read("stage") == "Unused" && Read("passes") == "None" &&
                Read("precision") == "Inherit → " + add.concretePrecision && Read("preview") == "Inherit → Image (2D)" &&
                Read("outputs") == "Dynamic Vector → Float", "disconnected node resolution");
            Verify(hint.resolvedStyle.display == DisplayStyle.None && Previews().Count == 1 &&
                fields.Query<Label>().ToList().Any(l => l.text == "Precision") &&
                !fields.Query<EnumField>().ToList().Any(f => f.value is PreviewMode), "one Preview field alongside native Precision");
            var image = a.Q<ToolbarToggle>("node-preview-image");
            var mesh = a.Q<ToolbarToggle>("node-preview-3d");
            var height = a.Q<ToolbarToggle>("node-preview-height");
            Verify(a.Q<WhimShaderPreviewControls>().Query<ToolbarToggle>().ToList().Count == 3 &&
                Previews().Single().value == "Inherit" && image.value && !mesh.value, "only three mode icons, Image inherited");
            Previews().Single().value = "3D";
            await Layout();
            Verify(Read("preview") == "3D", "Information follows explicit preview mode");
            Verify(add.m_PreviewMode == PreviewMode.Preview3D && mesh.value && previewService.EffectiveMode(sine) == WhimShaderPreviewMode.ThreeD,
                "inspector updates the toolbar and collapsed downstream node");
            mesh.value = false;
            await Layout();
            Verify(Previews().Single().value == "Inherit" && image.value, "click pinned 3D to restore Inherit");
            image.value = false;
            await Layout();
            Verify(Previews().Single().value == "Image (2D)" && image.value, "click inherited Image to pin it");
            var wire = Graph.Connect(normal.GetSlotReference(0), add.GetInputSlots<MaterialSlot>().First().slotReference);
            Graph.ValidateGraph();
            await Layout();
            Verify(wire != null && image.value && previewService.EffectiveMode(sine) == WhimShaderPreviewMode.Flat, "pinned image survives a 3D input");
            image.value = false;
            await Layout();
            Verify(mesh.value && mesh.tooltip.Contains("Inherit") && Previews().Single().value == "Inherit" &&
                previewService.EffectiveMode(sine) == WhimShaderPreviewMode.ThreeD, "restored inheritance follows the branch");
            Verify(Read("preview") == "Inherit → 3D" && Read("outputs") == "Dynamic Vector → Vector3",
                "Information follows input type and inherited preview");

            panel.Placement.bounds.width = 232;
            panel.Place();
            Previews().Single().value = "Height";
            await Layout();
            Verify(height.value && previewService.EffectiveMode(add) == WhimShaderPreviewMode.Height &&
                previewService.EffectiveMode(sine) == WhimShaderPreviewMode.Flat, "Height is local and supplies 2D downstream");
            Preview().value = false;
            tabs.activeTab = shaderTab;
            var shortcut = a.Q<ToolbarButton>("node-preview-height-settings");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = shortcut; shortcut.SendEvent(submit); }
            await Layout();
            Verify(tabs.activeTab == tab && Preview().value, "Height shortcut opens Preview on the selected node");
            fields.Q<EnumField>("height-channel").value = HeightPreviewRenderer.Channel.Luminance;
            fields.Q<FloatField>("height-scale").value = .75f;
            fields.Q<Toggle>("height-texture").value = false;
            fields.Q<Toggle>("height-highlight-range").value = true;
            await Layout();
            var relief = WhimShaderNodePresentationMetadata.Read(add);
            Verify(relief.heightChannel == HeightPreviewRenderer.Channel.Luminance && relief.heightScale == .75f &&
                !relief.heightTexture && relief.highlightOutOfRange, "all height controls edit the same node settings");
            var viewport = nodeSettings.contentViewport.worldBound;
            var inputs = new VisualElement[] { Previews().Single(), fields.Q<EnumField>("height-channel"),
                fields.Q<FloatField>("height-scale"), fields.Q<Button>("node-settings-channel-a") };
            Verify(inputs.All(f => f.worldBound.width > 0 && f.worldBound.xMin >= viewport.xMin - 1 &&
                f.worldBound.xMax <= viewport.xMax + 1), "preview fields fit at minimum panel width");
            height.value = false;
            await Layout();
            Verify(Previews().Single().value == "Inherit" && mesh.value &&
                fields.Q<HeightPreviewUI.Fields>().resolvedStyle.display == DisplayStyle.None, "unpin Height and hide its options");
            Graph.RemoveEdge(wire);
            Graph.ValidateGraph();
            await Layout();
            Verify(image.value && !mesh.value && Previews().Single().value == "Inherit", "disconnect switches inherited 3D back to Image");
            Verify(Read("preview") == "Inherit → Image (2D)" && Read("outputs") == "Dynamic Vector → Float",
                "disconnect refreshes Information without reselection");
            canvas.ClearSelection();
            canvas.AddToSelection(b);
            await Layout();
            Verify(!Preview().value, "preview foldout is per node");
            Preview().value = true;
            Previews().Single().value = "Image (2D)";
            await Layout();
            Verify(add.m_PreviewMode == PreviewMode.Inherit && sine.m_PreviewMode == PreviewMode.Preview2D,
                "selection changes rebind edits to the collapsed node");
            canvas.AddToSelection(a);
            await Layout();
            Verify(Previews().Count == 2, "multi-selection");
            Verify(fields.Query<Foldout>("node-information").ToList().Count(f => f.value) == 1,
                "each selected node retains its own foldout state");
            Previews().Single(p => p.value == "Inherit").value = "Height";
            await Layout();
            Verify(Previews().Count(p => p.value == "Height") == 1 && height.value &&
                fields.Q<FloatField>("height-scale").value == .75f && sine.m_PreviewMode == PreviewMode.Preview2D,
                "selected nodes keep independent modes and saved height controls");
            canvas.ClearSelection();
            canvas.AddToSelection(c);
            await Layout();
            Preview().value = true;
            Info().value = true;
            await Layout();
            Verify(Read("outputs").Contains("RGBA · Vector4") && Read("outputs").Contains("RGB · Vector3") &&
                Read("outputs").Contains("RG · Vector2"), "all visible ports have a named output type");
            var output = fields.Q<DropdownField>("node-settings-output");
            output.index = 2;
            await Layout();
            var inline = c.Q<DropdownField>("preview-output");
            Verify(inline.index == 2 && WhimShaderNodePresentationMetadata.Read(combine).outputSlotId == 6,
                "inspector maps output to slot ID");
            inline.index = 1;
            await Layout();
            Verify(fields.Q<DropdownField>("node-settings-output").index == 1, "inline output updates inspector");
            var alpha = fields.Q<Button>("node-settings-channel-a");
            using (var submit = NavigationSubmitEvent.GetPooled()) { submit.target = alpha; alpha.SendEvent(submit); }
            await Layout();
            Verify(WhimShaderNodePresentationMetadata.Read(combine).EffectiveMask == 7 &&
                !alpha.ClassListContains("whimshader-channel-button--enabled"), "channel buttons edit the selected preview mask");
            Verify(WhimShaderNodePresentationMetadata.ReadFinal(Graph).Equals(finalBefore) &&
                previewService.RawRenderCount == 0 && previewService.ShaderBuildCount == 0, "independent final preview, no GPU work");
            canvas.ClearSelection();
            await Layout();
            Verify(fields.childCount == 0 && hint.resolvedStyle.display == DisplayStyle.Flex, "deselection clears old drawers");
            return new { passed = checks.Count, checks };
        }
    }
}
