// Reroute gestures adapted from WhimTex ShaderGraphWindow.Canvas.cs.
// Copyright (c) 2026 Mikhail. MIT. See UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Linq;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using UnityEngine.UIElements;
using EdgeView = UnityEditor.Experimental.GraphView.Edge;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        RedirectNodeData pendingReroute;

        static EdgeView WireAt(VisualElement target) =>
            target as EdgeView ?? target?.GetFirstAncestorOfType<EdgeView>();

        void OnWireMouseDown(MouseDownEvent evt)
        {
            if (evt.button != 0 || evt.clickCount != 2 ||
                WireAt(evt.target as VisualElement)?.userData is not IEdge edge) return;
            if (InsertReroute(edge, editor.graphView.contentViewContainer.WorldToLocal(evt.mousePosition)))
                evt.StopImmediatePropagation();
        }

        void RerouteMenu(ContextualMenuPopulateEvent evt, VisualElement target)
        {
            if (WireAt(target)?.userData is not IEdge edge) return;
            var menu = evt.menu;
            var index = menu.MenuItems().FindIndex(item => item is DropdownMenuAction action &&
                action.name.StartsWith("Add Redirect Node", StringComparison.Ordinal));
            if (index >= 0) menu.RemoveItemAt(index);
            if (!CanReroute(edge)) return;
            var position = editor.graphView.contentViewContainer.WorldToLocal(evt.mousePosition);
            menu.InsertAction(0, "Add Reroute", _ => InsertReroute(edge, position));
        }

        // SG does not define redirect slots for external data. An input-connection
        // test also needs the original property directly on its input.
        static bool CanReroute(IEdge edge) =>
            edge.inputSlot.slot is { concreteValueType: not (ConcreteSlotValueType.PropertyConnectionState or ConcreteSlotValueType.External) } &&
            edge.outputSlot.slot is { concreteValueType: not (ConcreteSlotValueType.PropertyConnectionState or ConcreteSlotValueType.External) };

        bool InsertReroute(IEdge edge, Vector2 point)
        {
            if (!Editable || !Graph.edges.Any(e => ReferenceEquals(e, edge)) || !CanReroute(edge)) return false;
            var group = edge.outputSlot.node.group;
            if (group != edge.inputSlot.node.group) group = null;
            // Let SG own the slot types, undo record and both connections. Its default
            // position assumes a 60px node. Our Reroute is 48 x 24 at graph scale.
            var node = RedirectNodeData.Create(Graph, edge.outputSlot.slot.concreteValueType, point,
                edge.inputSlot, edge.outputSlot, group);
            var draw = node.drawState;
            draw.position = new Rect(point - new Vector2(24, 12), Vector2.zero);
            node.drawState = draw;
            pendingReroute = node;
            nextUpdate = 0;
            return true;
        }

        void SelectNewReroute()
        {
            var canvas = editor.graphView;
            var view = canvas.GetNodeByGuid(pendingReroute.objectId);
            pendingReroute = null;
            if (view == null) return;
            canvas.ClearSelection();
            canvas.AddToSelection(view);
        }

        void RenameConversionCommands(DropdownMenu menu)
        {
            var actions = menu.MenuItems();
            for (int i = 0; i < actions.Count; i++)
            {
                if (actions[i] is not DropdownMenuAction command ||
                    command.name is not ("Convert To/Property" or "Convert To/Inline Node")) continue;
                bool toParameter = command.name == "Convert To/Property";
                var nodes = editor.graphView.selection.OfType<IShaderNodeView>().Select(v => v.node);
                // Native conversion processes every selected property, including custom LUTs.
                bool available = toParameter ? nodes.Any(n => n is IPropertyFromNode) :
                    nodes.Any(n => n is PropertyNode) && nodes.OfType<PropertyNode>().All(p =>
                        WhimShaderParametersPanel.CanConvertToValue(p.property));
                menu.RemoveItemAt(i);
                if (!available) { i--; continue; }
                menu.InsertAction(i, toParameter ? "Convert to Parameter" : "Convert to Value", _ => command.Execute());
            }
        }
    }
}
