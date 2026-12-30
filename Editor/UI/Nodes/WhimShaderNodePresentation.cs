// Visual hierarchy/port badges/preview chrome adapted from WhimTex ShaderGraphWindow.Nodes.cs,
// Branches.cs, Connections.cs and Preview.cs. Copyright (c) 2026 Mikhail.
// MIT; see ../Workspace/LICENSE.WhimTex.md. Native model/views remain owned by GraphEditorView.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.UIElements;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEngine.UIElements;
using Node = UnityEditor.Experimental.GraphView.Node;

namespace DCFApixels.WhimShader
{
    internal sealed class WhimShaderNodePreviewContext
    {
        internal AbstractMaterialNode Node { get; set; }
        internal Image NativeImage { get; set; }
        internal Image DisplayImage { get; set; }
        internal VisualElement Surface { get; set; }
        internal WhimShaderNodePreviewSettings Settings { get; set; }
        internal WhimShaderNodePreview View { get; set; }
        internal Action<string, string> Message { get; set; }
        internal void SetUpdating(bool value) => View?.SetUpdating(value);
        internal void SetMessage(string text, string detail = null) => Message?.Invoke(text, detail);
    }

    internal sealed partial class WhimShaderNodePresentation : IDisposable
    {
        const string Root = "Packages/com.dcfapixels.whimshader/Editor/UI/";
        readonly GraphEditorView editor;
        readonly MaterialGraphView graphView;
        readonly WhimShaderNodeBranches branches;
        readonly Action changed;
        readonly Dictionary<Node, Binding> bindings = new();
        readonly List<StyleSheet> addedSheets = new();
        readonly HashSet<Node> current = new();
        readonly List<Node> stale = new();
        readonly Dictionary<AbstractMaterialNode, Binding> byModel = new();
        internal readonly List<WhimShaderRerouteView> rerouteViews = new();
        HashSet<AbstractMaterialNode> pending = new(), processing = new();
        readonly bool addedGraphClass;
        bool disposed, refreshing, retryPorts;
        readonly HashSet<AbstractMaterialNode> additions = new();
        WhimShaderPortReplacement portReplacement;

        internal int BindingRefreshes { get; private set; }
        internal WhimCustomPass AutoPass { get; set; }
        internal void RefreshPass(WhimShaderPassSwitchNode node) => pending.Add(node);
        internal string PortReplacementFailure => portReplacement?.LastFailure;
        // Subscribe before SetEdgeConnectorListener if a custom popup retains a ShaderPort reference.
        internal event Action<ShaderPort, ShaderPort> PortReplaced;
        // Configure during CreateGUI before graph interaction, while no native search popup is open.
        internal void SetEdgeConnectorListener(IEdgeConnectorListener listener)
        {
            if (ReferenceEquals(portReplacement?.Listener, listener) && listener != null) return;
            portReplacement = new WhimShaderPortReplacement(listener)
            { PortReplaced = (previous, current) => PortReplaced?.Invoke(previous, current) };
            Refresh();
        }

        // Receives the PreviewManager-owned source Image. Render and call SetPreview(node, texture).
        // Called on native preview changes, settings changes and Refresh.
        // Without a renderer the existing native texture is displayed; controls still persist their state.
        internal Action<AbstractMaterialNode, Image, WhimShaderNodePreviewSettings> PresentPreview { get; set; }
        internal event Action<WhimShaderNodePreviewContext> PreviewCreated;
        internal event Action<WhimShaderNodePreviewContext> PreviewRemoved;
        internal Action<WhimCustomPass> CustomPassAdded;
        internal Action<AbstractMaterialNode> OpenPreviewSettings;

        readonly WhimShaderDiagnostics diagnostics;
        internal static WhimShaderNodePresentation Attach(GraphEditorView editor, Action changed = null,
            WhimShaderDiagnostics diagnostics = null) => new(editor, changed, diagnostics);
        internal static WhimShaderNodePresentation Apply(GraphEditorView editor, Action changed = null) => Attach(editor, changed);

