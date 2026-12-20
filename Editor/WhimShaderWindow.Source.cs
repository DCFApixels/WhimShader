// Adapted from the Generated HLSL panel in WhimTex ShaderGraphWindow.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;
using UnityEngine;
using UnityEngine.UIElements;
using Issue = DCFApixels.WhimShader.WhimShaderDiagnostics.Issue;
using Severity = UnityEditor.Rendering.ShaderCompilerMessageSeverity;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        [SerializeField] bool sourceExpanded;
        [SerializeField] float sourceHeight = 220;
        Foldout codePanel;
        ShaderCodeField source;
        Label status;
        WhimShaderDiagnostics diagnostics;
        double sourceRefreshAt;
        int codeCursor, codeSelection;
        Vector2 codeScroll;
        IVisualElementScheduledItem restoreCode;
        IVisualElementScheduledItem captureSelection;
        bool importLines, graphDiagnosticsDirty;

        void CreateCodePanel()
        {
            diagnostics = new WhimShaderDiagnostics(RevealDiagnostic);
            rootVisualElement.Add(diagnostics);
            graphDiagnosticsDirty = true;
            codePanel = new Foldout { text = "Generated HLSL", name = "generated-hlsl-panel" };
            codePanel.SetValueWithoutNotify(sourceExpanded);
            codePanel.AddToClassList("whimshader-generated-source");
            var header = codePanel.Q<Toggle>();
            header.style.height = VerticalRevealHandle.HeaderHeight;
            header.Add(new VerticalRevealHandle(() => codePanel.resolvedStyle.height, ResizeGeneratedCode)
            { name = "generated-hlsl-resizer", tooltip = "Drag to resize or collapse Generated HLSL" });
            status = new Label("Ready") { name = "graph-compile-status", pickingMode = PickingMode.Ignore };
            status.AddToClassList("whimshader-compile-status");
            header.Add(status);
            codePanel.contentContainer.style.marginLeft = 0;
            codePanel.contentContainer.style.flexGrow = 1;
            codePanel.contentContainer.style.minHeight = 0;
            codePanel.RegisterValueChangedCallback(evt =>
            {
                if (evt.target != codePanel) return;
                sourceExpanded = evt.newValue;
                UpdateCodeLayout();
            });
            rootVisualElement.Add(codePanel);
            rootVisualElement.RegisterCallback<GeometryChangedEvent>(CodeGeometryChanged);
            diagnostics.RegisterCallback<GeometryChangedEvent>(CodeGeometryChanged);
            sourceRefreshAt = 0;
            UpdateCodeLayout();
        }

        void DisposeCodePanel()
        {
            if (codePanel == null) return;
            rootVisualElement.UnregisterCallback<GeometryChangedEvent>(CodeGeometryChanged);
            diagnostics.UnregisterCallback<GeometryChangedEvent>(CodeGeometryChanged);
            restoreCode?.Pause();
            restoreCode = null;
            captureSelection?.Pause();
            captureSelection = null;
            source = null;
            codePanel = null;
            status = null;
            diagnostics = null;
            importLines = false;
            codeCursor = codeSelection = 0;
            codeScroll = default;
        }

        float MaxCodeHeight()
        {
            float height = rootVisualElement.contentRect.height;
            if (!(height > 0)) height = position.height;
            float details = diagnostics.layout.height;
            return Mathf.Max(VerticalRevealHandle.HeaderHeight, height - 80f - (details > 0 ? details : 0));
        }

        void CodeGeometryChanged(GeometryChangedEvent evt)
        {
            if (evt.newRect.height != evt.oldRect.height) UpdateCodeLayout();
        }

        void ResizeGeneratedCode(float requested)
        {
            float maximum = MaxCodeHeight();
            sourceExpanded = !VerticalRevealHandle.ShouldCollapse(requested, maximum);
            if (sourceExpanded) sourceHeight = Mathf.Min(maximum, Mathf.Max(requested, VerticalRevealHandle.MinimumExpandedHeight));
            codePanel.SetValueWithoutNotify(sourceExpanded);
            UpdateCodeLayout();
        }

        void UpdateCodeLayout()
        {
            float maximum = MaxCodeHeight();
            bool show = sourceExpanded && maximum > VerticalRevealHandle.HeaderHeight;
            codePanel.style.height = show ? Mathf.Min(maximum, Mathf.Max(sourceHeight, VerticalRevealHandle.MinimumExpandedHeight))
                : VerticalRevealHandle.HeaderHeight;
            if (!show)
            {
                if (source?.parent == null) return;
                RememberCodePosition();
                restoreCode?.Pause();
                restoreCode = null;
                source.RemoveFromHierarchy();
                return;
            }
            if (source == null)
            {
                source = new ShaderCodeField { name = "generatedHLSL" };
                source.style.flexGrow = 1;
                source.style.height = 0;
                source.style.marginTop = source.style.marginBottom = 0;
#if UNITY_6000_7_OR_NEWER
                captureSelection = source.schedule.Execute(RememberCodeSelection);
                captureSelection.Pause();
                source.textSelection.OnCursorIndexChange += QueueCodeSelection;
                source.textSelection.OnSelectIndexChange += QueueCodeSelection;
#endif
            }
            if (source.parent != null) return;
            codePanel.Add(source);
            if (sourceRefreshAt < double.PositiveInfinity) RefreshSource();
            RestoreCodePosition(refocus: true);
        }

        ScrollView CodeScrollView => ((VisualElement)source.textEdition).GetFirstAncestorOfType<ScrollView>();

        void QueueCodeSelection() => captureSelection?.ExecuteLater(0);

        void RememberCodeSelection()
        {
            if (restoreCode != null || source?.parent == null) return;
            var focused = source?.panel?.focusController?.focusedElement as VisualElement;
            if (focused == null || source.SearchHasFocus || focused != source && !source.Contains(focused)) return;
            codeCursor = source.textSelection.cursorIndex;
            codeSelection = source.textSelection.selectIndex;
        }

        void RememberCodePosition()
        {
            if (restoreCode != null) return;
            RememberCodeSelection();
            codeScroll = CodeScrollView?.scrollOffset ?? default;
        }

        void RestoreCodePosition(bool reveal = false, bool refocus = false)
        {
            restoreCode?.Pause();
            int length = source.value?.Length ?? 0;
            int cursor = Mathf.Clamp(codeCursor, 0, length), selection = Mathf.Clamp(codeSelection, 0, length);
            if (reveal || refocus && cursor != selection) source.Focus();
            source.textSelection.SelectRange(cursor, selection);
            // On reattachment the first layout queues a native scroll-to-caret.
            // Apply our saved viewport after that pass, when the scroll range exists.
            void RestoreViewport()
            {
                restoreCode = null;
                if (CodeScrollView is not ScrollView scroll) return;
                if (reveal)
                {
#if UNITY_6000_7_OR_NEWER
                    Vector2 point = source.textSelection.GetCursorPositionFromStringIndex(cursor);
                    codeScroll = new Vector2(0, Mathf.Max(0, point.y - scroll.contentViewport.layout.height * .5f));
#else
                    codeScroll = scroll.scrollOffset;
#endif
                }
                scroll.scrollOffset = codeScroll;
            }
            restoreCode = source.schedule.Execute(() =>
                restoreCode = source.schedule.Execute(RestoreViewport).StartingIn(1));
        }

        void InvalidateSource(double delay = .2)
        {
            sourceRefreshAt = EditorApplication.timeSinceStartup + delay;
            importLines = false;
            diagnostics?.ClearCompileMessages();
            if (status != null) status.text = "Modified";
        }

        void UpdateCodePanel()
        {
            if (source?.parent != null && EditorApplication.timeSinceStartup >= sourceRefreshAt) RefreshSource();
            // GraphEditorView must consume fixed-node notifications first so SG clears its own badges.
            if (graphDiagnosticsDirty && !messages.nodeMessagesChanged)
            {
                graphDiagnosticsDirty = false;
                diagnostics.ReadGraph(messages, Graph);
            }
            diagnostics.Refresh(Graph);
        }

        void SetCode(string text)
        {
            if (source?.parent == null || source.value == text) return;
            RememberCodePosition();
            source.SetValueWithoutNotify(text ?? string.Empty);
            RestoreCodePosition();
        }

        void RefreshSource()
        {
            try { GenerateSource(); }
            catch (Exception error)
            {
                SetCode("// " + error.Message);
                ShowCodeFailure(error);
            }
        }

        string GenerateSource()
        {
            sourceRefreshAt = source?.parent == null ? 0 : double.PositiveInfinity;
            Graph.ValidateGraph();
            string text = Graph.isSubGraph ? "// Sub Graph functions are generated by their parent graph." :
                WhimShaderSwitcherNode.Generate(Graph, Graph.outputNode, GenerationMode.ForReals,
                    "WhimShader/" + Path.GetFileNameWithoutExtension(AuthoringPath), humanReadable: !importLines).generatedShader;
            diagnostics?.ClearFailure();
            SetCode(text);
            return text;
        }

        void ShowCodeFailure(Exception error)
        {
            if (status != null) status.text = "Failed";
            diagnostics?.SetFailure(error.Message);
        }

        void ReadImportDiagnostics()
        {
            if (diagnostics == null) return;
            diagnostics.ClearCompileMessages();
            bool valid = ValidImport(assetPath, Graph.isSubGraph, out var results);
            bool previouslyMapped = importLines;
            importLines = false;
            var issues = new List<Issue>();
            bool hasError = messages.HasSeverity(null, Severity.Error);
            bool warnings = messages.HasSeverity(null, Severity.Warning);
            string imported = null;
            foreach (var item in results)
            {
                bool local = item.line > 0 && (string.IsNullOrEmpty(item.file) ||
                    string.Equals(item.file.Replace('\\', '/'), assetPath, StringComparison.OrdinalIgnoreCase));
                if (local && imported == null)
                {
                    // ShaderGraph's readable mode inserts comments and blank lines.
                    // Only switch to the importer's numbering for a local diagnostic.
                    importLines = true;
                    try { imported = GenerateSource(); }
                    catch (Exception error)
                    {
                        // The asset has already been saved. A location lookup cannot undo that.
                        importLines = false;
                        imported = string.Empty;
                        diagnostics.SetFailure(error.Message);
                    }
                }
                issues.Add(WhimShaderDiagnostics.Compiler(item, "Import",
                    local ? null : NodeForInclude(item.file), local ? imported : null));
                warnings |= item.severity == Severity.Warning;
                hasError |= item.severity == Severity.Error;
            }
            if (!valid && !hasError)
                issues.Add(new Issue(Severity.Error, "No usable shader was imported. See the Unity Console for details.", "Import"));
            if (Graph.isSubGraph && valid && !hasError)
                issues.Add(new Issue(HelpBoxMessageType.Info, "Sub Graph validated. Open a parent shader to inspect its generated passes.", "Sub Graph"));
            diagnostics.SetImport(issues);
            if (previouslyMapped && !importLines) sourceRefreshAt = 0;
            status.text = !valid || hasError ? "Compilation failed" : warnings ? "Compiled with warnings" : "Compiled successfully";
        }

        string NodeForInclude(string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string id = AssetDatabase.AssetPathToGUID(path.Replace('\\', '/'));
            if (string.IsNullOrEmpty(id)) return null;
            string match = null;
            foreach (var function in Graph.GetNodes<CustomFunctionNode>())
            {
                if (WhimShaderPreviewImports.IncludeGuid(function) != id) continue;
                if (match != null) return null;
                match = function.objectId;
            }
            return match;
        }

        void RevealDiagnostic(Issue issue)
        {
            if (issue.nodeId != null)
            {
                var canvas = editor.graphView;
                var view = canvas.GetNodeByGuid(issue.nodeId);
                if (view == null) return;
                canvas.ClearSelection();
                canvas.AddToSelection(view);
                canvas.FrameSelection();
                return;
            }
            if (!issue.generated || !importLines) return;
            codePanel.value = true;
            if (source?.parent == null || !WhimShaderDiagnostics.TryLine(source.value, issue.line,
                out codeCursor, out codeSelection, out _)) return;
            RestoreCodePosition(true);
        }
    }
}
