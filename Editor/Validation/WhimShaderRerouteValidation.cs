using System.IO;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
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
        // Exercise the installed edge connector on a laid-out GraphView. No document,
        // preview work, synthetic OS input or user window participates in this check.
        public static Task<object> CheckReroute(string monitor) =>
            CheckGraphView(monitor, "Reroute", host => host.CheckRerouteView(monitor));

        static async Task<object> CheckGraphView(string monitor, string name,
            System.Func<WhimShaderWindow, Task<object>> check, int timeoutSeconds = 30)
        {
            using var guard = new ValidationMemoryGuard(monitor, timeoutSeconds) { SuspendDraws = true };
            var host = CreateInstance<WhimShaderWindow>();
            try
            {
                host.validationGuard = guard;
                host.validationWindow = true;
                host.autoFrame = false;
                host.assetPath = name + "Validation.whimshader";
                host.layout = new ShaderGraphWorkspaceLayout();
                host.layout.Reset();
                host.titleContent = new GUIContent("WhimShader • " + name + " validation");
                host.ShowUtility();
                host.position = new Rect(40, 50, 1080, 570);
                guard.Check();
                host.graphObject = WhimShaderURP.CreateGraph().owner;
                return await check(host);
            }
            finally
            {
                if (host != null)
                {
                    if (host.graphObject != null) Undo.ClearUndo(host.graphObject);
                    host.ClosePreviewValidationFixture();
                }
            }
        }

        // Capture only the fixture's elements. This does not require an OS screenshot
        // or enabling shader preview draws in the test window.
        internal static void CaptureRoutingNode(VisualElement node, string path)
        {
            var previous = RenderTexture.active;
            RenderTexture target = null;
            Texture2D pixels = null;
            try
            {
                target = node.CaptureToRenderTexture();
                if (target == null) throw new System.InvalidOperationException("Could not render " + node.name);
                RenderTexture.active = target;
                pixels = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false)
                    { hideFlags = HideFlags.HideAndDontSave };
                pixels.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
                File.WriteAllBytes(path, pixels.EncodeToPNG());
            }
            finally
            {
                RenderTexture.active = previous;
                if (pixels != null) DestroyImmediate(pixels);
                if (target != null)
                {
                    target.Release();
                    DestroyImmediate(target);
                }
            }
        }

        async Task<object> CheckRerouteView(string monitor)
        {
            var graph = Graph;
            var sw = new WhimShaderRerouteNode();
            var first = new SineNode();
            var second = new UVNode();
            void Put(AbstractMaterialNode node, float x, float y)
            {
                var state = node.drawState;
                state.position = new Rect(x, y, 0, 0);
                node.drawState = state;
                node.previewExpanded = false;
                graph.AddNode(node);
            }
            Put(first, -850, -360);
            Put(second, -850, -220);
            Put(sw, -580, -320);
            var root = graph.GetNodes<BlockNode>().First(n => n.descriptor == WhimSurfaceBlocks.Color);
            graph.Connect(first.GetOutputSlots<MaterialSlot>().Single().slotReference, sw.GetSlotReference(sw.Selected));
            var redirect = new WhimShaderRerouteNode();
            Put(redirect, -574, -232);
            graph.Connect(sw.Out.slotReference, redirect.In.slotReference);
            graph.Connect(redirect.Out.slotReference, root.GetSlotReference(0));
            graph.ValidateGraph();
            validationGuard.Check();
            CreateGUI();
            async Task LayoutTick()
            {
                Repaint();
                await Task.Delay(100);
                validationGuard.Check();
            }
            await LayoutTick();
            var canvas = editor.graphView;
            canvas.UpdateViewTransform(new Vector3(1170, 480, 0), Vector3.one);
            await LayoutTick();
            var target = previewService.RerouteViews.Single(v => v.model == sw);
            var reroute = (RedirectNodeView)canvas.GetNodeByGuid(redirect.objectId);
            static object Metrics(Node node)
            {
                var left = node.inputContainer.Q("connector");
                var right = node.outputContainer.Q("connector");
                return new {
                    size = node.layout.size.ToString(),
                    input = node.inputContainer.layout.ToString(), output = node.outputContainer.layout.ToString(),
                    left = node.WorldToLocal(left.worldBound.center).ToString(),
                    right = node.WorldToLocal(right.worldBound.center).ToString(),
                    radius = node.Q("node-border").resolvedStyle.borderTopLeftRadius,
                    background = node.resolvedStyle.backgroundColor.ToString(),
                    inputColor = node.inputContainer.resolvedStyle.backgroundColor.ToString(),
                    outputColor = node.outputContainer.resolvedStyle.backgroundColor.ToString()
                };
            }
            var before = Metrics(target.view);
            bool matchesReroute = before.Equals(Metrics(reroute)) && target.view.layout.size == new Vector2(48, 24);
            var folder = Directory.CreateDirectory(Path.Combine("Temp", "WhimShader", "RoutingStyle", monitor)).FullName;
            CaptureRoutingNode(reroute, Path.Combine(folder, "reroute.png"));
            bool CheckRadios(int rows)
            {
                validationGuard.Check();
                var choices = target.view.Query<WhimShaderRerouteView.Choice>().ToList();
                CaptureRoutingNode(target.view, Path.Combine(folder, $"reroute-{rows}.png"));
                if (choices.Count != (rows == 1 ? 0 : rows) || target.view.mainContainer.style.overflow.value != Overflow.Hidden)
                    return false;
                // A centered hit alone misses a selector clipped at the join of the two halves.
                foreach (var choice in choices)
                {
                    var dot = choice.Q("reroute-dot").worldBound;
                    var offset = Vector2.right * (dot.width * .3f);
                    if (dot.width <= 0 || canvas.panel.Pick(dot.center - offset) != choice ||
                        canvas.panel.Pick(dot.center + offset) != choice) return false;
                }
                return true;
            }
            bool single = CheckRadios(1);
            bool fixedOutput = true;
            bool localHint = true;
            bool ghostGeometry = true;
            bool InspectGhost(int index, int rows)
            {
                var hint = target.view.Q("reroute-gap");
                if (hint == null || target.Insertion != index || hint.pickingMode != PickingMode.Ignore) return false;
                var bounds = target.view.worldBound;
                var box = hint.worldBound;
                bool outside = index == 0 || index == rows;
                float height = bounds.height / rows;
                float center = bounds.yMin + height * (index + (index == 0 ? -.5f : index == rows ? .5f : 0));
                var socket = hint.Q("reroute-ghost-socket");
                var original = target.view.inputContainer.Q("connector");
                return Mathf.Abs(box.width - bounds.width) < .1f &&
                    Mathf.Abs(box.height - height * (outside ? 1 : .5f)) < .1f &&
                    Mathf.Abs(box.center.y - center) < .1f && socket != null &&
                    Mathf.Abs(socket.worldBound.center.x - original.worldBound.center.x) < .6f &&
                    hint.Q("reroute-ghost-input").resolvedStyle.opacity < 1;
            }
            int HintCount() => previewService.RerouteViews.Count(v => v.Insertion >= 0);
            Vector2 OutputCenter() => target.view.outputContainer.Q("connector").worldBound.center;
            int gapAtMove = -1, gapAfterLayout = -1;
            async Task<bool> DragToReroute(AbstractMaterialNode source, int index)
            {
                int rows = sw.Inputs.Count;
                bool insertBetween = index > 0 && index < rows;
                var origin = (MaterialNodeView)canvas.GetNodeByGuid(source.objectId);
                var port = origin.outputContainer.Q<ShaderPort>();
                var start = port.Q("connector").worldBound.center;
                var dest = start;
                try
                {
                    // Use GraphView's installed EdgeConnector and WhimShader's normal drop listener.
                    using (var down = MouseDownEvent.GetPooled(new Event { type = EventType.MouseDown,
                        mousePosition = start, button = 0, clickCount = 1 }))
                    {
                        down.target = port;
                        port.SendEvent(down);
                    }
                    if (port.edgeConnector.edgeDragHelper.edgeCandidate == null) return false;
                    localHint &= HintCount() == 0;
                    var anchor = OutputCenter();
                    void Move(Vector2 point)
                    {
                        using var move = MouseMoveEvent.GetPooled(new Event { type = EventType.MouseDrag,
                            mousePosition = point, delta = point - dest, button = 0 });
                        dest = point;
                        move.target = port;
                        port.SendEvent(move);
                    }
                    // Cross the drag threshold on the canvas before entering the node.
                    var edge = target.view.inputContainer.LocalToWorld(new Vector2(24, 24 * index));
                    Move(Vector2.Lerp(start, edge, .5f));
                    localHint &= HintCount() == 0;
                    Move(edge);
                    if (insertBetween) gapAtMove = target.Insertion;
                    await LayoutTick();
                    if (insertBetween) gapAfterLayout = target.Insertion;
                    fixedOutput &= Vector2.Distance(anchor, OutputCenter()) < .1f;
                    ghostGeometry &= InspectGhost(index, rows);
                    var hint = target.view.Q("reroute-gap");
                    localHint &= HintCount() == 1 && hint != null && hint.worldBound.width > 0;
                    if (hint != null)
                    {
                        var file = index == 0 ? "prepend.png" : insertBetween ? "between.png" : "append.png";
                        var point = hint.worldBound.center;
                        if (!insertBetween)
                        {
                            // Drop two pixels inside the far edge, beyond the initial hover area.
                            point.x = hint.Q("reroute-ghost-socket").worldBound.center.x;
                            point.y = index == 0 ? hint.worldBound.yMin + 2 : hint.worldBound.yMax - 2;
                        }
                        CaptureRoutingNode(canvas, Path.Combine(folder, file));
                        Move(point);
                        localHint &= target.Insertion == index && HintCount() == 1;
                        fixedOutput &= Vector2.Distance(anchor, OutputCenter()) < .1f;
                    }
                }
                finally
                {
                    using var up = MouseUpEvent.GetPooled(new Event { type = EventType.MouseUp, mousePosition = dest, button = 0 });
                    up.target = port;
                    port.SendEvent(up);
                    if (port.HasMouseCapture()) port.ReleaseMouse();
                }
                await LayoutTick();
                await LayoutTick();
                return HintCount() == 0 && target.view.Q("reroute-gap") == null &&
                    !target.view.ClassListContains("whimshader-reroute-above") &&
                    !target.view.ClassListContains("whimshader-reroute-below");
            }
            var original = target.view.inputContainer.Q("connector").worldBound.center;
            var bounds = target.view.worldBound;
            var position = sw.drawState.position.position;
            var prepended = await DragToReroute(second, 0);
            var inputs = sw.Inputs;
            var sockets = target.view.inputContainer.Query<ShaderPort>().ToList();
            bool linked = inputs.Count == 2 && sw.GetInputNodeFromSlot(inputs[0].id) == second &&
                sw.GetInputNodeFromSlot(inputs[1].id) == first && sw.Selected == inputs[1].id;
            bool growsUp = prepended && linked && sockets.Count == 2 &&
                sockets[0].slot.id == inputs[0].id && sockets[1].slot.id == inputs[1].id &&
                Vector2.Distance(sockets[1].Q("connector").worldBound.center, original) < .1f &&
                Vector2.Distance(sockets[0].Q("connector").worldBound.center, original - Vector2.up * bounds.height) < .1f &&
                Mathf.Abs(target.view.worldBound.yMax - bounds.yMax) < .1f &&
                sw.drawState.position.position == position - new Vector2(0, 24);
            CaptureRoutingNode(canvas, Path.Combine(folder, "prepended.png"));
            var after = Metrics(target.view);
            bool pair = CheckRadios(2);
            bool onRelease = false;
            var radios = target.view.Query<WhimShaderRerouteView.Choice>().ToList();
            if (linked && radios.Count == 2)
            {
                var point = radios[0].worldBound.center;
                var hit = canvas.panel.Pick(point);
                if (hit == radios[0])
                {
                    using var down = MouseDownEvent.GetPooled(new Event { type = EventType.MouseDown,
                        mousePosition = point, button = 0, clickCount = 1 });
                    down.target = hit;
                    hit.SendEvent(down);
                    bool unchanged = sw.Selected == inputs[1].id;
                    using var up = MouseUpEvent.GetPooled(new Event { type = EventType.MouseUp,
                        mousePosition = point, button = 0 });
                    up.target = canvas.HasMouseCapture() ? canvas : hit;
                    ((VisualElement)up.target).SendEvent(up);
                    onRelease = unchanged && sw.GetInputNodeFromSlot(sw.Selected) == second;
                    // Let the selected wire and native ports finish rebinding before another drag.
                    await LayoutTick();
                    await LayoutTick();
                }
            }
            inputs = sw.Inputs;
            bool inserted = prepended && linked && await DragToReroute(first, 1);
            var final = sw.Inputs;
            var ports = target.view.inputContainer.Query<ShaderPort>().ToList();
            var wires = ports.Count(p => p.connections.Any());
            bool triple = CheckRadios(3);
            var ordered = final.Count == 3 && final[0].id == inputs[0].id && final[2].id == inputs[1].id &&
                sw.GetInputNodeFromSlot(final[1].id) == first && sw.Selected == inputs[0].id &&
                ports.Select(p => p.slot.id).SequenceEqual(final.Select(slot => slot.id));
            bool collapse = false, fallbackWire = false;
            if (ordered && triple)
            {
                var originalId = sw.objectId;
                var activePort = ports.Single(p => p.slot.id == sw.Selected);
                canvas.ClearSelection();
                canvas.AddToSelection(activePort.connections.Single());
                canvas.deleteSelection("Delete", GraphView.AskUser.DontAskUser);
                await LayoutTick();
                await LayoutTick();
                var remaining = target.view.inputContainer.Query<ShaderPort>().ToList();
                fallbackWire = remaining.Count == 2 && sw.Inputs.Count == 2 && CheckRadios(2) &&
                    sw.GetInputNodeFromSlot(sw.Selected) == first && remaining.All(p =>
                        p.connections.Count() == 1 && p.connections.Single().output.GetSlot().owner == first);
                EditGraphStructure("Keep Selected Input", sw.KeepSelected);
                await LayoutTick();
                await LayoutTick();
                collapse = CheckRadios(1) && sw.Inputs.Count == 1 && sw.GetInputNodeFromSlot(sw.Selected) == first &&
                    graph.GetNodeFromId(originalId) == sw && redirect.GetInputNodeFromSlot(redirect.Selected) == sw;
            }
            bool appended = false;
            if (collapse)
            {
                var anchor = target.view.inputContainer.Q("connector").worldBound.center;
                var top = target.view.worldBound.yMin;
                bool dropped = await DragToReroute(second, 1);
                var pairPorts = target.view.inputContainer.Query<ShaderPort>().ToList();
                appended = dropped && pairPorts.Count == 2 &&
                    sw.GetInputNodeFromSlot(pairPorts[1].slot.id) == second && pairPorts[0].slot.id == sw.Selected &&
                    Vector2.Distance(pairPorts[0].Q("connector").worldBound.center, anchor) < .1f &&
                    Mathf.Abs(target.view.worldBound.yMin - top) < .1f;
            }
            return new {
                fixedOutput, localHint, ghostGeometry, growsUp, fallbackWire, collapse, before, matchesReroute, after, appended, linked, onRelease, gapAtMove, gapAfterLayout, inserted, ordered, wires,
                folder, single, pair, triple,
                previews = previewService.RawRenderCount, builds = previewService.ShaderBuildCount,
                passed = localHint && ghostGeometry && growsUp && fixedOutput && fallbackWire && collapse && single && pair && triple && matchesReroute && appended && linked && onRelease &&
                    gapAfterLayout == 1 && inserted && ordered && wires == 3 &&
                    previewService.RawRenderCount == 0 && previewService.ShaderBuildCount == 0
            };
        }
    }
}