        WhimShaderNodePresentation(GraphEditorView editor, Action changed, WhimShaderDiagnostics diagnostics = null)
        {
            this.diagnostics = diagnostics;
            this.editor = editor ?? throw new ArgumentNullException(nameof(editor));
            graphView = editor.graphView ?? throw new ArgumentException("Initialize GraphEditorView before attaching presentation.", nameof(editor));
            branches = new WhimShaderNodeBranches(graphView);
            this.changed = changed;
            addedGraphClass = !graphView.ClassListContains("whimshader-shader-graph");
            ApplyStyles(graphView, addedSheets);
            Refresh();
        }

        internal static void ApplyStyles(VisualElement host, List<StyleSheet> installed = null)
        {
            host.AddToClassList("whimshader-shader-graph");
            host.AddToClassList("whimshader-node-presentation");
            foreach (string file in new[]
            {
                "WhimShaderNodePresentation.uss", "WhimShaderPorts.uss", "WhimShaderPill.uss",
                "WhimShaderReroute.uss", "WhimShaderNodePreview.uss"
            })
            {
                var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(Root + "Nodes/" + file);
                if (sheet == null || host.styleSheets.Contains(sheet)) continue;
                host.styleSheets.Add(sheet);
                installed?.Add(sheet);
            }
        }

        internal void Refresh()
        {
            if (disposed || refreshing) return;
            using var timing = WhimShaderPerformance.MeasurePanel(graphView, true);
            refreshing = true;
            try
            {
                portReplacement?.BeginRefresh(graphView);
                retryPorts = portReplacement?.DragInProgress == true;
                pending.Clear(); current.Clear(); stale.Clear(); byModel.Clear();
                foreach (var view in graphView.nodes)
                    if (view is IShaderNodeView { node: not null }) current.Add(view);
                foreach (var pair in bindings)
                    if (!current.Contains(pair.Key) || !ReferenceEquals(pair.Value.Model, ((IShaderNodeView)pair.Key).node))
                        stale.Add(pair.Key);
                foreach (var view in stale) { bindings[view].Dispose(); bindings.Remove(view); }
                stale.Clear();
                foreach (var view in current)
                {
                    if (!bindings.TryGetValue(view, out var binding)) bindings.Add(view, binding = new Binding(this, view));
                    byModel[binding.Model] = binding;
                    binding.Refresh();
                }
                current.Clear();
                branches.Refresh();
            }
            finally { refreshing = false; }
        }

        // As in WhimTex ShaderGraphWindow.Reconcile, keep bindings and preview
        // surfaces by identity. Unity supplies the structural delta and owns the
        // views. A restored object can have the same id as the one it replaces.
        void ReconcileNodes(GraphData graph)
        {
            foreach (var model in graph.removedNodes)
            {
                pending.Remove(model);
                if (!byModel.Remove(model, out var binding)) continue;
                branches.Forget(model);
                bindings.Remove(binding.View);
                binding.Dispose();
            }
            foreach (var model in graph.addedNodes)
                if (!byModel.ContainsKey(model)) additions.Add(model);
            if (additions.Count == 0) return;

            // One lookup pass for the whole paste, never one query per item.
            foreach (var view in graphView.nodes)
            {
                if (view is not IShaderNodeView { node: { } model } || !additions.Remove(model)) continue;
                var binding = new Binding(this, view);
                bindings.Add(view, binding);
                byModel.Add(model, binding);
                branches.Track(model, view);
                pending.Add(model);
                if (additions.Count == 0) break;
            }
            additions.Clear();
        }

        // Run after native views have consumed the same change lists, before Graph.ClearChanges.
        internal void ApplyChanges(GraphData graph)
        {
            if (disposed || refreshing) return;
            bool structural = graph.addedNodes.Any() || graph.removedNodes.Any();
            if (retryPorts && !structural)
            {
                portReplacement.BeginRefresh(graphView);
                if (!portReplacement.DragInProgress) Refresh();
                return;
            }
            if (structural) ReconcileNodes(graph);
            foreach (var edge in graph.addedEdges) Endpoints(edge);
            foreach (var edge in graph.removedEdges) Endpoints(edge);
            if (pending.Count == 0)
            {
                if (graph.removedEdges.Any()) branches.RefreshConnections();
                return;
            }
            using var timing = WhimShaderPerformance.MeasurePanel(graphView, true);
            (pending, processing) = (processing, pending);
            try
            {
                portReplacement?.BeginRefresh(graphView);
                retryPorts = portReplacement?.DragInProgress == true;
                foreach (var node in processing)
                    if (node != null && byModel.TryGetValue(node, out var binding)) binding.Refresh();
                // Disconnected additions have no edges to re-index.
                if (!structural || graph.addedEdges.Any() || graph.removedEdges.Any())
                    branches.RefreshConnections();
            }
            finally { processing.Clear(); }

            void Endpoints(IEdge edge)
            {
                pending.Add(edge.inputSlot.node);
                pending.Add(edge.outputSlot.node);
            }
        }

