using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEngine;
using Mode = DCFApixels.WhimShader.WhimShaderLabImport.ImportMode;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderExpansionValidation
    {
        const string StateProperties = @"
    [HideInInspector] _Cull (""Sides"", Float) = 1
    _DepthMode (""Depth"", Float) = 1
    _Write (""Write"", Float) = 0
    _Src (""Source"", Float) = 1
    _Dst (""Destination"", Float) = 0
    _Coverage (""Coverage"", Float) = 0";
        const string StateCommands = @"
    Cull [_Cull] ZTest [_DepthMode] ZWrite [_Write] AlphaToMask [_Coverage]
    Blend [_Src] [_Dst], One OneMinusSrcAlpha";

        static string VariantShader(string name, string flags, string controls, string fragment, bool lit)
        {
            string text = ForwardLit.Replace("NAME", name).Replace("FLAGS", flags)
                .Replace("Properties {", "Properties {" + StateProperties + "\n" + controls)
                .Replace("HLSLPROGRAM", StateCommands + "\n HLSLPROGRAM");
            if (!lit)
            {
                int start = text.IndexOf("InputData lighting", StringComparison.Ordinal);
                text = text.Remove(start, text.IndexOf("SURFACE", StringComparison.Ordinal) - start);
            }
            return text.Replace("SURFACE", "\n" + fragment);
        }

        public static object CheckKeywordImport(string monitor)
        {
            using var guard = new ValidationMemoryGuard(monitor, 30);
            void Pulse() => guard.Check();
            var results = new List<string>();
            string folder = Path.GetFullPath("Temp/WhimShader/KeywordImport/" + monitor);
            Directory.CreateDirectory(folder);
            void Check(bool ok, string reason)
            {
                Pulse();
                if (!ok) throw new InvalidOperationException("Keyword import · " + reason + " · " + folder);
            }

            void Probe(string name, string source, string[] active, bool transparent = false)
            {
                Pulse();
                Shader original = null;
                Material material = null;
                try
                {
                    original = ShaderUtil.CreateShaderAsset(source, false);
                    original.hideFlags = HideFlags.HideAndDontSave;
                    material = new Material(original) { hideFlags = HideFlags.HideAndDontSave };
                    material.SetFloat("_Cull", 2);
                    material.SetFloat("_DepthMode", 4);
                    material.SetFloat("_Write", transparent ? 0 : 1);
                    if (transparent) { material.SetFloat("_Src", 5); material.SetFloat("_Dst", 10); }
                    material.renderQueue = transparent ? 3007 : 2010;
                    // Match a material edited through Unity's Toggle / KeywordEnum drawers.
                    if (material.HasProperty("_Patina")) material.SetFloat("_Patina", 1);
                    if (material.HasProperty("_Style")) material.SetFloat("_Style", 1);
                    MaterialEditor.ApplyMaterialPropertyDrawers(material);
                    foreach (var key in active) material.EnableKeyword(key);
                    var originalState = EditorJsonUtility.ToJson(material);

                    foreach (Mode mode in new[] { Mode.PreserveKeywords, Mode.BakeVariant })
                    {
                        bool preserve = mode == Mode.PreserveKeywords;
                        var report = WhimShaderLabImport.Convert(source, Pulse, mode: mode, material: material);
                        var path = Path.Combine(folder, name + "-" + mode);
                        File.WriteAllText(path + ".txt", report.Summary());
                        Check(report.Ready, name + " " + mode + " · " + report.error);
                        var graph = WhimShaderApi.Clone(null, report.json);
                        try
                        {
                            var settings = WhimCustomPass.Target(graph);
                            var target = graph.activeTargets.OfType<UniversalTarget>().Single();
                            Check(settings.importedQueue == material.renderQueue && target.renderFace == RenderFace.Front &&
                                target.zTestMode == ZTestMode.LEqual && (target.surfaceType == SurfaceType.Transparent) == transparent &&
                                target.zWriteControl == (transparent ? ZWriteControl.ForceDisabled : ZWriteControl.ForceEnabled),
                                name + " · material states after reopening");
                            Check(graph.keywords.Count() == (preserve ? active.Length : 0) &&
                                graph.GetNodes<KeywordNode>().Any() == preserve, name + " · " + mode + " · keyword nodes");
                            Check(report.keywords.All(g => active.Contains(g.options[g.selected])), name + " · wrong selected variant");
                            if (preserve)
                                foreach (var group in report.keywords)
                                    Check(graph.keywords.Single(k => k.referenceName == group.keyword.referenceName).value == group.selected,
                                        name + " · keyword default after reopening");
                            Check(graph.GetNodes<BlockNode>().Count(b => b.isCustomBlock) == 3, "Duplicated varyings");
                            report.generatedShader = WhimShaderRerouteNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                                "Hidden/WhimShader/Keywords/" + name + mode, true).generatedShader;
                            Check(report.generatedShader.Contains("Cull [_WSState_Cull]") == preserve &&
                                report.generatedShader.Contains("ZWrite [_WSState_Write]") == preserve &&
                                report.generatedShader.Contains("Blend [_WSState_Src] [_WSState_Dst]") == preserve,
                                name + " · render bindings in " + mode);
                            foreach (string symbol in active)
                                Check(report.generatedShader.Split('\n').Any(l => l.Contains("#pragma") && l.Contains(symbol)) == preserve,
                                    name + " · generated keyword " + symbol);
                        }
                        finally { Object.DestroyImmediate(graph.owner); }
                        using var comparison = WhimShaderImportComparison.Render(report, original, material, Pulse);
                        for (int i = 0; i < comparison.images.Length; i++)
                            File.WriteAllBytes(path + "-" + i + ".png", comparison.images[i].EncodeToPNG());
                        File.AppendAllText(path + ".txt", "\n\n" + comparison.Summary);
                        Check(comparison.convertedQueue == material.renderQueue,
                            name + " · generated queue " + comparison.convertedQueue + " expected " + material.renderQueue);
                        Check(comparison.covered > 14000 && comparison.images[0].GetPixels32().Count(p => p.g > 20) > 4000 &&
                            comparison.mean < .0001f && comparison.peak < .01f && comparison.alpha < .001f,
                            name + " · " + mode + " · " + comparison.Summary);
                        results.Add(name + " · " + mode + " · " + comparison.Summary);
                        if (preserve)
                        {
                            // Reuse the exact same generated code with a second keyword
                            // selection. A graph frozen on its initial branch must fail.
                            var other = new Material(material) { hideFlags = HideFlags.HideAndDontSave };
                            try
                            {
                                if (other.HasProperty("_Patina")) other.SetFloat("_Patina", 0);
                                if (other.HasProperty("_Style")) other.SetFloat("_Style", 2);
                                MaterialEditor.ApplyMaterialPropertyDrawers(other);
                                if (name == "Orbit")
                                    foreach (var key in active) other.DisableKeyword(key);
                                Check(report.keywords.All(g => g.ActiveIndex(other) != g.selected), name + " · change selection");
                                using var switched = WhimShaderImportComparison.Render(report, original, other, Pulse);
                                Check(switched.covered > 14000 && switched.mean < .0001f && switched.peak < .01f &&
                                    switched.alpha < .001f && !switched.images[1].GetPixels32().SequenceEqual(comparison.images[1].GetPixels32()),
                                    name + " · switching a reopened graph · " + switched.Summary);
                                for (int i = 0; i < switched.images.Length; i++)
                                    File.WriteAllBytes(path + "-Switched-" + i + ".png", switched.images[i].EncodeToPNG());
                                File.WriteAllText(path + "-Switched.txt", switched.Summary);
                                results.Add(name + " · switched · " + switched.Summary);
                            }
                            finally { Object.DestroyImmediate(other); }
                        }
                    }
                    Check(EditorJsonUtility.ToJson(material) == originalState, "The source material changed");
                }
                finally
                {
                    Object.DestroyImmediate(material);
                    Object.DestroyImmediate(original);
                }
            }

            Probe("Oxide", VariantShader("Oxide", "#pragma shader_feature_local_fragment _PATINA_ON",
                "[Toggle] _Patina (\"Patina\", Float) = 0", Copper.Replace("s.albedo = _Tint.rgb;", @"
    #ifdef _PATINA_ON
    float wave = saturate(0.5 + sin(i.normalWS.y*10.0 + i.normalWS.x*4.0));
    s.albedo = lerp(_Tint.rgb, half3(0.02,0.47,0.36), wave);
    #else
    s.albedo = _Tint.rgb;
    #endif"), true), new[] { "_PATINA_ON" });

            Probe("Glass", VariantShader("Glass", "#pragma multi_compile_local_fragment _STYLE_FIRE _STYLE_ICE _STYLE_MOSS",
                "[KeywordEnum(Fire,Ice,Moss)] _Style (\"Style\", Float) = 0", @"
    float edge = 1.0 - abs(normalize(i.normalWS).z);
    #if defined(_STYLE_ICE)
    float3 tint = lerp(float3(0.015,0.15,0.65),float3(0.23,1.0,0.85),edge);
    #elif defined(_STYLE_FIRE)
    float3 tint = float3(1,0.21,0.1);
    #else
    float3 tint = float3(0.3,0.8,0.1);
    #endif
    return half4(tint,0.5 + edge * 0.5);", false), new[] { "_STYLE_ICE" }, true);

            string duo = VariantShader("Orbit", "#pragma multi_compile _ ORBIT_TILT\n#pragma shader_feature_local _ RINGS", "", @"
    float3 n = normalize(i.normalWS);
    #ifdef RINGS
    float rings = smoothstep(0.12,0.2,cos(n.y*18.0 + n.x*7.0));
    #else
    float rings = 0;
    #endif
    return half4(lerp(float3(0.1,0.025,0.38),float3(1.0,0.42,0.1),rings)*(0.3+0.7*abs(n.z)),1);", false)
                .Replace("Varyings o;", @"Varyings o;
    #ifdef ORBIT_TILT
    float3 p = v.positionOS.xyz * float3(0.85,1,1);
    #else
    float3 p = v.positionOS.xyz;
    #endif").Replace("TransformObjectToHClip(v.positionOS.xyz)", "TransformObjectToHClip(p)");
            Probe("Orbit", duo, new[] { "ORBIT_TILT", "RINGS" });
            return new { passed = true, folder, results };
        }
    }
}
