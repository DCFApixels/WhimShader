// Adapted from WhimTex ShaderGraphWindow.Diagnostics and ShaderDiagnosticPassDetails.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Graphing.Util;
using UnityEditor.ShaderGraph;
using UnityEngine.UIElements;
using Severity = UnityEditor.Rendering.ShaderCompilerMessageSeverity;

namespace DCFApixels.WhimShader
{
    internal sealed class WhimShaderDiagnostics : Foldout
    {
        internal readonly struct Issue
        {
            internal readonly HelpBoxMessageType severity;
            internal readonly string message, nodeId, group, file;
            internal readonly int line;
            internal readonly bool generated;

            internal Issue(Severity severity, string message, string group, string nodeId = null,
                string file = null, int line = 0, bool generated = false)
                : this(severity == Severity.Error ? HelpBoxMessageType.Error : HelpBoxMessageType.Warning,
                    message, group, nodeId, file, line, generated) { }

            internal Issue(HelpBoxMessageType severity, string message, string group, string nodeId = null,
                string file = null, int line = 0, bool generated = false)
            {
                this.severity = severity;
                this.message = message;
                this.group = group;
                this.nodeId = nodeId;
                this.file = file;
                this.line = line;
                this.generated = generated;
            }
        }

        readonly Dictionary<object, List<Issue>> sources = new();
        readonly object validation = new(), imported = new(), failure = new();
        readonly ScrollView scroll = new(ScrollViewMode.Vertical);
        readonly Action<Issue> navigate;
        readonly HashSet<Issue> unique = new();
        bool dirty;
        internal int Count => unique.Count;

        internal WhimShaderDiagnostics(Action<Issue> navigate)
        {
            this.navigate = navigate;
            name = "graph-diagnostics";
            AddToClassList("whimshader-diagnostics");
            style.display = DisplayStyle.None;
            SetValueWithoutNotify(false);
            scroll.style.maxHeight = EditorGUIUtility.singleLineHeight * 10;
            Add(scroll);
            this.RegisterValueChangedCallback(evt =>
            {
                if (evt.target == this) ShowDetails();
            });
        }

        // Replace a producer's entire result. Clearing a preview must never clear
        // validation messages, a draft error or a different preview's diagnostics.
        internal void SetMessages(object producer, List<Issue> issues)
        {
            if (issues == null || issues.Count == 0) { dirty |= sources.Remove(producer); return; }
            sources[producer] = issues;
            dirty = true;
        }

        internal void SetError(object producer, string message, string group, string nodeId = null) =>
            SetMessages(producer, string.IsNullOrEmpty(message) ? null :
                new List<Issue> { new(Severity.Error, message, group, nodeId) });

        internal void ClearCompileMessages() { SetMessages(imported, null); ClearFailure(); }
        internal void SetImport(List<Issue> issues) => SetMessages(imported, issues);
        internal void SetFailure(string message) => SetError(failure, message, "Generated HLSL");
        internal void ClearFailure() => SetMessages(failure, null);

        internal void ReadGraph(MessageManager messages, GraphData graph)
        {
            List<Issue> list = null;
            foreach (var pair in messages.GetNodeMessages())
            {
                var id = string.IsNullOrEmpty(pair.Key) || pair.Key == graph.objectId ? null : pair.Key;
                if (id != null && graph.GetNodeFromId(id) == null) continue;
                foreach (var item in pair.Value)
                    (list ??= new()).Add(new Issue(item.severity, item.message, "Graph", id, item.file, item.line));
            }
            SetMessages(validation, list);
        }