        internal void RefreshPorts(AbstractMaterialNode node) => pending.Add(node);

        internal WhimShaderNodePreviewSettings GetPreviewSettings(AbstractMaterialNode node) => WhimShaderNodePresentationMetadata.Read(node);
        internal void SetPreviewSettings(AbstractMaterialNode node, WhimShaderNodePreviewSettings settings)
        {
            WhimShaderNodePresentationMetadata.Write(node, settings);
            changed?.Invoke();
            if (byModel.TryGetValue(node, out var binding)) binding.RefreshPreview();
        }

        internal IEnumerable<WhimShaderNodePreviewContext> Previews => bindings.Values.Select(binding => binding.Preview).Where(context => context != null);

        // WhimTex ShaderGraphNodes.CanHaveNodePreview excludes Parameter/Split/Reroute and constants.
        // Native hasPreview supplies the corresponding eligibility for its larger node catalogue.
        // SG hides camera inputs because its stock preview has no scene. Our fullscreen
        // preview uses the same camera snapshot for these readers as for the final shader.
        internal static bool SupportsPreview(AbstractMaterialNode node) => node != null &&
            (node.hasPreview || (node is SceneDepthNode or SceneColorNode) && WhimFullscreen.Is(node.owner)) &&
            !WhimShaderPill.Supports(node) && node is not (BlockNode or SplitNode or WhimShaderParameterLayoutNode or WhimShaderNodePresentationMetadata) && PreviewSlots(node).Any();
        internal static IEnumerable<MaterialSlot> PreviewSlots(AbstractMaterialNode node) => node.GetOutputSlots<MaterialSlot>().Where(slot =>
            !slot.hidden && slot is not WhimGeometrySlot && slot.concreteValueType is ConcreteSlotValueType.Vector1 or ConcreteSlotValueType.Vector2 or ConcreteSlotValueType.Vector3 or ConcreteSlotValueType.Vector4);

        internal WhimShaderNodePreviewContext ContextFor(AbstractMaterialNode model) =>
            model != null && byModel.TryGetValue(model, out var binding) ? binding.Preview : null;

        internal bool TryGetPreviewImages(AbstractMaterialNode node, out Image nativeImage, out Image displayImage)
        {
            var preview = ContextFor(node);
            nativeImage = preview?.NativeImage; displayImage = preview?.DisplayImage;
            return preview != null;
        }

        internal void SetPreview(AbstractMaterialNode node, Texture texture)
        {
            if (!TryGetPreviewImages(node, out _, out var target)) return;
            target.image = texture; target.tintColor = texture == null ? Color.clear : Color.white;
            ContextFor(node)?.View?.RefreshTint();
            target.MarkDirtyRepaint();
        }

        void OnPreviewCreated(WhimShaderNodePreviewContext preview) => PreviewCreated?.Invoke(preview);
        void OnPreviewRemoved(WhimShaderNodePreviewContext preview) => PreviewRemoved?.Invoke(preview);

        public void Dispose()
        {
            if (disposed) return;
            disposed = true; pending.Clear(); processing.Clear(); byModel.Clear();
            foreach (var binding in bindings.Values) binding.Dispose();
            bindings.Clear();
            branches.Dispose();
            foreach (var sheet in addedSheets) graphView.styleSheets.Remove(sheet);
            graphView.RemoveFromClassList("whimshader-node-presentation");
            if (addedGraphClass) graphView.RemoveFromClassList("whimshader-shader-graph");
        }

