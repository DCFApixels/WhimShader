using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckColors(string monitor) =>
            CheckGraphView(monitor, "Colors", host => host.CheckColorView(monitor));

        async Task<object> CheckColorView(string monitor)
        {
            var checks = new List<string>();
            var pbr = Graph.GetNodes<UnityPBRNode>().Single();
            pbr.previewExpanded = false;
            var math = new AddNode { previewExpanded = false, precision = Precision.Half };
            Graph.AddNode(math);
            Graph.ValidateGraph();
            CreateGUI();
            var toolbar = rootVisualElement.Q<Toolbar>(className: "whimshader-shader-graph-toolbar");
            var menu = toolbar.Q<ToolbarMenu>("graph-color-mode");

            async Task Layout()
            {
                validationGuard.Check();
                nextUpdate = 0;
                Update();
                Repaint();
                await Task.Delay(160);
                validationGuard.Check();
            }
            async Task Select(string name)
            {
                menu.menu.MenuItems().OfType<DropdownMenuAction>().Single(item => item.name == name).Execute();
                await Layout();
                if (menu.text != name || editor.colorManager.activeProviderName != name)
                    throw new InvalidOperationException("Color menu lost selection " + name);
            }
            VisualElement Title(AbstractMaterialNode node) => editor.graphView.GetNodeByGuid(node.objectId).Q("title");
            void Verify(AbstractMaterialNode node, Color expected)
            {
                var style = Title(node).resolvedStyle;
                var color = style.borderBottomColor;
                if (Mathf.Abs(style.borderBottomWidth - 8) > .01f ||
                    Vector4.Distance(color, expected) > .02f)
                    throw new InvalidOperationException($"{menu.text} / {node.name}: {style.borderBottomWidth}px {color} expected {expected}.");
                checks.Add($"{menu.text} / {node.name}");
            }

            await Layout();
            await Select("<None>");
            float plainWidth = Title(math).resolvedStyle.borderBottomWidth;
            if (plainWidth >= 8 || menu.worldBound.width < 99 || Mathf.Abs(menu.worldBound.xMax - toolbar.worldBound.xMax) > 10)
                throw new InvalidOperationException($"Color Mode layout: {menu.worldBound}, toolbar {toolbar.worldBound}, plain border {plainWidth}.");
            checks.Add("Right-aligned toolbar and compact default headers");
            await Select("Category");
            Verify(math, ShaderGraphCatalogIcon.CategoryColor("Math"));
            Verify(pbr, ShaderGraphCatalogIcon.CategoryColor("Lighting"));
            // Unity catalogs the UV source under Input/Geometry and UV transforms under UV.
            var uvInput = new UVNode { previewExpanded = false };
            var tiling = new TilingAndOffsetNode { previewExpanded = false };
            Graph.AddNode(uvInput);
            Graph.AddNode(tiling);
            await Layout();
            Verify(uvInput, ShaderGraphCatalogIcon.CategoryColor("Input"));
            Verify(tiling, ShaderGraphCatalogIcon.CategoryColor("UV"));
            await Select("Precision");
            Verify(math, new Color32(203, 48, 34, 255));
            await Select("Heatmap");
            math.SetColor("User Defined", Color.magenta);
            await Select("User Defined");
            Verify(math, Color.magenta);
            await Select("<None>");
            if (!Mathf.Approximately(Title(math).resolvedStyle.borderBottomWidth, plainWidth))
                throw new InvalidOperationException("Disabling node colors left a stripe.");
            checks.Add("Reset after switching all providers");
            var folder = Directory.CreateDirectory(Path.GetFullPath("Temp/WhimShader/Toolbar/" + monitor)).FullName;
            // Check the actual minimum window width. Never invoke asset-writing actions.
            position = new Rect(position.position, new Vector2(680, position.height));
            await Layout();
            void CheckToolbar(bool subGraph)
            {
                var save = toolbar.Q<ToolbarMenu>("graph-save-menu");
                var actions = save.menu.MenuItems().OfType<DropdownMenuAction>().Select(a => a.name);
                var expected = subGraph ? new[] { "Save As", "Compile" } : new[] { "Save As", "Compile", "Export ShaderLab" };
                var buttons = toolbar.Query<ToolbarButton>().ToList().Select(b => b.text);
                if (!actions.SequenceEqual(expected) || !buttons.SequenceEqual(subGraph ? new[] { "Save" } : new[] { "Save", "Create Material" }))
                    throw new InvalidOperationException("Unexpected save or material actions.");
                var commands = toolbar.Q<ToolbarMenu>("graph-arrange").menu.MenuItems().OfType<DropdownMenuAction>();
                if (!commands.Select(a => a.name).SequenceEqual(new[] { "All Nodes", "Selected Nodes" }))
                    throw new InvalidOperationException("Missing Arrange commands.");
                var color = toolbar.Q<ToolbarMenu>("graph-color-mode");
                if (save.worldBound.width <= 0 || Mathf.Abs(color.worldBound.center.y - save.worldBound.center.y) > 3 ||
                    Mathf.Abs(toolbar.worldBound.xMax - color.worldBound.xMax) > 10)
                    throw new InvalidOperationException($"Toolbar wrapped or clipped: {toolbar.worldBound}, {save.worldBound}, {color.worldBound}.");
                CaptureRoutingNode(toolbar, Path.Combine(folder, subGraph ? "subgraph.png" : "graph.png"));
            }
            CheckToolbar(false);
            var view = toolbar.Q<ToolbarMenu>("graph-view-menu");
            void Invoke(string title) => view.menu.MenuItems().OfType<DropdownMenuAction>().Single(item => item.name == title).Execute();
            var preview = rootVisualElement.Q<WhimShaderFinalPreviewPanel>();
            var left = nodePalette.GetFirstAncestorOfType<ShaderGraphFloatingPanel>();
            const string tools = "Parameters · Inspector · Nodes";
            Invoke("Frame All");
            Invoke(tools);
            Invoke("Shader Preview");
            await Layout();
            var snapshot = JsonUtility.FromJson<ShaderGraphWorkspaceLayout>(JsonUtility.ToJson(layout));
            if (left.resolvedStyle.display != DisplayStyle.None || preview.resolvedStyle.display != DisplayStyle.None ||
                !snapshot.hidePreview || !snapshot.hosts.Single(h => snapshot.Members(h.root).Contains(ShaderGraphPanelKind.Nodes)).hidden)
                throw new InvalidOperationException("Panel visibility was not applied and persisted.");
            Invoke(tools);
            Invoke("Shader Preview");
            await Layout();
            if (left.resolvedStyle.display == DisplayStyle.None || preview.resolvedStyle.display == DisplayStyle.None ||
                left != nodePalette.GetFirstAncestorOfType<ShaderGraphFloatingPanel>())
                throw new InvalidOperationException("Showing panels lost the existing workspace.");
            layout.preview.anchor = ShaderGraphPanelAnchor.Left;
            Invoke("Shader Settings · Node Settings");
            Invoke("Reset Layout");
            await Layout();
            if (layout.hosts.Any(h => h.hidden) || preview.Placement.anchor != new ShaderGraphWorkspaceLayout().preview.anchor)
                throw new InvalidOperationException("Reset Layout did not restore panels and preview.");
            checks.Add("Minimum width, Save and View menus, panel visibility and reset");

            DisposeView();
            ReleaseTopology();
            ReleaseUniforms();
            ReleaseMoves();
            UnityEditor.Undo.ClearUndo(graphObject);
            DestroyImmediate(graphObject);
            assetPath = "ColorsValidation.shadersubgraph";
            // Open the serialized graph like LoadGraph, including the stage contexts
            // Unity initializes on deserialization. No project asset is required.
            var sub = NewSubGraph();
            try { graphObject = WhimShaderApi.Clone(sub).owner; }
            finally { DestroyImmediate(sub.owner); }
            messages = Graph.messageManager;
            CreateGUI();
            await Layout();
            toolbar = rootVisualElement.Q<Toolbar>(className: "whimshader-shader-graph-toolbar");
            CheckToolbar(true);
            checks.Add("Sub Graph hides material creation and shader export");
            return new { passed = true, checks, folder };
        }
    }
}
