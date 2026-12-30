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
        // Combined composites several draws in the final panel. A node displays
        // one value, so both Combined and Forward resolve to the Forward input.
        internal WhimCustomPass AutoPass => passPreview.solo;
        internal Action AutoPassChanged;
        List<WhimCustomPass> customPasses;
        BranchUsage branches;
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
            var previous = AutoPass;
            passPreview = new WhimPassPreview(customPasses, id, passPreview.stage);
            previewModes.AutoPass = AutoPass;
            if (presentation != null) presentation.AutoPass = AutoPass;
            if (previous?.id != AutoPass?.id)
            {
                // Preserve compiled previews on pinned switches, shared inputs
                // and branches where the two passes resolve to the same socket.
                var changed = new HashSet<AbstractMaterialNode>();
                foreach (var node in passSwitches)
                {
                    if (node.Geometry || node.PreviewPass != WhimShaderPassSwitchNode.Auto) continue;
                    presentation.RefreshPass(node);
                    if (node.ResolvePreviewInput(previous) != node.ResolvePreviewInput(AutoPass))
                        changed.Add(node);
                }
                if (changed.Count != 0)
                    foreach (var entry in entries.Values)
                        if (changed.Contains(entry.node) || entry.dependencies.Overlaps(changed))
                        {
                            dirtyDependencies.Add(entry);
                            entry.Invalidate(true);
                        }
                AutoPassChanged?.Invoke();
            }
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
            return passSwitches.Count == 0 ? null : new WhimShaderPassSwitchNode.Generation(passSwitches,
                preview: passPreview, nodePreview: !entry.isFinal);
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
            }
        }

        // UI reachability follows the same blocks, interpolator links and input
        // selection as Information > Used in Passes. Preview dependencies can
        // include extra inputs needed for compilation, so keep them independent.
        sealed class BranchUsage
        {
            internal readonly HashSet<AbstractMaterialNode> any = new(), visible = new();
            internal readonly HashSet<SlotReference> inputs = new(), visibleInputs = new();
            readonly Dictionary<AbstractMaterialNode, WhimShaderWindow.Stages> stages = new();
            readonly HashSet<SlotReference> slots = new();

            internal void Collect(GraphData graph, WhimPassPreview preview)
            {
                any.Clear();
                visible.Clear();
                inputs.Clear();
                visibleInputs.Clear();
                var target = WhimCustomPass.Target(graph);
                if (target == null) return;
                foreach (var pass in WhimShaderPassSwitchNode.Choices(graph))
                {
                    if (!target.IncludesPass(pass)) continue;
                    WhimShaderWindow.StageUsage(graph, pass, slots, stages);
                    any.UnionWith(stages.Keys);
                    inputs.UnionWith(slots);
                    // Combined draws Forward and the custom passes, not e.g. ShadowCaster.
                    bool shown = preview.solo != null ? pass.custom == preview.solo :
                        pass.flag == 1 || (preview.combined && pass.custom != null);
                    if (!shown) continue;
                    visible.UnionWith(stages.Keys);
                    visibleInputs.UnionWith(slots);
                }
            }
        }

        void UpdatePassMarks(bool structure)
        {
            bool show = finalPanel.HighlightPassBranches && customPasses is { Count: > 0 } &&
                passSwitches.Count != 0 && editor.viewSettings.isPreviewVisible;
            if (!marksDirty && marksVisible == show && (!show || !structure)) return;
            ClearPassMarks();
            marksVisible = show;
            marksDirty = false;
            if (!show) { branches = null; return; }

            branches ??= new BranchUsage();
            branches.Collect(graph, passPreview);
            var canvas = editor.graphView;
            foreach (var view in canvas.nodes)
            {
                if (view is not IShaderNodeView { node: { } model } || model is BlockNode || !branches.any.Contains(model)) continue;
                if (!branches.visible.Contains(model)) Mark(view, false);
                else if (model is WhimShaderPassSwitchNode)
                    foreach (var port in view.inputContainer.Query<ShaderPort>().ToList())
                        if (port.slot != null && branches.inputs.Contains(port.slot.slotReference))
                            Mark(port, branches.visibleInputs.Contains(port.slot.slotReference));
            }
            foreach (var edge in canvas.edges)
                if (edge.userData is IEdge wire && branches.inputs.Contains(wire.inputSlot) &&
                    !branches.visibleInputs.Contains(wire.inputSlot))
                    Mark(edge, false);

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