        // Records only presentation changes, so disposal never destroys native views or controls.
        internal sealed class Changes
        {
            readonly List<Action> undo = new();
            readonly HashSet<VisualElement> moved = new();
            internal void Record(Action action) => undo.Add(action);
            internal void Class(VisualElement element, string value)
            {
                if (element == null || element.ClassListContains(value)) return;
                element.AddToClassList(value); Record(() => element.RemoveFromClassList(value));
            }
            internal void RemoveClass(VisualElement element, string value)
            {
                if (!element.ClassListContains(value)) return;
                element.RemoveFromClassList(value); Record(() => element.AddToClassList(value));
            }
            internal void Name(VisualElement element, string value)
            {
                string old = element.name; element.name = value; Record(() => element.name = old);
            }
            internal void Move(VisualElement element, VisualElement parent, int index = -1)
            {
                if (element == null || element.parent == parent) return;
                if (moved.Add(element))
                {
                    var original = element.parent; int position = original?.IndexOf(element) ?? 0;
                    Record(() => { if (original == null) element.RemoveFromHierarchy(); else original.Insert(Math.Min(position, original.childCount), element); });
                }
                if (index < 0) parent.Add(element); else parent.Insert(Math.Min(index, parent.childCount), element);
            }
            internal void Restore() { for (int i = undo.Count - 1; i >= 0; --i) undo[i](); undo.Clear(); }
        }

        // Apply exactly the same frame to a live GraphView node and its palette preview.
        internal static void BindFrame(Node view, AbstractMaterialNode model, Changes changes)
        {
            if (model is not BlockNode) changes.Class(view, "whimshader-shader-graph-node");
            if (WhimShaderPill.Supports(model)) WhimShaderPill.Bind(view, changes);
            var container = view.mainContainer;
            var overflow = container.style.overflow;
            container.style.overflow = StyleKeyword.Null;
            changes.Record(() => container.style.overflow = overflow);
            var border = view.Q("selection-border");
            if (border == null) return;
            var parent = border.parent;
            int index = parent.IndexOf(border);
            if (index == 0) return;
            border.SendToBack();
            changes.Record(() => parent.Insert(Math.Min(index, parent.childCount), border));
        }

        sealed class Binding : IDisposable
        {
            readonly WhimShaderNodePresentation owner;
            readonly Node view;
            internal Node View => view;
            readonly MaterialNodeView material;
            readonly Changes changes = new();
            readonly Dictionary<ShaderPort, PortBinding> ports = new();
            readonly bool metadata, block, redirect;
            VisualElement nativeSurface;
            Image nativeImage, displayImage;
            WhimShaderNodePreview previewView;
            WhimShaderNodeMessageBadge messageBadge;
            WhimShaderFunctionEditor functionEditor;
            WhimShaderRerouteView reroute;
            PreviewRenderData renderData;
            internal AbstractMaterialNode Model { get; }
            internal WhimShaderNodePreviewContext Preview { get; private set; }

            internal Binding(WhimShaderNodePresentation owner, Node view)
            {
                this.owner = owner; this.view = view; Model = ((IShaderNodeView)view).node;
                material = view as MaterialNodeView;
                metadata = Model is WhimShaderParameterLayoutNode or WhimShaderNodePresentationMetadata;
                block = Model is BlockNode; redirect = view is RedirectNodeView;
                if (metadata) { changes.Class(view, "whimshader-presentation-hidden"); return; }
                if (redirect)
                {
                    // WhimTex RerouteView starts with a plain GraphView Node. The general node
                    // class moves ports onto the border and lets its children paint outside.
                    changes.Class(view, "whimshader-shader-graph-reroute");
                    RemoveSkin("Styles/RedirectNode");
                }
                else BindFrame(view, Model, changes);
                if (material != null && !block)
                {
                    // Inherit the same GraphView Node styling used by WhimTex; discard only the native
                    // MaterialNodeView skin (200px floating preview, thick title strip, zero-size extension).
                    RemoveSkin("Styles/MaterialNodeView");
                    foreach (string name in new[] { "controls", "dropdowns" })
                    {
                        var container = view.Q(name);
                        if (container == null) continue;
                        changes.Move(container, view.extensionContainer);
                        changes.Class(container, "whimshader-node-options");
                        changes.Class(container.Q("divider"), "whimshader-presentation-hidden");
                        foreach (var field in container.Query<VisualElement>(className: BaseField<float>.ussClassName).ToList())
                            changes.Class(field, "whimshader-shader-graph-node-field");
                    }
                    changes.Class(view.Q("previewFiller"), "whimshader-presentation-hidden");
                    view.RefreshExpandedState();
                }
                if (Model is WhimShaderCustomFunctionNode function)
                {
                    functionEditor = new WhimShaderFunctionEditor(function, view, owner.changed, owner.diagnostics);
                    view.extensionContainer.Add(functionEditor);
                    view.RefreshExpandedState();
                }
                if (Model is WhimShaderPassSwitchNode passSwitch)
                {
                    var button = WhimShaderWindow.PassButton(passSwitch, owner.changed, p => owner.CustomPassAdded?.Invoke(p));
                    view.extensionContainer.Add(button);
                    changes.Record(button.RemoveFromHierarchy);
                    view.RefreshExpandedState();
                }
                if (Model is WhimShaderRerouteNode selector)
                {
                    reroute = new WhimShaderRerouteView(view, selector);
                    owner.rerouteViews.Add(reroute);
                }
                Model.RegisterCallback(OnModified);
            }

