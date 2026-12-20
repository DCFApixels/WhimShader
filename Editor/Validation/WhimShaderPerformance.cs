using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using Unity.Profiling;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using PreviewRenderData = UnityEditor.ShaderGraph.Drawing.PreviewRenderData;
using OnPreviewChanged = UnityEditor.ShaderGraph.Drawing.OnPreviewChanged;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    // A real Editor window, native graph edits and the regular throttled preview loop.
    // No synthetic mouse input, forced frame pumping or shader cache clearing.
    public static partial class WhimShaderPerformance
    {
        // Account for UI Toolkit callbacks, including work outside EditorWindow.Update.
        internal readonly struct PanelTiming : IDisposable
        {
            readonly bool nodes;
            readonly long start;
            internal PanelTiming(bool nodes)
            {
                this.nodes = nodes;
                start = Stopwatch.GetTimestamp();
            }
            public void Dispose()
            {
                if (start == 0 || measuring == null) return;
                double ms = (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
                if (nodes) { measuring.canvasMs += ms; measuring.canvasRefreshes++; }
                else { measuring.panelMs += ms; measuring.panelRefreshes++; }
            }
        }
        static Measurement measuring;
        static object activeGraph, activeView;
        internal static PanelTiming MeasurePanel(object source, bool nodes) =>
            measuring != null && ReferenceEquals(source, nodes ? activeView : activeGraph) ? new PanelTiming(nodes) : default;

        internal enum Stage { Generate, Submit, Raw, Display }
        internal readonly struct StageTiming : IDisposable
        {
            readonly Stage stage;
            readonly long start;
            internal StageTiming(Stage stage) { this.stage = stage; start = Stopwatch.GetTimestamp(); }
            public void Dispose()
            {
                if (start == 0 || measuring == null) return;
                double ms = (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
                switch (stage)
                {
                    case Stage.Generate: measuring.generateMs += ms; break;
                    case Stage.Submit: measuring.submitMs += ms; break;
                    case Stage.Raw: measuring.rawMs += ms; break;
                    case Stage.Display: measuring.displayMs += ms; break;
                }
            }
        }
        internal static StageTiming MeasureStage(GraphData graph, Stage stage) =>
            measuring != null && ReferenceEquals(graph, activeGraph) ? new StageTiming(stage) : default;

        public static async Task<object> RunPanel(int repeats, int nodes, int branches = 4, int chain = 0)
        {
            if (repeats < 1 || repeats > 100 || nodes is not (28 or 48 or 100 or 300) ||
                branches is < 2 or > 8 || chain < 0 || chain > nodes - 7 * branches)
                throw new ArgumentOutOfRangeException("Use 1..100 repeats, 28/48/100/300 nodes and 2..8 branches fitting the graph.");
            using var fixture = new WhimShaderValidationFixture();
            const int seed = 1337;
            var graphRequest = BuildGraph(branches);
            int count = nodes == 28 ? 4 : nodes <= 100 ? 20 : 100;
            for (int i = branches; i < count; i++)
                graphRequest["parameters"]["Amount" + i] = new JObject { ["type"] = "Float", ["value"] = i * .01 };
            // Optionally put part of the padding on a live path. Keep these nodes
            // collapsed to vary dependency depth independently of visible preview count.
            string tail = "param0";
            for (int i = 0; i < chain; i++)
            {
                string id = "link" + i;
                graphRequest["nodes"][id] = new JObject { ["type"] = "One Minus", ["preview"] = false,
                    ["in"] = new JObject { ["In"] = tail }, ["position"] = new JArray(4800 + i * 300, -2000) };
                tail = id;
            }
            graphRequest["nodes"]["weight0"]["in"]["B"] = tail;
            for (int i = graphRequest["nodes"].Count(); i < nodes; ++i)
                graphRequest["nodes"]["spare" + i] = new JObject { ["type"] = "Sine", ["preview"] = false,
                    ["position"] = new JArray(4800 + i % 16 * 330, (i / 16 - 8) * 180) };
            var clock = Stopwatch.StartNew();
            string path = fixture.Create(graphRequest);
            double createMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            var window = fixture.Open(path);
            var bench = new Bench(window);
            await bench.Sample("open", null, null, clock);
            var panel = window.rootVisualElement.Q<WhimShaderParametersPanel>();
            var tabs = window.rootVisualElement.Query<Tab>(className: "whimshader-shader-graph-tab").ToList();
            var inspector = tabs.Single(t => t.userData is ShaderGraphPanelKind k && k == ShaderGraphPanelKind.Inspector);
            var parameters = tabs.Single(t => t.userData is ShaderGraphPanelKind k && k == ShaderGraphPanelKind.Parameters);
            var group = parameters.GetFirstAncestorOfType<TabView>();
            await bench.Sample("idle", null, null);
            var random = new System.Random(seed);
            FloatField Field(int i) => panel.Inspector.Query<FloatField>().ToList().Single(f => f.label == "Amount" + i);
            for (int i = 0; i < repeats; i++)
            {
                await bench.Sample("tab", null, () => group.activeTab = inspector);
                int index = random.Next(branches);
                var field = Field(index);
                var target = WhimShaderApi.Resolve(window.Graph, "weight" + index);
                float value = (float)(.05 + random.NextDouble() * .2);
                var expected = new HashSet<AbstractMaterialNode> { target };
                for (int j = Math.Max(1, index); j < branches; j++) expected.Add(WhimShaderApi.Resolve(window.Graph, "sum" + j));
                await bench.Sample("parameter", target, () => field.value = value, detail: field.label, expected: expected);
                if (Field(index).value != value) throw new InvalidOperationException("Inspector lost the edit.");
                var state = WhimShaderNodePresentationMetadata.ReadFinal(window.Graph);
                state.channelMask = state.EffectiveMask == 15 ? 1 : 15;
                await bench.Sample("channel", null, () => window.PreviewService.SetFinalPreviewSettings(state));
                state.mode = state.mode == WhimShaderPreviewMode.Height ? WhimShaderPreviewMode.Flat : WhimShaderPreviewMode.Height;
                await bench.Sample("mode", null, () => window.PreviewService.SetFinalPreviewSettings(state));
                await bench.Sample("tab", null, () => group.activeTab = parameters);
                await bench.Sample("layout", null, () => panel.AddGroup(WhimShaderParameterItemKind.Group));
                if (WhimShaderParameterLayoutNode.Find(window.Graph).layout.items.Count(x => x.kind == WhimShaderParameterItemKind.Group) != i + 1)
                    throw new InvalidOperationException("Missing group.");
            }
            // Count allocation events independently, so the recorder does not skew the timings.
            var probe = Field(0);
            using var gc = new ProfilerRecorder(ProfilerCategory.Internal, "GC.Alloc", 262144, ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
            long? editAllocEvents = null;
            if (gc.Valid)
            {
                gc.Start();
                probe.value += .03125f;
                gc.Stop();
                if (gc.Count > 0 && gc.Count < gc.Capacity)
                {
                    long events = 0;
                    for (int i = 0; i < gc.Count; i++) events += gc.GetSample(i).Count;
                    editAllocEvents = events;
                }
                await bench.Sample("settle", null, null);
            }
            return Report(window, graphRequest, bench, seed, repeats, branches, createMs, editAllocEvents);
        }

        public static Task<object> Run() => Run(5, 4, 1337);

        public static async Task<object> Run(int repeats, int branches, int seed)
        {
            if (repeats < 1 || repeats > 100 || branches < 2 || branches > 12)
                throw new ArgumentOutOfRangeException("Use 1..100 repeats and 2..12 branches.");
            using var fixture = new WhimShaderValidationFixture();
            var graphRequest = BuildGraph(branches);
            var clock = Stopwatch.StartNew();
            string path = fixture.Create(graphRequest);
            double createMs = clock.Elapsed.TotalMilliseconds;
            if (!WhimShaderWindow.ValidImport(path, false)) throw new InvalidOperationException("Fixture failed to import.");
            clock.Restart();
            var window = fixture.Open(path);
            var bench = new Bench(window);
            await bench.Sample("open", null, null, clock);
            var random = new System.Random(seed);
            var bypass = new bool[branches];
            var tabs = window.rootVisualElement.Query<Tab>(className: "whimshader-shader-graph-tab").ToList();
            Tab GetTab(ShaderGraphPanelKind kind) => tabs.Single(t => t.userData is ShaderGraphPanelKind k && k == kind);
            var parameters = GetTab(ShaderGraphPanelKind.Parameters);
            var inspector = GetTab(ShaderGraphPanelKind.Inspector);
            var group = parameters.GetFirstAncestorOfType<TabView>();
            AbstractMaterialNode Node(string name) => WhimShaderApi.Resolve(window.Graph, name);
            await bench.Sample("idle", null, null);
            var code = window.rootVisualElement.Q<Foldout>(className: "whimshader-generated-source");
            for (int i = 0; i < repeats; i++)
            {
                int index = random.Next(branches);
                var noise = (GradientNoiseNode)Node("noise" + index);
                float scale = (float)(random.NextDouble() * 11 + 2);
                await bench.Sample("value", noise, () =>
                {
                    window.Graph.owner.RegisterCompleteObjectUndo("Measure scale");
                    noise.FindInputSlot<Vector1MaterialSlot>(GradientNoiseNode.ScaleSlotId).value = scale;
                    noise.Dirty(ModificationScope.Node);
                }, detail: $"noise{index}.Scale={scale:R}");

                var target = Node("weight" + index);
                var source = Node((bypass[index] ? "abs" : "wave") + index);
                bypass[index] = !bypass[index];
                var output = source.GetOutputSlots<MaterialSlot>().Single();
                var input = target.GetInputSlots<MaterialSlot>().Single(s => s.shaderOutputName == "A");
                var expected = new HashSet<AbstractMaterialNode> { target };
                for (int j = Math.Max(1, index); j < branches; j++) expected.Add(Node("sum" + j));
                await bench.Sample("rewire", target, () =>
                {
                    window.Graph.owner.RegisterCompleteObjectUndo("Measure connection");
                    if (window.Graph.Connect(output.slotReference, input.slotReference) == null)
                        throw new InvalidOperationException("Rewire failed.");
                }, detail: source.name + " -> weight" + index, expected: expected);

                var state = WhimShaderNodePresentationMetadata.ReadFinal(window.Graph);
                state.channelMask = state.EffectiveMask == 15 ? 1 : 15;
                await bench.Sample("channel", null, () => window.PreviewService.SetFinalPreviewSettings(state));
                state.mode = state.mode == WhimShaderPreviewMode.Height ? WhimShaderPreviewMode.Flat : WhimShaderPreviewMode.Height;
                await bench.Sample("mode", null, () => window.PreviewService.SetFinalPreviewSettings(state), detail: state.mode.ToString());
                var tab = group.activeTab == inspector ? parameters : inspector;
                await bench.Sample("tab", null, () => group.activeTab = tab, detail: tab.userData.ToString());
                if (group.activeTab != tab) throw new InvalidOperationException("Tab switch failed.");
                await bench.Sample("source", null, () =>
                {
                    code.value = true;
                    if (!code.Q<TextField>().value.Contains("SurfaceDescriptionFunction"))
                        throw new InvalidOperationException("Generated HLSL missing.");
                    code.value = false;
                });
            }
            return Report(window, graphRequest, bench, seed, repeats, branches, createMs, null);
        }

        static object Report(WhimShaderWindow window, JObject graphRequest, Bench bench, int seed,
            int repeats, int branches, double createMs, long? editAllocEvents)
        {
            var directory = Path.GetFullPath("Temp/WhimShader/Benchmarks");
            Directory.CreateDirectory(directory);
            string report = Path.Combine(directory, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".json");
            var summary = bench.Summary();
            var environment = new { unity = Application.unityVersion, api = SystemInfo.graphicsDeviceType.ToString(),
                gpu = SystemInfo.graphicsDeviceName, pixelsPerPoint = EditorGUIUtility.pixelsPerPoint,
                width = window.position.width, height = window.position.height, seed, repeats, branches,
                nodes = graphRequest["nodes"].Count(), edges = window.Graph.edges.Count(), parameters = window.Graph.properties.Count(),
                eligiblePreviews = bench.nodes.Length, createMs, editAllocEvents };
            File.WriteAllText(report, JsonConvert.SerializeObject(new { environment, summary, samples = bench.samples, graphRequest }, Formatting.Indented));
            return new { report, environment, summary };
        }

        // A gesture advances once per EditorApplication.update, without waiting for previews.
        public static async Task<object> RunBurst(int repeats, int branches)
        {
            if (repeats < 1 || repeats > 50 || branches < 2 || branches > 8)
                throw new ArgumentOutOfRangeException("Use 1..50 repeats and 2..8 branches.");
            using var fixture = new WhimShaderValidationFixture();
            var request = BuildGraph(branches);
            string driver = "noise" + (branches - 1);
            for (int i = 0; i < branches - 1; ++i)
                request["nodes"]["freq" + i]["in"]["B"] = driver;
            var timer = Stopwatch.StartNew();
            var path = fixture.Create(request);
            double createMs = timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            var window = fixture.Open(path);
            var bench = new Bench(window);
            await bench.Sample("open", null, null, timer);
            var graph = window.Graph;
            AbstractMaterialNode Node(string id) => WhimShaderApi.Resolve(graph, id);
            var noise = Node(driver);
            var scale = noise.FindInputSlot<Vector1MaterialSlot>(GradientNoiseNode.ScaleSlotId);
            var weight = Node("weight0");
            var input = weight.GetInputSlots<MaterialSlot>().Single(s => s.shaderOutputName == "A");
            var outputs = new[] { "abs0", "wave0", "freq0" }.Select(id => Node(id).GetOutputSlots<MaterialSlot>().Single()).ToArray();
            var visible = ((JObject)request["nodes"]).Properties().Select(p => Node(p.Name))
                .Where(n => bench.nodes.Contains(n)).ToArray();
            if (visible.Length != bench.nodes.Length) throw new InvalidOperationException("Missing benchmark preview.");
            for (int i = 0; i < repeats; ++i)
            {
                await bench.Sample("burst", noise, null, detail: driver, stream: step =>
                {
                    graph.owner.RegisterCompleteObjectUndo("Drag noise scale");
                    scale.value = 4f + i * .375f + step * .125f;
                    noise.Dirty(ModificationScope.Node);
                });
                Verify();
                int start = i % 2;
                await bench.Sample("burstWire", weight, null, detail: "weight0.A", stream: step =>
                {
                    graph.owner.RegisterCompleteObjectUndo("Change wire");
                    // 29 intermediate connections and a distinct final source.
                    int index = step == 29 ? 2 : step == 30 || step % 2 == 1 ? 1 - start : start;
                    if (graph.Connect(outputs[index].slotReference, input.slotReference) == null)
                        throw new InvalidOperationException("Burst rewire failed.");
                });
                Verify();
            }
            return Report(window, request, bench, 1337, repeats, branches, createMs, null);

            void Verify()
            {
                var sample = bench.samples.Last();
                if (sample.visible != visible.Length || sample.edits != 30)
                    throw new InvalidOperationException("Incomplete burst.");
                if (sample.scenario == "burstWire")
                {
                    // The vertical Vertex-to-Fragment connector has no model wire.
                    var displayed = window.PreviewService.Editor.graphView.edges.ToList().Where(e => e.userData is IEdge);
                    var model = new HashSet<IEdge>(graph.edges);
                    foreach (var e in displayed)
                        if (e.input == null || e.output == null || !model.Remove((IEdge)e.userData))
                            throw new InvalidOperationException("Stale or duplicate wire in GraphView.");
                    if (model.Count != 0) throw new InvalidOperationException($"GraphView missing {model.Count} wires.");
                }
                sample.nodeHashes = visible.Select(n => bench.Pixels(n)).ToArray();
            }
        }

        public static async Task<object> CheckRenderPaths()
        {
            using var fixture = new WhimShaderValidationFixture();
            var request = BuildGraph(2);
            request["nodes"]["multi"] = JObject.Parse(
                @"{'type':'Combine','preview':true,'in':{'R':-0.5,'G':0.25,'B':2.0,'A':0.375}}");
            var path = fixture.Create(request);
            var timer = Stopwatch.StartNew();
            var window = fixture.Open(path);
            var bench = new Bench(window);
            var previews = window.PreviewService;
            var multi = WhimShaderApi.Resolve(window.Graph, "multi");
            var noise = WhimShaderApi.Resolve(window.Graph, "noise0");
            await bench.Sample("open", null, null, timer);
            bench.Pixels(multi, verifyRange: true);
            var view = previews.Editor.graphView;
            var position = view.viewTransform.position;
            var scale = view.viewTransform.scale;
            string before = bench.Pixels(null);
            view.UpdateViewTransform(new Vector3(100000, 100000, 0), scale);
            while (bench.nodes.Any(previews.IsPreviewVisible))
            {
                if (timer.Elapsed.TotalSeconds > 30) throw new TimeoutException("Cannot pan outside the graph.");
                await Task.Delay(20);
            }
            await bench.Sample("offscreen", null, () =>
            {
                noise.FindInputSlot<Vector1MaterialSlot>(GradientNoiseNode.ScaleSlotId).value = 7.75f;
                noise.Dirty(ModificationScope.Node);
            });
            var hidden = bench.samples.Last();
            hidden.finalHash = bench.Pixels(null);
            if (hidden.raw != 1 || hidden.finalHash == before)
                throw new InvalidOperationException($"Expected only a new final preview, got {hidden.raw} raw renders.");
            await bench.Sample("settle", null, () => view.UpdateViewTransform(position, scale));
            var state = WhimShaderNodePresentationMetadata.Read(multi);
            var final = WhimShaderNodePresentationMetadata.ReadFinal(window.Graph);
            foreach (var mode in new[] { WhimShaderPreviewMode.Flat, WhimShaderPreviewMode.Height, WhimShaderPreviewMode.ThreeD })
            {
                state.mode = final.mode = mode;
                state.channelMask = final.channelMask = mode == WhimShaderPreviewMode.Height ? 8 : 15;
                await bench.Sample("settle", null, () =>
                {
                    previews.SetNodeSettings(multi, state);
                    previews.SetFinalPreviewSettings(final);
                }, detail: mode.ToString());
                Capture();
            }
            state.mode = WhimShaderPreviewMode.Flat;
            state.outputSlotId = 6;
            await bench.Sample("settle", null, () => previews.SetNodeSettings(multi, state), detail: "RG");
            Capture();
            if (bench.samples.Any(m => m.nativeDraws != 0 || m.nativeBuilds != 0))
                throw new InvalidOperationException("The hidden Shader Graph renderer ran.");
            return Report(window, request, bench, 0, 1, 2, 0, null);

            void Capture()
            {
                var sample = bench.samples.Last();
                sample.finalHash = bench.Pixels(null);
                sample.editedHash = bench.Pixels(null, true);
                sample.nodeHashes = new[] { bench.Pixels(noise), bench.Pixels(multi), bench.Pixels(multi, true) };
            }
        }

        public static async Task<object> CheckScheduling()
        {
            using var fixture = new WhimShaderValidationFixture();
            var request = BuildGraph(2);
            request["nodes"]["multi"] = JObject.Parse(
                @"{'type':'Combine','preview':true,'in':{'R':0.8,'G':0.5,'B':0.25,'A':0.125}}");
            var window = fixture.Open(fixture.Create(request));
            var bench = new Bench(window);
            var previews = window.PreviewService;
            var multi = WhimShaderApi.Resolve(window.Graph, "multi");
            await bench.Sample("open", null, null, Stopwatch.StartNew());
            int initial = previews.DisplayRevision(null);
            string original = bench.Pixels(multi);
            void Select(int port)
            {
                var state = WhimShaderNodePresentationMetadata.Read(multi);
                state.outputSlotId = port;
                previews.SetNodeSettings(multi, state);
            }

            // An invalid selection exercises a recoverable local diagnostic, without
            // submitting a malformed shader to the project importer.
            Select(999);
            double start = EditorApplication.timeSinceStartup;
            while (true)
            {
                previews.TryGetPreview(multi, out _, out _, out var error, out _, out _);
                if (!string.IsNullOrEmpty(error))
                {
                    if (!error.Contains("numeric output")) throw new InvalidOperationException(error);
                    break;
                }
                if (EditorApplication.timeSinceStartup - start > 5) throw new TimeoutException("Missing output diagnostic.");
                await Task.Delay(10);
            }
            await bench.Sample("settle", null, () => Select(6));
            if (bench.Pixels(multi) == original) throw new InvalidOperationException("Output did not change.");
            // Switch again as soon as the next compile has been submitted.
            int build = previews.ShaderBuildCount;
            Select(5);
            start = EditorApplication.timeSinceStartup;
            while (previews.ShaderBuildCount == build)
            {
                if (EditorApplication.timeSinceStartup - start > 5) throw new TimeoutException("Missing preview build.");
                await Task.Yield();
            }
            await bench.Sample("settle", null, () => Select(4));
            if (bench.Pixels(multi) != original || previews.DisplayRevision(null) != initial)
                throw new InvalidOperationException("Stale port result or unrelated final update.");
            return new { diagnosticCleared = true, outputRestored = true, finalUnchanged = true };
        }

        public static async Task<object> RunAnimation()
        {
            using var fixture = new WhimShaderValidationFixture();
            var request = BuildGraph(4);
            request["nodes"]["clock"] = new JObject { ["type"] = "Time", ["preview"] = false };
            for (int i = 0; i < 4; i++) request["nodes"]["freq" + i]["in"]["B"] = "clock.Time";
            var timer = Stopwatch.StartNew();
            var path = fixture.Create(request);
            double createMs = timer.Elapsed.TotalMilliseconds;
            timer.Restart();
            var window = fixture.Open(path);
            var bench = new Bench(window);
            await bench.Sample("animateOpen", null, null, timer);
            var previews = window.PreviewService;
            int[] revisions = bench.nodes.Select(previews.DisplayRevision).ToArray();
            int final = previews.DisplayRevision(null);
            string before = bench.Pixels(null);
            await bench.Sample("animation", null, null);
            int callbacks = previews.DisplayRevision(null) - final;
            var changes = bench.nodes.Select((n, i) => new { n.name, count = previews.DisplayRevision(n) - revisions[i] }).ToArray();
            if (callbacks < 2 || before == bench.Pixels(null) || changes.Any(n => n.name == "Sine" && n.count < 1))
                throw new InvalidOperationException("Animation stalled.");
            return new { callbacks, changes, result = Report(window, request, bench, 0, 1, 4, createMs, null) };
        }

        // Exercise all four uniform paths through real UI Toolkit fields. Changing the
        // dimensions of the sampled image must update the texture and its texel size.
        public static async Task<object> CheckUniforms()
        {
            using var fixture = new WhimShaderValidationFixture();
            var request = JObject.Parse(@"{
                'parameters': {
                    'Tint': { 'type':'Color', 'value':[0.2,0.3,0.4,0.5] },
                    'Ramp': { 'type':'Gradient LUT', 'value':[[0,0,0,0,1],[1,1,1,1,1]] },
                    'Ease': { 'type':'Curve LUT', 'value':[[0,0,1,1],[1,1,1,1]] },
                    'Picture': { 'type':'Texture2D' }
                },
                'nodes': {
                    'tint':{'property':'Tint'}, 'ease':{'property':'Ease'},
                    'ramp':{'property':'Ramp'}, 'picture':{'property':'Picture'},
                    'rgb':{'type':'Sample Gradient LUT','in':{'LUT':'ramp','T':0.25}},
                    'gain':{'type':'Sample Curve LUT','in':{'LUT':'ease','T':0.75}},
                    'tex':{'type':'Sample Texture 2D','in':{'Texture':'picture'}},
                    'tinted':{'type':'Add','in':{'A':'tint','B':'rgb'}},
                    'alpha':{'type':'Add','in':{'A':'tex.A','B':'gain'}},
                    'combined':{'type':'Add','in':{'A':'tinted','B':'alpha'}},
                    'result':{'type':'Multiply','in':{'A':'combined','B':0.2}}
                }, 'fragment':{'Color':'result'}
            }");
            var clock = Stopwatch.StartNew();
            var path = fixture.Create(request);
            double createMs = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            var window = fixture.Open(path);
            var bench = new Bench(window);
            await bench.Sample("open", null, null, clock);
            var panel = window.rootVisualElement.Q<WhimShaderParametersPanel>().Inspector;
            var color = panel.Query<UnityEditor.UIElements.ColorField>().ToList().Single(f => f.label == "Tint");
            var curve = panel.Q<UnityEditor.UIElements.CurveField>();
            var ramp = panel.Q<UnityEditor.UIElements.GradientField>();
            var image = panel.Query<UnityEditor.UIElements.ObjectField>().ToList().Single(f => f.label == "Picture");
            var originalColor = color.value;
            var originalCurve = curve.value;
            var originalGradient = ramp.value;
            var original = bench.Pixels(null);
            AbstractMaterialNode Node(string id) => WhimShaderApi.Resolve(window.Graph, id);
            async Task Edit(string label, Action edit, params string[] aliases)
            {
                var expected = new HashSet<AbstractMaterialNode>(aliases.Select(Node)) { Node("combined"), Node("result") };
                await bench.Sample(label, Node(aliases[0]), edit, expected: expected);
                if (bench.samples.Last().ownedBuilds != 0)
                    throw new InvalidOperationException(label + " rebuilt a preview shader.");
            }
            void Restored()
            {
                if (bench.samples.Last().finalHash != original)
                    throw new InvalidOperationException(bench.samples.Last().scenario + " did not restore the initial pixels.");
            }
            await Edit("color", () => color.value = new Color(.8f, .5f, .3f, .7f), "tinted");
            await Edit("color", () => color.value = originalColor, "tinted");
            Restored();
            await Edit("curve", () => curve.value = AnimationCurve.Linear(0, 1, 1, 0), "gain", "alpha");
            await Edit("curve", () => curve.value = originalCurve, "gain", "alpha");
            Restored();
            var gradient = new Gradient();
            gradient.SetKeys(new[] { new GradientColorKey(Color.red, 0), new GradientColorKey(Color.blue, 1) },
                new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(.25f, 1) });
            await Edit("gradient", () => ramp.value = gradient, "rgb", "tinted");
            await Edit("gradient", () => ramp.value = originalGradient, "rgb", "tinted");
            Restored();
            foreach (int size in new[] { 16, 64 })
            {
                var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(WhimShaderWindow.PackagePath +
                    "/Editor/UI/Branding/WhimShaderIcon" + size + ".png");
                if (texture == null) throw new InvalidOperationException("Missing reference texture.");
                await Edit("texture", () => image.value = texture, "tex", "alpha");
            }
            await Edit("clear", () => image.value = null, "tex", "alpha");
            Restored();
            return Report(window, request, bench, 0, 1, 2, createMs, null);
        }

        public static async Task<object> CheckConnections()
        {
            using var fixture = new WhimShaderValidationFixture();
            var request = BuildGraph(2);
            // The final preview only reads branch 0. Sum1 reads both branches.
            request["fragment"]["Color"] = "weight0";
            var window = fixture.Open(fixture.Create(request));
            var bench = new Bench(window);
            await bench.Sample("open", null, null, Stopwatch.StartNew());
            var graph = window.Graph;
            AbstractMaterialNode Node(string name) => WhimShaderApi.Resolve(graph, name);
            MaterialSlot Input(string name) => Node(name).GetInputSlots<MaterialSlot>().Single(s => s.shaderOutputName == "A");
            void Connect(string source, string target)
            {
                var output = Node(source).GetOutputSlots<MaterialSlot>().Single();
                if (!window.ConnectPorts(output, Input(target))) throw new InvalidOperationException(source + " -> " + target);
            }
            var isolated = new HashSet<AbstractMaterialNode> { Node("weight1"), Node("sum1") };
            await bench.Sample("shared source", Node("weight1"), () => Connect("wave0", "weight1"),
                expected: isolated, expectFinal: false);
            await bench.Sample("disconnect", Node("weight1"), () =>
            {
                graph.owner.RegisterCompleteObjectUndo("Disconnect test branch");
                graph.RemoveEdge(graph.GetEdges(Input("weight1").slotReference).Single());
            }, expected: isolated, expectFinal: false);
            await bench.Sample("batch", Node("weight0"), () =>
            {
                Connect("abs0", "weight1");
                Connect("abs1", "weight0");
            }, expected: new HashSet<AbstractMaterialNode>(isolated) { Node("weight0") });
            // The two inputs have traded producers. Future value changes must follow the new edges.
            var noise = (GradientNoiseNode)Node("noise0");
            await bench.Sample("moved dependency", noise, () =>
            {
                graph.owner.RegisterCompleteObjectUndo("Change test scale");
                noise.FindInputSlot<Vector1MaterialSlot>(GradientNoiseNode.ScaleSlotId).value = 13;
                noise.Dirty(ModificationScope.Node);
            }, expected: new HashSet<AbstractMaterialNode>(isolated) { noise, Node("freq0"), Node("wave0"), Node("abs0") },
                expectFinal: false);
            var panel = window.rootVisualElement.Q<WhimShaderParametersPanel>();
            FloatField Value() => panel.Inspector.Query<FloatField>().ToList().Single(f => f.label == "Amount1");
            await bench.Sample("unused by final", Node("weight1"), () => Value().value = .22f,
                expected: isolated, expectFinal: false);
            await bench.Sample("live patch", Node("weight1"), () =>
            {
                var patch = JObject.Parse("{'op':'patch','parameters':{'Amount1':{'value':0.31}},'nodes':{'weight1':{'in':{'A':'wave0'}}}}");
                patch["path"] = window.AuthoringPath;
                patch["expectedRevision"] = WhimShaderApi.Revision(graph);
                WhimShaderValidationFixture.Execute(patch);
                if (Node("noise0") != noise || Value().value != .31f) throw new InvalidOperationException("Live patch replaced unrelated views or lost the field.");
            }, expected: isolated, expectFinal: false);
            var state = WhimShaderNodePresentationMetadata.ReadFinal(graph);
            state.mode = WhimShaderPreviewMode.Height;
            await bench.Sample("mode", null, () => window.PreviewService.SetFinalPreviewSettings(state));
            int geometry = window.PreviewService.HeightDispatches;
            state.channelMask = 1;
            await bench.Sample("channel", null, () => window.PreviewService.SetFinalPreviewSettings(state));
            if (window.PreviewService.HeightDispatches != geometry) throw new InvalidOperationException("Channel rebuilt Height.");
            state.heightScale = .48f;
            await bench.Sample("mode", null, () => window.PreviewService.SetFinalPreviewSettings(state));
            if (window.PreviewService.HeightDispatches != geometry + 1) throw new InvalidOperationException("Height did not recompute once.");
            state.mode = WhimShaderPreviewMode.ThreeD;
            await bench.Sample("3D", null, () => window.PreviewService.SetFinalPreviewSettings(state));
            if (bench.samples.Last().raw == 0) throw new InvalidOperationException("3D reused a flat image.");

            var originalField = Value();
            await bench.Sample("layout", null, () => panel.AddGroup(WhimShaderParameterItemKind.Group));
            var layout = WhimShaderParameterLayoutNode.Find(graph).layout;
            var group = layout.items.Single(x => x.kind == WhimShaderParameterItemKind.Group);
            var item = layout.items.Single(x => x.propertyId == graph.properties.Single(p => p.displayName == "Amount1").objectId);
            await bench.Sample("layout", null, () => panel.MoveItem(item.id, group.id, null));
            if (layout.Find(item.id).parentId != group.id || Value() != originalField || Value().value != .31f)
                throw new InvalidOperationException("Moving a parameter changed its binding.");

            // Stay synchronous while manipulating our own Undo group.
            Undo.IncrementCurrentGroup();
            Value().value = .41f;
            panel.MoveItem(item.id, null, null);
            Undo.FlushUndoRecordObjects(); Undo.IncrementCurrentGroup();
            Undo.PerformUndo(); window.AuthoringEnsureReady();
            if (Value().value != .31f || WhimShaderParameterLayoutNode.Find(graph)?.layout?.Find(item.id)?.parentId != group.id)
                throw new InvalidOperationException("Value or group not restored by Undo.");
            Undo.PerformRedo(); window.AuthoringEnsureReady();
            if (Value().value != .41f || WhimShaderParameterLayoutNode.Find(graph)?.layout?.Find(item.id)?.parentId != string.Empty)
                throw new InvalidOperationException("Value or group not restored by Redo.");
            return new { passed = bench.samples.Count - 1, undoRedo = true, scenarios = bench.Summary() };
        }

        static JObject BuildGraph(int branches)
        {
            var nodes = new JObject { ["uv"] = new JObject { ["type"] = "UV", ["preview"] = true } };
            var parameters = new JObject();
            void Add(string name, string type, JObject inputs) => nodes[name] = new JObject
                { ["type"] = type, ["preview"] = true, ["in"] = inputs };
            string sum = null;
            for (int i = 0; i < branches; i++)
            {
                parameters["Amount" + i] = new JObject { ["type"] = "Float", ["value"] = .85 / branches };
                nodes["param" + i] = new JObject { ["property"] = "Amount" + i };
                Add("noise" + i, "Gradient Noise", new JObject { ["UV"] = "uv", ["Scale"] = 3 + i * 2 });
                Add("freq" + i, "Multiply", new JObject { ["A"] = "noise" + i, ["B"] = 6 + i });
                Add("wave" + i, "Sine", new JObject { ["In"] = "freq" + i });
                Add("abs" + i, "Absolute", new JObject { ["In"] = "wave" + i });
                Add("weight" + i, "Multiply", new JObject { ["A"] = "abs" + i, ["B"] = "param" + i });
                if (sum != null) Add("sum" + i, "Add", new JObject { ["A"] = sum, ["B"] = "weight" + i });
                sum = i == 0 ? "weight0" : "sum" + i;
            }
            return new JObject { ["nodes"] = nodes, ["parameters"] = parameters, ["fragment"] = new JObject { ["Color"] = sum } };
        }

        // Observe Unity independently of the WhimShader queue. SG also sends callbacks
        // for invalidation, missing textures and errors. Count only completed RT draws.
        sealed class NativeProbe : IDisposable
        {
            readonly List<(PreviewRenderData data, OnPreviewChanged handler)> subscriptions = new();
            readonly Material[] materials;
            readonly Measurement sample;

            internal NativeProbe(WhimShaderWindow window, Measurement sample)
            {
                this.sample = sample;
                var previews = window.PreviewService;
                var manager = previews.Editor.previewManager;
                var seen = new HashSet<PreviewRenderData>();
                foreach (var node in window.Graph.GetNodes<AbstractMaterialNode>().Prepend(null))
                {
                    var data = node == null ? manager.masterRenderData : manager.GetPreviewRenderData(node);
                    if (data == null || !seen.Add(data)) continue;
                    void Rendered()
                    {
                        if (data.renderTexture == null || data.texture != data.renderTexture ||
                            data.shaderData.isOutOfDate || data.shaderData.hasError || data.shaderData.passesCompiling != 0) return;
                        sample.nativeDraws++;
                        if (node == null) sample.nativeFinal++;
                        else if (!previews.IsPreviewVisible(node)) sample.nativeHidden++;
                    }
                    data.onPreviewChanged += Rendered;
                    subscriptions.Add((data, Rendered));
                }
                materials = subscriptions.Select(s => s.data.shaderData?.mat).ToArray();
            }

            // SG 17.7 BeginCompile creates a fresh material per shader submission.
            internal void ObserveBuilds()
            {
                for (int i = 0; i < materials.Length; i++)
                {
                    var next = subscriptions[i].data.shaderData?.mat;
                    if (ReferenceEquals(next, materials[i])) continue;
                    materials[i] = next;
                    if (next != null) sample.nativeBuilds++;
                }
            }

            public void Dispose()
            {
                foreach (var (data, handler) in subscriptions) data.onPreviewChanged -= handler;
            }
        }

        sealed class Measurement
        {
            public string scenario, detail;
            public string finalHash, editedHash;
            public string[] nodeHashes;
            public int edits, duringRaw, duringDisplay, editedTick;
            public double inputMs, maxGapMs, maxActionMs;
            public double actionMs, canvasMs, panelMs, durationMs;
            public int canvasRefreshes, panelRefreshes;
            public double? editedMs, finalMs, allMs;
            public List<double> updateMs = new();
            public int raw, display, ownedBuilds, visible;
            public int nativeDraws, nativeHidden, nativeFinal, nativeBuilds;
            public double generateMs, submitMs, rawMs, displayMs;
        }

        sealed class Bench
        {
            readonly WhimShaderWindow window;
            readonly WhimShaderPreviewService previews;
            internal readonly List<Measurement> samples = new();
            internal readonly AbstractMaterialNode[] nodes;

            internal Bench(WhimShaderWindow window)
            {
                this.window = window;
                previews = window.PreviewService;
                nodes = window.Graph.GetNodes<AbstractMaterialNode>()
                    .Where(n => n.previewExpanded && WhimShaderNodePresentation.SupportsPreview(n)).ToArray();
                if (nodes.Length == 0) throw new InvalidOperationException("Empty benchmark.");
            }

            internal bool Ready(AbstractMaterialNode node)
            {
                window.validationGuard?.Check(immediate: false);
                if (!previews.IsPreviewVisible(node)) return false;
                if (!previews.TryGetPreview(node, out var raw, out var display, out string error, out bool pending, out _)) return false;
                if (!string.IsNullOrEmpty(error)) throw new InvalidOperationException(previews.DescribePreview(node));
                return !pending && raw != null && display != null && raw.IsCreated() && display.IsCreated();
            }

            // Synchronous verification is deliberately outside the measured interval.
            internal string Pixels(AbstractMaterialNode node, bool displayed = false, bool verifyRange = false)
            {
                Texture2D copy = null;
                try { return ReadPixels(node, displayed, verifyRange, ref copy); }
                finally { if (copy != null) UnityEngine.Object.DestroyImmediate(copy); }
            }

            // Reuse a single CPU buffer for a batch, including both images of a pair.
            // Do not retain it while waiting for the next edit or another window.
            internal string[] PixelPairs(IEnumerable<AbstractMaterialNode> targets)
            {
                Texture2D copy = null;
                try
                {
                    var hashes = new List<string>();
                    foreach (var node in targets)
                        hashes.Add(ReadPixels(node, false, false, ref copy) + ReadPixels(node, true, false, ref copy));
                    return hashes.ToArray();
                }
                finally { if (copy != null) UnityEngine.Object.DestroyImmediate(copy); }
            }

            string ReadPixels(AbstractMaterialNode node, bool displayed, bool verifyRange, ref Texture2D copy)
            {
                window.validationGuard?.Check();
                previews.TryGetPreview(node, out var raw, out var display, out _, out _, out _);
                if (displayed) raw = display;
                var previous = RenderTexture.active;
                if (copy == null || copy.width != raw.width || copy.height != raw.height)
                {
                    if (copy != null) UnityEngine.Object.DestroyImmediate(copy);
                    copy = new Texture2D(raw.width, raw.height, TextureFormat.RGBAFloat, false, true);
                }
                try
                {
                    RenderTexture.active = raw;
                    copy.ReadPixels(new Rect(0, 0, raw.width, raw.height), 0, 0, false);
                    if (verifyRange)
                    {
                        var actual = copy.GetPixel(raw.width / 2, raw.height / 2);
                        if (actual != new Color(-.5f, .25f, 2f, .375f)) throw new InvalidOperationException("Lost HDR/alpha: " + actual);
                    }
                    return Hash128.Compute(copy.GetRawTextureData<byte>()).ToString();
                }
                finally { RenderTexture.active = previous; }
            }

            internal async Task Sample(string name, AbstractMaterialNode edited, Action apply, Stopwatch opening = null, string detail = null,
                HashSet<AbstractMaterialNode> expected = null, bool expectFinal = true, Action<int> stream = null)
            {
                var m = new Measurement { scenario = name, detail = detail };
                int raw = previews.RawRenderCount, display = previews.DisplayRenderCount, builds = previews.ShaderBuildCount;
                int oldFinal = previews.DisplayRevision(null), oldEdited = previews.DisplayRevision(edited);
                int stable = 0, previous = -1;
                bool ui = name is "idle" or "tab" or "source" or "layout" or "settle";
                string oldFinalHash = edited == null ? null : Pixels(null);
                string oldEditedHash = edited == null ? null : Pixels(edited);
                var revisions = expected == null ? null : nodes.Select(previews.DisplayRevision).ToArray();
                using var probe = new NativeProbe(window, m);
                activeGraph = window.Graph; activeView = previews.Editor.graphView; measuring = m;
                var clock = opening ?? Stopwatch.StartNew();
                try { apply?.Invoke(); }
                catch { StopMeasuring(); throw; }
                m.actionMs = clock.Elapsed.TotalMilliseconds;
                Exception failure = null;
                bool animating = name is "animation" or "animateOpen";
                var wall = Stopwatch.StartNew();
                double lastTick = 0;
                void Pulse()
                {
                    double now = wall.Elapsed.TotalMilliseconds;
                    if (lastTick > 0) m.maxGapMs = Math.Max(m.maxGapMs, now - lastTick);
                    lastTick = now;
                    if (stream == null || m.edits >= 30 || failure != null) return;
                    if (m.edits == 29)
                    {
                        m.inputMs = now;
                        m.duringRaw = previews.RawRenderCount - raw;
                        m.duringDisplay = previews.DisplayRenderCount - display;
                        oldFinal = previews.DisplayRevision(null);
                        oldEdited = previews.DisplayRevision(edited);
                        clock.Restart();
                    }
                    try { stream(++m.edits); }
                    catch (Exception error) { failure = error; }
                    m.actionMs = wall.Elapsed.TotalMilliseconds - now;
                    m.maxActionMs = Math.Max(m.maxActionMs, m.actionMs);
                }
                if (stream != null) EditorApplication.update += Pulse;
                window.measureUpdate = ticks =>
                {
                    if (failure != null) return;
                    try
                    {
                        probe.ObserveBuilds();
                        m.updateMs.Add(1000d * ticks / Stopwatch.Frequency);
                        if (stream != null && m.edits < 30) return;
                        if (stream != null && !m.editedMs.HasValue) m.editedTick++;
                        double time = clock.Elapsed.TotalMilliseconds;
                        bool final = Ready(null) && (ui || !expectFinal || previews.DisplayRevision(null) > oldFinal);
                        bool changed = edited == null || Ready(edited) && previews.DisplayRevision(edited) > oldEdited;
                        if (!ui && expectFinal && final) m.finalMs ??= time;
                        if (edited != null && changed) m.editedMs ??= time;
                        int visible = 0;
                        bool ready = final && changed;
                        foreach (var node in nodes)
                        {
                            if (!previews.IsPreviewVisible(node)) continue;
                            visible++;
                            ready &= Ready(node);
                        }
                        m.visible = visible;
                        // GraphView can restore its transform after the window's initial Frame All.
                        // Wait for layout before framing. Never benchmark a smaller visible subset.
                        if (visible != (name == "offscreen" ? 0 : nodes.Length))
                        {
                            ready = false;
                            if ((name == "open" || name == "animateOpen") && m.updateMs.Count is 2 or 6)
                            {
                                var view = previews.Editor.graphView;
                                if (window.Graph.properties.Count() < 20) view.FrameAll();
                                else
                                {
                                    var bounds = view.nodes.ToList().Where(v => v.userData is AbstractMaterialNode n && nodes.Contains(n))
                                        .Select(v => v.GetPosition()).ToList();
                                    if (bounds.Count != 0)
                                    {
                                        var center = new Vector2((bounds.Min(r => r.xMin) + bounds.Max(r => r.xMax)) * .5f,
                                            (bounds.Min(r => r.yMin) + bounds.Max(r => r.yMax)) * .5f);
                                        view.UpdateViewTransform(view.contentRect.center - center * view.minScale, Vector3.one * view.minScale);
                                    }
                                }
                            }
                            if (name == "offscreen" && m.updateMs.Count > 14) throw new InvalidOperationException("Unexpected visible preview.");
                            if (m.updateMs.Count > 14)
                                throw new InvalidOperationException($"Visible {visible}/{nodes.Length}. " +
                                    previews.DescribePreview(nodes.First(n => !previews.IsPreviewVisible(n))));
                        }
                        if (!ready || !animating && previous != previews.DisplayRenderCount)
                        {
                            stable = 0;
                            m.allMs = null;
                        }
                        if (ready && (visible != 0 || name == "offscreen"))
                        {
                            if (!ui) m.allMs ??= time;
                            stable++;
                        }
                        previous = previews.DisplayRenderCount;
                    }
                    catch (Exception error) { failure = error; }
                };
                try
                {
                    // Timestamp the start of the stable interval, not the confirmation ticks.
                    while (stable < (name == "idle" ? 12 : 3) || name == "animation" && wall.Elapsed.TotalSeconds < 3)
                    {
                        await Task.Delay(12);
                        if (failure != null) throw failure;
                        if (window == null) throw new InvalidOperationException("Fixture closed.");
                        window.validationGuard?.Check();
                        if (clock.Elapsed.TotalSeconds > 30)
                            throw new TimeoutException($"{name} {detail} visible={m.visible} final={m.finalMs} edited={m.editedMs} " +
                                previews.DescribePreview(nodes.FirstOrDefault(n => !Ready(n)) ?? edited));
                    }
                }
                finally
                {
                    if (stream != null) EditorApplication.update -= Pulse;
                    StopMeasuring();
                    if (window != null) window.measureUpdate = null;
                }
                m.durationMs = clock.Elapsed.TotalMilliseconds;
                void StopMeasuring() { activeGraph = activeView = null; measuring = null; }
                m.raw = previews.RawRenderCount - raw;
                m.display = previews.DisplayRenderCount - display;
                m.ownedBuilds = previews.ShaderBuildCount - builds;
                if (edited != null)
                {
                    m.finalHash = Pixels(null);
                    m.editedHash = Pixels(edited);
                    if ((m.finalHash != oldFinalHash) != expectFinal || m.editedHash == oldEditedHash)
                        throw new InvalidOperationException($"Stale pixels for {name} {detail}, final changed={m.finalHash != oldFinalHash}, edited changed={m.editedHash != oldEditedHash}.");
                }
                if (expected != null)
                {
                    if ((previews.DisplayRevision(null) != oldFinal) != expectFinal)
                        throw new InvalidOperationException(name + " unexpected final update.");
                    for (int i = 0; i < nodes.Length; i++)
                        if ((previews.DisplayRevision(nodes[i]) != revisions[i]) != expected.Contains(nodes[i]))
                            throw new InvalidOperationException($"{name} {detail} wrong redraw set for {nodes[i].name}, expected={expected.Contains(nodes[i])}, draws={m.display}.");
                }
                if (name is "channel" or "mode" or "layout")
                {
                    if (m.raw != 0 || m.ownedBuilds != 0 || m.display != (name == "layout" ? 0 : 1))
                        throw new InvalidOperationException($"{name} caused extra work ({m.raw} raw, {m.display} display, {m.ownedBuilds} builds).");
                    m.finalHash = Pixels(null);
                    m.editedHash = Pixels(null, true);
                }
                samples.Add(m);
            }

            internal object Summary() => samples.GroupBy(m => m.scenario).Select(g => new
            {
                scenario = g.Key, runs = g.Count(), minVisible = g.Min(m => m.visible),
                maxGapMs = g.Max(m => m.maxGapMs), maxUpdateMs = g.Max(m => m.updateMs.Max()),
                maxActionMs = g.Max(m => m.maxActionMs), input = Stats(g.Select(m => m.inputMs)),
                action = Stats(g.Select(m => m.actionMs)), update = Stats(g.SelectMany(m => m.updateMs)),
                edited = Stats(g.Where(m => m.editedMs.HasValue).Select(m => m.editedMs.Value)),
                final = Stats(g.Where(m => m.finalMs.HasValue).Select(m => m.finalMs.Value)),
                all = Stats(g.Where(m => m.allMs.HasValue).Select(m => m.allMs.Value)),
                canvasMs = g.Sum(m => m.canvasMs), panelMs = g.Sum(m => m.panelMs),
                canvasRefreshes = g.Sum(m => m.canvasRefreshes), panelRefreshes = g.Sum(m => m.panelRefreshes),
                elapsed = g.Sum(m => m.durationMs),
                nativeDraws = g.Sum(m => m.nativeDraws), nativeHidden = g.Sum(m => m.nativeHidden),
                nativeFinal = g.Sum(m => m.nativeFinal), nativeBuilds = g.Sum(m => m.nativeBuilds),
                generateMs = g.Sum(m => m.generateMs), submitMs = g.Sum(m => m.submitMs),
                rawMs = g.Sum(m => m.rawMs), displayMs = g.Sum(m => m.displayMs),
                raw = g.Sum(m => m.raw), display = g.Sum(m => m.display), ownedBuilds = g.Sum(m => m.ownedBuilds)
            }).ToArray();

            static object Stats(IEnumerable<double> input)
            {
                var values = input.OrderBy(v => v).ToArray();
                if (values.Length == 0) return null;
                return new { p50 = Math.Round((values[(values.Length - 1) / 2] + values[values.Length / 2]) * .5, 3),
                    p95 = Math.Round(values[(int)Math.Ceiling(values.Length * .95) - 1], 3) };
            }
        }
    }
}
