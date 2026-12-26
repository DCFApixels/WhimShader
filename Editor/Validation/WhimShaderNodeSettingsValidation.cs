using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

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
            Graph.AddNode(add, usePreviewPref: false);
            Graph.AddNode(sine, usePreviewPref: false);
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
            List<EnumField> Previews() => fields.Query<EnumField>().ToList().Where(f => f.value is PreviewMode).ToList();
            canvas.ClearSelection();
            await Layout();
            Verify(tabs.activeTab == tab && tab.label == "Node Settings" && panel.Bounds.width > 0 && nodeSettings.worldBound.height > 0 &&
                parameterPanel.Inspector.Q("NodeSettingsContainer") == null, "dedicated visible tab");
            Verify(hint.resolvedStyle.display == DisplayStyle.Flex && fields.childCount == 0, "empty selection hint");
            Verify(settingsPanel.Q("GraphSettingsContainer") != null, "graph options retained under Shader Settings");

            canvas.AddToSelection(a);
            await Layout();
            Verify(hint.resolvedStyle.display == DisplayStyle.None && Previews().Count == 1 &&
                fields.Query<Label>().ToList().Any(l => l.text == "Precision"), "native Preview and Precision fields");
            Previews().Single().value = PreviewMode.Preview3D;
            await Layout();
            Verify(add.m_PreviewMode == PreviewMode.Preview3D && previewService.EffectiveMode(add) == WhimShaderPreviewMode.ThreeD,
                "native preview edits update the selected node");
            a.Q<ToolbarToggle>("node-preview-inherit").value = true;
            await Layout();
            Verify(Previews().Single().value.Equals(PreviewMode.Inherit), "inline preview edits update the drawer");

            panel.Placement.bounds.width = 232;
            panel.Place();
            canvas.ClearSelection();
            canvas.AddToSelection(b);
            await Layout();
            Previews().Single().value = PreviewMode.Preview2D;
            await Layout();
            Verify(add.m_PreviewMode == PreviewMode.Inherit && sine.m_PreviewMode == PreviewMode.Preview2D,
                "selection changes rebind edits to the collapsed node");
            var viewport = nodeSettings.contentViewport.worldBound;
            var inputs = fields.Query<EnumField>().ToList();
            Verify(inputs.Count >= 2 && inputs.All(f => f.worldBound.width > 0 &&
                f.worldBound.xMin >= viewport.xMin - 1 && f.worldBound.xMax <= viewport.xMax + 1),
                "native fields fit at minimum panel width");
            canvas.AddToSelection(a);
            await Layout();
            Verify(Previews().Count == 2, "multi-selection");
            canvas.ClearSelection();
            await Layout();
            Verify(fields.childCount == 0 && hint.resolvedStyle.display == DisplayStyle.Flex, "deselection clears old drawers");
            return new { passed = checks.Count, checks };
        }
    }
}
