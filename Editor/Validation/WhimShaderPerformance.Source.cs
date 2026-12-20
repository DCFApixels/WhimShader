using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.ShaderGraph;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Issue = DCFApixels.WhimShader.WhimShaderDiagnostics.Issue;
using Severity = UnityEditor.Rendering.ShaderCompilerMessageSeverity;

namespace DCFApixels.WhimShader
{
    public sealed partial class WhimShaderWindow
    {
        // End of Light, on the same window after restoring the deleted branch.
        // No additional assets, shader submissions, simulated keystrokes or draws.
        internal async Task<object> CheckLightSource(AbstractMaterialNode node)
        {
            void Check(bool condition, string step)
            {
                validationGuard.Check();
                if (!condition) throw new InvalidOperationException("Light Generated HLSL: " + step);
            }
            async Task Layout()
            {
                for (int i = 0; i < 20; i++)
                {
                    validationGuard.Check();
                    Repaint();
                    await Task.Delay(25);
                    if (restoreCode == null && source?.layout.height > 0 && CodeScrollView?.verticalScroller.highValue > 0) return;
                }
                throw new InvalidOperationException("Light Generated HLSL: no scrolling code layout.");
            }

            int builds = previewService.ShaderBuildCount;
            Check(validationGuard.SuspendDraws && source == null && !sourceExpanded, "lazy creation");
            ResizeGeneratedCode(200);
            await Layout();
            const string query = "SurfaceDescriptionFunction";
            Check(source.isReadOnly && source.value.Contains(query) && source.multiline, "read-only source");
#if UNITY_6000_7_OR_NEWER
            Check(source.Q<ShaderCodeLineNumbers>() != null, "line numbers");
#endif
            source.Search.Open();
            source.Q<ToolbarSearchField>("codeSearchQuery").value = query;
            Check(source.Q<Label>("codeSearchCount").text.StartsWith("1 / ", StringComparison.Ordinal), "find");
            source.Search.Close();
            await Layout();
            int cursor = source.value.IndexOf(query, StringComparison.Ordinal);
            source.Focus();
            source.textSelection.SelectRange(cursor, cursor + query.Length);
            await Layout();
            RememberCodeSelection();
            var scroll = CodeScrollView;
            scroll.scrollOffset = new Vector2(0, Mathf.Min(scroll.verticalScroller.highValue, 64));
            float offset = scroll.scrollOffset.y;
            var original = source;
            ResizeGeneratedCode(VerticalRevealHandle.HeaderHeight);
            Check(source.parent == null && !sourceExpanded, "collapse");
            codePanel.value = true;
            await Layout();
            Check(source == original && source.textSelection.cursorIndex == cursor &&
                source.textSelection.selectIndex == cursor + query.Length, "selection after reopen");
            Check(offset > 0 && Mathf.Abs(CodeScrollView.scrollOffset.y - offset) < 2,
                $"scroll after reopen (requested {offset}, saved {codeScroll.y}, actual {CodeScrollView.scrollOffset.y})");

            // Insert a diagnostic through SG itself. Its native badges must get
            // both the error and its removal, even when another source remains.
            int before = diagnostics.Count;
            var provider = new object();
            var error = new ShaderMessage("Light node issue", Severity.Error);
            messages.AddOrAppendError(provider, node.objectId, error);
            messages.AddOrAppendError(provider, node.objectId, error);
            diagnostics.SetMessages(provider, new List<Issue> { new(Severity.Warning, "Light warning", "DepthOnly") });
            SyncEdit();
            diagnostics.value = true;
            Check(diagnostics.Count == before + 2 && !messages.nodeMessagesChanged, "combined messages and duplicate suppression");
            RevealDiagnostic(new Issue(Severity.Error, error.message, "Graph", node.objectId));
            Check(editor.graphView.selection.Contains(editor.graphView.GetNodeByGuid(node.objectId)), "node navigation");
            messages.ClearAllFromProvider(provider);
            SyncEdit();
            Check(diagnostics.Count == before + 1, "clear only the repaired producer");
            diagnostics.SetMessages(provider, null);

            // Only the importer layout can be addressed by a compiler line.
            importLines = true;
            string raw = GenerateSource();
            int target = raw.IndexOf(query, StringComparison.Ordinal);
            Check(target >= 0, "import format");
            int line = 1;
            for (int i = 0; i < target; i++) if (raw[i] == '\n') line++;
            Check(WhimShaderDiagnostics.TryLine(raw, line, out int start, out int end, out string pass) &&
                start <= target && end >= target + query.Length, "resolve generated line");
            Check(WhimShaderDiagnostics.TryLine("Pass\r\nName \"ShadowCaster\"\r\nexample", 3,
                out _, out _, out var shadow) && shadow == "ShadowCaster", "pass lookup");
            var item = new Issue(HelpBoxMessageType.Info, "Light location", pass ?? "Import", line: line, generated: true);
            diagnostics.SetImport(new List<Issue> { item });
            UpdateCodePanel();
            Check(diagnostics.Count == before + 1, "import diagnostics");
            RevealDiagnostic(item);
            Check(source.textSelection.cursorIndex == start && source.textSelection.selectIndex == end, "line navigation");
            codePanel.value = false;
            diagnostics.value = false;
            InvalidateSource();
            UpdateCodePanel();
            Check(diagnostics.Count == before && !importLines && source.parent == null, "invalidation");
            Check(previewService.ShaderBuildCount == builds, "unexpected preview compilation");
            return new { readOnly = true, search = query, retainedSelection = true, retainedScroll = offset,
                nodeNavigation = true, line, pass, cleared = true, previewBuilds = previewService.ShaderBuildCount - builds };
        }
    }
}