            void RemoveSkin(string path)
            {
                var skin = Resources.Load<StyleSheet>(path);
                if (skin == null || !view.styleSheets.Contains(skin)) return;
                view.styleSheets.Remove(skin);
                changes.Record(() => view.styleSheets.Add(skin));
            }

            void OnModified(AbstractMaterialNode node, ModificationScope scope)
            {
                if (node is PropertyNode && scope == ModificationScope.Node) return;
                if (scope != ModificationScope.Layout || functionEditor != null || node is WhimShaderPassSwitchNode)
                    owner.pending.Add(node);
            }

            internal void Refresh()
            {
                owner.BindingRefreshes++;
                functionEditor?.Refresh();
                if (metadata) return;
                owner.portReplacement?.Apply((IShaderNodeView)view, old =>
                {
                    if (!ports.TryGetValue(old, out var previous)) return;
                    previous.Dispose(); ports.Remove(old);
                });
                var current = view.Query<ShaderPort>().ToList();
                foreach (var port in ports.Keys.Where(port => !current.Contains(port)).ToList())
                { ports[port].Dispose(); ports.Remove(port); }
                var choice = WhimShaderBranchChoice.Read(Model, owner.AutoPass);
                foreach (var port in current)
                {
                    if (!owner.retryPorts) WhimShaderEdge.Bind(owner.graphView, port);
                    if (!ports.TryGetValue(port, out var binding)) ports.Add(port, binding = new PortBinding(owner.branches, port, redirect));
                    binding.Refresh(choice);
                }
                reroute?.Refresh();
                // Native PreviewManager remains the texture source. Its container may be absent on
                // initial collapse; the copied WhimTex UI must not depend on that hierarchy existing.
                var currentSurface = view.Q("previewContainer");
                if (currentSurface != null && currentSurface != nativeSurface)
                {
                    nativeSurface = currentSurface; nativeImage = nativeSurface.Q<Image>("preview");
                    changes.Class(nativeSurface, "whimshader-presentation-hidden");
                    if (Preview != null) Preview.NativeImage = nativeImage;
                }
                RefreshPreview();
            }

            internal void RefreshPreview()
            {
                bool supported = SupportsPreview(Model) && !redirect;
                if (supported && previewView == null) BuildPreview();
                if (previewView == null) return;
                previewView.style.display = supported ? DisplayStyle.Flex : DisplayStyle.None;
                bool expanded = supported && Model.previewExpanded;
                view.EnableInClassList("whimshader-shader-graph-node--preview", expanded);
                previewView.SetExpanded(expanded);
                previewView.SetState(owner.GetPreviewSettings(Model), PreviewSlots(Model));
                Render();
            }

            void BuildPreview()
            {
                previewView = new WhimShaderNodePreview(ChangeExpanded, value => owner.SetPreviewSettings(Model, value),
                    () => owner.OpenPreviewSettings?.Invoke(Model)) { userData = Model.objectId };
                view.extensionContainer.Add(previewView); changes.Record(previewView.RemoveFromHierarchy);
                view.RefreshExpandedState();
                displayImage = previewView.Image;
                Preview = new WhimShaderNodePreviewContext
                {
                    Node = Model, NativeImage = nativeImage, DisplayImage = displayImage, Surface = previewView.Surface,
                    Settings = owner.GetPreviewSettings(Model), View = previewView, Message = SetMessage
                };
                renderData = owner.editor.previewManager.GetPreviewRenderData(Model);
                if (renderData != null) renderData.onPreviewChanged += Render;
                owner.OnPreviewCreated(Preview);
            }

