using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    internal enum WhimPreviewStage { Fragment, Vertex, Geometry }

    // Window-local. IDs survive graph replacement, references only live until the next refresh.
    internal readonly struct WhimPassPreview
    {
        internal const string Combined = "*";
        internal readonly WhimCustomPass solo;
        internal readonly bool combined;
        internal readonly WhimPreviewStage stage;
        internal bool Inspecting => stage != WhimPreviewStage.Fragment;
        internal string Id => combined ? Combined : solo?.id;

        internal WhimPassPreview(List<WhimCustomPass> passes, string id, WhimPreviewStage stage = WhimPreviewStage.Fragment)
        {
            this.stage = stage;
            combined = passes is { Count: > 0 } && id == Combined;
            solo = combined || id == null ? null : passes?.Find(p => p.id == id);
        }
    }

    internal sealed partial class WhimShaderPreviewService
    {
        internal Action<WhimCustomPass> CustomPassAdded { set => presentation.CustomPassAdded = value; }
        WhimPassPreview passPreview;
        List<WhimCustomPass> customPasses;
        readonly HashSet<SlotReference> activePassInputs = new();
        readonly HashSet<AbstractMaterialNode> passPath = new();
        readonly List<VisualElement> marked = new();
        bool marksDirty, marksVisible;
        internal const string InactivePass = "whimshader-pass-inactive";
        internal const string ActivePass = "whimshader-pass-active";

        internal void RefreshPasses()
        {
            customPasses = WhimCustomPass.Target(graph)?.customPasses;
            SelectPreviewPass(passPreview.Id);
        }

        void SelectPreviewPass(string id)
        {
            passPreview = new WhimPassPreview(customPasses, id, passPreview.stage);
            finalPanel.SetPasses(customPasses, passPreview);
            dirtyDependencies.Add(final);
            final.Invalidate(true);
            marksDirty = true;
            NextDelay = 0;
        }

        WhimShaderPassSwitchNode.Generation PreviewGeneration(Entry entry)
        {
            if (entry.isFinal && (passPreview.Id != null || passPreview.Inspecting))
                return new WhimShaderPassSwitchNode.Generation(passSwitches, WhimCustomPass.Target(graph), passPreview);
            return passSwitches.Count == 0 ? null : new WhimShaderPassSwitchNode.Generation(passSwitches, nodePreview: !entry.isFinal);
        }

        internal void PreviewPassChanged(WhimShaderPassSwitchNode node)
        {
            foreach (var entry in entries.Values)
                if (entry.dependencies.Contains(node) || entry.node == node)
                {
                    dirtyDependencies.Add(entry);
                    entry.Invalidate(true);
                }
            NextDelay = 0;
        }

        // Traverse from the roots separately per pass. Walking every input of every
        // switch together would include impossible paths through nested switches.
        void BuildPassPaths(HashSet<AbstractMaterialNode> result)
        {
            marksDirty = true;
            activePassInputs.Clear();
            var roots = graph.vertexContext.blocks.Select(v => v.value)
                .Where(b => b != null && b.descriptor != UniversalBlockFields.VertexDescription.MotionVector)
                .Concat(graph.fragmentContext.blocks.Select(f => f.value)
                    .Where(b => b != null && WhimSurfaceSubTarget.FragmentBlocks.Contains(b.descriptor))).ToArray();
            using var inputs = passSwitches.Count == 0 ? null : new WhimShaderPassSwitchNode.Generation(passSwitches);
            if (passPreview.solo != null) Trace(passPreview.solo);
            else
            {
                Trace(1);
                if (passPreview.combined && inputs != null)
                    foreach (var pass in customPasses) Trace(pass);
            }
            passPath.Clear();

            void Trace(WhimShaderPassSwitchNode.Choice pass)
            {
                inputs?.Select(pass);
                passPath.Clear();
                passPath.UnionWith(roots);
                PreviewManager.PropagateNodes(passPath, PreviewManager.PropagationDirection.Upstream, passPath);
                result.UnionWith(passPath);
                foreach (var node in passSwitches)
                    if (passPath.Contains(node)) activePassInputs.Add(node.GetSlotReference(node.Selected(pass)));
            }
        }

        void UpdatePassMarks(bool structure)
        {
            bool show = customPasses is { Count: > 0 } && passSwitches.Count != 0 && editor.viewSettings.isPreviewVisible;
            if (!marksDirty && marksVisible == show && (!show || !structure)) return;
            ClearPassMarks();
            marksVisible = show;
            marksDirty = false;
            if (!show) return;

            var canvas = editor.graphView;
            foreach (var view in canvas.nodes)
            {
                if (view is not IShaderNodeView binding || binding.node is not { } model) continue;
                if (!final.dependencies.Contains(model))
                {
                    if (model is not BlockNode) Mark(view, false);
                    continue;
                }
                if (model is WhimShaderPassSwitchNode)
                    foreach (var port in view.inputContainer.Query<ShaderPort>().ToList())
                        if (port.slot != null) Mark(port, activePassInputs.Contains(port.slot.slotReference));
            }
            foreach (var edge in canvas.edges)
            {
                if (edge.userData is not IEdge wire) continue;
                var slot = wire.inputSlot;
                if (!final.dependencies.Contains(slot.node) || !final.dependencies.Contains(wire.outputSlot.node) ||
                    slot.node is WhimShaderRerouteNode sw && sw.Selected != slot.slotId ||
                    slot.node is UnityPBRNode pbr && !pbr.Uses(slot.slotId) ||
                    slot.node is WhimShaderPassSwitchNode && !activePassInputs.Contains(slot))
                    Mark(edge, false);
            }

            void Mark(VisualElement view, bool active)
            {
                view.AddToClassList(active ? ActivePass : InactivePass);
                marked.Add(view);
            }
        }

        void ClearPassMarks()
        {
            foreach (var view in marked)
            {
                view.RemoveFromClassList(ActivePass);
                view.RemoveFromClassList(InactivePass);
            }
            marked.Clear();
        }
    }
}
