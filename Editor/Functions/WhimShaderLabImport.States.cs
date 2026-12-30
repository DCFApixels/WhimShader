using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Lab = DCFApixels.WhimShader.Vendor.UnityShaderParser.ShaderLab;
using BlendMode = UnityEngine.Rendering.BlendMode;

namespace DCFApixels.WhimShader
{
    internal sealed partial class WhimShaderLabImport
    {
        readonly Dictionary<string, int> stateValues = new(StringComparer.Ordinal);

        float NumericProperty(string name, string usage, bool fromMaterial = true)
        {
            if (!declarations.TryGetValue(name, out var property))
                throw new FormatException(usage + " needs a declared numeric property " + name + ".");
            float value = property.Value switch
            {
                Lab.ShaderPropertyValueFloatNode f => f.Number,
                Lab.ShaderPropertyValueIntegerNode i => i.Number,
                _ => throw new FormatException(usage + " requires a numeric property. Check " + name + ".")
            };
            if (fromMaterial && material != null)
            {
                if (!material.HasProperty(name)) throw new FormatException("Missing material property " + name);
                value = property.Kind == Lab.ShaderPropertyKind.Integer ? material.GetInteger(name) : material.GetFloat(name);
            }
            return value;
        }

        int StateValue(string name, string state, int max)
        {
            report.hasStateOptions = true;
            float value = NumericProperty(name, state);
            if (!(value >= 0 && value <= max) || (int)value != value)
                throw new FormatException($"{state} needs an integer from 0 to {max}. {name} is {value}.");
            if (keywordControls.Contains(name)) throw new FormatException(name + " controls both a keyword and " + state + ".");
            if (stateValues.TryAdd(name, (int)value))
            {
                if (report.mode == ImportMode.PreserveKeywords)
                {
                    // URP and its MaterialGUI own _Cull, _SrcBlend, etc. Isolate
                    // the imported values from native property generation/validation.
                    string mapped = "_WSState" + name;
                    if (declarations.ContainsKey(mapped)) throw new FormatException("Render state property collision " + mapped);
                    report.stateBindings.Add(name, mapped);
                }
                report.converted.Add($"{state} · {name} = {value}" +
                    (report.stateBindings.TryGetValue(name, out var id) ? " → " + id : " · fixed"));
            }
            return (int)value;
        }

        void CollectStates(Lab.SubShaderNode sub, List<ProgramPass> programs)
        {
            var inherited = ResolveStates(sub.Commands, default);
            foreach (var program in programs)
            {
                try { program.states = ResolveStates(program.pass.Commands, inherited); }
                catch (FormatException ex) { throw new FormatException(program.description + " · " + ex.Message, ex); }
            }
            var target = WhimCustomPass.Target(graph);
            target.importedStates = programs[0].states;
            if (material != null)
            {
                target.importedQueue = material.renderQueue;
                report.converted.Add("Material render queue · " + target.importedQueue);
            }
        }

        // Resolve on the private parser tree, once for the SubShader and once
        // for each pass. Existing render-state validation then sees literals.
        WhimImportedStates ResolveStates(IEnumerable<Lab.ShaderLabCommandNode> commands, WhimImportedStates states)
        {
            string Reference(string property) => property != null && report.stateBindings.TryGetValue(property, out var mapped)
                ? "[" + mapped + "]" : null;
            Lab.PropertyReferenceOr<T> Literal<T>(T value) => new() { Value = value };
            Lab.PropertyReferenceOr<Lab.BlendFactor> Factor(Lab.PropertyReferenceOr<Lab.BlendFactor> v)
            {
                if (!v.IsPropertyReference) return v;
                // ShaderLab's parser enum has a different order from Unity's BlendMode.
                var mode = (BlendMode)StateValue(v.Property, "Blend", 10);
                return Literal((Lab.BlendFactor)Enum.Parse(typeof(Lab.BlendFactor), mode.ToString()));
            }
            foreach (var command in commands)
            {
                switch (command)
                {
                    case Lab.ShaderLabCommandCullNode c:
                    {
                        string name = c.Mode.Property;
                        if (name != null) c.Mode = Literal((Lab.CullMode)StateValue(name, "Cull", 2));
                        states.cull = Reference(name);
                        break;
                    }
                    case Lab.ShaderLabCommandZWriteNode w:
                    {
                        string name = w.Enabled.Property;
                        if (name != null) w.Enabled = Literal(StateValue(name, "ZWrite", 1) != 0);
                        states.zWrite = Reference(name);
                        break;
                    }
                    case Lab.ShaderLabCommandZTestNode z:
                    {
                        string name = z.Mode.Property;
                        if (name != null) z.Mode = Literal((Lab.ComparisonMode)StateValue(name, "ZTest", 8));
                        states.zTest = Reference(name);
                        break;
                    }
                    case Lab.ShaderLabCommandAlphaToMaskNode a:
                    {
                        string name = a.Enabled.Property;
                        if (name != null) a.Enabled = Literal(StateValue(name, "AlphaToMask", 1) != 0);
                        states.alphaToMask = Reference(name) ?? (a.Enabled.Value ? "On" : "Off");
                        break;
                    }
                    case Lab.ShaderLabCommandBlendNode b:
                    {
                        if (b.RenderTarget != 0) throw new FormatException("Per-target Blend requires manual conversion.");
                        states.blend = null;
                        if (!b.Enabled) break;
                        var factors = new[] { b.SourceFactorRGB.Value, b.DestinationFactorRGB.Value,
                            b.SourceFactorAlpha ?? b.SourceFactorRGB.Value, b.DestinationFactorAlpha ?? b.DestinationFactorRGB.Value };
                        var resolved = factors.Select(Factor).ToArray();
                        b.SourceFactorRGB = resolved[0];
                        b.DestinationFactorRGB = resolved[1];
                        b.SourceFactorAlpha = resolved[2];
                        b.DestinationFactorAlpha = resolved[3];
                        string At(int i) => Reference(factors[i].Property) ?? resolved[i].Value.ToString();
                        string rgb = At(0) + " " + At(1), alpha = At(2) + " " + At(3);
                        if (factors.Any(v => v.IsPropertyReference) || alpha != rgb)
                            states.blend = rgb + (alpha == rgb ? "" : ", " + alpha);
                        break;
                    }
                }
            }
            return states;
        }
    }
}
