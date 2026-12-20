// Adapted from WhimTex ShaderSourceBuilder.GetDependencies.
// Copyright (c) 2026 Mikhail. MIT. See Editor/UI/Workspace/LICENSE.WhimTex.md.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Drawing;

namespace DCFApixels.WhimShader
{
    // One batch per window. Do not scan generated shaders during ordinary edits
    // or retain header contents, graph objects or additional shader variants.
    internal sealed class WhimShaderPreviewImports
    {
        static readonly Regex Includes = new(
            @"//[^\r\n]*|/\*[\s\S]*?\*/|#[ \t]*include(?:_with_pragmas)?[ \t]*[""<]([^""<>\r\n]+)["">]");
        readonly HashSet<string> changes;
        readonly HashSet<string> visited = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, string[]> headers = new(StringComparer.OrdinalIgnoreCase);
        readonly bool frameworkChanged, subGraphChanged;

        internal WhimShaderPreviewImports(HashSet<string> paths)
        {
            changes = paths;
            foreach (string path in paths)
            {
                frameworkChanged |= Framework(path);
                subGraphChanged |= path.EndsWith(".shadersubgraph", StringComparison.OrdinalIgnoreCase);
            }
        }

        static bool Framework(string path) =>
            path.StartsWith("Packages/com.unity.", StringComparison.OrdinalIgnoreCase);

        internal static string IncludeGuid(CustomFunctionNode function) =>
            function is WhimShaderCustomFunctionNode custom && !string.IsNullOrEmpty(custom.appliedInclude)
                ? custom.appliedInclude : function.sourceType == HlslSourceType.File ? function.functionSource : null;

        // A missing file can prevent source generation altogether. Keep the GUID
        // binding so reimporting that file can recover the failed preview.
        internal bool AffectsBindings(HashSet<AbstractMaterialNode> nodes)
        {
            foreach (var node in nodes)
            {
                if (node is CustomFunctionNode function && Changed(IncludeGuid(function))) return true;
                if (subGraphChanged && node is SubGraphNode sub &&
                    (Changed(sub.subGraphGuid) || sub.asset != null && sub.asset.descendents.Exists(Changed))) return true;
            }
            return false;
        }

        bool Changed(string guid) => !string.IsNullOrEmpty(guid) && changes.Contains(AssetDatabase.GUIDToAssetPath(guid));

        internal bool Affects(string source)
        {
            if (string.IsNullOrEmpty(source)) return false;
            visited.Clear();
            foreach (string path in Paths(source, ""))
                if (Visit(path, 0)) return true;
            return false;
        }

        bool Visit(string path, int depth)
        {
            if (changes.Contains(path)) return true;
            // Stock SRP headers only include other Unity libraries. A project
            // edit doesn't require loading the entire renderer source tree.
            if (!frameworkChanged && Framework(path)) return false;
            if (!visited.Add(path)) return false;
            if (depth > 32 || visited.Count > 512) return true;
            if (!headers.TryGetValue(path, out var children))
            {
                try
                {
                    var file = new FileInfo(WhimShaderFunctions.PhysicalPath(path));
                    if (file.Exists && file.Length > 2 * 1024 * 1024) return true;
                    children = file.Exists
                        ? new List<string>(Paths(File.ReadAllText(file.FullName), path)).ToArray()
                        : Array.Empty<string>();
                    headers.Add(path, children);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
                {
                    // If a header is locked, only discard programs that use it.
                    return true;
                }
            }
            foreach (string child in children)
                if (Visit(child, depth + 1)) return true;
            return false;
        }

        static IEnumerable<string> Paths(string text, string owner)
        {
            foreach (Match match in Includes.Matches(text))
            {
                if (!match.Groups[1].Success) continue;
                string path = match.Groups[1].Value.Replace('\\', '/');
                if (!Rooted(path))
                {
                    if (owner.Length == 0 || path.StartsWith("/", StringComparison.Ordinal)) continue;
                    path = owner.Substring(0, owner.LastIndexOf('/') + 1) + path;
                }
                if (path.Contains("/.") || path.Contains("//"))
                {
                    var parts = new List<string>();
                    foreach (string part in path.Split('/'))
                    {
                        if (part.Length == 0 || part == ".") continue;
                        if (part != "..") parts.Add(part);
                        else if (parts.Count > 1) parts.RemoveAt(parts.Count - 1);
                        else { parts.Clear(); break; }
                    }
                    path = string.Join("/", parts);
                }
                if (Rooted(path) && !path.Contains(":")) yield return path;
            }

            static bool Rooted(string path) => path.StartsWith("Assets/", StringComparison.Ordinal) ||
                                              path.StartsWith("Packages/", StringComparison.Ordinal);
        }
    }
}
