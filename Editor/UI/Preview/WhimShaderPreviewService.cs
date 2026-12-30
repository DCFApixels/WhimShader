using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.Experimental.GraphView;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEditor.ShaderGraph.Drawing;
using UnityEditor.ShaderGraph.Drawing.Inspector;
using UnityEngine;
using UnityEngine.UIElements;
using Stage = DCFApixels.WhimShader.WhimShaderPerformance.Stage;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    /// <summary>Owns presentation renders, never native PreviewManager resources.</summary>
    internal sealed partial class WhimShaderPreviewService : IDisposable
    {
        internal ValidationMemoryGuard validationGuard;
        readonly HashSet<WhimShaderRerouteNode> reroutes = new();
        readonly HashSet<UnityPBRNode> materials = new();
        WhimShaderRerouteNode.ActiveInputs ActiveInputs() => reroutes.Count == 0 && materials.Count == 0
            ? default : new WhimShaderRerouteNode.ActiveInputs(reroutes, materials);
        readonly HashSet<WhimShaderPassSwitchNode> passSwitches = new();
        int specialVertexNodes;
        readonly WhimShaderDiagnostics diagnostics;
        internal Action SourceInvalidated;
        readonly GraphData graph;
        readonly WhimFullscreenPreview fullscreen;
        readonly GraphEditorView editor;
        readonly WhimShaderNodePresentation presentation;
        readonly WhimShaderFinalPreviewPanel finalPanel;
        bool panelsHidden;
        internal void SetPanelsHidden(bool hidden)
        {
            panelsHidden = hidden;
            finalPanel.SetShown(!hidden && editor.viewSettings.isPreviewVisible);
            NextDelay = 0;
        }
        bool hasGeometryStage;
        readonly WhimPreviewRenderer renderer = new();
        readonly WhimShaderPreviewProperties properties = new();
        readonly Dictionary<AbstractMaterialNode, Entry> entries = new();
        readonly WhimShaderPreviewModes previewModes = new();
        readonly HashSet<AbstractMaterialNode> watched = new();
        readonly HashSet<AbstractMaterialNode> affected = new();
        // Reconnects, dynamic port changes and newly attached views can all
        // request the same traversal before this editor update finishes.
        readonly HashSet<Entry> dirtyDependencies = new();
        readonly HashSet<AbstractShaderProperty> changedProperties = new();
        bool reconcile;
        internal bool HasPresentationChanges { get; private set; }
        internal void ParameterChanged(AbstractShaderProperty property) => changedProperties.Add(property);
        internal void RefreshPorts(AbstractMaterialNode node) => presentation.RefreshPorts(node);
        internal Action<AbstractMaterialNode> OpenPreviewSettings { set => presentation.OpenPreviewSettings = value; }

        readonly List<MaterialSlot> finalSlots = new();
        readonly Entry final;
        readonly Action changed;
        readonly VisualElement viewport;
        readonly StyleSheet sheet;
        readonly MasterPreviewView nativeMaster;
        readonly StyleEnum<DisplayStyle> nativeDisplay;
        readonly bool addedSheet;
        List<BlockNode> temporaryBlocks;
        bool propertiesDirty = true, topologyDirty = true, settingsDirty = true, disposed, updating;
        bool propertiesValid;
        float frameTime;
        bool timeBound;

        internal GraphData Graph => graph;
        internal GraphEditorView Editor => editor;
        internal int BindingRefreshes => presentation.BindingRefreshes;
        internal IReadOnlyList<WhimShaderRerouteView> RerouteViews => presentation.rerouteViews;
        internal int DependencyBuilds { get; private set; }
        internal int Generations { get; private set; }
        internal int ShaderBuildCount { get; private set; }
        internal int HeightDispatches => renderer.HeightDispatches;
        internal int RawRenderCount { get; private set; }
        internal int DisplayRenderCount { get; private set; }
        internal int DisplayRevision(AbstractMaterialNode node) => node == null ? final.revision :
            entries.TryGetValue(node, out var entry) ? entry.revision : 0;
        internal int OwnedTextureCount => spareTargets.Count * 2 + (final.raw != null ? 1 : 0) + (final.display != null ? 1 : 0) +
            entries.Values.Sum(e => (e.raw != null ? 1 : 0) + (e.display != null ? 1 : 0));
        internal int NodePreviewCount => entries.Count;
        internal int PresentationPreviewCount => presentation.Previews.Count();
        internal string FinalError => final.error;
        internal bool HasNodeChanges { get; private set; }
        internal bool HasCodeChanges { get; private set; }
        internal bool InterpolatorEdited { get; private set; }
        internal int EditVersion { get; private set; }
        internal bool ValuesOnly => HasNodeChanges && dirtyDependencies.Count == 0 && !topologyDirty && !settingsDirty && !reconcile && propertiesValid;
        internal void InvalidateFinal()
        {
            propertiesDirty = true;
            final.Invalidate(true);
        }
        internal bool IsPreviewVisible(AbstractMaterialNode node) => node == null ? final.Visible :
            entries.TryGetValue(node, out var entry) && entry.Visible;

        internal void SetNodeSettings(AbstractMaterialNode node, WhimShaderNodePreviewSettings settings)
            => presentation.SetPreviewSettings(node, settings);
        internal WhimShaderPreviewMode EffectiveMode(AbstractMaterialNode node) => node == null ? final.settings.mode :
            entries.TryGetValue(node, out var entry) ? entry.settings.mode : previewModes.Resolve(node);
        internal void SetFinalPreviewSettings(WhimShaderNodePreviewSettings settings) => SetFinalSettings(settings);
        internal void SetEdgeConnectorListener(IEdgeConnectorListener listener) => presentation.SetEdgeConnectorListener(listener);

        // Borrowed textures for parent validation/readback; callers must not destroy or retain them across Dispose.
        internal bool TryGetPreview(AbstractMaterialNode node, out RenderTexture raw, out RenderTexture display,
            out string error, out bool pending, out bool ownsShader)
        {
            Entry entry = node == null ? final : entries.TryGetValue(node, out var found) ? found : null;
            raw = entry?.raw; display = entry?.display; error = entry?.error;
            pending = entry == null || entry.codeDirty || entry.compiling || entry.rawDirty || entry.displayDirty;
            ownsShader = entry?.shader != null;
            return entry != null;
        }

        internal string DescribePreview(AbstractMaterialNode node)
        {
            Entry entry = node == null ? final : entries.TryGetValue(node, out var found) ? found : null;
            if (entry == null) return "No presentation binding";
            return $"visible={entry.Visible}; bounds={entry.surface.worldBound}; shader={entry.shader?.name}; " +
                $"compiling={entry.compiling}; codeDirty={entry.codeDirty}; error={entry.error}; " +
                $"rawDirty={entry.rawDirty}; displayDirty={entry.displayDirty}; timed={entry.timed}; " +
                $"attached={entry.surface.panel != null}; imageVisible={entry.image.visible}; " +
                $"imageDisplay={entry.image.resolvedStyle.display}; imageTint={entry.image.tintColor}";
        }

        internal WhimShaderPreviewService(GraphData graph, GraphEditorView editor, VisualElement viewport,
            ShaderGraphWorkspaceLayout layout, Action savePlacement, Action changed, WhimShaderDiagnostics diagnostics = null)
        {
            this.graph = graph; this.editor = editor; this.viewport = viewport; this.changed = changed;
            this.diagnostics = diagnostics;
            try
            {
            sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(WhimShaderWindow.PackagePath + "/Editor/UI/Preview/WhimShaderPreview.uss");
            addedSheet = sheet != null && !viewport.styleSheets.Contains(sheet);
            if (addedSheet) viewport.styleSheets.Add(sheet);
            if (WhimFullscreen.Is(graph)) fullscreen = new WhimFullscreenPreview();
            finalPanel = new WhimShaderFinalPreviewPanel(layout, graph.isSubGraph, SetFinalSettings, savePlacement,
                fullscreen == null ? null : (input, texture, camera) =>
                {
                    fullscreen.Select(input, texture, camera);
                    final.Invalidate(false);
                    foreach (var item in entries.Values) item.Invalidate(false);
                    NextDelay = 0;
                });
            final = new Entry(this, graph.outputNode, true, finalPanel.Surface, finalPanel.Image);
            finalPanel.PassChanged = SelectPreviewPass;
            finalPanel.HighlightChanged = () =>
            {
                marksDirty = true;
                NextDelay = 0;
            };
            finalPanel.MeshChanged = SelectMesh;
            finalPanel.StageChanged = SelectStage;
            finalPanel.SetMesh(graph.previewData.serializedMesh.mesh);
            RefreshPasses();
            nativeMaster = editor.Q<MasterPreviewView>("masterPreview");
            if (nativeMaster != null) { nativeDisplay = nativeMaster.style.display; nativeMaster.style.display = DisplayStyle.None; }
            viewport.Add(finalPanel);
            presentation = WhimShaderNodePresentation.Attach(editor, PresentationChanged, diagnostics);
            presentation.PresentPreview = RequestNode;
            presentation.PreviewCreated += AddNode;
            presentation.PreviewRemoved += RemoveNode;
            SynchronizePresentations();
            AssemblyReloadEvents.beforeAssemblyReload += Dispose;
            WhimShaderFunctionImports.SourceChanged += QueueSourceChange;
            EditorApplication.quitting += Dispose;
            SynchronizeNodes(true);
            RefreshSettings();
            }
            catch { Dispose(); throw; }
        }

        internal void SelectMesh(Mesh mesh)
        {
            if (mesh == graph.previewData.serializedMesh.mesh) return;
            graph.previewData.serializedMesh.mesh = mesh;
            finalPanel.SetMesh(mesh);
            if (final.settings.mode == WhimShaderPreviewMode.ThreeD) final.Invalidate(false);
            foreach (var entry in entries.Values)
                if (entry.settings.mode == WhimShaderPreviewMode.ThreeD) entry.Invalidate(false);
            HasPresentationChanges = true;
            NextDelay = 0;
            changed?.Invoke();
        }

        internal void SelectStage(WhimPreviewStage stage)
        {
            hasGeometryStage = !graph.isSubGraph && WhimGeometryStack.Block(graph) != null;
            if (graph.isSubGraph || final.settings.mode != WhimShaderPreviewMode.ThreeD ||
                (stage == WhimPreviewStage.Geometry && !hasGeometryStage)) stage = WhimPreviewStage.Fragment;
            finalPanel.SetStage(stage, hasGeometryStage);
            if (stage == passPreview.stage) return;
            passPreview = new WhimPassPreview(customPasses, passPreview.Id, stage);
            final.Invalidate(true);
            NextDelay = 0;
        }

        void SetFinalSettings(WhimShaderNodePreviewSettings value)
        {
            WhimShaderNodePresentationMetadata.WriteFinal(graph, value);
            HasPresentationChanges = true;
            settingsDirty = true;
            changed?.Invoke();
        }

        void PresentationChanged() { HasPresentationChanges = settingsDirty = true; changed?.Invoke(); }
        WhimShaderPreviewHistory history;
        readonly Dictionary<Entry, (HashSet<string> ids, WhimShaderNodePreviewSettings settings)> settled = new();

        // The window checks GraphObject.wasUndoRedoPerformed before calling us.
        // Global Undo also fires for edits to another graph, object or selection.
        internal void BeginHistoryRestore()
        {
            history = null;
            settled.Clear();
            // An immediate Undo can arrive before a layout notification is consumed.
            // Actual preview settings changes still block reuse via settingsDirty.
            if (!HasNodeChanges && !topologyDirty && !settingsDirty &&
                dirtyDependencies.Count == 0 && !graph.addedEdges.Any() && !graph.removedEdges.Any() &&
                !graph.addedNodes.Any() && !graph.removedNodes.Any() && !graph.addedInputs.Any() && !graph.removedInputs.Any())
            {
                history = WhimShaderPreviewHistory.Capture(graph);
                if (history != null)
                {
                    Remember(final);
                    foreach (var entry in entries.Values) Remember(entry);
                }
            }
            changedProperties.Clear();
            edits.Clear(); directNodes.Clear(); hasEditPosition = false;
            viewportDirty = orderDirty = true;
            nextAnimation = 0;
            reconcile = true;
            propertiesDirty = topologyDirty = settingsDirty = true;
            InvalidateAll(true);

            void Remember(Entry entry)
            {
                if (entry.codeDirty || entry.rawDirty || entry.displayDirty || entry.compiling || entry.error != null ||
                    entry.shader == null || entry.material == null || entry.raw == null || entry.display == null ||
                    !entry.raw.IsCreated() || !entry.display.IsCreated() || entry.timed) return;
                history.Remember(entry.dependencies);
                settled.Add(entry, (new HashSet<string>(entry.dependencies.Select(n => n.objectId)), entry.settings));
            }
        }

        // This editor disables PreviewManager.RenderPreviews. Keep SG's view
        // bindings and wrappers intact, but drop the unused color/depth storage.
        static void ReleasePlaceholder(PreviewRenderData data)
        {
            var target = data?.renderTexture;
            if (target != null && data.texture == null && target.IsCreated()) target.Release();
        }

        // Reconcile the complete set only when attaching or after Unity
        // has deserialized a replacement graph with the same serialized ids.
        void SynchronizeNodes(bool full)
        {
            var manager = editor.previewManager;
            ReleasePlaceholder(manager.masterRenderData);
            if (full)
            {
                foreach (var node in graph.GetNodes<AbstractMaterialNode>()) Watch(node);
                foreach (var node in watched.ToArray())
                    if (!ReferenceEquals(graph.GetNodeFromId(node.objectId), node)) Forget(node);
                topologyDirty = propertiesDirty = settingsDirty = true;
            }
            else
            {
                foreach (var node in graph.removedNodes) Forget(node);
                foreach (var node in graph.addedNodes) Watch(node);
            }

            if (full || graph.addedNodes.Any(n => n is BlockNode) || graph.removedNodes.Any(n => n is BlockNode))
                SelectStage(passPreview.stage);

            if (graph.addedInputs.Any() || graph.removedInputs.Any())
            {
                propertiesDirty = true;
                // A pasted uniform has a fresh, sanitized reference. Existing
                // property nodes still read their original bindings. Custom HLSL
                // and subgraphs can read names without a visible property wire.
                if (graph.removedInputs.Any() || !graph.addedNodes.Any() ||
                    graph.addedInputs.Any(input => input is not AbstractShaderProperty p || !WhimShaderPreviewProperties.IsUniform(p)) ||
                    watched.Any(n => n is CustomFunctionNode or SubGraphNode))
                {
                    topologyDirty = settingsDirty = true;
                    InvalidateAll(true);
                }
            }

            void Watch(AbstractMaterialNode node)
            {
                ReleasePlaceholder(manager.GetPreviewRenderData(node));
                if (!watched.Add(node)) return;
                if (node is WhimShaderRerouteNode sw) reroutes.Add(sw);
                if (node is UnityPBRNode pbr) materials.Add(pbr);
                if (node is WhimShaderPassSwitchNode ps) passSwitches.Add(ps);
                if (WhimGeometryStack.NeedsGenerationCopy(node)) specialVertexNodes++;
                node.RegisterCallback(OnModified);
                StructureChanged(node);
            }

            void Forget(AbstractMaterialNode node)
            {
                if (!watched.Remove(node)) return;
                previewModes.Clear();
                directNodes.Remove(node);
                if (node is WhimShaderRerouteNode sw) reroutes.Remove(sw);
                if (node is UnityPBRNode pbr) materials.Remove(pbr);
                if (node is WhimShaderPassSwitchNode ps) passSwitches.Remove(ps);
                if (WhimGeometryStack.NeedsGenerationCopy(node)) specialVertexNodes--;
                node.UnregisterCallback(OnModified);
                if (entries.Remove(node, out var entry)) ReleaseEntry(entry);
                StructureChanged(node);
            }

            void StructureChanged(AbstractMaterialNode node)
            {
                propertiesDirty = true;
                // Blocks feed the final pass without an explicit edge. Custom
                // interpolators may also acquire or lose an implicit upstream link.
                if (node is BlockNode block)
                {
                    final.Invalidate(true);
                    dirtyDependencies.Add(final);
                    if (block.isCustomBlock) { topologyDirty = true; InvalidateAll(true); }
                }
                if (graph.isSubGraph) settingsDirty = true;
            }
        }

        void RefreshDependencies()
        {
            if (!ReferenceEquals(final.node, graph.outputNode))
            { final.node = graph.outputNode; final.Invalidate(true); topologyDirty = settingsDirty = true; }
            if (settingsDirty || topologyDirty || dirtyDependencies.Count != 0) previewModes.Clear();
            if (settingsDirty) RefreshSettings();
            if (topologyDirty)
            {
                topologyDirty = false; BuildDependencies(final);
                foreach (var entry in entries.Values) BuildDependencies(entry);
            }
            else
                foreach (var entry in dirtyDependencies) BuildDependencies(entry);
            dirtyDependencies.Clear();
        }

        void RestoreBindings()
        {
            // Keep successful resources alive until the replacement views have
            // their own settings and dependency closures. Never transfer live jobs.
            var passes = new List<Entry>();
            try
            {
                foreach (var old in watched)
                {
                    var restored = graph.GetNodeFromId(old.objectId);
                    if (restored == null || ReferenceEquals(restored, old) || restored.GetType() != old.GetType()) continue;
                    if (!entries.TryGetValue(old, out var entry) || entry.compiling || entry.shader == null ||
                        entry.material == null || entry.source == null || entry.error != null) continue;
                    entries.Remove(old);
                    passes.Add(entry);
                }
                SynchronizeNodes(true);
                RefreshPasses();
                presentation.Refresh();
                SynchronizePresentations();
                RefreshDependencies();
                var restoredState = history == null ? null : WhimShaderPreviewHistory.Capture(graph);
                Reuse(final, final);
                foreach (var old in passes)
                {
                    var restored = graph.GetNodeFromId(old.node.objectId);
                    if (restored == null || !entries.TryGetValue(restored, out var fresh) || fresh.shader != null) continue;
                    // If the stamps differ, BuildShader still checks exact source
                    // equality before deciding whether to submit a new program.
                    fresh.shader = old.shader;
                    fresh.material = old.material;
                    fresh.source = old.source;
                    fresh.compilePass = old.compilePass;
                    old.shader = null;
                    old.material = null;
                    Reuse(old, fresh);
                }

                void Reuse(Entry old, Entry fresh)
                {
                    if (restoredState == null || !settled.TryGetValue(old, out var cached) ||
                        fresh.timed || !fresh.settings.Equals(cached.settings) || fresh.shader == null ||
                        ShaderUtil.ShaderHasError(fresh.shader) ||
                        !restoredState.Match(history, fresh.dependencies, cached.ids, out bool values)) return;
                    fresh.codeDirty = false;
                    fresh.buildingRevision = fresh.codeRevision;
                    if (old.reported) fresh.ReadWarnings();
                    if (!values) return;
                    if (!ReferenceEquals(old, fresh))
                    {
                        old.image.image = null;
                        fresh.raw = old.raw;
                        fresh.display = old.display;
                        old.raw = old.display = null;
                        fresh.heightDirty = old.heightDirty;
                        fresh.image.image = fresh.display;
                        fresh.image.tintColor = Color.white;
                        fresh.image.MarkDirtyRepaint();
                    }
                    fresh.rawDirty = fresh.displayDirty = false;
                    fresh.Message(null);
                }
            }
            finally
            {
                history = null;
                settled.Clear();
                foreach (var old in passes) ReleaseEntry(old);
            }
        }

        void InvalidateConnections()
        {
            marksDirty = true;
            // The consumer's expression changes, not the producer or its other consumers.
            // Collect both deltas before traversing the resulting graph, even for disconnects.
            propertiesDirty = true;
            affected.Clear();
            void Touch(IEdge edge)
            {
                if (watched.Contains(edge.outputSlot.node)) edits.Add(edge.outputSlot.node);
                if (!watched.Contains(edge.inputSlot.node)) return;
                if (edge.inputSlot.node is WhimShaderRerouteNode sw && edge.inputSlot.slotId != sw.Selected) return;
                if (edge.inputSlot.node is UnityPBRNode pbr && !pbr.Uses(edge.inputSlot.slotId)) return;
                edits.Add(edge.inputSlot.node);
                affected.Add(edge.inputSlot.node);
            }
            foreach (var edge in graph.removedEdges) Touch(edge);
            foreach (var edge in graph.addedEdges) Touch(edge);
            if (reroutes.Count != 0)
            {
                // Even for a disconnect the consumer belongs to the old active path.
                foreach (var entry in entries.Values)
                    if (entry.dependencies.Overlaps(affected)) Rewire(entry);
                if (final.dependencies.Overlaps(affected)) Rewire(final);
                if (graph.isSubGraph) settingsDirty = true;
                return;
            }
            PreviewManager.PropagateNodes(affected, PreviewManager.PropagationDirection.Downstream, affected);
            bool reachesOutput = false;
            foreach (var node in affected)
            {
                if (node is BlockNode || node == graph.outputNode) reachesOutput = true;
                if (entries.TryGetValue(node, out var entry)) Rewire(entry);
            }
            if (reachesOutput) Rewire(final);
            if (graph.isSubGraph) settingsDirty = true;

            void Rewire(Entry entry)
            {
                entry.Invalidate(true);
                dirtyDependencies.Add(entry);
            }
        }

        void OnModified(AbstractMaterialNode node, ModificationScope scope)
        {
            if (disposed) return;
            if (node is WhimShaderNodePresentationMetadata) { HasPresentationChanges = settingsDirty = true; return; }
            if (scope == ModificationScope.Graph && entries.TryGetValue(node, out var preview) &&
                preview.context.Settings.NativeMode != node.m_PreviewMode)
            {
                WhimShaderNodePresentationMetadata.InspectorChanged(node);
                HasPresentationChanges = settingsDirty = true;
                return;
            }
            if (entries.TryGetValue(node, out var local) && (scope == ModificationScope.Layout || local.expanded != node.previewExpanded))
            {
                geometryChanges.Add(local);
                if (active.Contains(local)) orderDirty = true;
            }
            if (scope == ModificationScope.Layout)
            {
                // Moving a node dirties GraphObject for save/Undo. Account for that
                // edit so the window's unknown-change fallback leaves the shader alone.
                HasPresentationChanges = true;
                return;
            }
            edits.Add(node);
            EditVersion++;
            HasNodeChanges = true;
            bool code = scope == ModificationScope.Graph || scope == ModificationScope.Topological;
            HasCodeChanges |= code;
            // A route can change outside the currently previewed pass.
            if (code && node is WhimShaderPassSwitchNode or WhimShaderRerouteNode or UnityPBRNode or BlockNode or CustomInterpolatorNode)
                marksDirty = true;
            if (!code && node is PropertyNode { property: { } property })
                changedProperties.Add(property);
            else propertiesDirty = true;
            if (node is BlockNode { isCustomBlock: true })
            {
                InterpolatorEdited = true;
                topologyDirty = true;
                InvalidateAll(true);
                return;
            }
            if (final.dependencies.Contains(node)) Invalidate(final);
            foreach (var entry in entries.Values)
                if (entry.dependencies.Contains(node)) Invalidate(entry);

            void Invalidate(Entry entry)
            {
                entry.Invalidate(code);
                if (code) dirtyDependencies.Add(entry);
            }
        }

        void InvalidateAll(bool code)
        {
            final.Invalidate(code);
            foreach (var entry in entries.Values) entry.Invalidate(code);
        }

        void RequestNode(AbstractMaterialNode node, Image nativeImage, WhimShaderNodePreviewSettings settings)
        {
            if (disposed) return;
            if (!entries.TryGetValue(node, out var entry))
            {
                var context = presentation.ContextFor(node);
                if (context == null) return;
                AddNode(context);
                entry = entries[node];
            }
            entry.SetNodeSettings(settings);
        }

        void AddNode(WhimShaderNodePreviewContext context)
        {
            if (disposed || context == null || context.Node?.owner != graph) return;
            if (entries.TryGetValue(context.Node, out var existing))
            {
                if (ReferenceEquals(existing.context, context)) return;
                ReleaseEntry(existing);
            }
            var entry = new Entry(this, context.Node, false, context.Surface, context.DisplayImage, context);
            entries[context.Node] = entry;
            entry.WatchGeometry();
            entry.SetNodeSettings(context.Settings);
            dirtyDependencies.Add(entry);
        }

        void ReleaseEntry(Entry entry)
        {
            dirtyDependencies.Remove(entry);
            if (!ReferenceEquals(graph.GetNodeFromId(entry.node.objectId), entry.node))
                RetireProgram(entry);
            entry.Dispose();
        }

        void SynchronizePresentations()
        {
            // Attach creates existing contexts before subscribers can register; later contexts can
            // arrive from a scheduled refresh or a native view replacement. Reconcile both paths.
            foreach (var context in presentation.Previews) AddNode(context);
        }

        void RemoveNode(WhimShaderNodePreviewContext context)
        {
            if (entries.TryGetValue(context.Node, out var entry) && ReferenceEquals(entry.context, context))
            { entries.Remove(context.Node); ReleaseEntry(entry); }
        }

        void RefreshSettings()
        {
            settingsDirty = false;
            finalSlots.Clear();
            if (graph.isSubGraph && graph.outputNode != null) graph.outputNode.GetInputSlots(finalSlots);
            var state = WhimShaderNodePresentationMetadata.ReadFinal(graph);
            if (fullscreen != null && state.mode == WhimShaderPreviewMode.ThreeD) state.mode = WhimShaderPreviewMode.Flat;
            bool hasSavedFinal = graph.GetNodes<WhimShaderNodePresentationMetadata>().Any(m =>
                m.previews != null && m.previews.Any(e => e != null && e.nodeId == WhimShaderNodePresentationMetadata.FinalId));
            if (!hasSavedFinal && finalSlots.Count > 0) state.outputSlotId = finalSlots[0].id;
            final.SetSettings(state);
            finalPanel.SetState(final.settings, finalSlots);
            SelectStage(passPreview.stage);
            foreach (var entry in entries.Values) entry.SetNodeSettings(WhimShaderNodePresentationMetadata.Read(entry.node));
        }

        void BuildDependencies(Entry entry)
        {
            DependencyBuilds++;
            if (!entry.isFinal && entry.context.Settings.mode == WhimShaderPreviewMode.Inherit)
                entry.SetNodeSettings(entry.context.Settings);
            var dependencies = entry.dependencies;
            dependencies.Clear();
            // Use the same implicit custom-interpolator links as native compilation.
            using (ActiveInputs())
            {
                if (entry.isFinal && customPasses is { Count: > 0 })
                    BuildPassPaths(dependencies);
                else
                {
                    if (entry.isFinal && !graph.isSubGraph)
                        foreach (var block in graph.GetNodes<BlockNode>()) dependencies.Add(block);
                    else if (entry.node != null) dependencies.Add(entry.node);
                    using var inputs = PreviewGeneration(entry);
                    PreviewManager.PropagateNodes(dependencies, PreviewManager.PropagationDirection.Upstream, dependencies);
                }
            }
            entry.timed = false;
            foreach (var node in dependencies)
                if (node.RequiresTime()) { entry.timed = true; break; }
            UpdateAnimation(entry);
        }

        /// <summary>Call after native HandleGraphChanges, before Graph.ClearChanges. Does not drive native rendering.</summary>
        internal void Update(bool deferBindings)
        {
            if (disposed || updating) return;
            updating = true;
            try
            {
                CheckProgramSources();
                bool structure = graph.addedNodes.Any() || graph.removedNodes.Any();
                if (reconcile)
                {
                    RestoreBindings();
                    reconcile = false;
                }
                else
                {
                    if (structure || graph.addedInputs.Any() || graph.removedInputs.Any()) SynchronizeNodes(false);
                    if (graph.addedEdges.Any() || graph.removedEdges.Any()) InvalidateConnections();
                    if (structure || !deferBindings) presentation.ApplyChanges(graph);
                    RefreshDependencies();
                }
                frameTime = Time.realtimeSinceStartup;
                timeBound = false;
                finalPanel.SetShown(!panelsHidden && editor.viewSettings.isPreviewVisible);
                UpdatePassMarks(structure);
                if (validationGuard?.SuspendDraws != true) Schedule();
            }
            finally { edits.Clear(); InterpolatorEdited = HasNodeChanges = HasCodeChanges = HasPresentationChanges = false; updating = false; }
        }

        readonly HashSet<AbstractMaterialNode> edits = new();
        Vector2 editPosition;
        bool hasEditPosition;
        double now, animationDelay, recentEditUntil;
        internal double NextDelay { get; private set; } = .05;
        internal bool WakeSoon => NextDelay == 0 || NextDelay < .05 && now < recentEditUntil;
        const double WorkSeconds = .004, MaxWait = .15, AnimationInterval = .1;
        const int MaxDraws = 8;
        // Once the final is ready, leave room for the second node shader in
        // a quiet tick. A single Generator call often costs more than 4 ms.
        const double PairSeconds = .012;

        // Panning across the graph should not flush a viewport the user was
        // working in. Keep separate bounded queues for transit and longer visits.
        // The final result and all currently visible roots are outside both limits.
        const double WorkingSeconds = 2;
        const int RecentLimit = 24, SpareLimit = 8;
        readonly List<Entry> transit = new(), working = new();
        readonly Stack<(RenderTexture raw, RenderTexture display)> spareTargets = new();
        internal int ReusedPairs { get; private set; }

        bool TakeTargets(int width, int height, out RenderTexture raw, out RenderTexture display)
        {
            while (spareTargets.Count > 0)
            {
                (raw, display) = spareTargets.Pop();
                if (raw != null && display != null && raw.width == width && raw.height == height &&
                    display.width == width && display.height == height && raw.IsCreated() && display.IsCreated())
                {
                    ReusedPairs++;
                    return true;
                }
                Entry.ReleaseTexture(ref raw);
                Entry.ReleaseTexture(ref display);
            }
            raw = display = null;
            return false;
        }

        void Schedule()
        {
            if (validationGuard?.Stopped == true) return;
            now = EditorApplication.timeSinceStartup;
            NextDelay = .05;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            double interval = EditorWindow.focusedWindow?.rootVisualElement?.Contains(viewport) == true
                ? AnimationInterval : 2 * AnimationInterval;
            bool finalVisible = final.Visible;
            PrepareQueue(Mathf.Max(1, EditorGUIUtility.pixelsPerPoint), interval);
            int builds = 2;
            if (validationGuard?.Light == true)
            {
                // Poll existing submissions before starting the next visible shader.
                bool pending = final.compiling && !final.codeDirty && finalVisible ||
                    work.Exists(e => e.compiling && !e.codeDirty);
                builds = pending ? 0 : 1;
            }
            int initial = DisplayRenderCount;
            // Limit the number of intermediate frames during a gesture. Once input
            // stops, use the remaining time budget to finish the whole visible set.
            int limit = HasNodeChanges ? MaxDraws : int.MaxValue;
            if (finalVisible)
            {
                bool building = final.codeDirty || final.compiling;
                UpdateEntry(final, ref builds);
                Observe(final);
                // Submit the final pass before starting node generation. If that took
                // the frame budget, let the Editor present/poll it before building more.
                if (building && final.error == null && (final.compiling || DisplayRenderCount > initial) &&
                    System.Diagnostics.Stopwatch.GetTimestamp() - start >= WorkSeconds * System.Diagnostics.Stopwatch.Frequency)
                {
                    NextDelay = 0;
                    return;
                }
            }
            else final.Message(null);

            int attempted = 0;
            foreach (var entry in work)
            {
                if (validationGuard?.Stopped == true) return;
                if (!active.Contains(entry)) continue;
                // Always give the closest edit a turn, even after a costly final pass.
                // Animated frames alone must never starve waiting static previews.
                bool pair = !HasNodeChanges && !final.compiling && !final.codeDirty &&
                    builds == 1 && entry.codeDirty;
                double budget = pair ? PairSeconds : WorkSeconds;
                if (attempted > 0 && (DisplayRenderCount - initial >= limit ||
                    System.Diagnostics.Stopwatch.GetTimestamp() - start >= budget * System.Diagnostics.Stopwatch.Frequency))
                {
                    NextDelay = 0;
                    break;
                }
                int before = DisplayRenderCount;
                int oldBuilds = builds;
                UpdateEntry(entry, ref builds);
                if (before != DisplayRenderCount || builds != oldBuilds) attempted++;
                Observe(entry);
            }
        }

        static int CompareWork(Entry a, Entry b)
        {
            int rank = a.rank.CompareTo(b.rank);
            if (rank != 0) return rank;
            if (a.rank == 0) return a.waitSince.CompareTo(b.waitSince);
            int distance = a.distance.CompareTo(b.distance);
            return distance != 0 ? distance : a.waitSince.CompareTo(b.waitSince);
        }

        void Observe(Entry entry)
        {
            if (entry.error == null && (entry.compiling || entry.codeDirty || entry.rawDirty || entry.displayDirty))
                NextDelay = Math.Min(NextDelay, entry.isFinal || now < recentEditUntil ? .006 : .025);
            else if (!entry.isFinal)
            {
                Dequeue(entry);
                if (entry.error == null && entry.timed) nextAnimation = Math.Min(nextAnimation, entry.NextFrame);
            }
        }

        bool RefreshProperties()
        {
            if (propertiesDirty || changedProperties.Count != 0)
            {
                try
                {
                    if (propertiesDirty || !propertiesValid || !properties.TryUpdate(changedProperties))
                    {
                        properties.Rebuild(graph, temporaryBlocks);
                        timeBound = false;
                    }
                    propertiesValid = true;
                }
                catch (Exception error)
                {
                    propertiesValid = false;
                    final.Fail(error.Message);
                    foreach (var entry in entries.Values) entry.Fail(error.Message);
                }
                finally { propertiesDirty = false; changedProperties.Clear(); }
            }
            if (propertiesValid && !timeBound)
            {
                properties.SetTime(frameTime);
                timeBound = true;
            }
            return propertiesValid;
        }

        void UpdateEntry(Entry entry, ref int buildBudget)
        {
            try
            {
                if (entry.codeDirty)
                {
                    if (buildBudget == 0) { entry.Pending(); NextDelay = 0; return; }
                    entry.codeDirty = false;
                    entry.error = null;
                    int submitted = ShaderBuildCount;
                    BuildShader(entry);
                    if (ShaderBuildCount != submitted) buildBudget--;
                }
                if (validationGuard?.Stopped == true || !string.IsNullOrEmpty(entry.error)) return;
                Material material = entry.material;
                if (material == null) { entry.Pending(); return; }
                if (entry.compiling && !FinishCompilation(entry)) return;
                if (entry.TimeDue) entry.rawDirty = true;
                if (!entry.EnsureTextures()) { entry.Pending(); return; }
                if (entry.rawDirty)
                {
                    if (!RefreshProperties() || validationGuard?.Stopped == true) return;
                    properties.ApplyMaterialOnlyProperties(material);
                    using (WhimShaderPerformance.MeasureStage(graph, Stage.Raw))
                    {
                        if (entry.isFinal && fullscreen != null)
                            fullscreen.Draw(material, properties.Block, entry.raw, entry.compilePass);
                        else
                        {
                            fullscreen?.Bind(properties.Block);
                            renderer.RenderMaterial(material, properties.Block, entry.settings.mode, entry.raw,
                                entry.isFinal && !graph.isSubGraph, entry.overlays, graph.previewData.serializedMesh.mesh,
                                entry.isFinal && hasGeometryStage);
                        }
                    }
                    entry.DrewFrame(); RawRenderCount++;
                    entry.rawDirty = false; entry.heightDirty = entry.displayDirty = true;
                }
                if (entry.displayDirty)
                {
                    if (validationGuard?.Stopped == true) return;
                    using (WhimShaderPerformance.MeasureStage(graph, Stage.Display))
                        renderer.Render(entry.raw, entry.display, entry.settings.mode, entry.settings.EffectiveMask,
                            entry.settings.heightChannel, entry.settings.heightScale, entry.settings.heightTexture,
                            entry.settings.highlightOutOfRange, encodeGamma: entry.isFinal,
                            canvasSize: new Vector2Int(entry.raw.width, entry.raw.height), updateHeight: entry.heightDirty);
                    entry.heightDirty = entry.settings.mode != WhimShaderPreviewMode.Height;
                    DisplayRenderCount++; entry.revision++; entry.displayDirty = false;
                    entry.image.image = entry.display; entry.image.tintColor = Color.white; entry.image.MarkDirtyRepaint();
                }
                entry.Message(null);
            }
            catch (Exception error)
            {
                if (entry.compiling) entry.ReleaseShader();
                entry.Fail(error.Message);
            }
        }

        bool FinishCompilation(Entry entry)
        {
            // A compile may finish after a port change, Undo or a replacement wire.
            // Discard the obsolete pass and its diagnostics before looking at the result.
            if (entry.buildingRevision != entry.codeRevision)
            {
                entry.ReleaseShader();
                return true;
            }
            if (ShaderUtil.ShaderHasError(entry.shader))
            {
                entry.compiling = false;
                var errors = ShaderUtil.GetShaderMessages(entry.shader);
                entry.Fail(string.Join("\n", errors.Select(m => m.message)), errors);
                return false;
            }
            if (!entry.PassesCompiled())
            { entry.Pending(); return false; }
            entry.compiling = false;
            entry.material.shader = entry.shader;
            entry.ReadWarnings();
            return true;
        }

        void BuildShader(Entry entry)
        {
            Generations++;
            var root = entry.isFinal ? graph.outputNode : entry.node;
            if (entry.isFinal && !graph.isSubGraph) renderer.EnsurePipeline();
            MaterialSlot slot = null;
            bool adapt = false;
            if (root != null)
            {
                slot = root is SubGraphOutputNode
                    ? root.FindInputSlot<MaterialSlot>(entry.settings.outputSlotId)
                    : root.FindOutputSlot<MaterialSlot>(entry.settings.outputSlotId);
                if (!WhimShaderPreviewSource.Supports(slot))
                    throw new InvalidOperationException("Choose an existing numeric output for this preview.");
                // Preserve SG's exact default remap for its usual first numeric output.
                // Other ports, previewless nodes and float4 alpha use our existing adapter.
                adapt = root is SubGraphOutputNode || slot.concreteValueType == ConcreteSlotValueType.Vector4 ||
                    root.GetOutputSlots<MaterialSlot>().FirstOrDefault()?.id != slot.id ||
                    !(root.hasPreview || root.hasUserAuthoredCode) || !MaterialNodeView.IsPreviewable(root);
            }
            string source;
            using (WhimShaderPerformance.MeasureStage(graph, Stage.Generate))
            {
                var name = "Hidden/WhimShader/Presentation/" + (root?.objectId ?? "Final");
                Generator generated;
                if (root == null && specialVertexNodes > 0)
                    generated = WhimShaderRerouteNode.Generate(graph, null, GenerationMode.Preview, name, adapt, passPreview);
                else
                {
                    using var activeInputs = ActiveInputs();
                    using var passes = PreviewGeneration(entry);
                    generated = new Generator(graph, root, GenerationMode.Preview, name, humanReadable: adapt);
                }
                source = WhimShaderPreviewSource.Prepare(generated.generatedShader, root, adapt ? slot.id : null);
                if (fullscreen != null) source = WhimFullscreenPreview.BindNativeBuffer(source);
                if (entry.isFinal && root == null)
                {
                    temporaryBlocks = generated.temporaryBlocks;
                    propertiesDirty = true;
                }
            }
            if (validationGuard?.Stopped == true) return;
            if (string.IsNullOrEmpty(source)) throw new InvalidOperationException("No preview source was generated.");
            // A wire can return to the same expression while its first submission
            // is in flight. Only exact source equality lets that submission survive.
            if (entry.source == source && entry.shader != null && entry.material != null && !ShaderUtil.ShaderHasError(entry.shader))
            {
                entry.buildingRevision = entry.codeRevision;
                if (!entry.compiling) entry.ReadWarnings();
                return;
            }
            if (entry.compiling) entry.ReleaseShader();
            using var timing = WhimShaderPerformance.MeasureStage(graph, Stage.Submit);
            bool previousAsync = ShaderUtil.allowAsyncCompilation;
            try
            {
                ShaderUtil.allowAsyncCompilation = true;
                var cached = TakeProgram(source, entry.isFinal);
                RetireProgram(entry);
                if (cached != null)
                {
                    entry.ReleaseShader();
                    entry.shader = cached;
                }
                else if (entry.shader == null)
                {
                    entry.shader = ShaderUtil.CreateShaderAsset(source, false);
                    entry.shader.hideFlags = HideFlags.HideAndDontSave;
                }
                else
                {
                    ShaderUtil.ClearCachedData(entry.shader); ShaderUtil.ClearShaderMessages(entry.shader);
                    ShaderUtil.UpdateShaderAsset(entry.shader, source, false);
                }
                // Like SG's BeginCompile, reset keyword state when replacing a shader.
                if (entry.material != null) Object.DestroyImmediate(entry.material);
                entry.material = new Material(entry.shader) { hideFlags = HideFlags.HideAndDontSave };
                if (entry.isFinal && !graph.isSubGraph)
                {
                    foreach (var target in graph.activeTargets) if (target.IsActive()) target.ProcessPreviewMaterial(entry.material);
                    entry.material.SetVector("unity_SpriteProps", new Vector4(1, 1, -1, 0));
                    entry.material.SetVector("unity_SpriteColor", Vector4.one);
                    entry.material.SetVector("_RendererColor", Vector4.one);
                }
                if (entry.material.passCount == 0) throw new InvalidOperationException("Preview shader has no supported passes.");
                entry.compilePass = 0;
                if (entry.isFinal && !graph.isSubGraph)
                {
                    foreach (string name in new[] { "Whim Forward", "Universal Forward", "Universal Forward Only", "Universal2D" })
                    {
                        int pass = entry.material.FindPass(name);
                        if (pass >= 0) { entry.compilePass = pass; break; }
                    }
                }
                if (validationGuard?.Stopped == true) return;
                entry.overlays = entry.isFinal && passPreview.combined ?
                    new WhimPreviewRenderer.Overlays(entry.material, customPasses) : null;
                if (cached != null && entry.PassesCompiled())
                {
                    entry.buildingRevision = entry.codeRevision;
                    entry.source = source;
                    ProgramHits++;
                    entry.ReadWarnings();
                    return;
                }
                ShaderUtil.CompilePass(entry.material, entry.compilePass);
                if (entry.overlays != null)
                    foreach (var index in entry.overlays.indices) ShaderUtil.CompilePass(entry.material, index);
                // A URP renderer may request depth on its first draw. Queue these
                // variants behind forward rather than compiling inside Camera.Render.
                // Only the visible color passes gate presentation.
                if (entry.isFinal && !graph.isSubGraph)
                    for (int pass = 0; pass < entry.material.passCount && validationGuard?.Stopped != true; ++pass)
                        if (pass != entry.compilePass && entry.material.GetPassName(pass).ToUpperInvariant() is "DEPTHONLY" or "DEPTHNORMALS" or "DEPTHNORMALSONLY")
                            ShaderUtil.CompilePass(entry.material, pass);
                entry.buildingRevision = entry.codeRevision;
                entry.source = source; entry.compiling = true; ShaderBuildCount++;
            }
            finally { ShaderUtil.allowAsyncCompilation = previousAsync; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            ClearPassMarks();
            fullscreen?.Dispose();
            ClearPrograms();
            AssemblyReloadEvents.beforeAssemblyReload -= Dispose;
            WhimShaderFunctionImports.SourceChanged -= QueueSourceChange;
            EditorApplication.quitting -= Dispose;
            foreach (var node in watched) node.UnregisterCallback(OnModified);
            watched.Clear();
            reroutes.Clear();
            materials.Clear();
            passSwitches.Clear();
            specialVertexNodes = 0;
            if (presentation != null)
            {
                presentation.PresentPreview = null;
                presentation.PreviewCreated -= AddNode;
                presentation.PreviewRemoved -= RemoveNode;
            }
            foreach (var entry in entries.Values) entry.Dispose();
            ClearQueue();
            previewModes.Clear();
            entries.Clear(); final?.Dispose();
            while (spareTargets.Count != 0)
            {
                var pair = spareTargets.Pop();
                Entry.ReleaseTexture(ref pair.raw);
                Entry.ReleaseTexture(ref pair.display);
            }
            presentation?.Dispose(); finalPanel?.Dispose(); renderer.Dispose();
            if (nativeMaster != null) nativeMaster.style.display = nativeDisplay;
            if (addedSheet) viewport.styleSheets.Remove(sheet);
            temporaryBlocks = null;
        }

        sealed partial class Entry : IDisposable
        {
            readonly WhimShaderPreviewService owner;
            internal AbstractMaterialNode node;
            internal readonly bool isFinal;
            internal readonly VisualElement surface;
            internal readonly Image image;
            internal readonly WhimShaderNodePreviewContext context;
            internal readonly HashSet<AbstractMaterialNode> dependencies = new();
            internal WhimShaderNodePreviewSettings settings;
            bool hasSettings;
            internal bool codeDirty = true, rawDirty = true, displayDirty = true, heightDirty = true, timed, compiling;
            internal int compilePass;
            internal WhimPreviewRenderer.Overlays overlays;
            internal bool PassesCompiled()
            {
                if (!ShaderUtil.IsPassCompiled(material, compilePass)) return false;
                if (overlays != null)
                    foreach (var index in overlays.indices)
                        if (!ShaderUtil.IsPassCompiled(material, index)) return false;
                return true;
            }
            internal int revision;
            internal Material material;
            internal Shader shader;
            internal string source, error;
            internal RenderTexture raw, display;

            internal Entry(WhimShaderPreviewService owner, AbstractMaterialNode node, bool isFinal, VisualElement surface, Image image,
                WhimShaderNodePreviewContext context = null)
            {
                this.owner = owner; this.node = node; this.isFinal = isFinal; this.surface = surface; this.image = image;
                this.context = context;
            }

            internal bool Visible
            {
                get
                {
                    if (surface.panel == null || !surface.worldBound.Overlaps(owner.viewport.worldBound) || !surface.visible || surface.contentRect.width <= 0 || surface.contentRect.height <= 0 ||
                        !(isFinal ? owner.finalPanel.CanDraw && owner.editor.viewSettings.isPreviewVisible : node.owner != null && node.previewExpanded)) return false;
                    for (var element = surface; element != null && element != owner.viewport; element = element.parent)
                        if (element.resolvedStyle.display == DisplayStyle.None) return false;
                    return true;
                }
            }

            internal void SetNodeSettings(WhimShaderNodePreviewSettings value)
            {
                context.Settings = value;
                var requested = value.mode;
                if (requested == WhimShaderPreviewMode.Inherit)
                    value.mode = owner.previewModes.Resolve(node);
                context.View?.SetMode(requested, value.mode);
                SetSettings(value);
            }

            internal void SetSettings(WhimShaderNodePreviewSettings value)
            {
                value.mode = (WhimShaderPreviewMode)Math.Clamp((int)value.mode, 0, 2);
                value.channel = (WhimShaderPreviewChannel)Math.Clamp((int)value.channel, 0, 4);
                value.heightChannel = (HeightPreviewRenderer.Channel)Math.Clamp((int)value.heightChannel, 0, 4);
                float scale = value.heightScale;
                value.heightScale = scale;
                if (!hasSettings || value.outputSlotId != settings.outputSlotId) Invalidate(true);
                if (!hasSettings || value.mode != settings.mode)
                {
                    rawDirty |= !hasSettings || (value.mode == WhimShaderPreviewMode.ThreeD) != (settings.mode == WhimShaderPreviewMode.ThreeD);
                    displayDirty = true;
                    if (error != null) Invalidate(true);
                }
                heightDirty |= !hasSettings || value.heightScale != settings.heightScale || value.heightChannel != settings.heightChannel;
                if (!hasSettings || value.EffectiveMask != settings.EffectiveMask || value.heightChannel != settings.heightChannel ||
                    value.heightScale != settings.heightScale || value.heightTexture != settings.heightTexture ||
                    value.highlightOutOfRange != settings.highlightOutOfRange)
                { displayDirty = true; if (error != null) Invalidate(true); }
                settings = value; hasSettings = true;
                if (rawDirty || displayDirty) owner.Enqueue(this);
            }

            internal bool direct => owner.directNodes.Contains(node);
            internal int rank;
            internal float distance;
            internal bool longVisit;
            internal double waitSince, visibleSince;
            internal int codeRevision, buildingRevision;
            double lastDraw;

            internal double NextFrame => lastDraw +
                (isFinal || direct && owner.now < owner.recentEditUntil ? .05 : owner.animationDelay);
            internal bool TimeDue => timed && owner.now >= NextFrame;

            internal bool NeedsUpdate(float density) => error == null &&
                (codeDirty || compiling || rawDirty || displayDirty || TimeDue || MissingTargets(density));

            internal bool MissingTargets(float density) =>
                raw == null || !raw.IsCreated() || display == null || !display.IsCreated() ||
                raw.width != Mathf.Clamp(Mathf.CeilToInt(128 * density), 32, 1024);

            internal void DrewFrame() => lastDraw = owner.now;

            internal void Invalidate(bool code)
            {
                if (error != null) { error = null; code = true; Message(null); }
                if (code) { codeDirty = true; codeRevision++; ClearDiagnostics(); }
                rawDirty = displayDirty = true;
                owner.Enqueue(this);
            }

            internal bool EnsureTextures()
            {
                float density = Mathf.Max(1, EditorGUIUtility.pixelsPerPoint);
                float width = isFinal ? surface.contentRect.width : 128;
                float height = isFinal ? surface.contentRect.height : 128;
                if (!ShaderGraphWorkspaceUI.Finite(width) || !ShaderGraphWorkspaceUI.Finite(height) || width <= 0 || height <= 0) return false;
                int w = Mathf.Clamp(Mathf.CeilToInt(width * density), 32, 1024);
                int h = Mathf.Clamp(Mathf.CeilToInt(height * density), 32, 1024);
                // Keep the snapshot's aspect as the floating panel is resized.
                if (isFinal && owner.fullscreen?.SquareInput == true) w = h = Math.Min(w, h);
                if (!isFinal && raw == null && display == null && owner.TakeTargets(w, h, out raw, out display))
                    rawDirty = displayDirty = heightDirty = true;
                if (raw == null || raw.width != w || raw.height != h || !raw.IsCreated())
                {
                    ReleaseTexture(ref raw);
                    var format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf) ? RenderTextureFormat.ARGBHalf : RenderTextureFormat.ARGBFloat;
                    raw = MakeTexture(w, h, format, RenderTextureReadWrite.Linear, "WhimShader raw preview");
                    rawDirty = displayDirty = true;
                }
                // WhimTex Height output is square and Image.ScaleToFit handles the panel aspect.
                // Switching Flat/Height must not release or rerender the raw material texture.
                if (settings.mode == WhimShaderPreviewMode.Height) w = h = Math.Max(w, h);
                if (display == null || display.width != w || display.height != h || !display.IsCreated())
                {
                    image.image = null;
                    owner.renderer.ReleaseTarget(display);
                    ReleaseTexture(ref display);
                    display = MakeTexture(w, h, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default, "WhimShader display preview");
                    displayDirty = true;
                }
                return true;
            }

            static RenderTexture MakeTexture(int width, int height, RenderTextureFormat format, RenderTextureReadWrite colorSpace, string name)
            {
                var texture = new RenderTexture(width, height, 0, format, colorSpace)
                { name = name, hideFlags = HideFlags.HideAndDontSave, useMipMap = false, autoGenerateMips = false,
                    filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, antiAliasing = 1 };
                if (texture.Create()) return texture;
                Object.DestroyImmediate(texture);
                throw new InvalidOperationException("Could not allocate an RGBA preview texture.");
            }

            internal void Pending() => Message(null, null, true);

            internal void Message(string text, string detail = null, bool pending = false)
            {
                if (isFinal) { owner.finalPanel.SetUpdating(pending); owner.finalPanel.SetMessage(text, detail); }
                else { context?.SetUpdating(pending); context?.SetMessage(text, detail); }
            }
            internal bool reported;
            void ClearDiagnostics()
            {
                if (!reported) return;
                owner.diagnostics?.SetMessages(this, null);
                reported = false;
            }

            internal void ReadWarnings()
            {
                if (owner.diagnostics != null && ShaderUtil.GetShaderMessageCount(shader) > 0)
                    Report(ShaderUtil.GetShaderMessages(shader));
            }

            void Report(ShaderMessage[] messages)
            {
                if (owner.diagnostics == null) return;
                string id = isFinal ? null : node.objectId;
                string group = isFinal ? "Final preview" : "Node preview";
                if (messages == null || messages.Length == 0) owner.diagnostics.SetError(this, error, group, id);
                else
                {
                    var list = new List<WhimShaderDiagnostics.Issue>(messages.Length);
                    foreach (var item in messages)
                    {
                        string pass = null;
                        if (string.IsNullOrEmpty(item.file))
                            WhimShaderDiagnostics.TryLine(source, item.line, out _, out _, out pass);
                        list.Add(WhimShaderDiagnostics.Compiler(item, group, id, fallbackPass: pass));
                    }
                    owner.diagnostics.SetMessages(this, list);
                }
                reported = true;
            }

            internal void Fail(string detail, ShaderMessage[] messages = null)
            {
                owner.validationGuard?.ReportError(detail);
                owner.Dequeue(this);
                error = detail; image.image = null; image.MarkDirtyRepaint();
                Report(messages);
                Message("Preview unavailable", detail);
            }

            internal void ReleaseShader()
            {
                if (material != null) Object.DestroyImmediate(material);
                if (shader != null) { ShaderUtil.ClearShaderMessages(shader); Object.DestroyImmediate(shader); }
                material = null; shader = null; source = null; compiling = false;
            }
            internal void Evict()
            {
                if (raw != null && display != null && owner.spareTargets.Count < SpareLimit)
                {
                    image.image = null;
                    owner.renderer.ReleaseTarget(display);
                    owner.spareTargets.Push((raw, display));
                    raw = display = null;
                }
                else ReleaseTextures();
                ReleaseShader();
                longVisit = false;
                // Preserve real errors until the next edit. Successful entries
                // must regenerate from the current graph when they return.
                if (error == null) Invalidate(true);
                heightDirty = true;
            }

            void ReleaseTextures()
            {
                image.image = null;
                owner.renderer.ReleaseTarget(display);
                ReleaseTexture(ref raw); ReleaseTexture(ref display);
            }
            internal static void ReleaseTexture(ref RenderTexture texture)
            {
                if (texture != null) { texture.Release(); Object.DestroyImmediate(texture); }
                texture = null;
            }
            public void Dispose()
            {
                StopWatching();
                ClearDiagnostics();
                ReleaseTextures(); ReleaseShader(); Message(null);
                dependencies.Clear();
            }
        }
    }
}
