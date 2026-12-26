using System.Collections.Generic;
using System.Linq;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Drawing.Inspector;
using UnityEngine;
using UnityEngine.UIElements;
using Mode = DCFApixels.WhimShader.WhimShaderPreviewMode;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderNodeSettings : ScrollView
    {
        readonly InspectorView inspector;
        readonly WhimShaderWindow window;
        readonly List<System.Action> stageSections = new();
        internal bool StagesDirty { get; set; }
        readonly VisualElement fields;
        readonly VisualElement routes = new() { name = "reroute-settings" };
        readonly List<WhimShaderRerouteNode> inspectedRoutes = new();
        readonly Label empty = new("Select a node to edit its settings.") { name = "node-settings-empty" };
        readonly Foldout graphSettings = new() { text = "Graph Settings", value = false };
        internal VisualElement GraphSettings => graphSettings;
        VisualElement firstDrawer;
        object firstSelected;

        internal WhimShaderNodeSettings(InspectorView inspector, WhimShaderWindow window) : base(ScrollViewMode.Vertical)
        {
            this.inspector = inspector;
            this.window = window;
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
            Add(routes);
        }

        internal void Sync(bool informationChanged = false)
        {
            informationChanged |= StagesDirty;
            if (informationChanged) passUsage = null;
            // Native drawers can rebuild even with a stable selection (Undo, port edits).
            var first = fields.childCount == 0 ? null : fields[0];
            if (SyncReroutes(first == null) || first != firstDrawer)
                empty.style.display = first == null && inspectedRoutes.Count == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            if (first == firstDrawer)
            {
                if (StagesDirty)
                    foreach (var refresh in stageSections) refresh();
                if (informationChanged)
                    foreach (var refresh in informationSections) refresh();
                StagesDirty = false;
                return;
            }
            stageSections.Clear();
            informationSections.Clear();
            StagesDirty = false;
            firstDrawer = first;
            var selected = inspector.selection.FirstOrDefault();
            if (selected != firstSelected) scrollOffset = Vector2.zero;
            firstSelected = selected;
            if (first == null) return;
            ProtectGeneratedFunctionSettings(inspector, fields);
            // InspectorView draws one sheet per inspectable in selection order, up to its limit.
            int index = 0;
            foreach (var item in inspector.selection)
            {
                if (index >= fields.childCount) break;
                if (item is not IInspectable inspectable || inspectable.GetObjectToInspect() == null) continue;
                var sheet = fields[index++];
                if (item is not MaterialNodeView view) continue;
                if (window.AddStageSettings(sheet, view) is { } refresh) stageSections.Add(refresh);
                var controls = view.Q<WhimShaderPreviewControls>();
                AddInformation(sheet, view.node, controls);
                var native = sheet.Query<EnumField>().Where(f => f.value is PreviewMode).First();
                var row = native?.GetFirstAncestorOfType<PropertyRow>();
                if (row == null) continue;
                var parent = row.parent;
                int position = parent.IndexOf(row);
                row.RemoveFromHierarchy();
                if (controls != null && WhimShaderNodePresentation.SupportsPreview(view.node))
                    parent.Insert(position, new PreviewFields(controls));
            }
        }

        // RedirectNodeView does not implement IInspectable. Its selection changes
        // independently of the native property drawers (including an empty list).
        bool SyncReroutes(bool noDrawer)
        {
            var selection = inspector.selection;
            int count = 0;
            bool changed = false;
            for (int i = 0; i < selection.Count && i < 20; i++) // InspectorView.k_InspectorElementLimit
            {
                if (selection[i] is not IShaderNodeView { node: WhimShaderRerouteNode node }) continue;
                if (count == inspectedRoutes.Count) { inspectedRoutes.Add(node); changed = true; }
                else if (inspectedRoutes[count] != node) { inspectedRoutes[count] = node; changed = true; }
                count++;
            }
            if (count < inspectedRoutes.Count)
            {
                inspectedRoutes.RemoveRange(count, inspectedRoutes.Count - count);
                changed = true;
            }
            if (changed || (StagesDirty && count != 0))
            {
                routes.Clear();
                foreach (var route in inspectedRoutes) window.RerouteSettings(routes, route);
                if (changed && noDrawer) scrollOffset = Vector2.zero;
            }
            return changed;
        }

        sealed class PreviewFields : VisualElement
        {
            readonly WhimShaderPreviewControls controls;
            readonly DropdownField mode = new() { name = "node-settings-preview" };
            readonly DropdownField output = new() { name = "node-settings-output" };
            readonly PropertyRow outputRow;
            readonly WhimShaderPreviewChannels channels;
            readonly HeightPreviewSettings height = new();
            HeightPreviewUI.Fields heightFields;

            internal PreviewFields(WhimShaderPreviewControls controls)
            {
                this.controls = controls;
                mode.choices = new List<string> { "Inherit", "Image (2D)", "Height", "3D" };
                if (!HeightPreviewRenderer.Supported) mode.choices.Remove("Height");
                AddRow("Preview", mode);
                outputRow = AddRow("Preview Output", output);
                channels = new WhimShaderPreviewChannels("node-settings", bit =>
                {
                    var next = controls.State;
                    next.channelMask = next.EffectiveMask ^ bit;
                    controls.Apply(next);
                });
                AddRow("Channels", channels);
                mode.RegisterValueChangedCallback(e =>
                {
                    var next = controls.State;
                    next.mode = e.newValue switch
                    {
                        "Image (2D)" => Mode.Flat,
                        "Height" => Mode.Height,
                        "3D" => Mode.ThreeD,
                        _ => Mode.Inherit
                    };
                    controls.Apply(next);
                });
                output.RegisterValueChangedCallback(_ =>
                {
                    if (output.index < 0 || output.index >= controls.OutputIds.Count) return;
                    var next = controls.State;
                    next.outputSlotId = controls.OutputIds[output.index];
                    controls.Apply(next);
                });
                RegisterCallback<AttachToPanelEvent>(_ => { controls.StateChanged += Refresh; Refresh(); });
                RegisterCallback<DetachFromPanelEvent>(_ => controls.StateChanged -= Refresh);
            }

            PropertyRow AddRow(string label, VisualElement field)
            {
                var row = new PropertyRow(new Label(label));
                row.Add(field);
                Add(row);
                return row;
            }

            void Refresh()
            {
                var value = controls.State;
                mode.SetValueWithoutNotify(value.mode switch
                {
                    Mode.Flat => "Image (2D)",
                    Mode.Height => "Height",
                    Mode.ThreeD => "3D",
                    _ => "Inherit"
                });
                mode.tooltip = value.mode == Mode.Inherit
                    ? controls.EffectiveMode == Mode.ThreeD ? "Inherit · 3D" : "Inherit · Image"
                    : mode.value;
                if (!output.choices.SequenceEqual(controls.OutputLabels))
                    output.choices = new List<string>(controls.OutputLabels);
                outputRow.style.display = output.choices.Count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
                if (output.choices.Count > 1)
                {
                    int index = 0;
                    for (int i = 0; i < controls.OutputIds.Count; i++)
                        if (controls.OutputIds[i] == value.outputSlotId) { index = i; break; }
                    output.SetValueWithoutNotify(output.choices[index]);
                    output.tooltip = output.value;
                }
                channels.SetMask(value.EffectiveMask);
                if (value.mode == Mode.Height)
                {
                    height.Read(value);
                    if (heightFields == null)
                    {
                        heightFields = new HeightPreviewUI.Fields(height, _ => controls.Apply(height.Write(controls.State)), inspector: true);
                        Add(heightFields);
                    }
                    else heightFields.Refresh(height);
                }
                if (heightFields != null)
                    heightFields.style.display = value.mode == Mode.Height ? DisplayStyle.Flex : DisplayStyle.None;
            }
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
            }
        }
    }
}
