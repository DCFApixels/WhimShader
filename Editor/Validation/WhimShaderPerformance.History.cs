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
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    // Installed for a single sample. Sum the editor's synchronous stages, including
    // subsequent updates while native views attach and visible previews settle.
    internal sealed class HistoryTiming
    {
        long last;
        public double modelMs, graphViewMs, panelsMs, previewsMs;
        internal void Start() => last = Stopwatch.GetTimestamp();
        double Elapsed()
        {
            long previous = last;
            Start();
            return (last - previous) * 1000d / Stopwatch.Frequency;
        }
        internal void Model() => modelMs += Elapsed();
        internal void GraphView() => graphViewMs += Elapsed();
        internal void Panels() => panelsMs += Elapsed();
        internal void Previews() => previewsMs += Elapsed();
    }

    public sealed partial class WhimShaderWindow
    {
        internal HistoryTiming historyTiming;
    }

    public static partial class WhimShaderPerformance
    {
        // A checkpoint contains measurements only. Resume always rebuilds a private
        // fixture from the request above, never deserializes an arbitrary graph.
        sealed class HistoryReport
        {
            internal readonly List<object> Samples = new(), Ui = new();
            internal readonly HashSet<UnityEngine.Object> Tracked = new();
            internal readonly bool Light;
            internal readonly string PathName;
            internal readonly int Restored;
            internal readonly string Boundary;
            readonly JObject header;

            internal HistoryReport(int nodes, string monitor, bool light, string resume)
            {
                Light = light;
                string folder = Path.GetFullPath("Temp/WhimShader/Benchmarks");
                Directory.CreateDirectory(folder);
                string prefix = Path.Combine(folder, (light ? "Light-" : "History-") + nodes + "-");
                PathName = prefix + monitor + ".json";
                header = JObject.FromObject(new { nodes, repeats = 1, profile = light ? "Light" : "History",
                    unity = Application.unityVersion, gpu = SystemInfo.graphicsDeviceName, dpi = EditorGUIUtility.pixelsPerPoint,
                    assembly = typeof(WhimShaderPerformance).Module.ModuleVersionId.ToString("N") });
                if (string.IsNullOrEmpty(resume)) return;
                if (!Guid.TryParseExact(resume, "N", out var id)) throw new ArgumentException("Invalid checkpoint ID.");
                var prior = JObject.Parse(File.ReadAllText(prefix + id.ToString("N") + ".json"));
                if ((bool?)prior["complete"] != false || header.Properties().Any(p => !JToken.DeepEquals(prior[p.Name], p.Value)))
                    throw new InvalidOperationException("Expected an incomplete report from the same fixture and Editor assembly.");
                Ui.AddRange((JArray)prior["ui"]);
                var saved = (JArray)prior["samples"];
                if (saved.Count == 0) return;
                Restored = (saved.Count - 1) / 3;
                if (Restored > 4 || saved.Count != 1 + 3 * Restored || (string)saved[0]["scenario"] != "start")
                    throw new InvalidOperationException("Invalid history checkpoint.");
                Samples.AddRange(saved);
                Boundary = string.Concat(saved.Last["pixels"].Values<string>());
            }

            internal void Save(bool complete = false)
            {
                var report = (JObject)header.DeepClone();
                report["complete"] = complete;
                report["replayedCycles"] = Restored;
                report["ui"] = JArray.FromObject(Ui);
                report["samples"] = JArray.FromObject(Samples);
                WhimShaderWindow.WriteAtomic(PathName, report.ToString(Formatting.Indented));
            }
        }

        public static Task<object> RunHistory(int nodes, string monitor, string resume = "")
        {
            if (nodes is not (100 or 300 or 500)) throw new ArgumentOutOfRangeException(nameof(nodes));
            return RunHistoryFixture(nodes, monitor, false, resume);
        }

        public static Task<object> RunLight(string monitor, string resume = "") =>
            RunHistoryFixture(32, monitor, true, resume);

        static async Task<object> RunHistoryFixture(int nodes, string monitor, bool light, string resume)
        {
            using var guard = new ValidationMemoryGuard(monitor, light ? 90 : 180)
                { Light = light, SuspendDraws = light || !string.IsNullOrEmpty(resume) };
            var progress = new HistoryReport(nodes, monitor, light, resume);
            using (var fixture = new WhimShaderValidationFixture(guard))
            {
                var request = WorkspaceRequest(nodes, out var aliases);
                if (light)
                {
                    // Keep both complete branches and one expanded offscreen sentinel.
                    foreach (var name in aliases)
                        request["nodes"][name]["preview"] = name is "freq0" or "weight0" or "wave1" or "abs1" or "sum1" or "spare31";
                }
                else
                    for (int j = 2; j < 24; j++)
                        request["parameters"]["Amount" + j] = new JObject { ["type"] = "Float", ["value"] = j * .01 };
                var window = fixture.Open(fixture.Create(request), false);
                await MeasureStructure(window, aliases, null, progress.Samples, 0, progress);
            }
            await Task.Yield();
            guard.Check();
            int retained = progress.Tracked.Count(o => o != null);
            if (retained != 0) throw new InvalidOperationException("Retained preview resources: " + retained);
            progress.Save(true);
            return new { report = progress.PathName, nodes, repeats = 1, count = progress.Samples.Count, ui = progress.Ui.Count, retained };
        }

        static async Task HistoryEdits(WhimShaderWindow window, string[] names, List<string> visible, string initial,
            Func<string, Action, Task<string>> step, Action<AbstractMaterialNode, AbstractMaterialNode, string> wire,
            HistoryReport progress)
        {
            var graph = window.Graph;
            var panel = window.rootVisualElement.Q<WhimShaderParametersPanel>();
            var ids = names.Take(PageSize).ToDictionary(id => id, id => WhimShaderApi.Resolve(graph, id).objectId);
            AbstractMaterialNode Node(string key) => graph.GetNodeFromId(ids[key]);
            FloatField Field() => panel.Inspector.Query<FloatField>().ToList().Single(f => f.label == "Amount0");
            float Value() => ((Vector1ShaderProperty)((PropertyNode)Node("param0")).property).value;
            void Check(string name, bool ok)
            {
                if (!ok || Field().value != Value()) throw new InvalidOperationException("Incorrect history state " + name);
            }
            int cycle = 0;
            async Task Cycle(string label, Action edit, Func<bool> state, bool affectsFinal, WhimShaderWindow other = null)
            {
                window.validationGuard.Check();
                var owner = other ?? window;
                void Sync()
                {
                    if (other != null) other.SyncEdit();
                    visible.Clear();
                    foreach (var id in ids.Values) if (graph.GetNodeFromId(id) != null) visible.Add(id);
                }
                Undo.IncrementCurrentGroup();
                if (++cycle <= progress.Restored)
                {
                    edit();
                    Sync();
                    window.SyncEdit();
                    Undo.FlushUndoRecordObjects();
                    Check(label, state());
                    Undo.ClearUndo(window.Graph.owner);
                    if (cycle == progress.Restored)
                    {
                        window.validationGuard.SuspendDraws = false;
                        initial = await step("resume", () => { });
                        Check("resume", initial == progress.Boundary);
                    }
                    return;
                }
                string changed = await step(label + ".edit", () =>
                {
                    edit();
                    Sync();
                    Undo.FlushUndoRecordObjects();
                    Undo.IncrementCurrentGroup();
                });
                Check(label, state() && (affectsFinal ? changed.Substring(0, 64) != initial.Substring(0, 64) : changed == initial));
                async Task<string> Restore(bool redo)
                {
                    var key = label + (redo ? ".redo" : ".undo");
                    var actual = await step(key, () =>
                    {
                        if (redo) Undo.PerformRedo(); else Undo.PerformUndo();
                        window.validationGuard.Check();
                        owner.SyncEdit();
                        Sync();
                    });
                    Check(key, state() == redo && actual == (redo ? changed : initial));
                    return actual;
                }
                await Restore(false);
                initial = await Restore(true);
                Undo.ClearUndo(owner.Graph.owner);
                if (other == null) progress.Save();
            }

            await Cycle("value", () => Field().value = .23f, () => Value() == .23f, true);
            var origin = Node("freq0").drawState.position.position;
            await Cycle("move", () =>
            {
                graph.owner.RegisterCompleteObjectUndo("Move node");
                var node = Node("freq0");
                var draw = node.drawState;
                var bounds = draw.position;
                bounds.position += new Vector2(10, 7);
                draw.position = bounds;
                node.drawState = draw;
            }, () => Node("freq0").drawState.position.position != origin, false);
            await Cycle("wire", () =>
            {
                graph.owner.RegisterCompleteObjectUndo("Reconnect");
                wire(Node("noise0"), Node("weight0"), "A");
            }, () => graph.edges.Any(e => e.outputSlot.node == Node("noise0") && e.inputSlot.node == Node("weight0")), true);
            await Cycle("delete", () =>
            {
                graph.owner.RegisterCompleteObjectUndo("Delete");
                graph.RemoveNode(Node("wave1"));
                wire(Node("freq1"), Node("abs1"), "In");
            }, () => Node("wave1") == null, true);

            if (progress.Light) return;
            // Only the cross-document isolation case needs two windows at once.
            using var second = new WhimShaderValidationFixture(window.validationGuard);
            var other = second.Open(second.Create(BuildGraph(2)));
            await new Bench(other).Sample("open", null, null);
            // Record counters and pixels only in the first document. Both use native Undo.
            var otherPanel = other.rootVisualElement.Q<WhimShaderParametersPanel>();
            FloatField OtherValue() => otherPanel.Inspector.Query<FloatField>().ToList().Single(f => f.label == "Amount0");
            await Cycle("other", () => OtherValue().value = .34f, () => OtherValue().value == .34f, false, other);
        }
    }
}
