using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Mode = DCFApixels.WhimShader.WhimShaderPreviewMode;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        public static Task<object> CheckScheduler(string monitor) =>
            CheckGraphView(monitor, "Scheduler", host => host.CheckSchedulerView());

        async Task<object> CheckSchedulerView()
        {
            var graph = Graph;
            foreach (var node in graph.GetNodes<AbstractMaterialNode>().ToArray()) node.previewExpanded = false;
            var still = new AddNode();
            var wave = new SineNode();
            var clock = new TimeNode { previewExpanded = false };
            void Put(AbstractMaterialNode node, float x)
            {
                var state = node.drawState;
                state.position = new Rect(x, -400, 0, 0);
                node.drawState = state;
                graph.AddNode(node, usePreviewPref: false);
            }
            still.previewExpanded = wave.previewExpanded = true;
            Put(still, -780);
            Put(wave, -470);
            Put(clock, -1300);
            graph.Connect(clock.GetSlotReference(TimeNode.OutputSlotId), wave.GetSlotReference(0));
            graph.ValidateGraph();
            CreateGUI();
            async Task Layout()
            {
                validationGuard.Check();
                nextUpdate = 0;
                Update();
                Repaint();
                await Task.Delay(130);
                validationGuard.Check();
            }
            await Layout();
            var origin = new Vector3(1170, 480, 0);
            editor.graphView.UpdateViewTransform(origin, Vector3.one);
            await Layout();
            await Layout();
            return await previewService.ValidateQueue(still, wave, clock, origin, Layout);
        }
    }

    internal sealed partial class WhimShaderPreviewService
    {
        // Exercise real GraphView layout, dependencies, dirty flags and scheduling.
        // Only the completion signal is simulated. No shader or texture is created.
        internal async Task<object> ValidateQueue(AddNode still, SineNode wave, TimeNode clock, Vector3 origin, Func<Task> layout)
        {
            if (validationGuard?.SuspendDraws != true) throw new InvalidOperationException("Requires a monitored, render-free fixture.");
            var checks = new List<string>();
            void Verify(bool ok, string name)
            {
                if (!ok) throw new InvalidOperationException(name + " failed after " + string.Join(", ", checks));
                checks.Add(name);
            }
            void Tick(double seconds, double interval = AnimationInterval)
            {
                validationGuard.Check();
                now = seconds;
                PrepareQueue(1, interval);
                edits.Clear();
            }
            void Complete(Entry item)
            {
                item.codeDirty = item.rawDirty = item.displayDirty = item.compiling = false;
                item.DrewFrame();
                Observe(item);
            }

            var a = entries[still];
            var b = entries[wave];
            Tick(100);
            Verify(active.SetEquals(new[] { a, b }) && work.Count == 2, "two visible previews");
            Verify(animated.Count == 1 && animated.Contains(b), "Time dependency");
            int visibility = visibilityChecks, priorities = priorityUpdates, animations = animationScans;
            for (int i = 1; i <= 40; i++) Tick(100 + i * .001);
            Verify(visibilityChecks == visibility && priorityUpdates == priorities && animationScans == animations,
                "pending queue reused");
            Complete(a);
            Complete(b);
            for (int i = 1; i <= 40; i++) Tick(100.04 + i * .001);
            int boundsChecks = visibilityChecks - visibility;
            int priorityPasses = priorityUpdates - priorities;
            int timerScans = animationScans - animations;
            Verify(work.Count == 0 && boundsChecks == 0 && priorityPasses == 0 && timerScans == 0, "idle queue asleep");
            Tick(100.15);
            Verify(work.Count == 1 && work[0] == b, "animation wakes alone");
            Complete(b);
            Tick(100.27, 2 * AnimationInterval);
            Verify(work.Count == 0, "background animation interval");
            Tick(100.27);
            Verify(work.Count == 1 && work[0] == b, "focus restores interval");

            edits.Add(still);
            for (int i = 0; i < 30; i++) a.Invalidate(false);
            Tick(100.29);
            Verify(work.Count == 2 && work[0] == a, "30 edits coalesced and prioritized");
            Tick(100.46);
            Verify(work[0] == a, "recent edit reserved");
            Tick(100.61);
            Verify(work[0] == b, "oldest wins after reservation");
            Complete(a);
            Complete(b);

            var canvas = editor.graphView;
            var view = canvas.GetNodeByGuid(still.objectId);
            var rect = view.GetPosition();
            var away = rect;
            away.x -= 4000;
            view.SetPosition(away);
            await layout();
            visibility = visibilityChecks;
            Tick(101);
            Verify(visibilityChecks == visibility + 1 && a.visibleIndex < 0 && b.visibleIndex >= 0, "local move");
            view.SetPosition(rect);
            await layout();
            Tick(102);
            Verify(a.visibleIndex >= 0, "moved preview returns");
            wave.previewExpanded = false;
            await layout();
            Tick(103);
            Verify(!active.Contains(b) && !animated.Contains(b), "collapse removes animation");
            wave.previewExpanded = true;
            await layout();
            Tick(104);
            Verify(active.Contains(b) && animated.Contains(b), "expand restores animation");

            canvas.UpdateViewTransform(origin + Vector3.left * 4000, Vector3.one);
            await layout();
            Tick(105);
            Verify(visible.Count == 0 && animated.Count == 0 && work.Count == 0, "pan out");
            canvas.UpdateViewTransform(origin, Vector3.one);
            await layout();
            Tick(106);
            Verify(visible.Count == 2 && animated.Count == 1, "pan back");
            canvas.UpdateViewTransform(origin, Vector3.one * .9f);
            await layout();
            visibility = visibilityChecks;
            Tick(107);
            Verify(visibilityChecks == visibility + entries.Count && visible.Count == 2, "zoom invalidates viewport");

            graph.RemoveEdge(graph.GetEdges(wave.GetSlotReference(0)).Single());
            graph.ValidateGraph();
            await layout();
            Tick(108);
            Verify(!b.timed && !animated.Contains(b), "disconnect removes Time");
            graph.Connect(clock.GetSlotReference(TimeNode.OutputSlotId), wave.GetSlotReference(0));
            graph.ValidateGraph();
            await layout();
            Tick(109);
            Verify(b.timed && animated.Contains(b), "reconnect restores Time");
            graph.RemoveNode(wave);
            graph.ValidateGraph();
            await layout();
            Tick(110);
            Verify(!entries.ContainsKey(wave) && !active.Contains(b) && !animated.Contains(b) &&
                !work.Contains(b) && !geometryChanges.Contains(b) && b.visibleIndex < 0, "deleted preview released");
            var normal = new NormalVectorNode { previewExpanded = false };
            var sink = new SineNode { previewExpanded = false };
            graph.AddNode(normal, usePreviewPref: false);
            graph.AddNode(sink, usePreviewPref: false);
            graph.Connect(still.GetOutputSlots<MaterialSlot>().Single().slotReference, sink.GetSlotReference(0));
            graph.ValidateGraph();
            await layout();
            var controls = a.context.View.Q<WhimShaderPreviewControls>();
            var image = controls.Q<ToolbarToggle>("node-preview-image");
            var threeD = controls.Q<ToolbarToggle>("node-preview-3d");
            Verify(image.value && image.tooltip.Contains("Inherit") && EffectiveMode(still) == Mode.Flat && EffectiveMode(sink) == Mode.Flat,
                "unconnected Inherit uses Image");
            var wire = graph.Connect(normal.GetOutputSlots<MaterialSlot>().First().slotReference,
                still.GetInputSlots<MaterialSlot>().First().slotReference);
            graph.ValidateGraph();
            await layout();
            Verify(wire != null && !normal.previewExpanded && !sink.previewExpanded, "collapsed endpoints");
            Verify(threeD.value && threeD.tooltip.Contains("Inherit") && !image.value && EffectiveMode(still) == Mode.ThreeD, "Inherit toolbar shows 3D");
            Verify(EffectiveMode(sink) == Mode.ThreeD, "inherit 3D through collapsed branch");
            int builds = DependencyBuilds;
            Complete(a);
            Complete(entries[sink]);
            image.value = true;
            await layout();
            Verify(still.m_PreviewMode == PreviewMode.Preview2D && image.value &&
                EffectiveMode(sink) == Mode.Flat && !a.codeDirty && !entries[sink].codeDirty && DependencyBuilds == builds,
                "Image override updates downstream without rebuilding shaders or dependencies");
            image.value = false;
            await layout();
            Verify(still.m_PreviewMode == PreviewMode.Inherit && EffectiveMode(sink) == Mode.ThreeD, "resume Inherit");
            controls.Q<ToolbarToggle>("node-preview-height").value = true;
            await layout();
            var output = controls.Q<DropdownField>("preview-output");
            var settings = controls.Q<ToolbarButton>("node-preview-height-settings");
            Verify(EffectiveMode(still) == Mode.Height && EffectiveMode(sink) == Mode.Flat,
                "Height stays local");
            Verify(output.worldBound.width >= 24 && output.worldBound.xMin >= settings.worldBound.xMax - 1 &&
                output.worldBound.xMax <= controls.worldBound.xMax + 1, "mode buttons leave space for output");
            still.m_PreviewMode = PreviewMode.Preview3D;
            still.Dirty(ModificationScope.Graph);
            await layout();
            Verify(controls.Q<ToolbarToggle>("node-preview-3d").value && EffectiveMode(sink) == Mode.ThreeD &&
                WhimShaderNodePresentationMetadata.Read(still).mode == Mode.ThreeD, "native Inspector sync");
            threeD.value = false;
            await layout();
            graph.RemoveEdge(wire);
            graph.ValidateGraph();
            await layout();
            Verify(image.value && image.tooltip.Contains("Inherit") && EffectiveMode(still) == Mode.Flat && EffectiveMode(sink) == Mode.Flat &&
                WhimShaderNodePresentationMetadata.Read(still).mode == Mode.Inherit, "disconnect restores Image without pinning it");
            Verify(RawRenderCount == 0 && DisplayRenderCount == 0 && ShaderBuildCount == 0 && OwnedTextureCount == 0,
                "no preview GPU work");
            return new { passed = true, checks, unchangedTicks = 80, boundsChecks, priorityPasses, timerScans };
        }
    }
}
