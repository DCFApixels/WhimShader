using System.Linq;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Drawing.Inspector;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    internal sealed class WhimShaderNodeSettings : ScrollView
    {
        readonly InspectorView inspector;
        readonly VisualElement fields;
        readonly Label empty = new("Select a node to edit its settings.") { name = "node-settings-empty" };
        readonly Foldout graphSettings = new() { text = "Graph Settings", value = false };
        internal VisualElement GraphSettings => graphSettings;
        VisualElement firstDrawer;
        object firstSelected;

        internal WhimShaderNodeSettings(InspectorView inspector) : base(ScrollViewMode.Vertical)
        {
            this.inspector = inspector;
            AddToClassList("whimshader-node-settings");
            // Keep SG's inspector as the sole owner of selection, property drawers and Undo.
            // Move only its two live containers. The native floating frame and tabs stay detached.
            inspector.RemoveFromHierarchy();
            fields = inspector.Q("NodeSettingsContainer");
            graphSettings.Add(inspector.Q("GraphSettingsContainer"));
            for (int i = 0; i < inspector.styleSheets.count; i++)
            {
                styleSheets.Add(inspector.styleSheets[i]);
                graphSettings.styleSheets.Add(inspector.styleSheets[i]);
            }
            Add(empty);
            Add(fields);
            Sync();
        }

        internal void Sync()
        {
            // Native drawers can rebuild even with a stable selection (Undo, preview buttons).
            var first = fields.childCount == 0 ? null : fields[0];
            if (first == firstDrawer) return;
            firstDrawer = first;
            empty.style.display = first == null ? DisplayStyle.Flex : DisplayStyle.None;
            var selected = inspector.selection.FirstOrDefault();
            if (selected != firstSelected) scrollOffset = Vector2.zero;
            firstSelected = selected;
            if (first != null) ProtectGeneratedFunctionSettings(inspector, fields);
        }

        internal static void ProtectGeneratedFunctionSettings(InspectorView inspector, VisualElement fieldsRoot)
        {
            var selection = inspector.selection;
            if (!selection.Any(item => item is MaterialNodeView { node: WhimShaderCustomFunctionNode }))
                return;

            var fields = fieldsRoot.Query<HlslFunctionView>().ToList();
            var functions = selection.OfType<MaterialNodeView>().Select(view => view.node).OfType<CustomFunctionNode>();
            foreach (var (field, function) in fields.Zip(functions, (field, function) => (field, function)))
            {
                if (function is not WhimShaderCustomFunctionNode || field.style.display == DisplayStyle.None)
                    continue;

                // The inline editor applies HLSL and port changes together, leaving the compiled wrapper intact on failure.
                field.SetEnabled(false);
                field.style.display = DisplayStyle.None;
                foreach (var ports in field.parent.Children().OfType<ReorderableSlotListView>())
                {
                    ports.SetEnabled(false);
                    ports.style.display = DisplayStyle.None;
                }
                field.parent.Add(new Label("Edit code and ports on the node.") { style = { whiteSpace = WhiteSpace.Normal } });
            }
        }
    }
}
