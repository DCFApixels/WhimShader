using System;
using System.Linq;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        WhimShaderRerouteView hoverRoute;
        WhimShaderRerouteView.Press reroutePress;
        ShaderPort rerouteDrag;
        Vector2? rerouteRelease;

        void BindReroute()
        {
            var canvas = editor.graphView;
            canvas.RegisterCallback<MouseDownEvent>(evt =>
            {
                EndRerouteDrag();
                if (evt.button != 0 || evt.target is not VisualElement target) return;
                if (target is WhimShaderRerouteView.Choice choice)
                {
                    if (!evt.actionKey && !evt.shiftKey && !evt.altKey)
                        reroutePress.Begin(choice, evt.mousePosition);
                    return;
                }
                var port = target as ShaderPort ?? target.GetFirstAncestorOfType<ShaderPort>();
                if (port?.direction == Direction.Output) BeginRerouteDrag(port);
            }, TrickleDown.TrickleDown);
            canvas.RegisterCallback<MouseMoveEvent>(evt => reroutePress.Move(evt.mousePosition), TrickleDown.TrickleDown);
            canvas.RegisterCallback<MouseUpEvent>(evt =>
            {
                if (evt.button != 0) return;
                var choice = reroutePress.Release(evt.mousePosition);
                if (choice?.panel != null && choice.worldBound.Contains(evt.mousePosition)) choice.Select();
            }, TrickleDown.TrickleDown);
            canvas.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (evt.keyCode == KeyCode.Escape) EndRerouteDrag();
            }, TrickleDown.TrickleDown);
            canvas.RegisterCallback<PointerCancelEvent>(_ => EndRerouteDrag(), TrickleDown.TrickleDown);
        }

        void BeginRerouteDrag(ShaderPort source)
        {
            if (previewService?.RerouteViews.Count is not > 0) return;
            rerouteDrag = source;
            // EdgeConnector captures the source port. During capture a move or release
            // can go directly to the port without travelling through the canvas.
            source.RegisterCallback<MouseMoveEvent>(MoveRerouteWire, TrickleDown.TrickleDown);
            source.RegisterCallback<MouseUpEvent>(ReleaseRerouteWire, TrickleDown.TrickleDown);
            source.RegisterCallback<MouseCaptureOutEvent>(LostRerouteCapture);
        }

        void MoveRerouteWire(MouseMoveEvent evt)
        {
            if (rerouteDrag?.edgeConnector?.edgeDragHelper?.edgeCandidate != null)
                PlaceReroutePort(evt.mousePosition);
        }

        void ReleaseRerouteWire(MouseUpEvent evt)
        {
            if (evt.button != 0) return;
            rerouteRelease = evt.mousePosition;
            ScheduleRerouteCleanup();
        }

        void LostRerouteCapture(MouseCaptureOutEvent evt) => ScheduleRerouteCleanup();

        void ScheduleRerouteCleanup()
        {
            // OnDrop runs during this event. A deferred cleanup also handles a short
            // click or cancellation, for which GraphView never calls the listener.
            var source = rerouteDrag;
            if (source == null) return;
            editor.graphView.schedule.Execute(() =>
            {
                if (source == rerouteDrag && !source.HasMouseCapture()) EndRerouteDrag();
            });
        }

        void EndRerouteDrag()
        {
            reroutePress = default;
            if (rerouteDrag != null)
            {
                rerouteDrag.UnregisterCallback<MouseMoveEvent>(MoveRerouteWire, TrickleDown.TrickleDown);
                rerouteDrag.UnregisterCallback<MouseUpEvent>(ReleaseRerouteWire, TrickleDown.TrickleDown);
                rerouteDrag.UnregisterCallback<MouseCaptureOutEvent>(LostRerouteCapture);
            }
            hoverRoute?.HideGap();
            hoverRoute = null;
            rerouteDrag = null;
            rerouteRelease = null;
        }

        WhimShaderRerouteView PlaceReroutePort(Vector2 point)
        {
            var source = rerouteDrag?.slot;
            var targets = previewService?.RerouteViews;
            WhimShaderRerouteView nearest = null;
            int index = -1;
            float best = float.PositiveInfinity;
            if (source != null && targets != null)
            {
                var hit = rootVisualElement.panel?.Pick(point);
                var top = hit as Node ?? hit?.GetFirstAncestorOfType<Node>();
                if (hit is not ShaderGraphFloatingPanel && hit?.GetFirstAncestorOfType<ShaderGraphFloatingPanel>() == null)
                {
                    foreach (var target in targets)
                    {
                        var view = target.view;
                        if (top != null && top != view || view.panel == null || !view.visible) continue;
                        var bounds = view.worldBound;
                        float distance = (point - Vector2.Max(bounds.min, Vector2.Min(point, bounds.max))).sqrMagnitude;
                        if (distance >= best || (target != hoverRoute && distance > bounds.width * bounds.width / 8f)) continue;
                        int slot = target.InsertionAt(view.inputContainer.WorldToLocal(point));
                        if (slot < 0 || !target.model.In.isConnected ||
                            (target != hoverRoute && !target.model.CanInsert(source))) continue;
                        nearest = target;
                        best = distance;
                        index = slot;
                        if (distance == 0) break;
                    }
                }
            }
            if (hoverRoute != nearest) hoverRoute?.HideGap();
            hoverRoute = nearest;
            hoverRoute?.ShowGap(index, rerouteDrag.portColor);
            return hoverRoute;
        }

        bool DropReroute(ShaderPort source, Vector2 position)
        {
            if (source != rerouteDrag || source?.slot?.isOutputSlot != true || source.slot.owner?.owner != Graph) return false;
            // Native snap can return an occupied input even over the insertion
            // marker. Resolve using the actual release position in both drop paths.
            var target = PlaceReroutePort(rerouteRelease ?? position);
            int index = target?.Insertion ?? -1;
            EndRerouteDrag();
            if (target == null) return false;
            if (index >= 0 && target.model.owner == Graph && target.model.CanInsert(source.slot))
                EditGraphStructure("Insert Reroute Input", () => target.InsertBranch(source.slot, index));
            return true;
        }

        void EditGraphStructure(string label, Action edit)
        {
            // Unlike a wire-only edit this can add/remove ports and change selection.
            graphObject.RegisterCompleteObjectUndo(label);
            edit();
            nextUpdate = 0;
        }

        void CompactReroutes()
        {
            foreach (var node in Graph.removedEdges.Select(e => e.inputSlot.node)
                .Concat(Graph.addedNodes).OfType<WhimShaderRerouteNode>().Distinct().ToArray())
                if (ReferenceEquals(Graph.GetNodeFromId(node.objectId), node)) node.Compact();
        }

        static bool Numeric(MaterialSlot slot) => slot is not WhimGeometrySlot && slot?.concreteValueType is ConcreteSlotValueType.Vector1
            or ConcreteSlotValueType.Vector2 or ConcreteSlotValueType.Vector3 or ConcreteSlotValueType.Vector4;

        void RerouteInputMenu(ContextualMenuPopulateEvent evt, VisualElement target)
        {
            var view = target as Node ?? target?.GetFirstAncestorOfType<Node>();
            if (Editable && view is IShaderNodeView { node: WhimShaderRerouteNode node } && node.Inputs.Count > 1)
                evt.menu.InsertAction(0, "Keep Selected Input", _ =>
                {
                    if (Graph.GetNodeFromId(node.objectId) == node) EditGraphStructure("Keep Selected Input", node.KeepSelected);
                });
        }
    }
}