            void ChangeExpanded(bool value)
            {
                if (Model.owner?.owner == null || Model.previewExpanded == value) return;
                Model.owner.owner.RegisterCompleteObjectUndo("Toggle Node Preview");
                Model.previewExpanded = value; Model.owner.owner.isDirty = true;
                owner.changed?.Invoke(); RefreshPreview();
            }

            void SetMessage(string text, string detail)
            {
                bool error = !string.IsNullOrEmpty(text);
                view.EnableInClassList("whimshader-shader-graph-node--error", error);
                if (!error) { messageBadge?.RemoveFromHierarchy(); messageBadge = null; return; }
                if (messageBadge == null) { messageBadge = new WhimShaderNodeMessageBadge(); view.hierarchy.Add(messageBadge); }
                messageBadge.SetMessage(string.IsNullOrEmpty(detail) ? text : text + "\n\n" + detail, HelpBoxMessageType.Error);
            }

            void Render()
            {
                if (Preview == null || Model.owner == null) return;
                Preview.Settings = owner.GetPreviewSettings(Model);
                if (owner.PresentPreview != null) owner.PresentPreview(Model, nativeImage, Preview.Settings);
                else
                {
                    displayImage.image = nativeImage != null ? nativeImage.image : renderData?.texture;
                    displayImage.tintColor = nativeImage != null ? nativeImage.tintColor : Color.white;
                    displayImage.MarkDirtyRepaint();
                }
            }

            public void Dispose()
            {
                if (!metadata) Model.UnregisterCallback(OnModified);
                if (renderData != null) renderData.onPreviewChanged -= Render;
                if (Preview != null) owner.OnPreviewRemoved(Preview);
                previewView?.Dispose(); messageBadge?.RemoveFromHierarchy();
                functionEditor?.Dispose();
                if (reroute != null)
                {
                    owner.rerouteViews.Remove(reroute);
                    reroute.Dispose();
                }
                if (Preview != null) { Preview.View = null; Preview.Message = null; }
                view.RemoveFromClassList("whimshader-shader-graph-node--error");
                foreach (var port in ports.Values) port.Dispose(); ports.Clear();
                view.RemoveFromClassList("whimshader-shader-graph-node--preview");
                // Removed native views have already been disposed; don't reinsert their old controls.
                if (((IShaderNodeView)view).node != null) changes.Restore();
            }
        }

        internal sealed class PortBinding : IDisposable
        {
            readonly ShaderPort port;
            readonly Changes changes = new();
            readonly VisualElement connector, labelArea;
            readonly Label label, badge;
            VisualElement marker;
            string choiceHint;
            readonly WhimShaderNodeBranches.PortBranchLabel branch;
            readonly bool redirect;
            PortInputView input;
            VisualElement valueFields, stub;
            bool hovered;
            readonly Color originalColor;
            WhimShaderHueDrag.HueLabelDrag hue;

