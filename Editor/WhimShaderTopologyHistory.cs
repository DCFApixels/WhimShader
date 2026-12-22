// Based on WhimTex ShaderGraphWindow.Reconcile.cs. Keep nodes and edges
// with the same stable ids, update the rest via Shader Graph's own GraphData.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Serialization;
using UnityEngine;
using UnityEditor.Experimental.GraphView;
using UnityEngine.UIElements;
using EdgeView = UnityEditor.Experimental.GraphView.Edge;

namespace DCFApixels.WhimShader
{
    // Unity snapshots this target only for wire edits and ordinary node deletion.
    // Store the topology independently of presentation and parameter history.
    internal sealed class WhimShaderTopologyHistory : ScriptableObject
    {
        [Serializable]
        struct Link : IEquatable<Link>
        {
            public string source, target;
            public int output, input;
            public Link(IEdge e)
            {
                source = e.outputSlot.node.objectId;
                output = e.outputSlot.slotId;
                target = e.inputSlot.node.objectId;
                input = e.inputSlot.slotId;
            }

            public bool Equals(Link other) => source == other.source && output == other.output &&
                target == other.target && input == other.input;
            public override int GetHashCode() => HashCode.Combine(source, output, target, input);
        }

        [Serializable]
        sealed class Selection : JsonObject
        {
            public List<JsonData<AbstractMaterialNode>> nodes = new();
        }

        [SerializeField] List<Link> links = new();
        // Keep just the last deletion's ids. Later wire records must retain
        // them for Redo, but never accumulate tombstones for an entire session.
        [SerializeField] List<string> deleted = new();
        [SerializeField] int deletionRevision;
        [SerializeField] string removed;
        [SerializeField] int revision;
        [NonSerialized] int applied;
        [NonSerialized] int appliedDeletion;
        internal bool Pending => revision != applied;
        void OnEnable() { applied = revision; appliedDeletion = deletionRevision; }

        void Capture(GraphData graph)
        {
            links.Clear();
            foreach (var edge in graph.edges) links.Add(new Link(edge));
        }

        internal void Record(GraphData graph, string label, Action change, AbstractMaterialNode[] deleting)
        {
            Capture(graph);
            removed = null;
            if (deleting.Length != 0)
            {
                var selection = new Selection();
                foreach (var node in deleting) selection.nodes.Add(node);
                removed = MultiJson.Serialize(selection);
            }
            Undo.RegisterCompleteObjectUndo(this, label);
            removed = null;
            change();
            if (deleting.Length != 0)
            {
                deleted.Clear();
                foreach (var node in deleting) deleted.Add(node.objectId);
                appliedDeletion = ++deletionRevision;
            }
            Capture(graph);
            applied = ++revision;
            graph.owner.isDirty = true;
        }

        internal void Restore(GraphData graph, bool mixed)
        {
            bool undo = revision < applied;
            bool deletion = deletionRevision != appliedDeletion;
            appliedDeletion = deletionRevision;
            applied = revision;
            // Unity has already restored the complete end state on a mixed Redo.
            if (mixed && !undo) return;
            var deleting = undo || !deletion ? Array.Empty<AbstractMaterialNode>() :
                deleted.Select(id => graph.GetNodeFromId(id)).Where(CanDelete).ToArray();
            if (undo && deletion && !string.IsNullOrEmpty(removed))
            {
                var selection = new Selection();
                MultiJson.Deserialize(selection, removed);
                foreach (var item in selection.nodes)
                {
                    var node = item.value;
                    if (graph.GetNodeFromId(node.objectId) != null) continue;
                    // MultiJson has no GraphData root in this small snapshot.
                    // Follow GraphData.OnAfterMultiDeserialize before AddNode
                    // calls ValidateGraph and walks every slot reference.
                    node.owner = graph;
                    node.UpdateNodeAfterDeserialization();
                    node.SetupSlots();
                    WhimShaderStages.Prepare(node);
                    graph.AddNode(node, usePreviewPref: false);
                }
            }
            var retained = new HashSet<Link>(links);
            var disconnected = new List<IEdge>();
            foreach (var edge in graph.edges)
            {
                if (retained.Remove(new Link(edge))) continue;
                disconnected.Add(edge);
            }
            if (deleting.Length != 0)
                graph.RemoveElements(deleting, disconnected.ToArray(), Array.Empty<GroupData>(), Array.Empty<StickyNoteData>());
            else if (disconnected.Count > 0) graph.RemoveEdges(disconnected.ToArray());
            foreach (var edge in links)
            {
                if (!retained.Contains(edge)) continue;
                var output = graph.GetNodeFromId(edge.source)?.FindOutputSlot<MaterialSlot>(edge.output);
                var input = graph.GetNodeFromId(edge.target)?.FindInputSlot<MaterialSlot>(edge.input);
                if (output != null && input != null)
                    graph.Connect(output.slotReference, input.slotReference);
            }
            graph.owner.isDirty = true;
        }