        internal void Refresh(GraphData graph)
        {
            if (!dirty) return;
            dirty = false;
            unique.Clear();
            int errors = 0, warnings = 0;
            foreach (var list in sources.Values)
                foreach (var issue in list)
                {
                    if (string.IsNullOrWhiteSpace(issue.message) ||
                        issue.nodeId != null && graph.GetNodeFromId(issue.nodeId) == null || !unique.Add(issue)) continue;
                    if (issue.severity == HelpBoxMessageType.Error) errors++;
                    if (issue.severity == HelpBoxMessageType.Warning) warnings++;
                }
            style.display = Count == 0 ? DisplayStyle.None : DisplayStyle.Flex;
            text = $"Diagnostics   ·   Errors {errors}   ·   Warnings {warnings}   ·   Info {Count - errors - warnings}";
            currentGraph = graph;
            ShowDetails();
        }

        GraphData currentGraph;
        void ShowDetails()
        {
            scroll.Clear();
            if (!value || Count == 0) return;
            var passes = new Dictionary<string, List<Issue>>(StringComparer.Ordinal);
            foreach (var issue in unique)
            {
                if (!passes.TryGetValue(issue.group, out var list)) passes.Add(issue.group, list = new List<Issue>());
                list.Add(issue);
            }
            foreach (var pass in passes)
            {
                var heading = new Label(pass.Key);
                heading.AddToClassList("whimshader-pass");
                scroll.Add(heading);
                foreach (var issue in pass.Value)
                {
                    string node = issue.nodeId == null ? null : currentGraph.GetNodeFromId(issue.nodeId)?.name;
                    string where = issue.generated ? "Generated HLSL" : issue.file;
                    if (issue.line > 0) where = string.IsNullOrEmpty(where) ? $"Line {issue.line}" : $"{where}:{issue.line}";
                    string title = (node == null ? "" : node + "  ·  ") + (string.IsNullOrEmpty(where) ? "" : where + "  ·  ");
                    var box = new HelpBox(title + issue.message, issue.severity);
                    if (node != null || issue.generated)
                    {
                        box.AddToClassList("whimshader-diagnostic-link");
                        box.tooltip = node != null ? "Show node" : "Show line in Generated HLSL";
                        box.AddManipulator(new Clickable(() => navigate(issue)));
                    }
                    scroll.Add(box);
                }
            }
        }

        static readonly Regex PassDetails = new(@"\bPass:\s*([^,\r\n]+)", RegexOptions.IgnoreCase);

        // The line in an include, a preview shader or an SG validation message
        // belongs to a different document. Only accept lines of the main import.
        internal static Issue Compiler(ShaderMessage item, string group, string nodeId = null,
            string shader = null, string fallbackPass = null)
        {
            string pass = null;
            if (!string.IsNullOrEmpty(item.messageDetails))
            {
                var match = PassDetails.Match(item.messageDetails);
                if (match.Success) pass = match.Groups[1].Value.Trim();
            }
            bool mapped = TryLine(shader, item.line, out _, out _, out string sourcePass);
            if (mapped) pass ??= sourcePass;
            pass ??= fallbackPass;
            return new Issue(item.severity, item.message, string.IsNullOrEmpty(pass) ? group : group + "  ·  " + pass,
                nodeId, item.file, item.line, mapped);
        }

        internal static bool TryLine(string code, int line, out int start, out int end, out string pass)
        {
            start = end = 0;
            pass = null;
            if (line <= 0 || string.IsNullOrEmpty(code)) return false;
            for (int i = 1; i <= line; i++)
            {
                int next = code.IndexOf('\n', start);
                end = next < 0 ? code.Length : next;
                if (end > start && code[end - 1] == '\r') end--;
                var row = code.AsSpan(start, end - start).Trim();
                if (row.SequenceEqual("Pass".AsSpan()) || row.SequenceEqual("SubShader".AsSpan())) pass = null;
                if (row.StartsWith("Name ".AsSpan()))
                {
                    int first = row.IndexOf('"'), last = row.LastIndexOf('"');
                    if (first >= 0 && last > first) pass = row.Slice(first + 1, last - first - 1).ToString();
                }
                if (i == line) return true;
                if (next < 0) return false;
                start = next + 1;
            }
            return false;
        }
    }
}
