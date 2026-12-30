using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.Graphing.Util;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Drawing.Colors;
using UnityEditor.ShaderGraph.Serialization;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;
using Toolbar = UnityEditor.UIElements.Toolbar;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow : EditorWindow
    {
        internal const string PackagePath = "Packages/com.dcfapixels.whimshader";
        [SerializeField] string assetPath;
        [SerializeField] WhimShaderDocument document = new();
        [SerializeField] GraphObject graphObject;
        [SerializeField] ShaderGraphWorkspaceLayout layout;
        GraphEditorView editor;
        MessageManager messages;
        ShaderGraphPanelWorkspace workspace;
        WhimShaderParametersPanel parameterPanel;
        VisualElement settingsPanel;
        readonly WhimShaderSettings.Sections settingsSections = new();
        WhimShaderSettings shaderSettings;
        WhimFullscreenRequirements fullscreenRequirements;
        WhimShaderNodeSettings nodeSettings;
        const double ValueInterval = .016, WireInterval = .15, NativeSyncInterval = .15;
        double nextUpdate, nextEdit, nextNativeData;
        bool deferredValues;
        (int version, int added, int removed)? held;
        bool rebuilding;
        internal GraphData Graph => graphObject?.graph;

        [MenuItem("Window/WhimShader")]
        public static void OpenWindow() => GetWindow<WhimShaderWindow>("WhimShader").Show();

        [MenuItem("Assets/Create/WhimShader/Shader Graph", priority = 208)]
        public static void CreateGraphAsset() => CreateMainGraph(false);

        [MenuItem("Assets/Create/WhimShader/Fullscreen Shader Graph", priority = 210)]
        public static void CreateFullscreenAsset() => CreateMainGraph(true);

        static void CreateMainGraph(bool fullscreen)
        {
            string path = EditorUtility.SaveFilePanelInProject("Create Shader Graph",
                fullscreen ? "New Fullscreen Shader" : "New Shader", "whimshader", "Choose a graph file.");
            if (string.IsNullOrEmpty(path)) return;
            var graph = fullscreen ? WhimFullscreen.Create() : WhimShaderURP.CreateGraph();
            try { WriteAtomic(path, MultiJson.Serialize(graph)); }
            finally { DestroyImmediate(graph.owner); }
            AssetDatabase.ImportAsset(path);
            Open(path);
        }

        [MenuItem("Assets/Create/WhimShader/Sub Graph", priority = 209)]
        public static void CreateSubGraphAsset()
        {
            string path = EditorUtility.SaveFilePanelInProject("Create Sub Graph", "New Sub Graph", "shadersubgraph", "Choose a subgraph file.");
            if (string.IsNullOrEmpty(path)) return;
            var graph = NewSubGraph();
            try { WriteAtomic(path, MultiJson.Serialize(graph)); }
            finally { DestroyImmediate(graph.owner); }
            AssetDatabase.ImportAsset(path);
            Open(path);
        }

        static GraphData NewSubGraph()
        {
            var graph = new GraphData { isSubGraph = true, messageManager = new MessageManager() };
            var owner = CreateInstance<GraphObject>(); owner.hideFlags = HideFlags.HideAndDontSave; owner.graph = graph;
            var output = new SubGraphOutputNode();
            graph.AddNode(output);
            graph.outputNode = output;
            output.AddSlot(new Vector4MaterialSlot(0, "Out", "Out", SlotType.Input, Vector4.zero));
            graph.AddNode(new WhimShaderParameterLayoutNode());
            return graph;
        }

        [OnOpenAsset(-1)]
        static bool OnOpenAsset(EntityId instanceID, int line)
        {
            string path = AssetDatabase.GetAssetPath(EditorUtility.EntityIdToObject(instanceID));
            if (!IsWhimGraph(path)) return false;
            Open(path); return true;
        }

        static bool IsWhimGraph(string path) => path.EndsWith(".whimshader", StringComparison.OrdinalIgnoreCase) ||
            path.EndsWith(".shadersubgraph", StringComparison.OrdinalIgnoreCase) && File.Exists(path) &&
            File.ReadAllText(path).Contains("DCFApixels.WhimShader.WhimShaderParameterLayoutNode");

        public static WhimShaderWindow Open(string path)
        {
            foreach (var existing in Resources.FindObjectsOfTypeAll<WhimShaderWindow>())
                if (existing.AuthoringPath == path) { existing.Show(); existing.Focus(); return existing; }
            var window = CreateInstance<WhimShaderWindow>();
            window.assetPath = path;
            window.titleContent = new GUIContent("WhimShader — " + Path.GetFileNameWithoutExtension(path), WhimShaderBranding.Icon);
            window.minSize = new Vector2(680, 380);
            window.Show();
            window.LoadGraph();
            window.CreateGUI();
            return window;
        }

        void OnEnable()
        {
            document ??= new WhimShaderDocument();
            assetPath = AuthoringPath;
            titleContent = new GUIContent(string.IsNullOrEmpty(assetPath) ? "WhimShader" : "WhimShader — " + Path.GetFileNameWithoutExtension(assetPath), WhimShaderBranding.Icon);
            Undo.undoRedoPerformed += OnUndoRedo;
            if (Graph == null && !string.IsNullOrEmpty(assetPath)) LoadGraph();
            saveChangesMessage = "Save changes to the shader graph?";
        }

        void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            DisposeView();
        }

        void OnDestroy()
        {
            ReleaseTopology();
            ReleaseUniforms();
            ReleaseMoves();
            if (graphObject != null) DestroyImmediate(graphObject);
        }

        void LoadGraph()
        {
            assetPath = AuthoringPath;
            if (string.IsNullOrEmpty(assetPath) || !File.Exists(assetPath)) return;
            DisposeView();
            ReleaseTopology();
            ReleaseUniforms();
            ReleaseMoves();
            if (graphObject != null) DestroyImmediate(graphObject);
            messages = new MessageManager();
            graphObject = CreateInstance<GraphObject>();
            graphObject.hideFlags = HideFlags.HideAndDontSave;
            graphObject.graph = new GraphData
            {
                assetGuid = AssetDatabase.AssetPathToGUID(assetPath),
                isSubGraph = assetPath.EndsWith(".shadersubgraph", StringComparison.OrdinalIgnoreCase),
                messageManager = messages
            };
            MultiJson.Deserialize(Graph, document.Read(assetPath));
            Graph.OnEnable(); WhimShaderStages.Prepare(Graph); Graph.ValidateGraph();
        }

        void OnProjectChange()
        {
            nodePalette?.Invalidate();
            if (Graph == null || string.IsNullOrEmpty(assetPath) || assetPath == AuthoringPath) return;
            assetPath = AuthoringPath;
            titleContent = new GUIContent("WhimShader — " + Path.GetFileNameWithoutExtension(assetPath), WhimShaderBranding.Icon);
            InvalidateSource(0);
        }

        void DisposeView()
        {
            pendingReroute = null;
            EndRerouteDrag();
            localEdit = forceGraphRefresh = false;
            noteBindings.Clear();
            DisposePreviews();
            DisposeCodePanel();
            parameterPanel?.Dispose(); parameterPanel = null;
            paletteDragPreview?.Dispose(); paletteDragPreview = null;
            if (portSnapper != null)
            {
                editor.graphView.RemoveManipulator(portSnapper); portSnapper = null;
                editor.graphView.UnregisterCallback<MouseDownEvent>(OnWireMouseDown, TrickleDown.TrickleDown);
                editor.graphView.UnregisterCallback<ContextualMenuPopulateEvent>(ReplacementMenu);
            }
            catalogProvider?.Dispose(); catalogProvider = null; nodePalette = null;
            workspace?.Dispose(); workspace = null;
            nodeSettings = null;
            shaderSettings = null;
            settingsPanel = null;
            // In SG 17.7 PreviewManager.Dispose destroys per-node render data,
            // but its master placeholder lives outside that dictionary. Only
            // reclaim our private view's unused target if it survived disposal.
            var master = editor?.previewManager?.masterRenderData;
            var placeholder = master?.texture == null ? master?.renderTexture : null;
            editor?.Dispose(); editor = null;
            if (placeholder != null && !EditorUtility.IsPersistent(placeholder))
                UnityEngine.Object.DestroyImmediate(placeholder);
            if (Graph != null) WhimLutGraphProperties.ReleasePreview(Graph);
        }

        public void CreateGUI()
        {
            if (rebuilding) return;
            rebuilding = true;
            try
            {
                DisposeView(); rootVisualElement.Clear();
                if (Graph != null)
                {
                    var upgraded = WhimShaderFunctions.UpgradeLegacy(Graph);
                    if (!ReferenceEquals(upgraded, Graph)) { Graph.OnDisable(); graphObject.graph = upgraded; }
                    WhimShaderStages.Prepare(Graph);
                }
                rootVisualElement.AddToClassList("whimshader-shader-graph");
                rootVisualElement.AddToClassList("whimshader-theme");
                rootVisualElement.AddToClassList("whimshader-native");
                rootVisualElement.EnableInClassList("whimshader-shader-graph--light", !EditorGUIUtility.isProSkin);
                foreach (string file in new[] { "WhimShaderTheme.uss", "Workspace/ShaderGraphWorkspace.uss", "WhimShaderWindow.uss", "WhimShaderNative.uss", "WhimShaderHost.uss" })
                {
                    var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(PackagePath + "/Editor/UI/" + file);
                    if (sheet != null && !rootVisualElement.styleSheets.Contains(sheet)) rootVisualElement.styleSheets.Add(sheet);
                }
                if (Graph == null)
                {
                    rootVisualElement.Add(new Button(CreateGraphAsset) { text = "Create Shader Graph" });
                    rootVisualElement.Add(new Button(() =>
                    {
                        string path = EditorUtility.OpenFilePanel("Open Shader Graph", "Assets", "whimshader");
                        if (!string.IsNullOrEmpty(path)) Open(FileUtil.GetProjectRelativePath(path));
                    }) { text = "Open Shader Graph" });
                    return;
                }
                messages = Graph.messageManager ?? new MessageManager();
                Graph.messageManager = messages;
                var toolbar = new Toolbar();
                toolbar.AddToClassList("whimshader-shader-graph-toolbar");
                rootVisualElement.Add(toolbar);
                var body = new VisualElement { name = "whimshader-body" };
                body.style.flexGrow = 1; body.style.overflow = Overflow.Hidden;
                rootVisualElement.Add(body);
                // SG 17.7 exposes this constructor switch to skip PreviewManager.RenderPreviews.
                // Keep graph editing, validation and metadata. Only WhimShader draws these previews.
                editor = new GraphEditorView(this, Graph, messages, Path.GetFileNameWithoutExtension(assetPath),
                    disablePreviewsForTesting: true);
                editor.style.flexGrow = 1;
                editor.saveRequested = SaveGraph;
                editor.saveAsRequested = SaveAs;
                editor.convertToSubgraphRequested = ToSubGraph;
                editor.isCheckedOut = () => AssetDatabase.IsOpenForEdit(AuthoringPath);
                editor.showInProjectRequested = () => EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(assetPath));
                var nativeToolbar = editor.Children().FirstOrDefault();
                if (nativeToolbar is IMGUIContainer) nativeToolbar.RemoveFromHierarchy();
                body.Add(editor);
                editor.graphView.RegisterCallback<MouseDownEvent>(evt =>
                {
                    if (evt.button != 0 || evt.clickCount != 2 || evt.target is not VisualElement target) return;
                    var view = target.GetFirstAncestorOfType<MaterialNodeView>();
                    if (view?.node is not SubGraphNode subgraph || subgraph.asset == null) return;
                    string path = AssetDatabase.GetAssetPath(subgraph.asset);
                    if (!IsWhimGraph(path)) return;
                    evt.StopImmediatePropagation(); Open(path);
                }, TrickleDown.TrickleDown);
                editor.blackboardController.blackboard.RemoveFromHierarchy();
                parameterPanel = new WhimShaderParametersPanel(Graph, editor.graphView, OnSettingsChanged, OnParameterEdit, EditUniform);
                nodeSettings = new WhimShaderNodeSettings(editor.inspectorView, this);
                var catalog = BuildCatalog();
                BindClipboard();
                BindMoves();
                BindTopology();
                RefreshNotes();
                settingsPanel = new VisualElement();
                settingsPanel.style.flexGrow = 1;
                settingsPanel.style.minHeight = 0;
                RefreshSettingsPanel();
                if (layout == null)
                {
                    string saved = EditorPrefs.GetString("WhimShader.Workspace", "");
                    layout = string.IsNullOrEmpty(saved) ? new ShaderGraphWorkspaceLayout() : JsonUtility.FromJson<ShaderGraphWorkspaceLayout>(saved);
                    layout ??= new ShaderGraphWorkspaceLayout();
                    layout.Validate();
                }
                workspace = new ShaderGraphPanelWorkspace(body, new Dictionary<ShaderGraphPanelKind, VisualElement>
                {
                    [ShaderGraphPanelKind.Parameters] = parameterPanel,
                    [ShaderGraphPanelKind.Nodes] = catalog,
                    [ShaderGraphPanelKind.Inspector] = parameterPanel.Inspector,
                    [ShaderGraphPanelKind.ShaderSettings] = settingsPanel,
                    [ShaderGraphPanelKind.NodeSettings] = nodeSettings
                }, layout, SaveWorkspace);
                workspace.VisibilityChanged += hide =>
                {
                    previewService?.SetPanelsHidden(hide);
                    nextUpdate = 0;
                };
                editor.graphView.RegisterCallback<KeyDownEvent>(PanelShortcut, TrickleDown.TrickleDown);
                BuildToolbar(toolbar);
                AddColorMode(toolbar);
                CreateCodePanel();
                editor.viewSettings.isBlackboardVisible = false;
                editor.viewSettings.isInspectorVisible = true;
                editor.viewSettings.isPreviewVisible = !layout.hidePreview;
                InitializePreviews();
                HideMetadataNodes();
                Graph.ClearChanges();
                if (autoFrame) editor.schedule.Execute(FrameGraph).StartingIn(100);
            }
            finally { rebuilding = false; }
        }

        void BuildToolbar(Toolbar toolbar)
        {
            bool subGraph = Graph.isSubGraph;
            // Keep the native button and its dropdown together when the toolbar wraps.
            var save = new VisualElement { name = "graph-save", style = { flexDirection = FlexDirection.Row } };
            save.Add(new ToolbarButton(SaveGraph) { text = "Save" });
            var more = new ToolbarMenu { name = "graph-save-menu", tooltip = "More save actions" };
            more.menu.AppendAction("Save As", _ => SaveAs());
            more.menu.AppendAction("Compile", _ => Compile());
            if (!subGraph) more.menu.AppendAction("Export ShaderLab", _ => ExportShader());
            save.Add(more);
            toolbar.Add(save);
            if (!subGraph) toolbar.Add(new ToolbarButton(CreateMaterial) { text = "Create Material" });

            var arrange = new ToolbarMenu { name = "graph-arrange", text = "Arrange" };
            arrange.menu.AppendAction("All Nodes", _ => ArrangeNodes(true));
            arrange.menu.AppendAction("Selected Nodes", _ => ArrangeNodes(false), _ =>
                editor.graphView.selection.OfType<IShaderNodeView>().Any(v => v.node is not BlockNode && WhimShaderArrangement.Visible(v.node))
                    ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
            toolbar.Add(arrange);

            var view = new ToolbarMenu { name = "graph-view-menu", text = "View" };
            toolbar.Add(view);
            void RefreshViewMenu()
            {
                var menu = view.menu;
                menu.MenuItems().Clear();
                menu.AppendAction("Frame All", _ => FrameGraph());
                menu.AppendAction("Frame Selection", _ => editor.graphView.FrameSelection(), _ =>
                    editor.graphView.selection.Count > 0 ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Disabled);
                menu.AppendSeparator();
                menu.AppendAction("Hide Panels (Tab)", _ => TogglePanels(), _ => workspace.TemporarilyHidden ?
                    DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
                workspace.AppendPanelToggles(menu);
                menu.AppendAction(subGraph ? "Sub Graph Preview" : "Shader Preview", _ =>
                {
                    layout.hidePreview = !workspace.TemporarilyHidden && !layout.hidePreview;
                    editor.viewSettings.isPreviewVisible = !layout.hidePreview;
                    workspace.HidePanels(false);
                    nextUpdate = 0;
                    SaveWorkspace();
                }, _ => layout.hidePreview || workspace.TemporarilyHidden ? DropdownMenuAction.Status.Normal : DropdownMenuAction.Status.Checked);
                menu.AppendSeparator();
                menu.AppendAction("Reset Layout", _ =>
                {
                    layout.ResetPreview();
                    editor.viewSettings.isPreviewVisible = true;
                    rootVisualElement.Q<WhimShaderFinalPreviewPanel>()?.ApplyCollapse();
                    workspace.Reset();
                    nextUpdate = 0;
                });
            }
            workspace.Rebuilt += RefreshViewMenu;
            RefreshViewMenu();
        }

        void AddColorMode(Toolbar toolbar)
        {
            // WhimTex's trailing toolbar field, backed by Shader Graph's native providers.
            const string preference = "WhimShader.GraphColorMode";
            var manager = editor.colorManager;
            var names = manager.providerNames.ToList();
            if (!Graph.isSubGraph) names.Add(StageMode);
            var field = new VisualElement();
            field.AddToClassList("whimshader-shader-graph-color-mode-field");
            field.Add(new Label("Color Mode"));
            var menu = new ToolbarMenu { name = "graph-color-mode" };
            menu.AddToClassList("whimshader-shader-graph-color-mode");
            field.Add(menu);
            toolbar.Add(field);

            void Select(int index, bool remember)
            {
                // UserViewSettingsChangeCheck would also reopen Unity's native
                // panels and write WhimShader's dock state into Shader Graph.
                bool wasStage = stageColors;
                stageColors = index >= 0 && names[index] == StageMode;
                int native = stageColors ? names.IndexOf(NoColors.Title) : index;
                if (native != manager.activeIndex)
                    manager.SetActiveProvider(native, editor.graphView.Query<MaterialNodeView>().ToList());
                var mode = stageColors ? StageMode : manager.activeProviderName;
                if (wasStage || stageColors) RefreshStageColors();
                menu.text = mode;
                editor.graphView.EnableInClassList("whimshader-node-colors", !stageColors && mode != NoColors.Title);
                editor.graphView.EnableInClassList("whimshader-category-colors", mode == "Category");
                if (remember && !validationWindow) EditorPrefs.SetString(preference, mode);
            }

            for (int i = 0; i < names.Count; i++)
            {
                int index = i;
                menu.menu.AppendAction(names[i], _ => Select(index, true), _ => menu.text == names[index]
                    ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
            }
            int saved = names.IndexOf(EditorPrefs.GetString(preference, manager.activeProviderName));
            Select(saved >= 0 ? saved : manager.activeIndex, false);
        }

        void PanelShortcut(KeyDownEvent e)
        {
            if (e.keyCode != KeyCode.Tab || e.shiftKey || e.altKey || e.ctrlKey || e.commandKey ||
                EditorGUIUtility.editingTextField || GUIUtility.hotControl != 0 || workspace.InGesture ||
                DragAndDrop.GetGenericData(NodePaletteDragKey) is NodePaletteDragData ||
                rootVisualElement.panel.GetCapturingElement(PointerId.mousePointerId) != null) return;
            // Let fields and controls in the graph keep their own Tab navigation.
            for (var item = e.target as VisualElement; item != null && item != editor.graphView; item = item.parent)
                if (item is TextElement or IMGUIContainer or Button || item.ClassListContains("unity-base-field") ||
                    item.ClassListContains("unity-base-text-field")) return;
            e.StopImmediatePropagation();
            TogglePanels();
        }

        void TogglePanels()
        {
            workspace.HidePanels(!workspace.TemporarilyHidden);
            editor.graphView.Focus();
        }

        void FrameGraph()
        {
            if (editor == null) return;
            var view = editor.graphView;
            Rect available = view.contentRect;
            foreach (var panel in rootVisualElement.Query<ShaderGraphFloatingPanel>().ToList())
            {
                if (!panel.visible || panel.resolvedStyle.display == DisplayStyle.None) continue;
                Rect bounds = view.WorldToLocal(panel.worldBound);
                if (bounds.width < view.contentRect.width * .5f)
                {
                    if (bounds.xMin <= 2) available.xMin = Mathf.Max(available.xMin, bounds.xMax);
                    if (bounds.xMax >= view.contentRect.width - 2) available.xMax = Mathf.Min(available.xMax, bounds.xMin);
                }
            }
            available.xMin += 24; available.xMax -= 24; available.yMin += 24; available.yMax -= 24;
            if (available.width < 160 || available.height < 160) { view.FrameAll(); return; }
            Rect? total = null;
            foreach (var node in view.nodes.ToList())
            {
                if (node.userData is WhimShaderParameterLayoutNode or WhimShaderNodePresentationMetadata ||
                    node.resolvedStyle.display == DisplayStyle.None || node.GetFirstAncestorOfType<ContextView>() != null) continue;
                Rect bounds = node.GetPosition();
                if (!float.IsFinite(bounds.xMax) || !float.IsFinite(bounds.yMax)) continue;
                if (node.Query<PortInputView>().ToList().Any(input => input.visible)) bounds.xMin -= 236;
                if (total.HasValue)
                {
                    Rect previous = total.Value;
                    total = Rect.MinMaxRect(Mathf.Min(previous.xMin, bounds.xMin), Mathf.Min(previous.yMin, bounds.yMin),
                        Mathf.Max(previous.xMax, bounds.xMax), Mathf.Max(previous.yMax, bounds.yMax));
                }
                else total = bounds;
            }
            if (!total.HasValue) return;
            Rect rectangle = total.Value;
            float scale = Mathf.Clamp(Mathf.Min(available.width / Mathf.Max(1, rectangle.width),
                available.height / Mathf.Max(1, rectangle.height)), view.minScale, Mathf.Min(1, view.maxScale));
            view.UpdateViewTransform(available.center - rectangle.center * scale, Vector3.one * scale);
        }

        bool pendingSettings;

        static bool HiddenPanel(VisualElement content) =>
            content?.GetFirstAncestorOfType<TabView>()?.userData is ShaderGraphPanelLayoutNode { collapsed: true } ||
            content?.GetFirstAncestorOfType<ShaderGraphFloatingPanel>()?.style.display.value == DisplayStyle.None;

        static bool HiddenTab(VisualElement content) => HiddenPanel(content) ||
            content?.GetFirstAncestorOfType<Tab>() is Tab tab && tab.GetFirstAncestorOfType<TabView>()?.activeTab != tab;

        void RefreshSettingsPanel(bool deferHidden = false)
        {
            if (settingsPanel == null) return;
            shaderSettings = null;
            fullscreenRequirements = null;
            settingsPanel.Clear();
            pendingSettings = deferHidden && HiddenTab(settingsPanel);
            if (pendingSettings) return;
            var settings = WhimShaderURP.BuildSettings(Graph, OnSettingsChanged, OnCustomPassChanged, settingsSections);
            shaderSettings = settings as WhimShaderSettings;
            if (settings is ScrollView) fullscreenRequirements = settings.Q<WhimFullscreenRequirements>();
            settingsPanel.Add(settings);
            if (settings is ScrollView) settings.Add(nodeSettings.GraphSettings);
        }

        void RefreshReplacedGraph(bool refreshInputs = true)
        {
            WhimShaderStages.Prepare(Graph);
            RefreshSettingsPanel(deferHidden: !refreshInputs);
            if (refreshInputs) parameterPanel?.Refresh();
            nodePalette?.Invalidate();
            InvalidateSource(0);
        }

        // A saved UI change, a preview uniform and a shader definition have different costs.
        bool localEdit, forceGraphRefresh;
        void OnParameterEdit(UnityEditor.ShaderGraph.Internal.AbstractShaderProperty property)
        {
            localEdit = graphObject.isDirty = true;
            if (property != null)
            {
                shaderSettings?.RefreshBindings(property.referenceName);
                previewService?.ParameterChanged(property);
                InvalidateSource();
            }
            nextUpdate = 0;
        }

        void OnCustomPassChanged()
        {
            shaderSettings?.RefreshImports();
            if (nodeSettings != null) nodeSettings.StagesDirty = true;
            // Render states and tags belong to the final shader. Port edits already
            // notify their downstream nodes through the normal topology callbacks.
            previewService?.RefreshPasses();
            graphObject.isDirty = true;
            nextUpdate = 0;
        }

        void OnSettingsChanged()
        {
            forceGraphRefresh = true;
            nextUpdate = 0;
            nodePalette?.Invalidate();
            Graph.ValidateGraph();
            graphObject.isDirty = true;
            foreach (var node in Graph.GetNodes<AbstractMaterialNode>()) node.Dirty(ModificationScope.Graph);
        }

        void OnUndoRedo()
        {
            // Process each topology record even if several Undo commands run
            // before the next frame. The view and preview work stays batched.
            if (graphObject != null && !graphObject.wasUndoRedoPerformed && topologyHistory != null && topologyHistory.Pending)
                topologyHistory.Restore(Graph, false);
            restoreUniforms = uniformHistory.Count != 0;
            nextUpdate = nextEdit = 0;
        }

        void FlushHistory()
        {
            if (graphObject == null || !(graphObject.wasUndoRedoPerformed || restoreUniforms ||
                topologyHistory != null && topologyHistory.Pending || moveHistory != null && moveHistory.Pending)) return;
            nextUpdate = nextEdit = 0;
            Update();
        }

        void SaveWorkspace()
        {
            if (!validationWindow) EditorPrefs.SetString("WhimShader.Workspace", JsonUtility.ToJson(layout));
        }

        readonly HashSet<IEdge> removedWires = new();

        // Only filter pending view notifications. Graph contents and Undo stay intact.
        void CoalesceGraphNotifications()
        {
            // Two replacements before one Update can create and remove a node in
            // the same batch. SG 17.7 destroys its preview before creating its view.
            // Distinguish instances so Undo can still restore nodes with reused ids.
            if (Graph.addedNodes is List<AbstractMaterialNode> added && added.Count > 0 &&
                Graph.removedNodes is List<AbstractMaterialNode> deleted && deleted.Count > 0)
            {
                HashSet<AbstractMaterialNode> transient = null;
                foreach (var node in added)
                    if (!ReferenceEquals(Graph.GetNodeFromId(node.objectId), node))
                        (transient ??= new HashSet<AbstractMaterialNode>()).Add(node);
                if (transient != null)
                {
                    added.RemoveAll(transient.Contains);
                    deleted.RemoveAll(transient.Contains);
                    if (Graph.removedEdges is List<IEdge> disconnected)
                        disconnected.RemoveAll(e => transient.Contains(e.outputSlot.node) || transient.Contains(e.inputSlot.node));
                }
            }

            // GraphEditorView indexes by endpoint equality and nulls both ports
            // on first removal. Send each removal once, retaining the last addition.
            if (Graph.removedEdges is not List<IEdge> removed || removed.Count < 2) return;
            int count = 0;
            for (int i = 0; i < removed.Count; ++i)
                if (removedWires.Add(removed[i])) removed[count++] = removed[i];
            removed.RemoveRange(count, removed.Count - count);
            removedWires.Clear();
        }

        bool PendingStructure(bool nodes, bool inputs, bool edges) =>
            nodes || inputs || edges || Graph.checkAutoAddRemoveBlocks ||
            Graph.movedContexts || Graph.addedGroups.Any() || Graph.removedGroups.Any() ||
            Graph.addedStickyNotes.Count != 0 || Graph.removedNotes.Any() || Graph.parentGroupChanges.Any() ||
            Graph.addedCategories.Any() || Graph.removedCategories.Any() || Graph.movedCategories.Any();

        void Update()
        {
            if (editor == null || Graph == null || rebuilding || validationGuard?.Stopped == true) return;
            paletteDragPreview?.Validate();
            // Respond immediately to the first edit. While a gesture continues, batch
            // intermediate values and wire deltas before invoking native Shader Graph.
            double now = EditorApplication.timeSinceStartup;
            bool wires = Graph.addedEdges.Any() || Graph.removedEdges.Any();
            bool edit = wires || previewService?.HasNodeChanges == true;
            if (!graphObject.wasUndoRedoPerformed && !forceGraphRefresh)
            {
                if (!edit && now < nextUpdate) return;
                if (edit && now < nextEdit)
                {
                    var change = (previewService?.EditVersion ?? 0, Graph.addedEdges.Count(), Graph.removedEdges.Count());
                    if (held != change)
                    {
                        held = change;
                        Repaint();
                        return;
                    }
                    // No new input since the previous tick. Flush the trailing value now.
                }
            }
            held = null;
            long started = measureUpdate == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
            historyTiming?.Start();
            bool undo = graphObject.wasUndoRedoPerformed;
            // Promoting the nearest surviving row can move its wire to the active
            // socket. Include this delta in the same reconciliation, before ClearChanges.
            if (!undo && (Graph.removedEdges.Any() || Graph.addedNodes.Any())) CompactReroutes();
            CoalesceGraphNotifications();
            if (!undo && moveHistory != null && moveHistory.Pending)
            {
                moveHistory.Restore(Graph, editor.graphView);
                graphObject.isDirty = localEdit = true;
            }
            if (undo)
            {
                previewService?.BeginHistoryRestore();
                historyTiming?.Previews();
                // Flush pending structural work only. ReplaceWith queues the actual
                // removals/additions for the single native reconciliation below.
                if (PendingStructure(Graph.addedNodes.Any() || Graph.removedNodes.Any(),
                    Graph.addedInputs.Any() || Graph.removedInputs.Any() || Graph.movedInputs.Any(), wires))
                    editor.HandleGraphChanges(true);
                Graph.ClearChanges();
                historyTiming?.GraphView();
                graphObject.HandleUndoRedo();
                if (validationGuard?.Stopped == true) return;
                historyTiming?.Model();
                CoalesceGraphNotifications();
                editor.inspectorView.RefreshInspectables();
                RefreshReplacedGraph(refreshInputs: false);
                historyTiming?.Panels();
            }
            if (topologyHistory != null && topologyHistory.Pending)
            {
                topologyHistory.Restore(Graph, undo);
                CoalesceGraphNotifications();
                historyTiming?.Model();
            }
            if (restoreUniforms)
            {
                restoreUniforms = false;
                // A single Undo group can include both a property edit and a
                // graph replacement. Always resolve the property on the new model.
                foreach (var entry in uniformHistory)
                    if (entry != null) entry.Restore(Graph, parameterPanel);
            }
            bool inputs = Graph.addedInputs.Any() || Graph.removedInputs.Any() || Graph.movedInputs.Any();
            bool nodes = Graph.addedNodes.Any() || Graph.removedNodes.Any();
            bool edges = Graph.addedEdges.Any() || Graph.removedEdges.Any();
            bool documentDirty = graphObject.isDirty || undo;
            bool local = (localEdit || previewService?.HasPresentationChanges == true) &&
                !forceGraphRefresh && !inputs && !undo;
            if (documentDirty)
            {
                hasUnsavedChanges = true;
                graphObject.isDirty = false;
                // Wires and node edits invalidate their own downstream set. Catch changes
                // without a node callback (e.g. a change to the active target).
                if (!undo && (forceGraphRefresh || (inputs && !nodes) ||
                    !(local || nodes || edges || previewService?.HasNodeChanges == true)))
                    previewService?.InvalidateFinal();
            }
            if (nodes || edges || inputs || (documentDirty && !local) || previewService?.HasNodeChanges == true)
                InvalidateSource();
            bool valueEdit = previewService?.ValuesOnly == true && !forceGraphRefresh && !edges;
            bool informationChanged = forceGraphRefresh || previewService?.HasCodeChanges == true;
            localEdit = forceGraphRefresh = false;
            bool structure = undo || PendingStructure(nodes, inputs, edges);
            if (structure) nodeSettings.StagesDirty = true;
            bool reconcile = structure || messages.nodeMessagesChanged || editor.inspectorView.doesInspectorNeedUpdate;
            // Uniform edits already reach our own MPB via the model callbacks. While
            // dragging, batch graph view work. Never delay topology.
            bool draining = deferredValues && !edit && !documentDirty && previewService?.NextDelay == 0;
            if ((valueEdit || draining) && !reconcile && now < nextNativeData)
                deferredValues = true;
            else if (documentDirty || reconcile || previewService?.HasNodeChanges == true || deferredValues)
            {
                if (!undo) foreach (var added in Graph.addedNodes) WhimShaderStages.Prepare(added);
                bool changedMessages = messages.nodeMessagesChanged;
                editor.HandleGraphChanges(undo);
                if (stageColors && structure) RefreshStageColors();
                if (undo || Graph.addedNodes.Concat(Graph.removedNodes).Any(n => n is BlockNode))
                    BindOutputMenus();
                if (pendingReroute != null) SelectNewReroute();
                if (changedMessages || nodes || undo) graphDiagnosticsDirty = true;
                if (undo && moveHistory != null)
                {
                    if (moveHistory.Pending) moveHistory.Restore(Graph, editor.graphView);
                    moveHistory.Capture(Graph);
                }
                historyTiming?.GraphView();
                if (undo || Graph.addedStickyNotes.Count != 0 || Graph.removedNotes.Any()) RefreshNotes();
                deferredValues = false;
                nextNativeData = valueEdit ? EditorApplication.timeSinceStartup + NativeSyncInterval : 0;
                if (undo) parameterPanel?.Restore();
                else if (inputs) { nodePalette?.Invalidate(); parameterPanel?.Refresh(); }
                if (nodes || undo || Graph.addedNodes.Any() || Graph.removedNodes.Any())
                {
                    // New metadata views are hidden by their presentation binding.
                    if (!undo && !inputs && (Graph.addedNodes.Any(n => n is PropertyNode) || Graph.removedNodes.Any(n => n is PropertyNode)))
                        parameterPanel?.RefreshNodeHoverBindings();
                    if (Graph.addedNodes.Concat(Graph.removedNodes).Any(n => n is BlockNode))
                        nodePalette?.Invalidate();
                }
            }
            else
            {
                // Native HandleGraphChanges builds a lookup over every graph element. There is
                // nothing to reconcile, but compilation, animation and selection still need ticks.
                editor.inspectorView.HandleGraphChanges();
            }
            if (pendingSettings && !HiddenTab(settingsPanel)) RefreshSettingsPanel();
            if (inputs || informationChanged) shaderSettings?.RefreshBindings();
            if (structure || informationChanged || inputs) fullscreenRequirements?.Refresh();
            if (previewService?.InterpolatorEdited == true) nodePalette?.Invalidate();
            if (!HiddenTab(nodePalette)) nodePalette?.RefreshIfNeeded();
            historyTiming?.Panels();
            UpdatePreviews();
            if (HiddenPanel(nodeSettings)) nodeSettings.StagesDirty |= informationChanged;
            else nodeSettings.Sync(informationChanged);
            historyTiming?.Previews();
            Graph.ClearChanges();
            UpdateCodePanel();
            nextUpdate = now + (previewService?.NextDelay ?? .05);
            if (edit) nextEdit = EditorApplication.timeSinceStartup + (wires ? WireInterval : ValueInterval);
            if (previewService?.WakeSoon == true) Repaint();
            measureUpdate?.Invoke(System.Diagnostics.Stopwatch.GetTimestamp() - started);
        }

        void HideMetadataNodes()
        {
            foreach (var view in editor.graphView.graphElements)
                if (view.userData is WhimShaderParameterLayoutNode or WhimShaderNodePresentationMetadata)
                    view.style.display = DisplayStyle.None;
        }

        void Compile()
        {
            try
            {
                FlushHistory();
                GenerateSource();
                SaveGraphCore();
            }
            catch (Exception error) { ShowFailure(error); }
        }

        internal static bool ValidImport(string path, bool subGraph) => ValidImport(path, subGraph, out _);

        static bool ValidImport(string path, bool subGraph, out ShaderMessage[] results)
        {
            results = Array.Empty<ShaderMessage>();
            if (subGraph) return AssetDatabase.LoadAssetAtPath<SubGraphAsset>(path) is { isValid: true };
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(path);
            if (shader != null) results = ShaderUtil.GetShaderMessages(shader);
            return shader != null && shader.isSupported && WhimShaderMaterialMetadata.Find(shader) is { generationFailed: false } &&
                !ShaderUtil.ShaderHasError(shader) &&
                !results.Any(m => m.severity == UnityEditor.Rendering.ShaderCompilerMessageSeverity.Error);
        }

        void ShowFailure(Exception error)
        {
            ShowCodeFailure(error);
            ShowNotification(new GUIContent(error.Message));
            if (error is not IOException) Debug.LogException(error);
        }

        public override void SaveChanges() { SaveGraphCore(); base.SaveChanges(); }
        public override void DiscardChanges() { LoadGraph(); CreateGUI(); base.DiscardChanges(); }

        void SaveGraph()
        {
            try { SaveGraphCore(); }
            catch (Exception error) { ShowFailure(error); }
        }

        internal void SaveGraphCore()
        {
            FlushHistory();
            if (Graph == null || string.IsNullOrEmpty(assetPath)) throw new IOException("No open graph.");
            OnProjectChange();
            document.Save(assetPath, MultiJson.Serialize(Graph));
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
            graphObject.isDirty = false; hasUnsavedChanges = false;
            ReadImportDiagnostics();
        }

        void SaveAs()
        {
            FlushHistory();
            string extension = Graph.isSubGraph ? "shadersubgraph" : "whimshader";
            string path = EditorUtility.SaveFilePanelInProject("Save Graph As", Path.GetFileNameWithoutExtension(assetPath), extension, "Choose a graph file.");
            if (string.IsNullOrEmpty(path)) return;
            if (string.Equals(path, AuthoringPath, StringComparison.OrdinalIgnoreCase)) { SaveGraph(); return; }
            if (Resources.FindObjectsOfTypeAll<WhimShaderWindow>().Any(w => w.AuthoringPath == path))
            { ShowFailure(new IOException("The destination graph is open in another window.")); return; }
            WriteAtomic(path, MultiJson.Serialize(Graph)); AssetDatabase.ImportAsset(path); Open(path);
        }

        void ExportShader()
        {
            if (Graph.isSubGraph) return;
            string path = EditorUtility.SaveFilePanelInProject("Export ShaderLab", Path.GetFileNameWithoutExtension(assetPath), "shader", "Choose a ShaderLab file.");
            if (string.IsNullOrEmpty(path)) return;
            ExportShaderTo(path);
        }

        internal void ExportShaderTo(string path)
        {
            Graph.ValidateGraph();
            var generator = WhimShaderRerouteNode.Generate(Graph, Graph.outputNode, GenerationMode.ForReals,
                "WhimShader/" + Path.GetFileNameWithoutExtension(path), humanReadable: true);
            WriteAtomic(path, generator.generatedShader); AssetDatabase.ImportAsset(path);
            var shaderImporter = AssetImporter.GetAtPath(path) as ShaderImporter;
            var previous = WhimShaderMaterialMetadata.FindExport(path);
            var bindings = new List<WhimShaderMaterialMetadata.ExportedLut>();
            if (shaderImporter != null)
            {
                // Includes texture constants and promoted subgraph resources as well as
                // Texture2D/3D/array/cubemap properties, exactly as the native generator collected them.
                var textures = generator.allGeneratedShaders.First().assignedTextures
                    ?.GroupBy(t => t.name).ToDictionary(g => g.Key,
                        g => EditorUtility.EntityIdToObject(g.Last().textureId) as Texture) ?? new Dictionary<string, Texture>();
                foreach (var lut in WhimLutGraphProperties.ExportDefaults(Graph, Path.GetDirectoryName(path).Replace('\\', '/'),
                    previous != null && previous.exportShaderGuid == AssetDatabase.AssetPathToGUID(path) ? previous.exportedLuts : null, bindings))
                    textures[lut.PropertyName] = lut.Texture;
                shaderImporter.SetDefaultTextures(textures.Keys.ToArray(), textures.Values.ToArray());
                shaderImporter.SaveAndReimport();
            }
            WhimShaderMaterialMetadata.ExportMetadata(Graph, path, bindings);
        }

        void CreateMaterial()
        {
            if (Graph.isSubGraph) return;
            try { SaveGraphCore(); }
            catch (Exception error) { ShowFailure(error); return; }
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(assetPath);
            if (shader == null) throw new InvalidOperationException("The graph has no compiled shader.");
            string path = AssetDatabase.GenerateUniqueAssetPath(Path.ChangeExtension(assetPath, ".mat"));
            var material = new Material(shader);
            foreach (var target in Graph.activeTargets) target.ProcessPreviewMaterial(material);
            AssetDatabase.CreateAsset(material, path);
            Selection.activeObject = material;
        }

        internal static void WriteAtomic(string path, string contents, WhimShaderDocument document = null, bool createOnly = false)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, contents, new System.Text.UTF8Encoding(false));
                document?.Check(path);
                if (!createOnly && (document != null || File.Exists(path))) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
}
