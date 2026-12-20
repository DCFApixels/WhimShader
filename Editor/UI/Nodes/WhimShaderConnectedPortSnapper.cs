// Adapted from WhimTex ShaderGraphWindow.Interaction.cs.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.Experimental.GraphView;
using UnityEngine;
using UnityEngine.UIElements;
using GraphNodeView = UnityEditor.Experimental.GraphView.Node;

namespace DCFApixels.WhimShader
{
    internal sealed class WhimShaderConnectedPortSnapper : MouseManipulator
    {
        readonly MaterialGraphView canvas;
        readonly List<(Port moving, Port stationary)> connections = new();
        readonly List<GraphNodeView> stationaryNodes = new();

        internal WhimShaderConnectedPortSnapper(MaterialGraphView canvas) => this.canvas = canvas;

        private static bool IsFieldControl(VisualElement element)
        {
            for (; element != null && element is not GraphNodeView && element is not GraphView; element = element.parent)
                if (element.ClassListContains("unity-base-field") || element is Button) return true;
            return false;
        }

        private const float DistancePixels = 4;
        private readonly Dictionary<GraphNodeView, Vector2> starts = new Dictionary<GraphNodeView, Vector2>();
        private GraphNodeView anchor;
        private Vector2 startMouse;

        protected override void RegisterCallbacksOnTarget()
        {
            target.RegisterCallback<MouseDownEvent>(Begin, TrickleDown.TrickleDown);
            target.RegisterCallback<MouseMoveEvent>(Move);
            target.RegisterCallback<MouseUpEvent>(End);
            target.RegisterCallback<MouseCaptureOutEvent>(Cancel);
        }
        protected override void UnregisterCallbacksFromTarget()
        {
            target.UnregisterCallback<MouseDownEvent>(Begin, TrickleDown.TrickleDown);
            target.UnregisterCallback<MouseMoveEvent>(Move);
            target.UnregisterCallback<MouseUpEvent>(End);
            target.UnregisterCallback<MouseCaptureOutEvent>(Cancel);
            Clear();
        }
        internal void Clear() { anchor = null; starts.Clear(); connections.Clear(); stationaryNodes.Clear(); }
        private void End(MouseUpEvent e) { if (e.button == 0) Clear(); }
        private void Cancel(MouseCaptureOutEvent e) => Clear();

        private void Begin(MouseDownEvent e)
        {
            Clear();
            if (e.button != 0 || e.clickCount != 1 || IsFieldControl(e.target as VisualElement)) return;
            var element = e.target as VisualElement;
            if (element is Port || element?.GetFirstAncestorOfType<Port>() != null) return;
            BeginDrag(element as GraphNodeView ?? element?.GetFirstAncestorOfType<GraphNodeView>(),
                e.mousePosition, e.actionKey || e.shiftKey);
        }

        internal void BeginDrag(GraphNodeView nodeView, Vector2 mouse, bool additive)
        {
            Clear();
            anchor = nodeView;
            if (anchor is not IShaderNodeView shader || shader.node is BlockNode || (anchor.capabilities & Capabilities.Movable) == 0) { anchor = null; return; }
            if (canvas.selection.Contains(anchor) || additive)
                foreach (var selected in canvas.selection)
                    if (selected is GraphNodeView node && node is IShaderNodeView selectedView && selectedView.node is not BlockNode && (node.capabilities & Capabilities.Movable) != 0)
                        starts[node] = node.GetPosition().position;
            starts[anchor] = anchor.GetPosition().position;
            startMouse = canvas.contentViewContainer.WorldToLocal(mouse);
            // Capture the cut around the selection once, rather than querying
            // every port or wire for each drag event.
            foreach (var edge in canvas.edges)
            {
                if (edge.output?.node == null || edge.input?.node == null) continue;
                bool fromMoves = starts.ContainsKey(edge.output.node), toMoves = starts.ContainsKey(edge.input.node);
                if (fromMoves != toMoves) connections.Add(fromMoves ? (edge.output, edge.input) : (edge.input, edge.output));
            }
            if (connections.Count != 0)
                foreach (var node in canvas.nodes)
                    if (!starts.ContainsKey(node) && node.visible && node.resolvedStyle.display != DisplayStyle.None)
                        stationaryNodes.Add(node);
        }

        private void Move(MouseMoveEvent e)
        {
            if (anchor == null || anchor.panel == null || !canvas.HasMouseCapture() || (e.pressedButtons & 1) == 0 ||
                !EditorPrefs.GetBool("GraphSnapping", true)) return;
            Snap(e.mousePosition, e.shiftKey);
        }

        internal void Snap(Vector2 mouse, bool shift)
        {
            if (shift || anchor == null || connections.Count == 0) return;
            float scale = Mathf.Abs(canvas.contentViewContainer.worldTransform.m11);
            if (scale < .0001f) return;
            var proposed = CurrentRect(anchor);
            Vector2 raw = starts[anchor] + canvas.contentViewContainer.WorldToLocal(mouse) - startMouse;
            // Native rectangle snapping runs first. Only refine a free vertical axis.
            if (Mathf.Abs(proposed.y - raw.y) * scale > .5f || RectAligned(proposed, scale)) return;

            float best = DistancePixels / scale, adjustment = 0;
            foreach (var (moving, stationary) in connections)
            {
                if (moving.panel == null || stationary.panel == null || moving.node == null || stationary.node == null ||
                    !moving.visible || !stationary.visible || moving.worldBound.height <= 0 || stationary.worldBound.height <= 0) continue;
                float delta = PortY(stationary) - PortY(moving);
                if (Mathf.Abs(delta) > best) continue;
                best = Mathf.Abs(delta); adjustment = delta;
            }
            if (adjustment == 0) return;
            foreach (var item in starts)
            {
                if (item.Key.panel == null) continue;
                var position = CurrentRect(item.Key); position.y += adjustment;
                item.Key.SetPosition(position);
            }
        }

        internal bool RectAligned(Rect proposed, float scale)
        {
            foreach (var node in stationaryNodes)
            {
                if (node.panel == null) continue;
                var other = node.GetPosition();
                for (int a = 0; a < 3; a++) for (int b = 0; b < 3; b++)
                    if (Mathf.Abs((proposed.y + proposed.height * a * .5f) - (other.y + other.height * b * .5f)) * scale < .25f) return true;
            }
            return false;
        }
        internal float PortY(Port port)
        {
            var connector = port.Q("connector") ?? port;
            return canvas.contentViewContainer.WorldToLocal(connector.worldBound.center).y +
                CurrentRect(port.node).y - port.node.GetPosition().y;
        }
        internal static Rect CurrentRect(GraphElement node)
        {
            var rect = node.GetPosition();
            // SetPosition updates inline coordinates before UI Toolkit's next layout pass.
            rect.position = new Vector2(node.style.left.value.value, node.style.top.value.value);
            return rect;
        }
    }
}
