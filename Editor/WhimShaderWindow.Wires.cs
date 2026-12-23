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
        WhimShaderRerouteNode pendingReroute;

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
            if (WhimVertexToFragmentNode.CanInsert(edge))
                menu.InsertAction(1, "Insert Vertex To Fragment", _ =>
                {
                    if (!Editable || !Graph.edges.Any(e => ReferenceEquals(e, edge)) ||
                        !WhimVertexToFragmentNode.CanInsert(edge)) return;
                    EditGraphStructure("Insert Vertex To Fragment", () => InsertVertexToFragment(Graph, edge, position));
                });
        }

        internal static WhimVertexToFragmentNode InsertVertexToFragment(GraphData graph, IEdge edge, Vector2 position)
        {
            var node = new WhimVertexToFragmentNode();
            if (edge.outputSlot.node.group == edge.inputSlot.node.group) node.group = edge.outputSlot.node.group;
            var draw = node.drawState;
            draw.position = new Rect(position, Vector2.zero);
            node.drawState = draw;
            graph.AddNode(node);
            if (graph.Connect(edge.outputSlot, node.GetSlotReference(WhimVertexToFragmentNode.Input)) != null &&
                graph.Connect(node.GetSlotReference(WhimVertexToFragmentNode.Output), edge.inputSlot) != null) return node;
            graph.RemoveNode(node);
            if (!graph.GetEdges(edge.inputSlot).Any()) graph.Connect(edge.outputSlot, edge.inputSlot);
            return null;
        }

        static bool CanReroute(IEdge edge) => WhimShaderRerouteNode.Supports(edge.inputSlot.slot) &&
            WhimShaderRerouteNode.Supports(edge.outputSlot.slot);

        bool InsertReroute(IEdge edge, Vector2 point)
        {
            if (!Editable || !Graph.edges.Any(e => ReferenceEquals(e, edge)) || !CanReroute(edge)) return false;
            var group = edge.outputSlot.node.group;
            if (group != edge.inputSlot.node.group) group = null;
            var node = WhimShaderRerouteNode.ForPort(edge.outputSlot.slot);
            node.group = group;
            var draw = node.drawState;
            draw.position = new Rect(point - new Vector2(24, 12), Vector2.zero);
            node.drawState = draw;
            graphObject.RegisterCompleteObjectUndo("Add Reroute");
            Graph.AddNode(node);
            Graph.Connect(edge.outputSlot, node.In.slotReference);
            Graph.Connect(node.Out.slotReference, edge.inputSlot);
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
