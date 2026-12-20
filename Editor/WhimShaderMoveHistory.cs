// Adapted from WhimTex ShaderGraphWindow.Annotations.cs and ShaderGraphWindow.Reconcile.cs.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.ShaderGraph;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    // A separate target for native Undo keeps GraphObject.HandleUndoRedo from
    // replacing every node, port and target on a pure move. The graph remains
    // the source of truth for serialization and every structural operation.
    internal sealed class WhimShaderMoveHistory : ScriptableObject
    {
        [Serializable]
        struct Position
        {
            public string id;
            public Vector2 point;
        }

        [SerializeField] List<Position> positions = new();
        [SerializeField] int revision;
        [NonSerialized] int applied;

        void OnEnable() => applied = revision;
        internal bool Pending => revision != applied;

        internal void Capture(GraphData graph)
        {
            positions.Clear();
            foreach (var node in graph.GetNodes<AbstractMaterialNode>())
                if (node is not BlockNode && node.group == null && WhimShaderArrangement.Visible(node))
                    positions.Add(new Position { id = node.objectId, point = node.drawState.position.position });
            applied = revision;
        }

        internal void Record(GraphData graph, GraphView canvas, List<GraphElement> moved)
        {
            Capture(graph);
            Undo.RegisterCompleteObjectUndo(this, "Move Elements");
            foreach (var view in moved)
            {
                var node = (AbstractMaterialNode)view.userData;
                var state = node.drawState;
                state.position = view.parent.ChangeCoordinatesTo(canvas.contentViewContainer, WhimShaderConnectedPortSnapper.CurrentRect(view));
                node.drawState = state;
            }
            revision++;
            Capture(graph);
        }

        internal void Restore(GraphData graph, GraphView canvas)
        {
            applied = revision;
            foreach (var item in positions)
            {
                var node = graph.GetNodeFromId(item.id);
                if (node == null || node.drawState.position.position.Equals(item.point)) continue;
                var state = node.drawState;
                var rect = state.position;
                rect.position = item.point;
                state.position = rect;
                node.drawState = state;
                if (canvas.GetElementByGuid(item.id) is GraphElement view && view.parent != null)
                {
                    var bounds = view.GetPosition();
                    bounds.position = canvas.contentViewContainer.ChangeCoordinatesTo(view.parent, item.point);
                    view.SetPosition(bounds);
                }
            }
        }
    }

    public sealed partial class WhimShaderWindow
    {
        [SerializeField] WhimShaderMoveHistory moveHistory;

        void ReleaseMoves()
        {
            if (moveHistory == null) return;
            Undo.ClearUndo(moveHistory);
            DestroyImmediate(moveHistory);
            moveHistory = null;
        }

        void BindMoves()
        {
            var canvas = editor.graphView;
            var native = canvas.graphViewChanged;
            canvas.graphViewChanged = change =>
            {
                // Context blocks, group moves and mixed gestures require native semantics.
                var moved = change.movedElements;
                if (moved == null || moved.Count == 0 || change.edgesToCreate?.Count > 0 ||
                    change.elementsToRemove?.Count > 0 || graphObject.wasUndoRedoPerformed ||
                    moveHistory != null && moveHistory.Pending ||
                    !moved.TrueForAll(view => view.parent != null && view.userData is AbstractMaterialNode node &&
                        node is not BlockNode && node.group == null && ReferenceEquals(node.owner, Graph)))
                    return native(change);
                if (moveHistory == null)
                {
                    moveHistory = CreateInstance<WhimShaderMoveHistory>();
                    moveHistory.hideFlags = HideFlags.HideAndDontSave;
                }
                moveHistory.Record(Graph, canvas, moved);
                graphObject.isDirty = localEdit = true;
                nextUpdate = 0;
                return change;
            };
        }
    }
}
