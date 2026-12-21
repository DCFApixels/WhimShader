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
        public static Task<object> CheckSwitcher(string monitor) =>
            CheckGraphView(monitor, "Switcher", host => host.CheckSwitcherView(monitor));

        static async Task<object> CheckGraphView(string monitor, string name,
            System.Func<WhimShaderWindow, Task<object>> check)
        {
            using var guard = new ValidationMemoryGuard(monitor, 30) { SuspendDraws = true };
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
        static void CaptureRoutingNode(VisualElement node, string path)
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

        async Task<object> CheckSwitcherView(string monitor)
        {
            var graph = Graph;
            var sw = new WhimShaderSwitcherNode();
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
            var redirect = RedirectNodeData.Create(graph, ConcreteSlotValueType.Vector1, new Vector2(-550, -220),
                root.GetSlotReference(0), sw.GetSlotReference(WhimShaderSwitcherNode.Output), null);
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
            var target = previewService.SwitcherViews.Single();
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
            bool matchesReroute = before.Equals(Metrics(reroute));
            var folder = Directory.CreateDirectory(Path.Combine("Temp", "WhimShader", "RoutingStyle", monitor)).FullName;
            CaptureRoutingNode(reroute, Path.Combine(folder, "reroute.png"));
            bool CheckRadios(int rows)
            {
                validationGuard.Check();
                var choices = target.view.inputContainer.Query<WhimShaderSwitcherView.Choice>().ToList();
                CaptureRoutingNode(target.view, Path.Combine(folder, $"switcher-{rows}.png"));
                if (choices.Count != rows || target.view.mainContainer.style.overflow.value != Overflow.Hidden)
                    return false;
                // A centered hit alone misses a selector clipped at the join of the two halves.
                foreach (var choice in choices)
                {
                    var dot = choice.Q("switcher-dot").worldBound;
                    var offset = Vector2.right * (dot.width * .3f);
                    if (dot.width <= 0 || canvas.panel.Pick(dot.center - offset) != choice ||
                        canvas.panel.Pick(dot.center + offset) != choice) return false;
                }
                return true;
            }
            bool single = CheckRadios(1);
            int gapAtMove = -1, gapAfterLayout = -1;
            async Task<bool> DragToSwitcher(AbstractMaterialNode source, bool insertBetween)
            {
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
                    await LayoutTick();
                    if (target.AddPort?.panel == null || !canvas.GetCompatiblePorts(port, null).Contains(target.AddPort))
                        return false;
                    void Move(Vector2 point)
                    {
                        using var move = MouseMoveEvent.GetPooled(new Event { type = EventType.MouseDrag,
                            mousePosition = point, delta = point - dest, button = 0 });
                        dest = point;
                        move.target = port;
                        port.SendEvent(move);
                    }
                    if (insertBetween)
                    {
                        Move(target.view.inputContainer.LocalToWorld(new Vector2(24, 24)));
                        gapAtMove = target.Insertion;
                        await LayoutTick();
                        gapAfterLayout = target.Insertion;
                        if (gapAfterLayout == 1)
                            Move(target.view.inputContainer.LocalToWorld(new Vector2(24, 36)));
                    }
                    else Move(target.AddPort.Q("connector").worldBound.center);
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
                return target.AddPort?.panel == null && target.view.Q("switcher-gap") == null;
            }
            var appended = await DragToSwitcher(second, false);
            var inputs = sw.Inputs;
            var linked = inputs.Count == 2 && sw.GetInputNodeFromSlot(inputs[0].id) == first &&
                sw.GetInputNodeFromSlot(inputs[1].id) == second && sw.Selected == inputs[0].id;
            var after = Metrics(target.view);
            bool pair = CheckRadios(2);
            bool onRelease = false;
            var radios = target.view.inputContainer.Query<WhimShaderSwitcherView.Choice>().ToList();
            if (linked && radios.Count == 2)
            {
                var point = radios[1].worldBound.center;
                var hit = canvas.panel.Pick(point);
                if (hit == radios[1])
                {
                    using var down = MouseDownEvent.GetPooled(new Event { type = EventType.MouseDown,
                        mousePosition = point, button = 0, clickCount = 1 });
                    down.target = hit;
                    hit.SendEvent(down);
                    bool unchanged = sw.Selected == inputs[0].id;
                    using var up = MouseUpEvent.GetPooled(new Event { type = EventType.MouseUp,
                        mousePosition = point, button = 0 });
                    up.target = canvas.HasMouseCapture() ? canvas : hit;
                    ((VisualElement)up.target).SendEvent(up);
                    onRelease = unchanged && sw.Selected == inputs[1].id;
                    await LayoutTick();
                }
            }
            bool inserted = appended && linked && await DragToSwitcher(first, true);
            var final = sw.Inputs;
            var ports = target.view.inputContainer.Query<ShaderPort>().ToList();
            var wires = ports.Count(p => p.connections.Any());
            bool triple = CheckRadios(3);
            var ordered = final.Count == 3 && final[0].id == inputs[0].id && final[2].id == inputs[1].id &&
                sw.GetInputNodeFromSlot(final[1].id) == first && sw.Selected == inputs[1].id &&
                ports.Select(p => p.slot.id).SequenceEqual(final.Select(slot => slot.id));
            return new {
                before, matchesReroute, after, appended, linked, onRelease, gapAtMove, gapAfterLayout, inserted, ordered, wires,
                folder, single, pair, triple,
                previews = previewService.RawRenderCount, builds = previewService.ShaderBuildCount,
                passed = single && pair && triple && matchesReroute && appended && linked && onRelease &&
                    gapAfterLayout == 1 && inserted && ordered && wires == 3 &&
                    previewService.RawRenderCount == 0 && previewService.ShaderBuildCount == 0
            };
        }
    }
}
