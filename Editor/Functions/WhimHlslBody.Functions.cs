using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph.Internal;
using DCFApixels.WhimShader.Vendor.UnityShaderParser.HLSL;
using Definition = DCFApixels.WhimShader.WhimShaderFunctionDiscovery.Definition;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimHlslBody
    {
        // Each call has its own bindings. Only the source catalogue, recursion
        // guard and expansion budget are shared between invocations.
        sealed class Library
        {
            internal readonly Dictionary<Definition, WhimFunctionDraft> owners = new();
            internal readonly HashSet<Definition> active = new();
            readonly HashSet<string> files = new(StringComparer.Ordinal);
            internal int calls;

            internal void Load(WhimFunctionDraft draft)
            {
                if (draft.mode == WhimFunctionSource.File && !files.Add(draft.fileGuid)) return;
                if (files.Count > 16) throw new FormatException("Too many HLSL includes to expand.");
                string text = WhimShaderFunctions.Source(draft);
                if (text.Length > 262144) throw new FormatException("HLSL source is too large to expand.");
                var definitions = WhimShaderFunctionDiscovery.ParseLibrary(text, out var includes);
                foreach (var entry in definitions) owners.Add(entry, draft);

                if (draft.mode != WhimFunctionSource.File) return;
                foreach (var include in includes)
                {
                    // Only follow local, imported sibling files. The include remains
                    // a File node if a helper needs the file's own globals.
                    if (!Regex.IsMatch(include, "^\"[A-Za-z0-9_.-]+\\.(hlsl|cginc|cg)\"$")) continue;
                    string directory = Path.GetDirectoryName(AssetDatabase.GUIDToAssetPath(draft.fileGuid));
                    string path = Path.Combine(directory, include.Trim('"')).Replace('\\', '/');
                    string guid = AssetDatabase.AssetPathToGUID(path);
                    if (!string.IsNullOrEmpty(guid))
                        Load(new WhimFunctionDraft { mode = WhimFunctionSource.File, fileGuid = guid, usePragmas = draft.usePragmas });
                }
            }
        }

        Library library;

        internal static WhimHlslBody Expand(WhimShaderCustomFunctionNode original, Precision precision)
        {
            var draft = original.draft;
            WhimShaderFunctions.ValidatePorts(draft);
            var program = WithPorts(draft, precision);
            program.library = new Library();
            var dirty = new FormatException("Compile the current code, entry and port edits before expanding.");
            if (draft.mode == WhimFunctionSource.Body)
            {
                if (!string.IsNullOrEmpty(original.appliedInclude) || !string.IsNullOrEmpty(original.appliedSource) ||
                    draft.code != original.functionBody) throw dirty;
                program.Execute(draft.code, null);
                program.Finish(draft);
            }
            else
            {
                if (draft.mode == WhimFunctionSource.File
                    ? original.appliedInclude != draft.fileGuid || original.includePragmas != draft.usePragmas
                    : original.appliedSource != draft.code) throw dirty;
                program.library.Load(draft);
                var entries = program.library.owners.Where(pair => pair.Value == draft &&
                    WhimShaderFunctions.Key(pair.Key) == draft.entry).Select(pair => pair.Key).ToArray();
                if (entries.Length != 1) throw dirty;
                var entry = entries[0];
                var signature = draft.Clone();
                WhimShaderFunctions.DiscoverPorts(signature, entry);
                if (!signature.ports.Select(p => (p.id, p.name, p.direction, p.type))
                    .SequenceEqual(draft.ports.Select(p => (p.id, p.name, p.direction, p.type))) ||
                    WhimShaderFunctions.Invocation(signature, entry) != original.functionBody) throw dirty;
                var supplied = draft.ports.Where(p => p.direction == SlotType.Input).Select(p => program.inputs[p.id]).ToArray();
                var results = program.Invoke(entry, supplied, true);
                int index = 0;
                foreach (var port in draft.ports.Where(p => p.direction == SlotType.Output))
                    program.outputs.Add(port.id, ConvertTo(null, results[index++], PortShape(port.type, precision)));
            }

            // Re-expanding a residual should never wrap it in another identical node.
            var seen = new HashSet<Value>();
            bool HasOperation(Value value)
            {
                if (!seen.Add(value)) return false;
                if (value.op == "fragment") return value.args.Any(HasOperation);
                return value.op != "input";
            }
            if (!program.outputs.Values.Any(HasOperation) && seen.Any(v => v.fragment != null))
                throw new FormatException("No part of this HLSL can be safely expanded into graph operations.");
            return program;
        }

        static Shape Declared(string hlsl) => PortShape(WhimShaderFunctions.PortType(hlsl),
            hlsl.StartsWith("half", StringComparison.Ordinal) ? Precision.Half : Precision.Single);

        static Value Bind(HLSLSyntaxNode at, Value value, Shape type)
        {
            if (!type.Resource) return ConvertTo(at, value, type);
            if (type.kind == value.type.kind && type.bare == value.type.bare) return value;
            throw Error(at, "Incompatible texture or sampler argument.");
        }

        bool HasHelper(FunctionCallExpressionNode call) =>
            library != null && library.owners.Keys.Any(d => d.Name == call.Name.GetName());

        Value InvokeHelper(FunctionCallExpressionNode call, bool standalone)
        {
            var matches = library.owners.Keys.Where(d => d.Name == call.Name.GetName() &&
                d.Arguments.Count == call.Arguments.Count).ToArray();
            if (matches.Length != 1) throw Error(call, "Missing or ambiguous HLSL overload.");
            var helper = matches[0];
            var args = new List<Value>();
            var targets = new List<string>();
            for (int i = 0; i < helper.Arguments.Count; i++)
            {
                var arg = helper.Arguments[i];
                var expr = call.Arguments[i];
                if (arg.Direction != "in")
                {
                    if (!standalone || expr is not IdentifierExpressionNode id || !types.ContainsKey(id.GetName()) ||
                        constants.Contains(id.GetName()) || targets.Contains(id.GetName()))
                        throw Error(expr, "Use distinct writable variables for out/inout in a standalone call.");
                    targets.Add(id.GetName());
                }
                if (arg.Direction != "out") args.Add(Expression(expr));
            }
            if (standalone ? targets.Count == 0 : helper.ReturnType == "void")
                throw Error(call, "Expected a value or a function with output parameters.");
            var results = Invoke(helper, args.ToArray(), false);
            for (int i = 0; i < targets.Count; i++)
                bindings[targets[i]] = ConvertTo(call, results[i], types[targets[i]]);
            return standalone ? null : results.Last();
        }

        // Results follow the same ordering as DiscoverPorts and Invocation:
        // out/inout parameters first, then the optional return value.
        Value[] Invoke(Definition entry, Value[] supplied, bool root)
        {
            if (++library.calls > 96 || library.active.Count >= 12 || !library.active.Add(entry))
                throw new InvalidOperationException($"Recursive or excessive HLSL calls at {entry.Name}.");
            try
            {
                var child = new WhimHlslBody(precision) { library = library, branchDepth = branchDepth };
                int index = 0;
                foreach (var arg in entry.Arguments)
                {
                    var shape = Declared(arg.Type);
                    child.types.Add(arg.Name, shape);
                    if (arg.Direction != "out")
                        child.bindings.Add(arg.Name, Bind(null, supplied[index++], shape));
                }
                try
                {
                    var returned = child.Execute(entry.Body, entry);
                    var results = new List<Value>();
                    foreach (var arg in entry.Arguments.Where(a => a.Direction != "in"))
                    {
                        if (!child.bindings.TryGetValue(arg.Name, out var output) || Incomplete(output))
                            throw new FormatException($"Unassigned output {arg.Name} in {entry.Name}.");
                        results.Add(output);
                    }
                    if (returned != null) results.Add(returned);
                    return results.ToArray();
                }
                catch (FormatException) when (!root && branchDepth == 0 && CanKeepHelper(entry.Body))
                {
                    // Keep the actual definition and its dependencies, including a
                    // GUID for File mode. Never paste a bare call into an unrelated Body.
                    var owner = library.owners[entry];
                    var draft = new WhimFunctionDraft { title = entry.Name, mode = owner.mode, code = owner.code,
                        fileGuid = owner.fileGuid, usePragmas = owner.usePragmas, ports = new() };
                    WhimShaderFunctions.DiscoverPorts(draft, entry);
                    return Fragment(draft, supplied, precision);
                }
            }
            finally { library.active.Remove(entry); }
        }
    }
}
