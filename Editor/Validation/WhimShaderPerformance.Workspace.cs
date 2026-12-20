using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Unity.Profiling;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.ShaderGraph;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Profiling;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderPerformance
    {
        // Hold the viewport size and number of visible nodes constant across graph sizes.
        const int PageSize = 20;
        static Vector2 PageOrigin(int page) => new(page % 5 * 4000, page / 5 * 3000);

        static JObject WorkspaceRequest(int nodes, out string[] aliases)
        {
            var request = BuildGraph(2);
            request["layout"] = "none";
            var items = (JObject)request["nodes"];
            for (int i = items.Count; i < nodes; i++)
                items["spare" + i] = new JObject { ["type"] = "Sine", ["preview"] = true,
                    ["in"] = new JObject { ["In"] = i * .019 } };
            aliases = items.Properties().Select(p => p.Name).ToArray();
            for (int i = 0; i < nodes; i++)
            {
                var origin = PageOrigin(i / PageSize);
                items[aliases[i]]["position"] = new JArray(origin.x + i % 5 * 430, origin.y + i % PageSize / 5 * 380);
            }
            return request;
        }

        public static async Task<object> RunWorkspace(int nodes, int repeats)
        {
            if (nodes is not (100 or 300 or 500) || repeats < 2 || repeats > 100)
                throw new ArgumentOutOfRangeException("Use 100/300/500 nodes and 2..100 repeats.");
            var request = WorkspaceRequest(nodes, out var aliases);

            var pages = new List<object>();
            var timings = new List<object>();
            var tracked = new HashSet<Object>();
            var opened = new Stopwatch();
            double openMs;
            object revisit;
            RenderTexture master;
            using (var fixture = new WhimShaderValidationFixture())
            {
                var path = fixture.Create(request);
                opened.Restart();
                var window = fixture.Open(path, false);
                var service = window.PreviewService;
                var view = service.Editor.graphView;
                master = service.Editor.previewManager.masterRenderData.renderTexture;
                var bench = new Bench(window);
                var targets = aliases.Select(id => WhimShaderApi.Resolve(window.Graph, id)).ToArray();
                void Pan(int page, float delta = 0)
                {
                    float scale = .409f + .002f * delta;
                    view.UpdateViewTransform(new Vector2(60 + delta * 5, 20) - PageOrigin(page) * scale, Vector3.one * scale);
                }
                async Task Visit(int page)
                {
                    var watch = Stopwatch.StartNew();
                    Pan(page);
                    var expected = targets.Skip(page * PageSize).Take(PageSize).Where(n =>
                        n.previewExpanded && WhimShaderNodePresentation.SupportsPreview(n)).ToArray();
                    await Task.Delay(40);
                    // GraphView may restore the last transform on its first layout.
                    if (page == 0) { await Task.Delay(120); Pan(page); }
                    int attempts = 0;
                    while (!bench.Ready(null) || !expected.All(bench.Ready))
                    {
                        if (++attempts == 10 || attempts == 30) Pan(page);
                        if (watch.Elapsed.TotalSeconds > 40 || (attempts > 90 && expected.Any(n => !service.IsPreviewVisible(n))))
                            throw new TimeoutException($"Page {page} {view.contentRect} {view.contentViewContainer.worldBound} {expected.Count(service.IsPreviewVisible)}/{expected.Length} " + service.DescribePreview(expected.FirstOrDefault(n => !bench.Ready(n))));
                        await Task.Delay(12);
                    }
                    double readyMs = watch.Elapsed.TotalMilliseconds;
                    var memory = service.WorkspaceMemory(tracked);
                    var pixels = bench.PixelPairs(expected.Prepend(null));
                    pages.Add(new { page, readyMs, memory, pixels });
                }

                await Visit(0);
                openMs = opened.Elapsed.TotalMilliseconds;
                var moved = view.nodes.ToList().First(v => ReferenceEquals(v.userData, targets[2]));
                var bounds = moved.GetPosition();
                var hover = service.FixtureHover(targets[13]);
                var search = window.rootVisualElement.Q<ToolbarSearchField>("node-palette-search");
                var tabs = window.rootVisualElement.Query<Tab>(className: "whimshader-shader-graph-tab").ToList();
                Tab FindTab(ShaderGraphPanelKind kind) => tabs.First(t => t.userData is ShaderGraphPanelKind k && k == kind);
                var parameters = FindTab(ShaderGraphPanelKind.Parameters);
                var inspector = FindTab(ShaderGraphPanelKind.Inspector);
                var group = parameters.GetFirstAncestorOfType<TabView>();
                var create = window.FixtureCreateNode();
                try
                {
                    activeGraph = window.Graph;
                    activeView = view;
                    await Measure("panZoom", i => Pan(0, i % 2), timings, repeats, window);
                    await Measure("move", i => moved.SetPosition(new Rect(bounds.position + Vector2.right * (i % 2 * 20), bounds.size)), timings, repeats, window);
                    await Measure("hover", i => hover(), timings, repeats, window);
                    await Measure("tabDrag", i => window.FixtureDrag(), timings, repeats, window);
                    await Measure("switch", i => group.activeTab = i % 2 == 0 ? inspector : parameters, timings, repeats, window);
                    await Measure("search", i => search.value = i % 2 == 0 ? "noise" : "sin", timings, repeats, window);
                    await Measure("createTree", i => create(), timings, repeats, window);
                }
                finally
                {
                    window.measureUpdate = null;
                    activeGraph = activeView = null;
                    measuring = null;
                }
                moved.SetPosition(bounds);
                search.value = "";
                for (int page = 1; page < nodes / PageSize; page++) await Visit(page);
                await Visit(0);
                if (service.ReusedPairs == 0) throw new InvalidOperationException("No texture pairs recycled.");
                var snapshots = JArray.FromObject(pages);
                if (!JToken.DeepEquals(snapshots[0]["pixels"], snapshots[snapshots.Count - 1]["pixels"]))
                    throw new InvalidOperationException("First page changed on return.");
                // Exercise a second return, usually to an evicted transit page.
                await Visit(1);
                revisit = pages.Last();
                pages.RemoveAt(pages.Count - 1);
                if (!JToken.DeepEquals(snapshots[1]["pixels"], JObject.FromObject(revisit)["pixels"]))
                    throw new InvalidOperationException("Recycled target pixels changed on return.");
            }
            await Task.Delay(100);
            int leaked = tracked.Count(o => o != null);
            var leftovers = tracked.Where(o => o != null).Select(o => o == master ? "native master" :
                o is RenderTexture t ? t.name + $" {t.width}x{t.height}" : o.GetType().Name).ToArray();
            if (leaked != 0) throw new InvalidOperationException("Retained resources: " + string.Join(", ", leftovers));
            var directory = Path.GetFullPath("Temp/WhimShader/Benchmarks");
            Directory.CreateDirectory(directory);
            var report = Path.Combine(directory, "Workspace-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff") + ".json");
            File.WriteAllText(report, JsonConvert.SerializeObject(new { nodes, repeats, openMs, pages, revisit, timings, leaked, leftovers,
                unity = Application.unityVersion, gpu = SystemInfo.graphicsDeviceName, dpi = EditorGUIUtility.pixelsPerPoint }, Formatting.Indented));
            return new { report, nodes, repeats, openMs, leaked, leftovers, visited = pages.Count, last = JObject.FromObject(pages.Last())["memory"] };
        }

        // Separate from the canvas loop because a real popup takes focus.
        public static async Task<object> CheckCreateMenu()
        {
            if (WhimShaderSearchDropdown.IsOpen) throw new InvalidOperationException("Another dropdown is open.");
            using var fixture = new WhimShaderValidationFixture();
            var window = fixture.Open(fixture.Create(BuildGraph(2)));
            await new Bench(window).Sample("open", null, null);
            var fresh = new List<double>();
            var cached = new List<double>();
            for (int i = 0; i < 11; i++)
            {
                // Pair each cached opening with a forced rebuild of the same catalog.
                var first = window.FixtureOpenMenu(true);
                await Task.Yield();
                var second = window.FixtureOpenMenu(false);
                if (i == 0) continue;
                fresh.Add(first); cached.Add(second);
                await Task.Yield();
            }
            return new { fresh, cached };
        }

        static async Task MeasureLightUi(WhimShaderWindow window, List<object> timings)
        {
            var service = window.PreviewService;
            var view = service.Editor.graphView;
            var tabs = window.rootVisualElement.Query<Tab>(className: "whimshader-shader-graph-tab").ToList();
            var inspector = tabs.Single(t => t.userData is ShaderGraphPanelKind k && k == ShaderGraphPanelKind.Inspector);
            var group = inspector.GetFirstAncestorOfType<TabView>();
            var prior = group.activeTab;
            var search = window.rootVisualElement.Q<ToolbarSearchField>("node-palette-search");
            var hover = service.FixtureHover(WhimShaderApi.Resolve(window.Graph, "sum1"));
            try
            {
                activeGraph = window.Graph;
                activeView = view;
                await Measure("panZoom", i => view.UpdateViewTransform(new Vector2(60 + i % 2 * 5, 20),
                    Vector3.one * (.409f + i % 2 * .002f)), timings, 2, window);
                await Measure("hover", i => hover(), timings, 2, window);
                await Measure("tabDrag", i => window.FixtureDrag(), timings, 2, window);
                await Measure("switch", i => group.activeTab = i % 2 == 0 ? inspector : prior, timings, 2, window);
                await Measure("search", i => search.value = i % 2 == 0 ? "noise" : "sin", timings, 2, window);
                if (service.ShaderBuildCount != 0 || service.RawRenderCount != 0 || service.DisplayRenderCount != 0)
                    throw new InvalidOperationException("Preview work during UI-only measurements.");
            }
            finally
            {
                window.measureUpdate = null;
                activeGraph = activeView = null;
                measuring = null;
                search.value = "";
                group.activeTab = prior;
            }
        }

        static async Task Measure(string name, Action<int> action, List<object> timings, int repeats, WhimShaderWindow window)
        {
            window.validationGuard?.Check();
            action(0);
            await Task.Delay(40);
            var sample = measuring = new Measurement();
            window.measureUpdate = ticks => sample.updateMs.Add(ticks * 1000d / Stopwatch.Frequency);
            var cpu = new double[repeats];
            var turns = new double[repeats];
            for (int i = 0; i < repeats; i++)
            {
                window.validationGuard?.Check();
                var start = Stopwatch.GetTimestamp();
                action(i + 1);
                cpu[i] = (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
                await Task.Yield();
                turns[i] = (Stopwatch.GetTimestamp() - start) * 1000d / Stopwatch.Frequency;
            }
            window.measureUpdate = null;
            measuring = null;
            long? events = null;
            if (window.validationGuard?.Light != true)
            {
                using var gc = new ProfilerRecorder(ProfilerCategory.Internal, "GC.Alloc", 262144, ProfilerRecorderOptions.CollectOnlyOnCurrentThread);
                if (gc.Valid)
                {
                    gc.Start();
                    try { action(repeats + 1); action(repeats + 2); }
                    finally { gc.Stop(); }
                    if (gc.Count < gc.Capacity)
                    {
                        events = 0;
                        for (int i = 0; i < gc.Count; i++) events += gc.GetSample(i).Count;
                    }
                }
            }
            timings.Add(new { name, cpu, turns, allocEventsPerAction = events / 2d, sample.updateMs, sample.canvasRefreshes, sample.panelRefreshes,
                sample.generateMs, sample.rawMs, sample.displayMs });
        }
    }

    public sealed partial class WhimShaderWindow
    {
        internal void FixtureDrag() => workspace.FixtureDrag();
        internal double FixtureOpenMenu(bool fresh)
        {
            if (WhimShaderSearchDropdown.IsOpen) throw new InvalidOperationException("Another dropdown is open.");
            var prior = nodePalette.menu;
            if (fresh) nodePalette.menu = null;
            var request = new NodeCreationContext { screenMousePosition = position.center };
            var clock = Stopwatch.StartNew();
            var root = PrepareCreateNode(request, null);
            var popup = ShowCreateNode(request, null, root);
            double ms = clock.Elapsed.TotalMilliseconds;
            try
            {
                if (!ReferenceEquals(root, popup.CurrentGroup) || root.children.Count == 0 ||
                    ReferenceEquals(prior, root) == fresh)
                    throw new InvalidOperationException("Dropdown root or cache state is incorrect.");
                if (!popup.OpenPath(root.children.First(i => i.group).text) || popup.CurrentGroup == root)
                    throw new InvalidOperationException("Cannot navigate to a category.");
                return ms;
            }
            finally { if (popup != null) popup.Close(); }
        }

        internal Action FixtureCreateNode()
        {
            var request = new NodeCreationContext();
            int count = PrepareCreateNode(request, null).children.Count;
            return () =>
            {
                if (count == 0 || PrepareCreateNode(request, null).children.Count != count)
                    throw new InvalidOperationException("Inconsistent Create Node tree.");
            };
        }
    }

    internal sealed partial class ShaderGraphPanelWorkspace
    {
        internal void FixtureDrag()
        {
            const ShaderGraphPanelKind kind = ShaderGraphPanelKind.Parameters;
            var start = tabsByKind[kind].tabHeader.worldBound.center;
            try
            {
                for (int i = 0; i < 20; i++)
                    if (!DragTab(kind, start + Vector2.right * (i * 5), start))
                        throw new InvalidOperationException("Missing tab insertion preview.");
            }
            finally { DropTab(kind, start, true); }
        }
    }

    internal sealed partial class WhimShaderNodeBranches
    {
        internal Action FixtureHover(AbstractMaterialNode node)
        {
            var label = labels.First(l => l.port.slot?.owner == node && l.port.slot.isInputSlot);
            return () =>
            {
                ShowBranch(label);
                if (branchHighlights.Count == 0) throw new InvalidOperationException("No highlighted branch.");
                HideBranch(label);
            };
        }
    }

    internal sealed partial class WhimShaderNodePresentation
    {
        internal Action FixtureHover(AbstractMaterialNode node) => branches.FixtureHover(node);
    }

    internal sealed partial class WhimShaderPreviewService
    {
        internal Action FixtureHover(AbstractMaterialNode node) => presentation.FixtureHover(node);

        internal object LightMemory(HashSet<Object> tracked, int expected)
        {
            if (entries.Values.Count(e => e.Visible) != expected ||
                entries.Values.Any(e => !e.Visible && (e.raw != null || e.display != null || e.shader != null)))
                throw new InvalidOperationException("Light rendered an unexpected or hidden preview.");
            return WorkspaceMemory(tracked);
        }

        internal object WorkspaceMemory(HashSet<Object> tracked)
        {
            var resources = new HashSet<Object>();
            long owned = 0, native = 0, text = 0;
            int resident = 0, visible = 0, nativeCount = 0;
            long Size(RenderTexture target)
            {
                if (target == null || !resources.Add(target) || !target.IsCreated()) return 0;
                var bytes = GraphicsFormatUtility.GetBlockSize(target.graphicsFormat);
                if (target.depthStencilFormat != GraphicsFormat.None) bytes += GraphicsFormatUtility.GetBlockSize(target.depthStencilFormat);
                return (long)target.width * target.height * bytes;
            }
            foreach (var entry in entries.Values.Append(final))
            {
                if (!entry.isFinal && entry.Visible) visible++;
                if (entry.raw != null && !entry.isFinal) resident++;
                owned += Size(entry.raw) + Size(entry.display);
                if (entry.shader != null) resources.Add(entry.shader);
                if (entry.material != null) resources.Add(entry.material);
                text += (entry.source?.Length ?? 0) * 2L;
            }
            foreach (var pair in spareTargets) owned += Size(pair.raw) + Size(pair.display);
            long cachedBytes = 0;
            foreach (var item in programs)
            {
                if (item.shader == null || !resources.Add(item.shader))
                    throw new InvalidOperationException("Invalid ownership of cached preview program.");
                text += item.source.Length * 2L;
                cachedBytes += item.bytes;
            }
            if (programs.Count > ProgramLimit || cachedBytes > ProgramByteLimit || cachedBytes != programBytes)
                throw new InvalidOperationException("Preview program cache exceeded its budget.");
            if (resident > visible + 2 * RecentLimit || spareTargets.Count > SpareLimit)
                throw new InvalidOperationException("Offscreen cache exceeded its budget.");
            var manager = editor.previewManager;
            foreach (var node in graph.GetNodes<AbstractMaterialNode>().Prepend(null))
            {
                var data = node == null ? manager.masterRenderData : manager.GetPreviewRenderData(node);
                long size = Size(data?.renderTexture);
                if (size != 0) nativeCount++;
                native += size;
            }
            if (nativeCount != 0) throw new InvalidOperationException("Unused native targets still backed.");
            tracked.RemoveWhere(o => o == null);
            tracked.UnionWith(resources);
            return new { visible, resident, spare = spareTargets.Count, reused = ReusedPairs, nativeCount, native, owned, text,
                cachedPrograms = programs.Count, cachedBytes, hits = ProgramHits,
                resources = resources.Sum(o => Profiler.GetRuntimeMemorySizeLong(o)),
                unityAllocated = Profiler.GetTotalAllocatedMemoryLong(), managedUsed = Profiler.GetMonoUsedSizeLong() };
        }
    }
}
