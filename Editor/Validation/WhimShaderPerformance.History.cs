using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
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

        internal void ClearLocalUndo()
        {
            if (topologyHistory != null) Undo.ClearUndo(topologyHistory);
            if (moveHistory != null) Undo.ClearUndo(moveHistory);
            foreach (var item in uniformHistory)
                if (item != null) Undo.ClearUndo(item);
        }

        internal void MoveForHistory(AbstractMaterialNode node, Vector2 position)
        {
            var canvas = editor.graphView;
            var view = canvas.GetNodeByGuid(node.objectId);
            var rect = view.GetPosition();
            rect.position = canvas.contentViewContainer.ChangeCoordinatesTo(view.parent, position);
            view.SetPosition(rect);
            canvas.graphViewChanged(new GraphViewChange { movedElements = new List<GraphElement> { view } });
        }
    }

    public static partial class WhimShaderPerformance
    {
        // A checkpoint contains measurements only. Resume always rebuilds a private
        // fixture from the request above, never deserializes an arbitrary graph.
        sealed class HistoryReport
        {
            internal readonly List<object> Samples = new(), Ui = new();
            internal readonly List<object> Catalog = new();
            internal readonly List<object> Imports = new();
            internal List<object> Reconnect;
            internal readonly List<object> Alternating = new();
            internal object Discovery;
            internal object GeneratedCode;
            internal bool MixedHistory;
            internal string Folder;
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
                if (complete)
                {
                    report["tracked"] = Tracked.Count;
                    report["retained"] = Tracked.Count(o => o != null);
                }
                report["replayedCycles"] = Restored;
                report["ui"] = JArray.FromObject(Ui);
                report["samples"] = JArray.FromObject(Samples);
                if (Alternating.Count > 0) report["alternating"] = JArray.FromObject(Alternating);
                if (Discovery != null)
                {
                    report["hlsl"] = JObject.FromObject(new { discovery = Discovery, samples = Catalog });
                    if (Imports.Count > 0) report["imports"] = JArray.FromObject(Imports);
                    if (Reconnect?.Count > 0) report["reconnect"] = JArray.FromObject(Reconnect);
                    report["mixedHistory"] = MixedHistory;
                    if (GeneratedCode != null) report["generatedCode"] = JObject.FromObject(GeneratedCode);
                }
                WhimShaderWindow.WriteAtomic(PathName, report.ToString(Formatting.Indented));
            }
        }

        public static Task<object> RunHistory(int nodes, string monitor, string resume = "")
        {
            if (nodes is not (100 or 300 or 500)) throw new ArgumentOutOfRangeException(nameof(nodes));
            return RunHistoryFixture(nodes, monitor, false, resume);
        }

        public static Task<object> RunLight(string monitor, string resume = "", bool compareReconnect = false) =>
            RunHistoryFixture(32, monitor, true, resume, compareReconnect);

        static async Task<object> RunHistoryFixture(int nodes, string monitor, bool light, string resume, bool compareReconnect = false)
        {
            using var guard = new ValidationMemoryGuard(monitor, light ? 90 : 180)
                { Light = light, SuspendDraws = light || !string.IsNullOrEmpty(resume) };
            var progress = new HistoryReport(nodes, monitor, light, resume);
            if (light && compareReconnect) progress.Reconnect = new List<object>();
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
                progress.Folder = fixture.folder;
                await MeasureStructure(window, aliases, null, progress.Samples, 0, progress);
            }
            await Task.Yield();
            guard.Check();
            int tracked = progress.Tracked.Count;
            if (tracked == 0) throw new InvalidOperationException("No preview resources were tracked.");
            int retained = progress.Tracked.Count(o => o != null);
            if (retained != 0) throw new InvalidOperationException("Retained preview resources: " + retained);
            progress.Save(true);
            return new { report = progress.PathName, nodes, repeats = 1, count = progress.Samples.Count, ui = progress.Ui.Count, tracked, retained };
        }

        static async Task HistoryEdits(WhimShaderWindow window, string[] names, List<string> visible, string initial,
            Func<string, Action, Task<string>> step, HistoryReport progress)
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
                    window.ClearLocalUndo();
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
                bool finalChanged = changed.Substring(0, 64) != initial.Substring(0, 64);
                Check(label, state() && finalChanged == affectsFinal && (label == "hlsl" ? changed != initial : affectsFinal || changed == initial));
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
                owner.ClearLocalUndo();
                if (other == null) progress.Save();
            }

            var originalField = Field();
            await Cycle("value", () => originalField.value = .23f, () =>
            {
                Check("value field binding", ReferenceEquals(originalField, Field()));
                return Value() == .23f;
            }, true);
            var moved = Node("freq0");
            var origin = moved.drawState.position.position;
            var destination = origin + new Vector2(10, 7);
            await Cycle("move", () => window.MoveForHistory(moved, destination), () =>
            {
                var point = moved.drawState.position.position;
                var canvas = window.PreviewService.Editor.graphView;
                var view = canvas.GetNodeByGuid(moved.objectId);
                var visiblePoint = view.parent.ChangeCoordinatesTo(canvas.contentViewContainer, WhimShaderConnectedPortSnapper.CurrentRect(view).position);
                Check("move bindings", ReferenceEquals(Node("freq0"), moved) && Vector2.Distance(visiblePoint, point) < .1f &&
                    (Vector2.Distance(point, origin) < .1f || Vector2.Distance(point, destination) < .1f));
                return Vector2.Distance(point, destination) < .1f;
            }, false);
            void Connect(string from, string to, string name)
            {
                if (!window.ConnectPorts(Node(from).GetOutputSlots<MaterialSlot>().Single(),
                    Node(to).GetInputSlots<MaterialSlot>().Single(s => s.RawDisplayName() == name)))
                    throw new InvalidOperationException("Rejected test connection from " + from);
            }
            await Cycle("wire", () => Connect("noise0", "weight0", "A"),
                () => graph.edges.Any(e => e.outputSlot.node == Node("noise0") && e.inputSlot.node == Node("weight0")), true);
            var neighbor = Node("freq1");
            var neighborView = window.PreviewService.Editor.graphView.GetNodeByGuid(neighbor.objectId);
            await Cycle("delete", () =>
            {
                // Both profiles must use the editor's selection and topology history.
                var canvas = window.PreviewService.Editor.graphView;
                canvas.ClearSelection();
                canvas.AddToSelection(canvas.GetNodeByGuid(Node("wave1").objectId));
                int group = Undo.GetCurrentGroup();
                canvas.deleteSelection("Delete", GraphView.AskUser.DontAskUser);
                Connect("freq1", "abs1", "In");
                Undo.CollapseUndoOperations(group);
            }, () =>
            {
                Check("retained neighbor", neighborView != null && ReferenceEquals(neighbor, Node("freq1")) &&
                    ReferenceEquals(neighborView, window.PreviewService.Editor.graphView.GetNodeByGuid(neighbor.objectId)));
                var wave = Node("wave1");
                var source = wave ?? Node("freq1");
                Check("deleted node connections", graph.edges.Any(e => e.outputSlot.node == source && e.inputSlot.node == Node("abs1")) &&
                    (wave == null || wave.GetInputSlots<MaterialSlot>().Concat(wave.GetOutputSlots<MaterialSlot>()).All(s => s.owner == wave) &&
                        graph.edges.Any(e => e.outputSlot.node == Node("freq1") && e.inputSlot.node == wave)));
                return wave == null;
            }, true);

            if (progress.Light)
            {
                // Leave the graph at the delete checkpoint so a resumed Light can
                // replay this probe without storing any graph or shader objects.
                string alternate = null;
                for (int i = 0; i < 4; i++)
                {
                    bool first = i % 2 == 0;
                    string from = first ? "abs0" : "noise0";
                    Undo.IncrementCurrentGroup();
                    string pixels = await step("alternate." + i, () => Connect(from, "weight0", "A"));
                    alternate ??= pixels;
                    Check(from, alternate.Substring(0, 64) != initial.Substring(0, 64) &&
                        pixels == (first ? alternate : initial) &&
                        graph.edges.Any(e => e.outputSlot.node == Node(from) && e.inputSlot.node == Node("weight0")));
                    Undo.FlushUndoRecordObjects();
                    Undo.ClearUndo(graph.owner);
                    window.ClearLocalUndo();
                }
                progress.Save();
                // After the rewire freq0 is visible but no longer feeds the final.
                var probe = window.PrepareHlslCheck(progress.Folder, Node("freq0"), out progress.Discovery);
                await Cycle("hlsl", probe, () => window.HasHlslProbe(Node("freq0")), false);
                await window.CheckLightImports(progress.Folder, Node("freq0"), Node("noise0"), initial, step,
                    progress.Reconnect != null);
                progress.Save();

                // Exercise local and native records within a single Unity Undo
                // group on the same graph. This is a model check, with no draws.
                window.validationGuard.Check();
                window.validationGuard.SuspendDraws = true;
                int Groups() => WhimShaderParameterLayoutNode.Find(graph)?.layout?.items
                    .Count(i => i.kind == WhimShaderParameterItemKind.Group) ?? 0;
                int groups = Groups();
                var before = Node("freq0").drawState.position.position;
                var after = before + new Vector2(9, 3);
                Undo.IncrementCurrentGroup();
                int group = Undo.GetCurrentGroup();
                Field().value = .44f;
                window.MoveForHistory(Node("freq0"), after);
                panel.AddGroup(WhimShaderParameterItemKind.Group);
                Undo.FlushUndoRecordObjects();
                Undo.CollapseUndoOperations(group);
                Undo.IncrementCurrentGroup();
                window.SyncEdit();
                void VerifyMixed(bool changed)
                {
                    window.validationGuard.Check();
                    Check("mixed Undo/Redo", Groups() == groups + (changed ? 1 : 0) &&
                        Value() == (changed ? .44f : .23f) &&
                        Vector2.Distance(Node("freq0").drawState.position.position, changed ? after : before) < .1f);
                }
                VerifyMixed(true);
                Undo.PerformUndo(); window.SyncEdit(); VerifyMixed(false);
                Undo.PerformRedo(); window.SyncEdit(); VerifyMixed(true);
                // Repeat a deletion without creating more preview surfaces.
                // A second Undo must still have the serialized node and slots.
                var canvas = window.PreviewService.Editor.graphView;
                var keep = Node("freq1");
                var retainedView = canvas.GetNodeByGuid(keep.objectId);
                int edgeCount = graph.edges.Count();
                Undo.IncrementCurrentGroup();
                canvas.ClearSelection();
                canvas.AddToSelection(canvas.GetNodeByGuid(Node("abs1").objectId));
                canvas.deleteSelection("Delete", GraphView.AskUser.DontAskUser);
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                window.SyncEdit();
                for (int i = 0; i < 2; ++i)
                {
                    window.validationGuard.Check();
                    Check("repeat delete", Node("abs1") == null);
                    Undo.PerformUndo(); window.SyncEdit();
                    Check("repeat restore", Node("abs1") != null && graph.edges.Count() == edgeCount &&
                        graph.edges.Any(e => e.outputSlot.node == keep && e.inputSlot.node == Node("abs1")) &&
                        ReferenceEquals(retainedView, canvas.GetNodeByGuid(keep.objectId)));
                    if (i == 0) { Undo.PerformRedo(); window.SyncEdit(); }
                }
                progress.MixedHistory = true;
                progress.GeneratedCode = await window.CheckLightSource(Node("freq1"));
                return;
            }
            // Only the cross-document isolation case needs two windows at once.
            using var second = new WhimShaderValidationFixture(window.validationGuard);
            var other = second.Open(second.Create(BuildGraph(2)));
            await new Bench(other).Sample("open", null, null);
            // Record counters and pixels only in the first document. Both use native Undo.
            var otherPanel = other.rootVisualElement.Q<WhimShaderParametersPanel>();
            FloatField OtherValue() => otherPanel.Inspector.Query<FloatField>().ToList().Single(f => f.label == "Amount0");
            await Cycle("other", () => OtherValue().value = .34f, () => OtherValue().value == .34f, false, other);
            other.PreviewService.WorkspaceMemory(progress.Tracked);
        }
    }
}