            internal PortBinding(WhimShaderNodeBranches branches, ShaderPort port, bool redirect)
            {
                this.port = port; this.redirect = redirect; originalColor = port.portColor;
                changes.Class(port, "whimshader-shader-graph-port");
                label = port.Q<Label>("type"); connector = port.Q("connector");
                if (label != null && !redirect)
                {
                    labelArea = new VisualElement { name = "port-label", pickingMode = PickingMode.Ignore };
                    labelArea.AddToClassList("whimshader-shader-graph-port-label");
                    port.Insert(port.IndexOf(label), labelArea); changes.Record(labelArea.RemoveFromHierarchy);
                    changes.Move(label, labelArea);
                    badge = new Label { name = "port-metadata", pickingMode = PickingMode.Ignore, enableRichText = false };
                    badge.AddToClassList("whimshader-shader-graph-port-metadata"); labelArea.Add(badge);
                    // The property title sits inside ShaderPort. Ignoring it lets the edge connector capture the press.
                    if (WhimShaderPill.Supports(port.slot?.owner) || port.slot?.owner is BlockNode { isCustomBlock: true })
                    {
                        if (port.slot.owner is BlockNode)
                            labelArea.tooltip = "Drag onto the canvas to create a reader.";
                        else if (port.slot.owner is CustomInterpolatorNode)
                            labelArea.tooltip = "Double-click to show the interpolator in Vertex.";
                        var picking = label.pickingMode;
                        label.pickingMode = PickingMode.Ignore;
                        labelArea.pickingMode = PickingMode.Position;
                        labelArea.RegisterCallback<MouseDownEvent>(PressProperty);
                        changes.Record(() => labelArea.UnregisterCallback<MouseDownEvent>(PressProperty));
                        changes.Record(() => label.pickingMode = picking);
                    }
                    else if (branches != null) branch = new WhimShaderNodeBranches.PortBranchLabel(branches, port, label, labelArea);
                }
                else if (label != null) changes.Class(label, "whimshader-presentation-hidden");
                port.RegisterCallback<PointerEnterEvent>(Enter); port.RegisterCallback<PointerMoveEvent>(Move);
                port.RegisterCallback<PointerLeaveEvent>(Leave);
                if (connector != null) connector.generateVisualContent += DrawHover;
            }

            internal void Refresh() => Refresh(WhimShaderBranchChoice.Read(port.slot?.owner));

            internal void Refresh(WhimShaderBranchChoice choice)
            {
                if (port.slot == null) return;
                if (port.slot.owner is WhimLightingNode)
                {
                    var row = port.direction == Direction.Input ? port.parent : port;
                    row.EnableInClassList("whimshader-presentation-hidden", !WhimLightingNode.ShowPort(port.slot));
                    bool unused = port.slot.owner is UnityPBRNode pbr && !pbr.Uses(port.slot.id);
                    row.EnableInClassList("whimshader-parked-input", unused);
                }
                branch?.Refresh();
                var type = port.slot.concreteValueType;
                bool boolean = type is ConcreteSlotValueType.Boolean or ConcreteSlotValueType.PropertyConnectionState;
                bool geometry = port.slot is WhimGeometrySlot;
                bool numeric = !geometry && type is ConcreteSlotValueType.Vector1 or ConcreteSlotValueType.Vector2 or ConcreteSlotValueType.Vector3 or ConcreteSlotValueType.Vector4;
                port.EnableInClassList("whimshader-shader-graph-port--boolean", boolean);
                port.EnableInClassList("whimshader-shader-graph-port--resource", !boolean && !numeric);
                port.portColor = geometry ? (Color)ShaderGraphCatalogIcon.GeometryColor : WhimShaderNodeDrawing.PortColor(type);
                if (choice.hint != null && !redirect && port.direction == Direction.Input && labelArea != null)
                {
                    if (choiceHint == null)
                    {
                        port.RegisterCallback<TooltipEvent>(Describe, TrickleDown.TrickleDown);
                        changes.Record(() => port.UnregisterCallback<TooltipEvent>(Describe, TrickleDown.TrickleDown));
                    }
                    choiceHint = choice.Description(port.slot.owner) + "\n" + choice.hint;
                    if (port.slot.id != choice.predicate)
                    {
                        if (marker == null)
                        {
                            marker = WhimShaderBranchChoice.Marker("branch-choice");
                            labelArea.Insert(0, marker);
                        }
                        WhimShaderBranchChoice.Paint(marker, choice.input == port.slot.id, port.portColor);
                        labelArea.EnableInClassList("whimshader-choice-alternative",
                            choice.input.HasValue && choice.input != port.slot.id);
                    }
                }
                if (label != null && !redirect)
                {
                    label.text = port.slot.owner is CustomInterpolatorNode reader ? reader.customBlockNodeName : port.slot.RawDisplayName() +
                        (port.slot.owner is UnityPBRNode lighting && !lighting.Uses(port.slot.id) ? " (off)" : "");
                    badge.text = geometry ? "geo" : port.slot is ColorRGBMaterialSlot or ColorRGBAMaterialSlot || port.slot.owner is ColorNode ||
                        port.slot.owner is PropertyNode property && property.property is ColorShaderProperty ? "col" : WhimShaderNodeDrawing.PortTypeLabel(type);
                }
                connector?.MarkDirtyRepaint();
                if (port.direction != Direction.Input || redirect) return;
                // Keep native parent -> PortInputView + ShaderPort contract exactly intact.
                changes.Class(port.parent, "whimshader-shader-graph-port-row");
                var current = port.parent.Q<PortInputView>();
                if (current != input)
                {
                    input = current;
                    valueFields = input?.Q("container");
                    stub?.RemoveFromHierarchy();
                    stub = null;
                    if (input != null)
                    {
                        changes.Class(input, "whimshader-shader-graph-port-value");
                        changes.Class(valueFields, "whimshader-shader-graph-value-fields");
                        changes.Class(input.Q("slot"), "whimshader-presentation-hidden");
                        foreach (var edge in input.Query<EdgeControl>().ToList()) changes.Class(edge, "whimshader-presentation-hidden");
                    }
                }
                if (branch != null && input != null && port.slot is ColorRGBMaterialSlot or ColorRGBAMaterialSlot)
                {
                    var field = input.Q<ColorField>();
                    if (hue?.Field != field)
                    {
                        hue?.Dispose();
                        hue = WhimShaderHueDrag.Bind(field, labelArea, () => port.slot != null && !port.connected && !port.slot.isConnected);
                    }
                }
                // Native PortInputView hides #container when InstantiateControl returns null.
                // The stub is its sibling, so it cannot inherit that visibility.
                if (valueFields != null && valueFields.style.visibility.value != Visibility.Hidden)
                {
                    if (stub == null)
                    {
                        stub = new VisualElement { pickingMode = PickingMode.Ignore };
                        stub.AddToClassList("whimshader-shader-graph-value-stub");
                    }
                    if (stub.parent == null) input.Insert(0, stub);
                    var tint = port.portColor;
                    tint.a = .45f;
                    stub.style.backgroundColor = tint;
                }
                else stub?.RemoveFromHierarchy();
                if (input != null)
                {
                    var components = input.Query<VisualElement>("dummy").ToList();
                    for (int i = 1; i < components.Count; ++i) changes.Class(components[i], "whimshader-value-component-following");
                }
            }

