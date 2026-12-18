using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    // A real Editor window, native graph edits and the regular throttled preview loop.
    // No synthetic mouse input, forced frame pumping or shader cache clearing.
    public static class WhimShaderPerformance
    {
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
            var directory = Path.GetFullPath("Temp/WhimShader/Benchmarks");
            Directory.CreateDirectory(directory);
            string report = Path.Combine(directory, DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".json");
            var summary = bench.Summary();
            var environment = new { unity = Application.unityVersion, api = SystemInfo.graphicsDeviceType.ToString(),
                gpu = SystemInfo.graphicsDeviceName, pixelsPerPoint = EditorGUIUtility.pixelsPerPoint,
                width = window.position.width, height = window.position.height, seed, repeats, branches,
                nodes = graphRequest["nodes"].Count(), edges = window.Graph.edges.Count(), parameters = window.Graph.properties.Count(),
                eligiblePreviews = bench.nodes.Length, createMs };
            File.WriteAllText(report, JsonConvert.SerializeObject(new { environment, summary, samples = bench.samples, graphRequest }, Formatting.Indented));
            return new { report, environment, summary };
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
            return new { passed = bench.samples.Count - 1, scenarios = bench.Summary() };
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

        sealed class Measurement
        {
            public string scenario, detail;
            public string finalHash, editedHash;
            public double actionMs;
            public double? editedMs, finalMs, allMs;
            public List<double> updateMs = new();
            public int raw, display, ownedBuilds, visible;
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

            bool Ready(AbstractMaterialNode node)
            {
                if (!previews.IsPreviewVisible(node)) return false;
                if (!previews.TryGetPreview(node, out var raw, out var display, out string error, out bool pending, out _)) return false;
                if (!string.IsNullOrEmpty(error)) throw new InvalidOperationException(previews.DescribePreview(node));
                return !pending && raw != null && display != null && raw.IsCreated() && display.IsCreated();
            }

            // Synchronous verification is deliberately outside the measured interval.
            string Pixels(AbstractMaterialNode node)
            {
                previews.TryGetPreview(node, out var raw, out _, out _, out _, out _);
                var previous = RenderTexture.active;
                var copy = new Texture2D(raw.width, raw.height, TextureFormat.RGBAFloat, false, true);
                try
                {
                    RenderTexture.active = raw;
                    copy.ReadPixels(new Rect(0, 0, raw.width, raw.height), 0, 0, false);
                    return Hash128.Compute(copy.GetRawTextureData<byte>()).ToString();
                }
                finally { RenderTexture.active = previous; UnityEngine.Object.DestroyImmediate(copy); }
            }

            internal async Task Sample(string name, AbstractMaterialNode edited, Action apply, Stopwatch opening = null, string detail = null,
                HashSet<AbstractMaterialNode> expected = null, bool expectFinal = true)
            {
                var m = new Measurement { scenario = name, detail = detail };
                int raw = previews.RawRenderCount, display = previews.DisplayRenderCount, builds = previews.ShaderBuildCount;
                int oldFinal = previews.DisplayRevision(null), oldEdited = previews.DisplayRevision(edited);
                int stable = 0, previous = -1;
                bool ui = name is "idle" or "tab" or "source";
                string oldFinalHash = edited == null ? null : Pixels(null);
                string oldEditedHash = edited == null ? null : Pixels(edited);
                var revisions = expected == null ? null : nodes.Select(previews.DisplayRevision).ToArray();
                var clock = opening ?? Stopwatch.StartNew();
                apply?.Invoke();
                m.actionMs = clock.Elapsed.TotalMilliseconds;
                Exception failure = null;
                window.measureUpdate = ticks =>
                {
                    if (failure != null) return;
                    try
                    {
                        m.updateMs.Add(1000d * ticks / Stopwatch.Frequency);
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
                        if (visible != nodes.Length)
                        {
                            ready = false;
                            if (name == "open" && m.updateMs.Count is 2 or 6)
                                previews.Editor.graphView.FrameAll();
                            if (m.updateMs.Count > 14)
                                throw new InvalidOperationException($"Visible {visible}/{nodes.Length}. " +
                                    previews.DescribePreview(nodes.First(n => !previews.IsPreviewVisible(n))));
                        }
                        if (!ready || previous != previews.DisplayRenderCount)
                        {
                            stable = 0;
                            m.allMs = null;
                        }
                        if (ready && visible != 0)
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
                    while (stable < (name == "idle" ? 12 : 3))
                    {
                        await Task.Delay(12);
                        if (failure != null) throw failure;
                        if (window == null) throw new InvalidOperationException("Fixture closed.");
                        if (clock.Elapsed.TotalSeconds > 30)
                            throw new TimeoutException($"{name} {detail} visible={m.visible} final={m.finalMs} edited={m.editedMs} " +
                                previews.DescribePreview(nodes.FirstOrDefault(n => !Ready(n)) ?? edited));
                    }
                }
                finally { if (window != null) window.measureUpdate = null; }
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
                samples.Add(m);
            }

            internal object Summary() => samples.GroupBy(m => m.scenario).Select(g => new
            {
                scenario = g.Key, runs = g.Count(), minVisible = g.Min(m => m.visible),
                action = Stats(g.Select(m => m.actionMs)), update = Stats(g.SelectMany(m => m.updateMs)),
                edited = Stats(g.Where(m => m.editedMs.HasValue).Select(m => m.editedMs.Value)),
                final = Stats(g.Where(m => m.finalMs.HasValue).Select(m => m.finalMs.Value)),
                all = Stats(g.Where(m => m.allMs.HasValue).Select(m => m.allMs.Value)),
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
