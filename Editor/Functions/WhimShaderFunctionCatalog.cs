// Adapted from WhimTex ShaderGraphFunctionCatalog.cs and ShaderGraphWindow.Functions.cs.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.ShaderGraph;

namespace DCFApixels.WhimShader
{
    // Index file-backed functions only. The templates never join a live graph.
    // Changes invalidate the affected files, never rewrite existing instances.
    internal static class WhimShaderFunctionCatalog
    {
        internal const string Marker = "@whimshader-node";
        internal sealed class Entry
        {
            internal string path, menuPath;
            internal string[] title;
            internal WhimShaderCustomFunctionNode template;
        }

        static readonly Dictionary<string, List<Entry>> files = new(StringComparer.Ordinal);
        static readonly HashSet<string> pending = new(StringComparer.Ordinal);
        static List<Entry> entries;
        internal static int Revision { get; private set; }
        internal static int FilesRead { get; private set; }

        static bool Library(string path) => path.EndsWith(".hlsl", StringComparison.OrdinalIgnoreCase) &&
            (path.StartsWith("Assets/", StringComparison.Ordinal) ||
             path.StartsWith("Packages/", StringComparison.Ordinal) && !path.StartsWith("Packages/com.unity.", StringComparison.Ordinal));

        internal static void Invalidate(string[] paths)
        {
            if (entries == null) return;
            foreach (var path in paths)
                if (Library(path) && pending.Add(path)) Revision++;
        }

        internal static IReadOnlyList<Entry> Entries
        {
            get
            {
                if (entries == null)
                {
                    foreach (string path in AssetDatabase.GetAllAssetPaths())
                        if (Library(path)) pending.Add(path);
                }
                else if (pending.Count == 0) return entries;
                foreach (string path in pending)
                {
                    files.Remove(path);
                    try
                    {
                        var list = ReadFile(path);
                        if (list.Count > 0) files.Add(path, list);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException)
                    {
                        Report(path, e.Message);
                    }
                }
                pending.Clear();
                entries = files.Values.SelectMany(list => list)
                    .OrderBy(entry => entry.menuPath, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(entry => entry.path, StringComparer.Ordinal)
                    .ThenBy(entry => entry.template.draft.entry, StringComparer.Ordinal).ToList();
                Disambiguate(entries);
                return entries;
            }
        }

        static List<Entry> ReadFile(string path)
        {
            var result = new List<Entry>();
            string guid = AssetDatabase.AssetPathToGUID(path, AssetPathToGUIDOptions.OnlyExistingAssets);
            if (string.IsNullOrEmpty(guid)) return result;
            var file = new FileInfo(WhimShaderFunctions.PhysicalPath(path));
            if (!file.Exists || file.Length > 8 * 1024 * 1024) return result;
            FilesRead++;
            string source = File.ReadAllText(file.FullName);
            if (!source.Contains(Marker, StringComparison.Ordinal)) return result;
            var definitions = WhimShaderFunctionDiscovery.Parse(source);
            foreach (var definition in definitions)
            {
                if (definition.MenuPath == null) continue;
                try
                {
                    var parts = definition.MenuPath.Split('/').Select(s => s.Trim()).ToArray();
                    if (parts.Length > 16 || parts.Any(string.IsNullOrEmpty))
                        throw new FormatException("Choose a non-empty menu path with at most 16 segments.");
                    string key = WhimShaderFunctions.Key(definition);
                    if (definitions.Count(d => WhimShaderFunctions.Key(d) == key) != 1)
                        throw new FormatException("Ambiguous signature " + key);
                    var draft = new WhimFunctionDraft { title = parts[^1], mode = WhimFunctionSource.File,
                        fileGuid = guid, ports = new List<WhimFunctionPort>() };
                    WhimShaderFunctions.DiscoverPorts(draft, definition);
                    WhimShaderFunctions.ValidatePorts(draft);
                    var node = new WhimShaderCustomFunctionNode { codeExpanded = false };
                    node.ApplyPrepared(draft, WhimShaderFunctions.Invocation(draft, definition));
                    node.synonyms = new[] { definition.Name, Path.GetFileNameWithoutExtension(path), "HLSL" };
                    result.Add(new Entry { path = path, menuPath = string.Join("/", parts), template = node });
                }
                catch (FormatException e) { Report(path, definition.Name + ": " + e.Message); }
            }
            return result;
        }

        static void Disambiguate(List<Entry> choices)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { ["Custom Function"] = 1 };
            foreach (var entry in choices)
            {
                counts.TryGetValue(entry.menuPath, out int count);
                counts[entry.menuPath] = count + 1;
            }
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Custom Function" };
            foreach (var entry in choices)
            {
                string label = entry.menuPath;
                if (counts[label] > 1)
                    label += " (" + entry.template.draft.entry + ") [" + entry.path.Replace('/', '\\') + "]";
                string unique = label;
                for (int i = 2; !used.Add(unique); i++) unique = label + " " + i;
                entry.title = ("HLSL/" + unique).Split('/');
            }
        }

        static void Report(string path, string error) =>
            UnityEngine.Debug.LogWarning("WhimShader HLSL catalog: " + path + ": " + error);
    }

    internal sealed class WhimShaderFunctionImports : AssetPostprocessor
    {
        internal static event Action<string> SourceChanged;

        static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            Notify(imported);
            Notify(deleted);
            Notify(moved);
            Notify(movedFrom);
        }

        static void Notify(string[] paths)
        {
            WhimShaderFunctionCatalog.Invalidate(paths);
            if (SourceChanged == null) return;
            foreach (string path in paths)
                switch (Path.GetExtension(path).ToLowerInvariant())
                {
                    case ".hlsl": case ".cginc": case ".hlsli": case ".cg": case ".glslinc": case ".inc": case ".h":
                    case ".shader": case ".compute": case ".shadersubgraph": case ".shadergraph":
                        SourceChanged?.Invoke(path);
                        break;
                }
        }
    }
}
