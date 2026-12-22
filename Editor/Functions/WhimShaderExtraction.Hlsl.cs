using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEditor.Graphing;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderExtraction
    {
        static readonly Regex Identifier = new(@"\b[A-Za-z_][A-Za-z_0-9]*\b");
        static string Rename(string code, Dictionary<string, string> replacements) =>
            Identifier.Replace(code, m => replacements.TryGetValue(m.Value, out var name) ? name : m.Value);

        void WriteCode()
        {
            var code = new StringBuilder();
            var helpers = new StringBuilder();
            var definitions = new Dictionary<string, string>(StringComparer.Ordinal);
            var helperNames = new Dictionary<string, string>(StringComparer.Ordinal);
            string prefix = "WS_" + function.objectId.Replace("-", "").Substring(0, 12) + "_";
            bool single = precisions.Values.Contains(ConcretePrecision.Single);
            function.precision = single ? Precision.Single : Precision.Half;
            string scalar = single ? "float" : "half";

            // Keep the native code generator responsible for concrete slot
            // dimensions, implicit casts, defaults and node-specific settings.
            foreach (var node in order)
            {
                var slots = node.GetOutputSlots<MaterialSlot>().OrderBy(s => s.id).ToArray();
                string p = precisions[node].ToShaderString();
                foreach (var slot in slots)
                {
                    string key = node.GetVariableNameForSlot(slot.id);
                    if (!Regex.IsMatch(key, @"^[a-zA-Z_]\w*$"))
                        throw new FormatException($"Keep {node.name} outside the selection as an input.");
                    string label = slots.Length == 1 ? node.name : node.name + "_" + slot.shaderOutputName;
                    variables[key] = Name("v_" + label);
                }

                using var library = new ShaderStringBuilder { currentNode = node };
                var includes = new IncludeCollection();
                var registry = new FunctionRegistry(library, includes);
                if (node is IGeneratesFunction generator)
                    generator.GenerateNodeFunction(registry, GenerationMode.ForReals);
                if (includes.Any())
                    throw new FormatException($"{node.name} depends on an include. Leave it connected as an external input.");

                string text;
                if (node is WhimShaderRerouteNode route)
                    text = $"{slots[0].concreteValueType.ToShaderString(p)} {node.GetVariableNameForSlot(slots[0].id)} = {node.GetSlotValue(route.Selected, GenerationMode.ForReals)};";
                else if (!Inline(node, registry, p, out text))
                {
                    using var body = new ShaderStringBuilder { currentNode = node };
                    ((IGeneratesBodyCode)node).GenerateNodeCode(body, GenerationMode.ForReals);
                    text = body.ToString().Replace(PrecisionUtil.Token, p);
                    foreach (var key in registry.names)
                    {
                        var name = key.Replace(PrecisionUtil.Token, p);
                        string definition = registry.sources[key].code.Replace(PrecisionUtil.Token, p);
                        if (definitions.TryGetValue(name, out var previous))
                        {
                            if (previous != definition) throw new FormatException($"Conflicting definitions of {name}.");
                            continue;
                        }
                        definitions.Add(name, definition);
                        helperNames.Add(name, prefix + "Helper" + helperNames.Count);
                        helpers.AppendLine(definition.Trim());
                    }
                }
                if (string.IsNullOrWhiteSpace(text) || Regex.IsMatch(text, @"\b(?:IN|OUT)\s*\.|\b(?:ERROR|error)\b"))
                    throw new FormatException($"{node.name} requires graph context. Connect its implicit inputs or leave it outside the selection.");
                code.AppendLine(Rename(text.Trim(), variables));
            }

            foreach (var pair in outputs)
            {
                var slot = pair.Key;
                string local = variables[slot.node.GetVariableNameForSlot(slot.slotId)];
                code.AppendLine($"{pair.Value.name} = {local};");
            }

            if (helpers.Length == 0)
            {
                draft.code = code.ToString().TrimEnd();
                return;
            }

            // Helpers cannot be nested inside a Body. Give them graph-unique
            // names so a second, unselected instance of the node still compiles.
            string Signature(WhimFunctionPort port)
            {
                string type = port.type == "Boolean" ? "bool" :
                    WhimShaderFunctions.CreateSlot(port).concreteValueType.ToShaderString(scalar);
                return (port.direction == SlotType.Output ? "out " : "") + type + " " + port.name;
            }
            draft.mode = WhimFunctionSource.Source;
            draft.entry = prefix + "Evaluate";
            string parameters = string.Join(", ", draft.ports.Select(Signature));
            helpers.AppendLine().AppendLine($"void {draft.entry}({parameters})").AppendLine("{");
            foreach (var line in code.ToString().TrimEnd().Split('\n')) helpers.Append("    ").AppendLine(line.TrimEnd());
            draft.code = Rename(helpers.Append('}').ToString(), helperNames);
            WhimShaderFunctions.DiscoverPorts(draft);
        }

        // Most SG math helpers are a single assignment. Inline the expression
        // using the helper's actual parameter names, never arbitrary user code.
        static bool Inline(AbstractMaterialNode node, FunctionRegistry registry, string precision, out string code)
        {
            code = null;
            if (node is not (CodeFunctionNode or MultiplyNode) || registry.names.Count != 1) return false;
            var outputs = node.GetOutputSlots<MaterialSlot>().ToArray();
            if (outputs.Length != 1) return false;
            string source = registry.sources[registry.names[0]].code.Replace(PrecisionUtil.Token, precision);
            if (source.Contains('#')) return false;
            var functions = WhimShaderFunctionDiscovery.Parse(source);
            if (functions.Count != 1) return false;
            var definition = functions[0];
            var args = definition.Arguments;
            var inputs = node.GetInputSlots<MaterialSlot>().OrderBy(s => s.id).ToArray();
            if (args.Count != inputs.Length + 1 || args.Last().Direction != "out" ||
                args.Take(inputs.Length).Any(a => a.Direction != "in")) return false;
            var match = Regex.Match(definition.Body, @"^\s*" + Regex.Escape(args.Last().Name) + @"\s*=\s*([^;{}]+);\s*$");
            if (!match.Success) return false;
            var replacements = new Dictionary<string, string>();
            for (int i = 0; i < inputs.Length; i++)
            {
                var input = inputs[i];
                string value = node.GetSlotValue(input.id, GenerationMode.ForReals).Replace(PrecisionUtil.Token, precision);
                if (!Regex.IsMatch(value, @"^\w+$")) value = "(" + value + ")";
                replacements.Add(args[i].Name, value);
            }
            string result = Rename(match.Groups[1].Value, replacements);
            var output = outputs[0];
            code = $"{output.concreteValueType.ToShaderString(precision)} {node.GetVariableNameForSlot(output.id)} = {result};";
            return true;
        }
    }
}
