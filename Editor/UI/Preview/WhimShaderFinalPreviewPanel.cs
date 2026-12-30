// Header, channel controls, checkerboard and height settings copied from WhimTex
// LayerPreviewPanel.cs / LayerPreviewPanel.Height.cs / ShaderGraphWindow.Preview.cs.
// MIT; see ../Workspace/LICENSE.WhimTex.md. Only graph binding and 3D mode differ.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.ShaderGraph;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    internal sealed class WhimShaderPreviewChannels : VisualElement
    {
        readonly Button[] buttons = new Button[4];
        int mask;

        internal WhimShaderPreviewChannels(string prefix, Action<int> toggle)
        {
            name = prefix + "-channels";
            AddToClassList("whimshader-layer-preview-channels");
            for (int i = 0; i < buttons.Length; i++)
            {
                int bit = 1 << i;
                string label = "RGBA"[i].ToString();
                var button = new Button(() => toggle(bit))
                { name = prefix + "-channel-" + label.ToLowerInvariant(), text = label };
                button.AddToClassList("whimshader-channel-button");
                button.AddToClassList("whimshader-layer-preview-channel");
                buttons[i] = button;
                Add(button);
            }
            this.AddManipulator(new ChannelDragManipulator(buttons, () => mask, toggle));
        }

        internal void SetMask(int value)
        {
            mask = value;
            for (int i = 0; i < buttons.Length; i++)
                buttons[i].EnableInClassList("whimshader-channel-button--enabled", (mask & (1 << i)) != 0);
        }
    }

    internal sealed class WhimShaderFinalPreviewPanel : ShaderGraphFloatingPanel, IDisposable
    {
        internal readonly Image Image;
        internal readonly VisualElement Surface;
        internal readonly VisualElement HeaderControls = new() { name = "layer-preview-controls" };
        readonly Label message;
        readonly PreviewLoadingIndicator loading;
        readonly Action savePlacement;
        readonly Action<WhimShaderNodePreviewSettings> changed;
        readonly WhimShaderPreviewChannels channels;
        readonly ToolbarToggle imageModeButton, heightModeButton, meshModeButton;
        readonly ToolbarButton heightSettingsButton;
        readonly ToolbarButton meshSettingsButton;
        readonly VisualElement meshSettings = new() { name = "preview-3d-options" };
        readonly ObjectField mesh = new("Mesh") { name = "preview-mesh", objectType = typeof(Mesh), allowSceneObjects = false,
            tooltip = "Mesh used by 3D previews in this graph. Clear to restore the sphere." };
        readonly DropdownField stage = new("Stage") { name = "preview-stage" };
        readonly Label stageLabel = new() { name = "preview-stage-label", pickingMode = PickingMode.Ignore };
        internal Action<Mesh> MeshChanged;
        internal Action<WhimPreviewStage> StageChanged;
        bool showMeshSettings;
        readonly DropdownField output;
        readonly Label title;
        const string HighlightLabel = "Highlight Pass Branches";
        readonly ShaderGraphWorkspaceLayout workspace;
        readonly UnityEditor.UIElements.Toolbar header;
        float headerHeight = UnityEditor.EditorGUIUtility.singleLineHeight;
        bool updating, shown = true;
        internal bool Collapsed => workspace.collapsePreview;
        internal bool CanDraw => shown && !Collapsed;
        ToolbarMenu passMenu;
        internal bool HighlightPassBranches => !workspace.hidePassBranches;
        internal Action HighlightChanged;
        internal Action<string> PassChanged;
        readonly List<int> outputIds = new();
        readonly HeightPreviewSettings heightState = new();
        HeightPreviewUI.SettingsPopup heightSettings;
        WhimShaderNodePreviewSettings state;

        internal WhimShaderFinalPreviewPanel(ShaderGraphWorkspaceLayout workspace, bool subGraph,
            Action<WhimShaderNodePreviewSettings> changed, Action savePlacement, Action<WhimFullscreenInput, Texture2D, Camera> sourceChanged = null)
            : base(workspace.preview, new Vector2(200, 100))
        {
            this.workspace = workspace;
            this.savePlacement = savePlacement; this.changed = changed;
            name = "shader-layer-preview";
            AddToClassList("whimshader-shader-graph-layer-preview");
            AddToClassList("whimshader-final-preview");
            var content = new VisualElement { name = "layer-preview" };
            content.AddToClassList("whimshader-output-preview-footer");
            header = new UnityEditor.UIElements.Toolbar { name = "layer-preview-header" };
            title = new Label(subGraph ? "Sub Graph Preview" : "Shader Preview") { pickingMode = PickingMode.Ignore };
            header.Add(title);
            header.Add(new ToolbarSpacer { flex = true, pickingMode = PickingMode.Ignore });
            HeaderControls.AddToClassList("whimshader-layer-preview-controls");
            imageModeButton = HeightPreviewUI.ModeButton(false, "layer-preview-image", () => SetMode(WhimShaderPreviewMode.Flat));
            heightModeButton = HeightPreviewUI.ModeButton(true, "layer-preview-height", () => SetMode(WhimShaderPreviewMode.Height));
            meshModeButton = HeightPreviewUI.ModeButton(WhimShaderPreviewMode.ThreeD, "layer-preview-3d", () => SetMode(WhimShaderPreviewMode.ThreeD));
            HeaderControls.Add(imageModeButton); HeaderControls.Add(heightModeButton); HeaderControls.Add(meshModeButton);
            heightSettingsButton = new ToolbarButton(() =>
            {
                heightState.Read(state);
                heightSettings = new HeightPreviewUI.SettingsPopup(heightState,
                    _ => { state = heightState.Write(state); changed?.Invoke(state); }, () => heightSettings = null);
                UnityEditor.PopupWindow.Show(heightSettingsButton.worldBound, heightSettings);
            }) { name = "layer-preview-height-settings", text = "⋮", tooltip = "Height settings" };
            HeaderControls.Add(heightSettingsButton);
            meshSettingsButton = new ToolbarButton(ToggleMeshSettings)
                { name = "layer-preview-mesh-settings", text = "⋮", tooltip = "3D preview settings" };
            HeaderControls.Add(meshSettingsButton);
            if (subGraph)
            {
                output = new DropdownField { name = "layer-preview-output" };
                output.AddToClassList("whimshader-shader-graph-preview-output");
                output.RegisterValueChangedCallback(_ =>
                {
                    if (output.index < 0 || output.index >= outputIds.Count) return;
                    state.outputSlotId = outputIds[output.index]; changed?.Invoke(state);
                });
                HeaderControls.Add(output);
            }
            channels = new WhimShaderPreviewChannels("layer-preview", ToggleChannel);
            HeaderControls.Add(channels); header.Add(HeaderControls); content.Add(header);
            mesh.RegisterValueChangedCallback(evt => MeshChanged?.Invoke(evt.newValue as Mesh));
            meshSettings.Add(mesh);
            if (!subGraph)
            {
                stage.RegisterValueChangedCallback(evt =>
                {
                    if (Enum.TryParse<WhimPreviewStage>(evt.newValue, out var selected)) StageChanged?.Invoke(selected);
                });
                meshSettings.Add(stage);
            }
            content.Add(meshSettings);
            if (sourceChanged != null)
            {
                meshModeButton.style.display = DisplayStyle.None;
                var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
                var mode = new DropdownField(new List<string> { "Image", "3D Scene", "Scene View", "Camera" }, 0)
                    { name = "fullscreen-input", tooltip = "Fullscreen preview source. Scene inputs use a snapshot shared by all nodes." };
                mode.style.flexGrow = 1;
                mode.style.minWidth = 0;
                row.Add(mode);
                var refresh = new Button { text = "Refresh", name = "fullscreen-refresh",
                    tooltip = "Capture the current view again." };
                row.Add(refresh);
                content.Add(row);
                var source = new ObjectField("Blit Source") { name = "fullscreen-source", objectType = typeof(Texture2D),
                    allowSceneObjects = false, tooltip = "Preview input only. Clear to use the test pattern." };
                source.AddToClassList(BaseField<UnityEngine.Object>.alignedFieldUssClassName);
                content.Add(source);
                var camera = new ObjectField("Camera") { name = "fullscreen-camera", objectType = typeof(Camera), allowSceneObjects = true };
                camera.AddToClassList(BaseField<UnityEngine.Object>.alignedFieldUssClassName);
                content.Add(camera);
                camera.style.display = refresh.style.display = DisplayStyle.None;
                refresh.clicked += Select;
                source.RegisterValueChangedCallback(_ => Select());
                camera.RegisterValueChangedCallback(_ => Select());
                mode.RegisterValueChangedCallback(_ => Select());

                void Select()
                {
                    var input = (WhimFullscreenInput)mode.index;
                    source.style.display = input == WhimFullscreenInput.Image ? DisplayStyle.Flex : DisplayStyle.None;
                    camera.style.display = input == WhimFullscreenInput.Camera ? DisplayStyle.Flex : DisplayStyle.None;
                    refresh.style.display = input is WhimFullscreenInput.Camera or WhimFullscreenInput.SceneView
                        ? DisplayStyle.Flex : DisplayStyle.None;
                    sourceChanged(input, source.value as Texture2D, camera.value as Camera);
                }
            }
            Surface = new VisualElement { name = "layer-preview-surface" };
            Surface.AddToClassList("whimshader-output-preview-surface");
            Image = new Image { name = "final-preview-image", scaleMode = ScaleMode.ScaleToFit, pickingMode = PickingMode.Ignore };
            Image.AddToClassList("whimshader-output-preview-image"); Surface.Add(Image);
            stageLabel.style.display = DisplayStyle.None;
            Surface.Add(stageLabel);
            loading = new PreviewLoadingIndicator(Image); Surface.Add(loading);
            message = new Label { pickingMode = PickingMode.Ignore };
            message.AddToClassList("whimshader-preview-message"); Surface.Add(message);
            Surface.generateVisualContent += DrawCheckerboard;
            Surface.RegisterCallback<GeometryChangedEvent>(_ => Surface.MarkDirtyRepaint());
            content.Add(Surface); Add(content);
            AddDragHandle(header, HeaderControls, click: count => { if (count == 2) ToggleCollapse(); });
            header.AddManipulator(new ContextualMenuManipulator(e =>
            {
                e.menu.AppendAction(Collapsed ? "Expand" : "Collapse", _ => ToggleCollapse());
                e.StopPropagation();
            }));
            header.RegisterCallback<GeometryChangedEvent>(e =>
            {
                if (e.newRect.height <= 0 || e.newRect.height == headerHeight) return;
                headerHeight = e.newRect.height;
                if (Collapsed) SetCompactSize(new Vector2(0, headerHeight));
            });
            AddDragHandle(Surface);
            AddResizeHandles();
            PlacementChanged += savePlacement;
            ApplyCollapse();
        }

        internal void SetShown(bool visible)
        {
            if (shown == visible) return;
            shown = visible;
            style.display = shown ? DisplayStyle.Flex : DisplayStyle.None;
            if (shown) Place();
            loading.SetUpdating(CanDraw && updating);
        }

        void ToggleCollapse()
        {
            workspace.collapsePreview = !Collapsed;
            ApplyCollapse();
            savePlacement?.Invoke();
        }

        internal void ApplyCollapse()
        {
            title.style.display = Collapsed || passMenu == null ? DisplayStyle.Flex : DisplayStyle.None;
            HeaderControls.style.display = Surface.style.display = Collapsed ? DisplayStyle.None : DisplayStyle.Flex;
            SetCompactSize(new Vector2(0, Collapsed ? headerHeight : 0));
            loading.SetUpdating(CanDraw && updating);
            UpdateModeButtons();
        }

        internal void ToggleMeshSettings()
        {
            showMeshSettings = !showMeshSettings;
            UpdateModeButtons();
        }

        internal void SetMesh(Mesh value) => mesh.SetValueWithoutNotify(value);

        internal void SetStage(WhimPreviewStage value, bool geometry)
        {
            if (stage.choices == null || stage.choices.Count != (geometry ? 3 : 2))
                stage.choices = geometry ? new List<string> { "Geometry", "Vertex", "Fragment" } :
                    new List<string> { "Vertex", "Fragment" };
            stage.SetValueWithoutNotify(value.ToString());
            stage.tooltip = value switch
            {
                WhimPreviewStage.Geometry => "Generated faces before vertex deformation",
                WhimPreviewStage.Vertex => "Deformed mesh with interpolated world normals",
                _ => "Final shaded surface"
            };
            stageLabel.text = value.ToString();
            stageLabel.style.display = value == WhimPreviewStage.Fragment ? DisplayStyle.None : DisplayStyle.Flex;
        }

        internal void SetPasses(List<WhimCustomPass> passes, WhimPassPreview selection)
        {
            if (passes == null || passes.Count == 0)
            {
                if (passMenu == null) return;
                passMenu.RemoveFromHierarchy();
                passMenu = null;
                title.style.display = StyleKeyword.Null;
                HeaderControls.style.flexShrink = StyleKeyword.Null;
                return;
            }
            if (passMenu == null)
            {
                if (!Collapsed) title.style.display = DisplayStyle.None;
                HeaderControls.style.flexShrink = 1;
                passMenu = new ToolbarMenu { name = "preview-pass" };
                HeaderControls.Insert(0, passMenu);
            }
            passMenu.menu.MenuItems().Clear();
            Choice("Forward", null);
            foreach (var pass in passes)
            {
                string label = pass.name is "Forward" or "Combined" or HighlightLabel ? pass.name + " (Pass)" : pass.name;
                Choice(label, pass.id);
            }
            Choice("Combined", WhimPassPreview.Combined);
            passMenu.menu.AppendSeparator();
            passMenu.menu.AppendAction(HighlightLabel, _ =>
            {
                workspace.hidePassBranches = !workspace.hidePassBranches;
                savePlacement?.Invoke();
                HighlightChanged?.Invoke();
            }, _ => HighlightPassBranches ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);

            void Choice(string label, string id)
            {
                bool current = selection.Id == id;
                if (current) passMenu.text = label;
                passMenu.menu.AppendAction(label, _ => { if (!current) PassChanged?.Invoke(id); },
                    current ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            passMenu.tooltip = selection.combined
                ? "Combined draws Forward then custom passes in list order. Renderer Feature filters and overrides are not applied."
                : selection.solo == null ? "Forward preview" : selection.solo.name + " · " + selection.solo.lightMode +
                    (selection.solo.colorMask == WhimCustomPass.Channels.None ? " (no color writes)" : "");
        }

        void SetMode(WhimShaderPreviewMode mode)
        {
            if (state.mode != mode)
            {
                state.mode = mode; heightSettings?.editorWindow?.Close(); heightSettings = null;
                changed?.Invoke(state);
            }
            UpdateModeButtons();
        }
        void ToggleChannel(int bit)
        {
            state.channelMask = (state.EffectiveMask ^ bit) & 15;
            UpdateModeButtons(); changed?.Invoke(state);
        }
        void UpdateModeButtons()
        {
            imageModeButton.SetValueWithoutNotify(state.mode == WhimShaderPreviewMode.Flat);
            heightModeButton.SetValueWithoutNotify(state.mode == WhimShaderPreviewMode.Height);
            meshModeButton.SetValueWithoutNotify(state.mode == WhimShaderPreviewMode.ThreeD);
            heightSettingsButton.style.display = state.mode == WhimShaderPreviewMode.Height ? DisplayStyle.Flex : DisplayStyle.None;
            bool threeD = state.mode == WhimShaderPreviewMode.ThreeD;
            meshSettingsButton.style.display = threeD ? DisplayStyle.Flex : DisplayStyle.None;
            meshSettings.style.display = !Collapsed && threeD && showMeshSettings ? DisplayStyle.Flex : DisplayStyle.None;
            channels.SetMask(state.EffectiveMask);
        }
        internal void SetState(WhimShaderNodePreviewSettings value, IEnumerable<MaterialSlot> slots)
        {
            if (state.mode != value.mode) { heightSettings?.editorWindow?.Close(); heightSettings = null; }
            state = value; UpdateModeButtons();
            if (output == null) return;
            var current = slots?.ToList() ?? new List<MaterialSlot>();
            var labels = current.Select(slot => slot.RawDisplayName()).ToList();
            for (int i = 0; i < labels.Count; i++)
                if (current.Count(slot => slot.RawDisplayName() == current[i].RawDisplayName()) > 1) labels[i] += " [" + current[i].id + "]";
            if (!outputIds.SequenceEqual(current.Select(slot => slot.id)) || !output.choices.SequenceEqual(labels))
            { outputIds.Clear(); outputIds.AddRange(current.Select(slot => slot.id)); output.choices = labels; }
            int selected = Math.Max(0, outputIds.IndexOf(state.outputSlotId));
            output.SetValueWithoutNotify(labels.Count == 0 ? string.Empty : labels[selected]);
            output.style.display = labels.Count > 1 ? DisplayStyle.Flex : DisplayStyle.None;
        }
        internal void SetUpdating(bool pending)
        {
            updating = pending;
            loading.SetUpdating(CanDraw && pending);
        }
        internal void SetMessage(string text, string detail = null)
        {
            message.text = text; message.tooltip = detail;
            message.style.display = string.IsNullOrEmpty(text) ? DisplayStyle.None : DisplayStyle.Flex;
        }
        void DrawCheckerboard(MeshGenerationContext context)
        {
            Texture texture = Image.image; Rect area = Surface.contentRect;
            if (texture == null || area.width <= 0 || area.height <= 0) return;
            float scale = Mathf.Min(area.width / texture.width, area.height / texture.height);
            Vector2 size = new Vector2(texture.width, texture.height) * scale;
            WhimShaderNodeDrawing.DrawChecker(context, new Rect(area.center - size * .5f, size), 16);
        }
        public void Dispose()
        {
            heightSettings?.editorWindow?.Close(); heightSettings = null;
            loading.SetUpdating(false); Image.image = null;
            PlacementChanged -= savePlacement; Surface.generateVisualContent -= DrawCheckerboard;
            RemoveFromHierarchy();
        }
    }
}
