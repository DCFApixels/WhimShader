using System;
using System.Collections.Generic;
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
            CheckGraphView(monitor, "Colors", host => host.CheckColorView());

        async Task<object> CheckColorView()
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
            return new { passed = true, checks };
        }
    }
}
