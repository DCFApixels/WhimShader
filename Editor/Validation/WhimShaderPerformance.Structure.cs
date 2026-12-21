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
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using UnityEngine.UIElements;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderPerformance
    {
        // Stable node order and viewport for comparing independent Unity runs.
        public static async Task<object> RunStructure(int nodes, int repeats)
        {
            if (nodes is not (100 or 300 or 500) || repeats < 1 || repeats > 10)
                throw new ArgumentOutOfRangeException("Use 100/300/500 nodes and 1..10 repeats.");
            var samples = new List<object>();
            string fragment;
            using (var donor = new WhimShaderValidationFixture())
            {
                var request = BuildGraph(2);
                request["parameters"]["Amount0"]["value"] = .27;
                var source = donor.Open(donor.Create(request));
                await new Bench(source).Sample("open", null, null);
                fragment = source.StructureCopy(new[] { "param0", "abs0", "weight0" });
            }
            for (int i = 0; i < repeats; i++)
            {
                using var fixture = new WhimShaderValidationFixture();
                var request = WorkspaceRequest(nodes, out var aliases);
                var window = fixture.Open(fixture.Create(request), false);
                await MeasureStructure(window, aliases, fragment, samples, i);
            }
            var folder = Path.GetFullPath("Temp/WhimShader/Benchmarks");
            Directory.CreateDirectory(folder);
            var report = Path.Combine(folder, $"Structure-{nodes}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.json");
            File.WriteAllText(report, JsonConvert.SerializeObject(new { nodes, repeats, samples, unity = Application.unityVersion,
                gpu = SystemInfo.graphicsDeviceName, dpi = EditorGUIUtility.pixelsPerPoint }, Formatting.Indented));
            return new { report, nodes, repeats, count = samples.Count };
        }

        static async Task MeasureStructure(WhimShaderWindow window, string[] names, string fragment, List<object> samples, int run, HistoryReport progress = null)
        {
            bool history = progress != null;
            var graph = window.Graph;
            var service = window.PreviewService;
            var view = service.Editor.graphView;
            var bench = new Bench(window);
            AbstractMaterialNode Node(string name) => WhimShaderApi.Resolve(graph, name);
            void Pan() => view.UpdateViewTransform(new Vector2(60, 20), Vector3.one * .409f);
            Pan();
            await Task.Delay(150);
            window.validationGuard?.Check();
            Pan();
            var group = new GroupData("Twenty", PageOrigin(1));
            if (!history)
            {
                graph.CreateGroup(group);
                foreach (var id in names.Skip(PageSize).Take(PageSize)) graph.SetGroup(Node(id), group);
            }
            else
            {
                if (progress.Light && progress.Ui.Count == 0)
                {
                    await MeasureLightUi(window, progress.Ui);
                    progress.Save();
                    Pan();
                }
                window.validationGuard.SuspendDraws = progress.Restored != 0;
            }
            window.SyncEdit();
            var visible = names.Take(PageSize).Select(id => Node(id).objectId).ToList();
            async Task<string> Step(string scenario, Action action)
            {
                window.validationGuard?.Check();
                bool reconnect = scenario.StartsWith("reconnect.", StringComparison.Ordinal);
                bool imports = scenario.StartsWith("imports.", StringComparison.Ordinal);
                bool trace = progress?.Reconnect != null && (reconnect || imports);
                // Keep imports.restore as the original same-turn stress case.
                // For the paired probes let the Editor deliver project events
                // before the next input, and account for that time separately.
                double handoffMs = 0;
                if (reconnect && scenario.EndsWith(".restore", StringComparison.Ordinal) &&
                    scenario != "reconnect.warm.restore")
                {
                    var handoff = Stopwatch.StartNew();
                    int turns = 0;
                    void CountTurn() => turns++;
                    EditorApplication.update += CountTurn;
                    try
                    {
                        while (turns < 2)
                        {
                            window.validationGuard.Check();
                            await Task.Yield();
                        }
                    }
                    finally { EditorApplication.update -= CountTurn; }
                    handoffMs = handoff.Elapsed.TotalMilliseconds;
                }
                int bindings = service.BindingRefreshes, dependencies = service.DependencyBuilds;
                int builds = service.ShaderBuildCount, raw = service.RawRenderCount, displayed = service.DisplayRenderCount;
                int generations = service.Generations;
                var panel = window.rootVisualElement.Q<WhimShaderParametersPanel>();
                int rebuilds = panel.Rebuilds;
                var timing = window.historyTiming = new HistoryTiming();
                long updateTicks = 0;
                var watch = new Stopwatch();
                double? renderedMs = null, firstTickMs = null, passObservedMs = null, projectChangedMs = null;
                int draws = displayed;
                void ProjectChanged() => projectChangedMs ??= watch.Elapsed.TotalMilliseconds;
                int ticks = 0, pendingChecks = 0;
                double lastTick = 0, maxGapMs = 0;
                void Tick()
                {
                    double now = watch.Elapsed.TotalMilliseconds;
                    firstTickMs ??= now;
                    ticks++;
                    maxGapMs = Math.Max(maxGapMs, now - lastTick);
                    lastTick = now;
                    if (renderedMs == null && passObservedMs == null && service.LightPassReady() is bool ready)
                    {
                        if (ready) passObservedMs = now;
                        else pendingChecks++;
                    }
                }
                window.measureUpdate = elapsed =>
                {
                    updateTicks += elapsed;
                    if (service.DisplayRenderCount != draws)
                    {
                        renderedMs = watch.Elapsed.TotalMilliseconds;
                        draws = service.DisplayRenderCount;
                    }
                };
                if (trace)
                {
                    activeGraph = graph;
                    activeView = view;
                    measuring = new Measurement();
                    EditorApplication.projectChanged += ProjectChanged;
                }
                watch.Start();
                try
                {
                    action();
                    double editMs = watch.Elapsed.TotalMilliseconds;
                    window.validationGuard?.Check();
                    window.SyncEdit();
                    window.validationGuard?.Check();
                    double syncMs = watch.Elapsed.TotalMilliseconds;
                    if (trace)
                    {
                        lastTick = syncMs;
                        EditorApplication.update += Tick;
                    }
                    var expected = visible.Select(id => graph.GetNodeFromId(id) ?? throw new InvalidOperationException("Lost " + id))
                        .Where(n => n.previewExpanded && WhimShaderNodePresentation.SupportsPreview(n)).ToArray();
                    double? finalMs = null;
                    for (int polls = 0; ; polls++)
                    {
                        if (bench.Ready(null)) finalMs ??= watch.Elapsed.TotalMilliseconds;
                        else finalMs = null;
                        if (finalMs != null && expected.All(bench.Ready)) break;
                        if (polls == 10 || polls == 25) Pan();
                        if (watch.Elapsed.TotalSeconds > 40 || polls > 80 && expected.Any(n => !service.IsPreviewVisible(n)))
                            throw new TimeoutException(scenario + " " + expected.Count(service.IsPreviewVisible) + "/" + expected.Length +
                                " " + service.DescribePreview(expected.FirstOrDefault(n => !bench.Ready(n))));
                        await Task.Delay(10);
                    }
                    double readyMs = watch.Elapsed.TotalMilliseconds;
                    object stages = null;
                    if (trace)
                    {
                        stages = new { handoffMs, measuring.generateMs, measuring.submitMs, measuring.rawMs, measuring.displayMs,
                            ticks, firstTickMs, projectChangedMs, pendingChecks, passObservedMs,
                            maxGapMs = Math.Max(maxGapMs, readyMs - lastTick) };
                    }
                    // Readback, graph verification and file IO are outside the timed region.
                    if (scenario is "value.edit" or "value.undo" or "value.redo")
                    {
                        if (service.Generations != generations || service.ShaderBuildCount != builds ||
                            panel.Rebuilds != rebuilds || service.BindingRefreshes != bindings ||
                            service.DependencyBuilds != dependencies)
                            throw new InvalidOperationException(scenario + " regenerated a shader or rebuilt unchanged controls.");
                    }
                    if (scenario is "move.edit" or "move.undo" or "move.redo")
                    {
                        if (panel.Rebuilds != rebuilds || service.BindingRefreshes != bindings || service.DependencyBuilds != dependencies)
                            throw new InvalidOperationException(scenario + " rebuilt graph bindings or panel controls.");
                        if (service.Generations != generations || service.ShaderBuildCount != builds ||
                            service.RawRenderCount != raw || service.DisplayRenderCount != displayed)
                            throw new InvalidOperationException($"{scenario} changed settled previews: " +
                                $"generations={service.Generations - generations}, builds={service.ShaderBuildCount - builds}, " +
                                $"raw={service.RawRenderCount - raw}, display={service.DisplayRenderCount - displayed}");
                    }
                    var pixels = bench.PixelPairs(expected.Prepend(null));
                    window.validationGuard?.Check();
                    if (service.NodePreviewCount != service.PresentationPreviewCount)
                        throw new InvalidOperationException("Stale preview bindings after " + scenario);
                    service.ValidateStructure(scenario, bindings, dependencies, history);
                    object memory = null;
                    if (progress?.Light == true)
                    {
                        if (expected.Length is < 4 or > 5)
                            throw new InvalidOperationException("Unexpected Light preview count: " + expected.Length);
                        memory = service.LightMemory(progress.Tracked, expected.Length);
                    }
                    else if (history)
                        memory = service.WorkspaceMemory(progress.Tracked);
                    window.validationGuard?.Check();
                    if (scenario == "resume") return string.Concat(pixels);
                    var edges = graph.edges.Count();
                    var destination = scenario.StartsWith("hlsl.", StringComparison.Ordinal) ? progress.Catalog :
                        imports ? progress.Imports : reconnect ? progress.Reconnect :
                        scenario.StartsWith("alternate.", StringComparison.Ordinal) ? progress.Alternating : samples;
                    destination.Add(new { run, scenario, editMs, syncMs, updateMs = 1000d * updateTicks / Stopwatch.Frequency,
                        finalMs, readyMs, renderedMs, timing.modelMs, timing.graphViewMs, timing.panelsMs, timing.previewsMs,
                        generations = service.Generations - generations, rebuilds = panel.Rebuilds - rebuilds, views = service.BindingRefreshes - bindings, dependencies = service.DependencyBuilds - dependencies,
                        builds = service.ShaderBuildCount - builds, raw = service.RawRenderCount - raw,
                        display = service.DisplayRenderCount - displayed, edges, properties = graph.properties.Count(), pixels, memory, stages });
                    return string.Concat(pixels);
                }
                finally
                {
                    if (trace)
                    {
                        EditorApplication.update -= Tick;
                        EditorApplication.projectChanged -= ProjectChanged;
                        activeGraph = activeView = null;
                        measuring = null;
                    }
                    window.measureUpdate = null;
                    window.historyTiming = null;
                }
            }

            void Start(string label)
            {
                Undo.IncrementCurrentGroup();
                graph.owner.RegisterCompleteObjectUndo(label);
            }
            void Wire(AbstractMaterialNode from, AbstractMaterialNode to, string port)
            {
                var output = from.GetOutputSlots<MaterialSlot>().Single();
                var input = to.GetInputSlots<MaterialSlot>().Single(s => s.RawDisplayName() == port);
                if (graph.Connect(output.slotReference, input.slotReference) == null) throw new InvalidOperationException("Rejected wire.");
            }
            void Position(AbstractMaterialNode node, int index)
            {
                var state = node.drawState;
                state.position = new Rect(48 + index % 5 * 430, 30 + index / 5 * 380, 0, 0);
                node.drawState = state;
            }
            void Add(AbstractMaterialNode node, int index)
            {
                Position(node, index);
                node.previewExpanded = true;
                graph.AddNode(node);
                visible.Add(node.objectId);
            }
            void Paste(string operation, string text, int count)
            {
                view.unserializeAndPaste(operation, text);
                var added = graph.pastedNodes.ToArray();
                if (added.Length != count) throw new InvalidOperationException(operation + " added " + added.Length);
                for (int i = 0; i < added.Length; i++)
                {
                    Position(added[i], i);
                    visible.Add(added[i].objectId);
                }
            }

            string original = progress?.Boundary ?? await Step("start", () => { });
            if (history)
            {
                if (progress.Boundary == null) progress.Save();
                else if (progress.Restored == 0 && original != await Step("resume", () => { }))
                    throw new InvalidOperationException("Restored starting pixels differ.");
                await HistoryEdits(window, names, visible, original, Step, progress);
                return;
            }
            int wires = graph.edges.Count();
            var isolated = new SineNode();
            var inserted = new OneMinusNode();
            string before = await Step("add", () => { Start("Isolated"); Add(isolated, 3); });
            string linked = await Step("insert", () =>
            {
                Start("Insert");
                Add(inserted, 4);
                Wire(Node("abs0"), inserted, "In");
                Wire(inserted, Node("weight0"), "A");
            });
            if (graph.edges.Count() != wires + 1 || linked.Substring(0, 64) == original.Substring(0, 64))
                throw new InvalidOperationException("Insertion failed to change the final.");
            string deleted = await Step("delete", () =>
            {
                Start("Delete");
                visible.Remove(inserted.objectId);
                graph.RemoveNode(inserted);
                Wire(Node("abs0"), Node("weight0"), "A");
            });
            if (deleted != before || graph.edges.Count() != wires) throw new InvalidOperationException("Delete did not restore pixels.");
            int index = Array.IndexOf(names, "freq0");
            string changed = await Step("replace", () =>
            {
                window.StructureReplace(Node("freq0"));
                visible[index] = Node("freq0").objectId;
            });
            if (changed.Substring(0, 64) == deleted.Substring(0, 64) || graph.edges.Count() != wires)
                throw new InvalidOperationException("Replacement lost wires or returned stale pixels.");
            string restored = await Step("undo", () =>
            {
                Undo.FlushUndoRecordObjects();
                Undo.IncrementCurrentGroup();
                Undo.PerformUndo();
                window.SyncEdit();
                visible[index] = Node("freq0").objectId;
            });
            string redone = await Step("redo", () =>
            {
                Undo.PerformRedo();
                window.SyncEdit();
                visible[index] = Node("freq0").objectId;
            });
            if (restored != deleted || redone != changed || graph.edges.Count() != wires)
                throw new InvalidOperationException("Undo/Redo mismatch.");
            string duplicate = await Step("duplicate20", () =>
                Paste("Duplicate", window.StructureCopy(names.Skip(PageSize).Take(PageSize), group.objectId), PageSize));
            int properties = graph.properties.Count();
            string pasted = await Step("paste", () => Paste("Paste", fragment, 3));
            if (!duplicate.StartsWith(changed, StringComparison.Ordinal) || !pasted.StartsWith(duplicate, StringComparison.Ordinal) ||
                graph.properties.Count() != properties + 1 || graph.edges.Count() != wires + 2)
                throw new InvalidOperationException("Unexpected copy/paste result.");
        }
    }

    internal sealed partial class WhimShaderPreviewService
    {
        // Reproduce the pre-selective import policy in the Light window only.
        internal void LightResetPrograms()
        {
            if (validationGuard?.Light != true) throw new InvalidOperationException("Light fixture required.");
            validationGuard.Check();
            pendingSources = null;
            ClearPrograms();
            final.ReleaseShader();
            foreach (var entry in entries.Values) entry.ReleaseShader();
            InvalidateAll(true);
        }

        // Observe native completion independently of the preview window's
        // scheduled draws. No extra compilation, forced update or GPU readback.
        internal bool? LightPassReady()
        {
            if (validationGuard?.Stopped != false) return null;
            foreach (var entry in entries.Values)
                if (entry.compiling && entry.material != null && !entry.codeDirty)
                    return ShaderUtil.IsPassCompiled(entry.material, entry.compilePass);
            return null;
        }

        // Independent oracle for this fixture (ordinary wires, no custom interpolators).
        // Check offscreen entries too, without warming them or replacing the cached sets.
        internal void ValidateStructure(string scenario, int bindingsBefore, int dependenciesBefore, bool history)
        {
            if (!watched.SetEquals(graph.GetNodes<AbstractMaterialNode>()))
                throw new InvalidOperationException("Stale model subscriptions after " + scenario);
            var upstream = graph.edges.ToLookup(e => e.inputSlot.node, e => e.outputSlot.node);
            var expected = new HashSet<AbstractMaterialNode>();
            void Visit(AbstractMaterialNode node)
            {
                if (expected.Add(node))
                    foreach (var parent in upstream[node]) Visit(parent);
            }
            foreach (var entry in entries.Values.Prepend(final))
            {
                expected.Clear();
                if (entry.isFinal)
                    foreach (var block in graph.GetNodes<BlockNode>()) Visit(block);
                else Visit(entry.node);
                if (!entry.dependencies.SetEquals(expected) || entry.timed != expected.Any(n => n.RequiresTime()))
                    throw new InvalidOperationException("Stale dependencies for " + (entry.node?.name ?? "final") + " after " + scenario);
            }
            if (!history && scenario is not ("start" or "undo" or "redo") &&
                (BindingRefreshes - bindingsBefore > 20 || DependencyBuilds - dependenciesBefore > 20))
                throw new InvalidOperationException("Unrelated branches refreshed after " + scenario);
            if (scenario == "redo" || scenario == "paste")
            {
                var errors = WhimShaderPortReplacement.Validate(editor.graphView);
                if (errors.Length > 0) throw new InvalidOperationException(errors[0]);
            }
        }
    }

    public sealed partial class WhimShaderWindow
    {
        internal string StructureCopy(IEnumerable<string> aliases, string group = null)
        {
            var view = editor.graphView;
            var views = view.nodes.ToList().OfType<IShaderNodeView>().ToDictionary(x => x.node);
            var selected = aliases.Select(id => (GraphElement)views[WhimShaderApi.Resolve(Graph, id)].gvNode).ToList();
            if (group != null) selected.Add(view.Query<ShaderGroup>().ToList().Single(x => x.userData.objectId == group));
            return view.serializeGraphElements(selected);
        }

        internal void StructureReplace(AbstractMaterialNode node)
        {
            var add = nodePalette.Entries().Select(e => e.userData).OfType<CatalogChoice>().First(c => c.entry.node is AddNode);
            if (!ReplaceNode(node, add)) throw new InvalidOperationException("Replacement failed.");
        }
    }
}
