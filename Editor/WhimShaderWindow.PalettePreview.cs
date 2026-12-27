// Adapted from WhimTex ShaderGraphWindow.PalettePreview.cs.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using Node = UnityEditor.Experimental.GraphView.Node;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        private PaletteDragPreview paletteDragPreview;

        private sealed class PaletteDragPreview : IDisposable
        {
            readonly WhimShaderWindow window;
            readonly VisualElement root;
            NodePaletteDragData data;
            GraphData detachedGraph;
            VisualElement overlay;
            Node view;
            Vector2 pointer, anchor;

            internal PaletteDragPreview(WhimShaderWindow window)
            {
                this.window = window; root = window.rootVisualElement;
                root.RegisterCallback<DragUpdatedEvent>(Updated, TrickleDown.TrickleDown);
                root.RegisterCallback<DragPerformEvent>(Perform, TrickleDown.TrickleDown);
                root.RegisterCallback<DragExitedEvent>(Exited, TrickleDown.TrickleDown);
                root.RegisterCallback<DragLeaveEvent>(Leave, TrickleDown.TrickleDown);
                root.RegisterCallback<KeyDownEvent>(Key, TrickleDown.TrickleDown);
            }

            // Use the real slot controls and WhimShader port presentation without
            // MaterialNodeView.Initialize, which requires a registered SG preview.
            readonly List<Action> bindings = new();
            internal Node View => view;

            internal void Begin(NodePaletteDragData drag, Vector2 position)
            {
                Clear();
                data = drag;
                try
                {
                    if (drag.choice is not CatalogChoice choice || choice.entry.node is BlockNode) { Clear(); return; }
                    var model = CopyCatalogNode(window.catalogProvider, choice.entry.node);
                    WhimShaderStages.Prepare(model);
                    model.owner = detachedGraph ??= new GraphData { isSubGraph = drag.graph.isSubGraph };
                    if (model.GetSlots<MaterialSlot>().Any(s => s is DynamicValueMaterialSlot or DynamicMatrixMaterialSlot or DynamicVectorMaterialSlot))
                        model.Concretize();
                    if (overlay == null)
                    {
                        overlay = new VisualElement { name = "node-palette-drag-preview", usageHints = UsageHints.DynamicTransform };
                        overlay.AddToClassList("whimshader-shader-graph-drag-preview");
                        WhimShaderNodePresentation.ApplyStyles(overlay);
                    }
                    var listener = new CatalogEdgeListener(window);
                    if (model is PropertyNode or CustomInterpolatorNode)
                    {
                        // Match PropertyNodeView without subscribing a temporary view to the property.
                        var port = ShaderPort.Create(model.GetOutputSlots<MaterialSlot>().First(), listener);
                        bindings.Add(port.Dispose);
                        view = new TokenNode(null, port);
                        view.styleSheets.Add(Resources.Load<StyleSheet>("Styles/PropertyNodeView"));
                        view.AddToClassList("whimshader-shader-graph-parameter-node");
                        view.Q("icon")?.AddToClassList("whimshader-presentation-hidden");
                        view.Q("title-label")?.RemoveFromHierarchy();
                        Bind(port);
                    }
                    else
                    {
                        view = new Node { title = model.name };
                        view.AddToClassList("MaterialNode");
                        AddSlots(model, listener);
                    }
                    view.capabilities = 0;
                    view.style.position = Position.Relative;
                    overlay.Add(view);
                    view.AddToClassList("whimshader-shader-graph-node");
                    view.mainContainer.style.overflow = StyleKeyword.Null;
                    view.Q("selection-border")?.SendToBack();
                    if (model is WhimShaderCustomFunctionNode function)
                    {
                        var code = new WhimShaderFunctionEditor(function, view, null);
                        bindings.Add(code.Dispose); view.extensionContainer.Add(code);
                    }
                    if (WhimShaderNodePresentation.SupportsPreview(model))
                    {
                        bool expanded = model.UsePreviewPref ? ShaderGraphPreferences.newNodesPreview : model.previewExpanded;
                        var preview = new WhimShaderNodePreview(_ => { }, _ => { });
                        bindings.Add(preview.Dispose);
                        view.extensionContainer.Add(preview);
                        preview.SetExpanded(expanded);
                        preview.SetState(WhimShaderNodePresentationMetadata.Read(model), WhimShaderNodePresentation.PreviewSlots(model));
                        view.EnableInClassList("whimshader-shader-graph-node--preview", expanded);
                    }
                    if (model is not (PropertyNode or CustomInterpolatorNode)) { view.RefreshPorts(); view.RefreshExpandedState(); }
                    IgnoreInput(overlay);
                    view.RegisterCallback<GeometryChangedEvent>(Geometry);
                    root.Add(overlay);
                    IgnoreInput(overlay);
                    Move(position);
                }
                catch (Exception error)
                {
                    // A third-party slot can require a live graph. Keep the native
                    // drag usable even when that control cannot be drawn detached.
                    ReleaseView();
                    Debug.LogWarning("Cannot preview the dragged node. " + error);
                }
            }

            void AddSlots(AbstractMaterialNode model, CatalogEdgeListener listener)
            {
                foreach (var slot in model.GetSlots<MaterialSlot>())
                {
                    if (slot.hidden || !WhimLightingNode.ShowPort(slot)) continue;
                    if (slot.hideConnector)
                    {
                        var control = slot.InstantiateControl();
                        if (control == null) continue;
                        if (control is IDisposable disposable) bindings.Add(disposable.Dispose);
                        control.AddToClassList("whimshader-node-options");
                        view.extensionContainer.Add(control);
                        continue;
                    }
                    var port = ShaderPort.Create(slot, listener);
                    bindings.Add(port.Dispose);
                    if (slot.isOutputSlot) view.outputContainer.Add(port);
                    else
                    {
                        var row = new VisualElement { style = { flexDirection = FlexDirection.Row } };
                        var input = new PortInputView(slot) { style = { position = Position.Absolute } };
                        // EdgeControl expects a GraphView ancestor on attach. WhimShader
                        // already draws this input stub in PortBinding.
                        input.Q<EdgeControl>()?.RemoveFromHierarchy();
                        bindings.Add(input.Dispose);
                        row.Add(input); row.Add(port); view.inputContainer.Add(row);
                    }
                    Bind(port);
                }
            }

            void Bind(ShaderPort port)
            {
                var binding = new WhimShaderNodePresentation.PortBinding(null, port, false);
                bindings.Add(binding.Dispose);
                binding.Refresh();
            }

            void ReleaseView()
            {
                if (view != null) view.UnregisterCallback<GeometryChangedEvent>(Geometry);
                overlay?.RemoveFromHierarchy();
                for (int i = bindings.Count - 1; i >= 0; --i) bindings[i]();
                bindings.Clear();
                overlay?.Clear(); view = null; anchor = default;
            }

            static void IgnoreInput(VisualElement element)
            {
                element.pickingMode = PickingMode.Ignore; element.focusable = false; element.tooltip = string.Empty;
                for (int i = 0; i < element.hierarchy.childCount; i++) IgnoreInput(element.hierarchy[i]);
            }

            void Geometry(GeometryChangedEvent e)
            {
                if (view == null) return;
                IgnoreInput(overlay);
                // Grip the actual title center; no second copy of node/header metrics.
                var header = view.titleContainer;
                anchor = view is not TokenNode && header?.parent != null && header.layout.height > 0
                    ? header.ChangeCoordinatesTo(view, header.contentRect.center)
                    : view.contentRect.center;
                Move(pointer);
            }

            internal Vector2 DropPosition(Vector2 position)
            {
                var scale = window.editor.graphView.contentViewContainer.resolvedStyle.scale.value;
                return window.editor.graphView.contentViewContainer.WorldToLocal(position - Vector2.Scale(anchor, new Vector2(scale.x, scale.y)));
            }

            internal void Move(Vector2 position)
            {
                pointer = position;
                if (view == null) return;
                var scale = window.editor.graphView.contentViewContainer.resolvedStyle.scale.value;
                overlay.style.scale = new Scale(new Vector3(scale.x, scale.y, 1));
                var local = root.WorldToLocal(position) - Vector2.Scale(anchor, new Vector2(scale.x, scale.y));
                overlay.style.translate = new Translate(local.x, local.y);
                overlay.style.display = root.worldBound.Contains(position) ? DisplayStyle.Flex : DisplayStyle.None;
            }

            internal void Validate()
            {
                if (data != null && (window.editor?.graphView == null || !window.Editable ||
                    !ReferenceEquals(window.Graph, data.graph) || data.palette != window.nodePalette ||
                    !ReferenceEquals(DragAndDrop.GetGenericData(NodePaletteDragKey), data))) Clear();
            }

            void Updated(DragUpdatedEvent e)
            {
                Validate();
                if (data == null) return;
                if (!window.ReadNodePaletteDrag(out _)) { Clear(); return; }
                Move(e.mousePosition);
                DragAndDrop.visualMode = OverCanvas(e.mousePosition) ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            }

            bool OverCanvas(Vector2 position)
            {
                for (var picked = root.panel?.Pick(position); picked != null; picked = picked.parent)
                    if (picked == window.editor.graphView) return true;
                return false;
            }

            void Perform(DragPerformEvent e)
            {
                if (data == null || OverCanvas(e.mousePosition)) return;
                Clear(); e.StopPropagation();
            }
            void Exited(DragExitedEvent e) => Clear();
            void Leave(DragLeaveEvent e)
            {
                if (view != null && !root.worldBound.Contains(e.mousePosition)) overlay.style.display = DisplayStyle.None;
            }
            void Key(KeyDownEvent e) { if (e.keyCode == KeyCode.Escape) Clear(); }

            internal void Clear()
            {
                if (data != null && ReferenceEquals(DragAndDrop.GetGenericData(NodePaletteDragKey), data))
                    DragAndDrop.SetGenericData(NodePaletteDragKey, null);
                ReleaseView(); data = null;
            }

            public void Dispose()
            {
                Clear();
                root.UnregisterCallback<DragUpdatedEvent>(Updated, TrickleDown.TrickleDown);
                root.UnregisterCallback<DragPerformEvent>(Perform, TrickleDown.TrickleDown);
                root.UnregisterCallback<DragExitedEvent>(Exited, TrickleDown.TrickleDown);
                root.UnregisterCallback<DragLeaveEvent>(Leave, TrickleDown.TrickleDown);
                root.UnregisterCallback<KeyDownEvent>(Key, TrickleDown.TrickleDown);
            }
        }
    }
}