            void PressProperty(MouseDownEvent evt)
            {
                if (evt.button == 0 && port.node != null)
                    WhimShaderNodeBranches.ForwardNodePress(port.node, evt);
            }
            bool OverConnector(Vector2 point) => port.ContainsPoint(port.WorldToLocal(point)) &&
                !(port.slot?.owner is PropertyNode or CustomInterpolatorNode or BlockNode { isCustomBlock: true } && labelArea != null && labelArea.worldBound.Contains(point));
            void Enter(PointerEnterEvent evt) { hovered = OverConnector(evt.position); connector?.MarkDirtyRepaint(); }
            void Move(PointerMoveEvent evt) { hovered = OverConnector(evt.position); connector?.MarkDirtyRepaint(); }
            void Leave(PointerLeaveEvent evt) { hovered = false; connector?.MarkDirtyRepaint(); }
            void DrawHover(MeshGenerationContext context) { if (hovered && port.connected) WhimShaderNodeDrawing.DrawConnectorHover(context); }
            void Describe(TooltipEvent e)
            {
                e.tooltip = choiceHint;
                e.rect = port.worldBound;
                e.StopPropagation();
            }

            public void Dispose()
            {
                stub?.RemoveFromHierarchy();
                hue?.Dispose();
                branch?.Dispose();
                port.UnregisterCallback<PointerEnterEvent>(Enter); port.UnregisterCallback<PointerMoveEvent>(Move); port.UnregisterCallback<PointerLeaveEvent>(Leave);
                if (connector != null) connector.generateVisualContent -= DrawHover;
                if (port.slot?.owner is WhimLightingNode)
                {
                    var row = port.direction == Direction.Input ? port.parent : port;
                    row?.RemoveFromClassList("whimshader-presentation-hidden");
                    row?.RemoveFromClassList("whimshader-parked-input");
                }
                port.RemoveFromClassList("whimshader-shader-graph-port--boolean"); port.RemoveFromClassList("whimshader-shader-graph-port--resource");
                if (port.slot != null) { port.portColor = originalColor; if (label != null) label.text = port.slot.displayName; }
                changes.Restore();
            }
        }
    }
}
