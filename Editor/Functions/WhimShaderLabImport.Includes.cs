using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.Common;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL.PreProcessor;
using H = DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderLabImport
    {
        static string ReadInclude(string path)
        {
            if (string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path)))
                throw new FormatException("Include is not an imported project file: " + path);
            string file = WhimShaderFunctions.PhysicalPath(path);
            if (new FileInfo(file).Length > 256 * 1024) throw new FormatException("Include too large: " + path);
            return File.ReadAllText(file);
        }

        internal static bool DependenciesMatch(Report report, Func<string, string> read = null)
        {
            read ??= ReadInclude;
            try { return report.dependencies.All(pair => read(pair.Key) == pair.Value); }
            catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException) { return false; }
        }

        // The parser visits only active includes. It must never fall back to its
        // filesystem search, which would resolve relative names outside Unity.
        sealed class Includes : IPreProcessorIncludeResolver
        {
            readonly Report report;
            readonly Func<string, string> read;
            readonly Stack<string> files = new();
            readonly HashSet<string> once = new(StringComparer.Ordinal);
            int remaining = 128 * 1024, count;
            bool conditional;

            internal Includes(Report report, Func<string, string> read)
            {
                this.report = report;
                this.read = read ?? ReadInclude;
            }

            bool PipelineHeader(string name) => name == "UnityCG.cginc" || (report.fullscreen && name == BlitHeader) ||
                Regex.IsMatch(name, @"^Packages/com\.unity\.render-pipelines\.universal/ShaderLibrary/(Core|Lighting|SurfaceData|Input|RealtimeLights)\.hlsl$");

            string Resolve(string from, string name)
            {
                if (PipelineHeader(name))
                    return name;
                if (!Regex.IsMatch(name, @"^[\w .+@/-]+\.(?:hlsl|cginc)$", RegexOptions.IgnoreCase) || name.StartsWith("/"))
                    throw new FormatException("Expected a project .hlsl or .cginc include: " + name);
                string path = name;
                if (!path.StartsWith("Assets/", StringComparison.Ordinal) && !path.StartsWith("Packages/", StringComparison.Ordinal))
                {
                    if (string.IsNullOrEmpty(from)) throw new FormatException("Missing source path for include " + name);
                    path = from.Substring(0, from.LastIndexOf('/') + 1) + name;
                }
                var parts = new List<string>();
                int root = path.StartsWith("Packages/", StringComparison.Ordinal) ? 2 : 1;
                foreach (string part in path.Split('/'))
                {
                    if (part == ".") continue;
                    if (part == ".." && parts.Count > root) parts.RemoveAt(parts.Count - 1);
                    else if (part.Length == 0 || part.EndsWith(".") || part.EndsWith(" "))
                        throw new FormatException("Invalid project include path " + name);
                    else parts.Add(part);
                }
                if (parts.Count <= root || parts[0] is not ("Assets" or "Packages"))
                    throw new FormatException("Include leaves the project: " + name);
                return string.Join("/", parts);
            }

            public void EnterFile(ref string basePath, ref string filePath, string includePath)
            {
                files.Push(basePath);
                basePath = Resolve(basePath, includePath);
            }

            public void ExitFile(ref string basePath, ref string filePath) => basePath = files.Pop();

            public string ReadFile(string basePath, string includePath)
            {
                if (files.Count >= 12 || ++count > 32) throw new FormatException("Include recursion or too many includes.");
                string path = Resolve(basePath, includePath);
                if (PipelineHeader(path)) return "";
                if (once.Contains(path)) return "";
                if (!report.dependencies.TryGetValue(path, out string text))
                {
                    text = read(path) ?? throw new FormatException("Missing include " + path);
                    report.dependencies.Add(path, text);
                    report.converted.Add("Include snapshot · " + path);
                }
                return Prepare(text, path);
            }

            string Prepare(string source, string path)
            {
                remaining -= source.Length;
                if (remaining < 0) throw new FormatException("Shader and active includes exceed the import budget.");
                string text = Regex.Replace(source, @"/\*[\s\S]*?\*/|//[^\r\n]*", " ");
                text = Regex.Replace(text, @"(?m)^[ \t]*#[ \t]*pragma[ \t]+once[ \t]*\r?$", _ => { once.Add(path); return ""; });
                int depth = 0;
                foreach (Match line in Regex.Matches(text, @"(?m)^[ \t]*#[ \t]*(\w+)[ \t]*([^\r\n]*)"))
                {
                    string key = line.Groups[1].Value, arg = line.Groups[2].Value.Trim();
                    if (key is "if" or "ifdef" or "ifndef") depth++;
                    if (key == "endif") depth--;
                    if (depth < 0 || depth > 24) throw new FormatException("Invalid or excessive conditional nesting in " + path);
                    if (key is "if" or "elif" or "ifdef" or "ifndef")
                    {
                        if (Regex.IsMatch(arg, @"\b(?:UNITY_|SHADER_API_|SHADER_TARGET|SHADER_STAGE_|PLATFORM_)\w*"))
                            throw new FormatException("Resolve platform-dependent condition #" + key + " " + arg);
                        conditional = true;
                    }
                    if (key == "define" && (arg.Length > 512 || arg.Contains("#") || arg.EndsWith("\\")))
                        throw new FormatException("Only simple single-line macro definitions are supported.");
                    if (key is not ("include" or "pragma" or "define" or "undef" or "if" or "ifdef" or "ifndef"
                        or "elif" or "else" or "endif" or "error"))
                        throw new FormatException("Unsupported directive #" + key);
                }
                if (depth != 0) throw new FormatException("Unclosed conditional in " + path);
                return text;
            }

            internal string Expand(string source, string path, out List<string> pragmas, HashSet<string> flags)
            {
                string text = Prepare(source, path);
                // Evaluate the active macro state after local includes, #if and #undef.
                flags.Clear();
                if (text.Contains("WSI_ActiveFlag")) throw new FormatException("Reserved WSI_ prefix.");
                foreach (string flag in LightingFlags)
                    text += $"\n#ifdef {flag}\nWSI_ActiveFlag{flag};\n#endif\n";
                var config = new H.HLSLParserConfig { IncludeResolver = this, BasePath = path ?? "",
                    PreProcessorMode = PreProcessorMode.ExpandAll };
                string result = ShaderParser.PreProcessToString(text, config, out var errors, out pragmas);
                if (errors.Count > 0) throw new FormatException("Shader preprocessing failed: " + errors[0].Text);
                if (conditional) report.review.Add("Preprocessor conditions were evaluated for each imported variant. Undefined symbols are off.");
                if (report.dependencies.Count != 0) report.review.Add("Included functions are copied into this graph. Reimport to pick up file changes.");
                return Regex.Replace(result, @"\bWSI_ActiveFlag(_\w+)\s*;", m => { flags.Add(m.Groups[1].Value); return ""; });
            }
        }
    }
}