        // Only self-contained nodes. Groups, redirects, references to graph
        // inputs, custom interpolators and Sub Graphs need the native hooks.
        internal static bool CanDelete(AbstractMaterialNode node) =>
            node is (CodeFunctionNode or MultiplyNode or SplitNode or SwizzleNode or UVNode or
                GradientNoiseNode or NoiseNode or VoronoiNode) && node.group == null && node.canDeleteNode;
    }

    public sealed partial class WhimShaderWindow
    {
        [SerializeField] WhimShaderTopologyHistory topologyHistory;

        void EditTopology(string label, Action edit, params AbstractMaterialNode[] deleting)
        {
            if (topologyHistory == null)
            {
                topologyHistory = CreateInstance<WhimShaderTopologyHistory>();
                topologyHistory.hideFlags = HideFlags.HideAndDontSave;
            }
            topologyHistory.Record(Graph, label, edit, deleting);
            nextUpdate = 0;
        }

        void BindTopology()
        {
            var canvas = editor.graphView;
            var native = canvas.deleteSelection;
            canvas.deleteSelection = (name, ask) =>
            {
                if ((ask == GraphView.AskUser.AskUser && canvas.focusController?.focusedElement is UnityEditor.UIElements.ObjectField) ||
                    !TryDeleteSelection(name)) native(name, ask);
            };
            var changed = canvas.graphViewChanged;
            canvas.graphViewChanged = change =>
            {
                // GraphView disconnects a dragged edge before delivering its new
                // endpoint. Record both halves on the same Unity Undo target.
                if (change.elementsToRemove is { Count: > 0 } items && change.movedElements?.Count is not > 0 &&
                    change.edgesToCreate?.Count is not > 0 &&
                    items.TrueForAll(item => item is EdgeView { userData: IEdge }))
                {
                    var edges = items.Select(item => (IEdge)item.userData).ToArray();
                    var endpoints = items.Cast<EdgeView>().SelectMany(e => new[] { e.input?.node, e.output?.node })
                        .OfType<IShaderNodeView>().Distinct().ToArray();
                    if (edges.Any(e => e.inputSlot.node is WhimShaderRerouteNode))
                        EditGraphStructure("Remove Reroute Input", () => Graph.RemoveEdges(edges));
                    else EditTopology("Remove Elements", () => Graph.RemoveEdges(edges));
                    foreach (var endpoint in endpoints) endpoint.OnModified(ModificationScope.Topological);
                    return change;
                }
                return changed(change);
            };
        }

        bool LocalSelection()
        {
            var selection = editor.graphView.selection;
            return selection.Count != 0 && selection.All(s => s is EdgeView { userData: IEdge } ||
                s is IShaderNodeView view && (view.node is WhimShaderRerouteNode || WhimShaderTopologyHistory.CanDelete(view.node)));
        }

        void UseLocalDelete(DropdownMenu menu)
        {
            // Native MaterialGraphView's context action bypasses deleteSelection.
            if (!LocalSelection()) return;
            int index = menu.MenuItems().FindIndex(i => i is DropdownMenuAction { name: "Delete" });
            if (index < 0) return;
            menu.RemoveItemAt(index);
            menu.InsertAction(index, "Delete", _ =>
                editor.graphView.deleteSelection("Delete", GraphView.AskUser.DontAskUser));
        }

        bool TryDeleteSelection(string name)
        {
            if (!LocalSelection()) return false;
            var selection = editor.graphView.selection;
            var nodes = selection.OfType<IShaderNodeView>().Select(v => v.node).ToArray();
            var edges = selection.OfType<EdgeView>().Select(e => (IEdge)e.userData).ToArray();
            void Delete() => Graph.RemoveElements(nodes, edges, Array.Empty<GroupData>(), Array.Empty<StickyNoteData>());
            if (nodes.Any(n => n is WhimShaderRerouteNode) ||
                edges.Any(e => e.inputSlot.node is WhimShaderRerouteNode) ||
                nodes.Any(n => Graph.GetEdges(n).Any(e => e.inputSlot.node is WhimShaderRerouteNode)))
                EditGraphStructure(name, Delete);
            else EditTopology(name, Delete, nodes);
            return true;
        }

        void ReleaseTopology()
        {
            if (topologyHistory == null) return;
            Undo.ClearUndo(topologyHistory);
            DestroyImmediate(topologyHistory);
            topologyHistory = null;
        }
    }
}
