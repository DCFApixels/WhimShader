using System;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.Graphing.Util;
using UnityEditor.Rendering.Fullscreen.ShaderGraph;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    internal static class WhimFullscreen
    {
        internal static UniversalFullscreenSubTarget Target(GraphData graph) =>
            graph?.activeTargets.OfType<UniversalTarget>().FirstOrDefault()?.activeSubTarget as UniversalFullscreenSubTarget;

        internal static bool Is(GraphData graph) => Target(graph) != null;

        internal static void Prepare(GraphData graph)
        {
            // FullscreenData is stored on UniversalTarget. Unity reconnects
            // IRequiresData during Setup, which must precede reading settings.
            foreach (var target in graph.activeTargets.OfType<UniversalTarget>())
                if (target.activeSubTarget is UniversalFullscreenSubTarget { fullscreenData: null })
                {
                    var context = new TargetSetupContext();
                    target.Setup(ref context);
                }
        }

        internal static GraphData Create(bool withSource = true)
        {
            WhimShaderURP.RequireVersion();
            var target = new UniversalTarget();
            if (!target.TrySetActiveSubTarget(typeof(UniversalFullscreenSubTarget)))
                throw new InvalidOperationException("URP Fullscreen is unavailable.");
            var graph = new GraphData { messageManager = new MessageManager() };
            var owner = ScriptableObject.CreateInstance<GraphObject>();
            owner.hideFlags = HideFlags.HideAndDontSave;
            owner.graph = graph;
            try
            {
                graph.AddContexts();
                graph.fragmentContext.position = Vector2.zero;
                graph.InitializeOutputs(new Target[] { target }, new[]
                {
                    BlockFields.SurfaceDescription.BaseColor, BlockFields.SurfaceDescription.Alpha
                });
                if (withSource)
                {
                    var blit = new WhimBlitSourceNode();
                    var draw = blit.drawState;
                    draw.position = new Rect(-380, 0, 0, 0);
                    blit.drawState = draw;
                    graph.AddNode(blit, usePreviewPref: false);
                    void Connect(BlockFieldDescriptor field, int output)
                    {
                        var block = graph.fragmentContext.blocks.Select(b => b.value).Single(b => b.descriptor == field);
                        if (graph.Connect(blit.GetSlotReference(output), block.GetSlotReference(0)) == null)
                            throw new InvalidOperationException("Cannot initialize the fullscreen " + field.name + " block.");
                    }
                    Connect(BlockFields.SurfaceDescription.BaseColor, WhimBlitSourceNode.RGBA);
                    Connect(BlockFields.SurfaceDescription.Alpha, WhimBlitSourceNode.Alpha);
                }
                graph.ValidateGraph();
                return graph;
            }
            catch { Object.DestroyImmediate(owner); throw; }
        }

        static bool IsDepth(BlockFieldDescriptor d) => d == FullscreenBlocks.eyeDepth ||
            d == FullscreenBlocks.linear01Depth || d == FullscreenBlocks.rawDepth;

        // Reuse Unity's depth descriptors. Preserve the wire when changing its encoding
        // and park any edited depth block while depth testing/writing is disabled.
        internal static void Sync(GraphData graph)
        {
            var active = graph.GetActiveBlocksForAllActiveTargets();
            var depth = active.FirstOrDefault(IsDepth);
            if (depth != null)
            {
                var blocks = graph.fragmentContext.blocks.Select(b => b.value).Where(b => IsDepth(b.descriptor)).ToArray();
                var output = WhimSurfaceSubTarget.EnsureBlock(graph, depth);
                foreach (var old in blocks.Where(b => b != output))
                {
                    var input = old.FindInputSlot<MaterialSlot>(0);
                    var destination = output.FindInputSlot<MaterialSlot>(0);
                    if (destination.isConnected) continue;
                    destination.CopyValuesFrom(input);
                    var edge = graph.GetEdges(input.slotReference).FirstOrDefault();
                    if (edge != null && graph.Connect(edge.outputSlot, destination.slotReference) == null)
                        throw new InvalidOperationException("Cannot transfer fullscreen depth.");
                    graph.RemoveNode(old);
                }
            }
            graph.UpdateActiveBlocks(active);
        }

        internal static VisualElement Settings(GraphData graph, UniversalFullscreenSubTarget target,
            Action changed, Action<string> undo)
        {
            var panel = new ScrollView(ScrollViewMode.Vertical) { style = { flexGrow = 1, minHeight = 0 } };
            panel.AddToClassList("whimshader-urp-settings");
            panel.Add(new HelpBox("URP Full Screen Pass Renderer Feature · Pass 0 (DrawProcedural)", HelpBoxMessageType.Info));
            var requirements = new WhimFullscreenRequirements(graph);
            panel.Add(requirements);
            var section = new VisualElement();
            section.AddToClassList("whimshader-surface-section");
            panel.Add(section);
            void Refresh()
            {
                section.Clear();
                var fields = new TargetPropertyGUIContext(graph.ValidateGraph);
                target.GetPropertiesGUI(ref fields, () =>
                {
                    Sync(graph);
                    requirements.Refresh();
                    changed?.Invoke();
                    section.schedule.Execute(Refresh);
                }, undo);
                foreach (var row in fields.Children().ToList()) section.Add(row);
            }
            Refresh();
            return panel;
        }
    }
}
