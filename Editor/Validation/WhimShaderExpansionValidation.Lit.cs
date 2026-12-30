using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.ShaderGraph;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderExpansionValidation
    {
        const string ForwardLit = @"Shader ""Hidden/WhimShaderValidation/NAME"" {
 Properties {
    _Tint (""Base color"", Color) = (0.94,0.46,0.19,1)
    _Gloss (""Smoothness"", Range(0, 1)) = 0.64
    _Pattern (""Pattern"", 2D) = ""white"" {}
 }
 SubShader { Tags { ""RenderPipeline""=""UniversalPipeline"" }
 Pass { Tags { ""LightMode""=""UniversalForward"" }
 HLSLPROGRAM
 #pragma target 3.5
 #pragma vertex vert
 #pragma fragment frag
 #pragma multi_compile _ _ADDITIONAL_LIGHTS
 #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
 FLAGS
 #include ""Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl""
 #include ""Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl""
 TEXTURE2D(_Pattern); SAMPLER(sampler_Pattern);
 CBUFFER_START(UnityPerMaterial)
 float4 _Tint, _Pattern_ST;
 float _Gloss;
 CBUFFER_END
 struct Attributes {float4 positionOS:POSITION; float3 normalOS:NORMAL; float2 uv:TEXCOORD0;};
 struct Varyings {float4 positionCS:SV_POSITION; float3 normalWS:TEXCOORD0; float3 positionWS:TEXCOORD1; float2 uv:TEXCOORD2;};
 Varyings vert(Attributes v) {
    Varyings o;
    o.positionCS = TransformObjectToHClip(v.positionOS.xyz);
    o.normalWS = TransformObjectToWorldNormal(v.normalOS);
    o.positionWS = TransformObjectToWorld(v.positionOS.xyz);
    o.uv = TRANSFORM_TEX(v.uv, _Pattern);
    return o;
 }
 half4 frag(Varyings i) : SV_Target {
    InputData lighting = (InputData)0;
    lighting.positionWS = i.positionWS;
    lighting.normalWS = normalize(i.normalWS);
    lighting.viewDirectionWS = GetWorldSpaceNormalizeViewDir(i.positionWS);
    lighting.bakedGI = SampleSH(lighting.normalWS);
    lighting.shadowCoord = TransformWorldToShadowCoord(i.positionWS);
    lighting.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(i.positionCS);
    lighting.shadowMask = half4(1, 1, 1, 1);
    SURFACE
 }
 ENDHLSL
 } } }";

        const string Copper = @"SurfaceData s = (SurfaceData)0;
    s.albedo = _Tint.rgb;
    s.metallic = 0.72;
    s.smoothness = _Gloss;
    s.occlusion = 1;
    s.alpha = _Tint.a;
    return UniversalFragmentPBR(lighting, s);";

        const string Jade = @"float t = saturate(0.52 + lighting.normalWS.y * 0.46);
    half3 albedo = lerp(half3(0.012,0.044,0.14),_Tint.rgb,t);
    return UniversalFragmentPBR(lighting, albedo, 0.0, half3(0.12,0.36,0.34), _Gloss, 1.0, albedo*0.09, 1.0);";

        const string Enamel = @"SurfaceData s = (SurfaceData)0;
    half4 paint = SAMPLE_TEXTURE2D(_Pattern, sampler_Pattern, i.uv);
    Light key = GetMainLight();
    s.albedo = paint.rgb * _Tint.rgb;
    s.emission = paint.rgb * key.color * 0.1;
    s.smoothness = _Gloss;
    s.occlusion = 1.0;
    s.alpha = 1.0;
    half4 lit = UniversalFragmentPBR(lighting, s);
    return lit;";

        public static object CheckLitImport(string monitor)
        {
            using var guard = new ValidationMemoryGuard(monitor, 30);
            void Pulse() => guard.Check();
            string folder = Path.GetFullPath("Temp/WhimShader/LitImport/" + monitor);
            Directory.CreateDirectory(folder);
            var results = new List<string>();
            string Source(string name, string surface, string flags = "") =>
                ForwardLit.Replace("NAME", name).Replace("FLAGS", flags).Replace("SURFACE", surface);
            void Assert(bool ok, string message)
            {
                Pulse();
                if (!ok) throw new InvalidOperationException("Lit import · " + message);
            }

            void Probe(string name, string program, bool specular = false, bool texture = false)
            {
                var report = WhimShaderLabImport.Convert(program, Pulse);
                File.WriteAllText(Path.Combine(folder, name + ".txt"), report.Summary());
                Assert(report.Ready, name + " · " + report.error);
                var graph = WhimShaderApi.Clone(null, report.json);
                try
                {
                    var pbr = graph.GetNodes<UnityPBRNode>().Single();
                    Assert(pbr.specularWorkflow == specular &&
                        pbr.FindSlot<MaterialSlot>(UnityPBRNode.WorldNormalSlot).isConnected &&
                        pbr.FindSlot<MaterialSlot>(specular ? UnityPBRNode.SpecularSlot : UnityPBRNode.MetallicSlot).isConnected,
                        name + " · workflow and lighting links after reopening");
                    Assert(!texture || graph.GetNodes<SceneLightingNode>().Any() && graph.GetNodes<WhimShaderRawSampleNode>().Any(),
                        "Expected editable main light and texture nodes. " + report.Summary());
                    Assert(graph.GetNodes<CustomInterpolatorNode>().Any(), "Missing varyings after reopening");
                    Assert(!graph.GetNodes<WhimShaderCustomFunctionNode>().Any(), name + " · unexpected residual HLSL. " + report.Summary());
                    report.generatedShader = WhimShaderRerouteNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                        "Hidden/WhimShader/Converted" + name, true).generatedShader;
                }
                finally { Object.DestroyImmediate(graph.owner); }

                Shader original = null;
                Material material = null;
                Texture2D pattern = null;
                try
                {
                    original = ShaderUtil.CreateShaderAsset(program, false);
                    original.hideFlags = HideFlags.HideAndDontSave;
                    if (specular || texture)
                    {
                        material = new Material(original) { hideFlags = HideFlags.HideAndDontSave };
                        material.SetColor("_Tint", texture ? Color.white : new Color(.08f, .94f, .7f));
                        material.SetFloat("_Gloss", texture ? .5f : .75f);
                    }
                    if (texture)
                    {
                        const int size = 128;
                        pattern = new Texture2D(size, size, TextureFormat.RGBA32, true) { hideFlags = HideFlags.HideAndDontSave };
                        for (int y = 0; y < size; y++)
                        for (int x = 0; x < size; x++)
                        {
                            float v = y / (float)size;
                            float wave = v * 3 + .23f * Mathf.Sin(Mathf.PI * (x * 4f / size + v * 2));
                            float t = Mathf.Repeat(wave, 1);
                            pattern.SetPixel(x, y, t < .43f ? new Color(.13f,.23f,.76f) :
                                t < .55f ? new Color(1,.59f,.18f) : new Color(.98f,.93f,.86f));
                        }
                        pattern.Apply();
                        material.SetTexture("_Pattern", pattern);
                        material.SetTextureScale("_Pattern", new Vector2(2, 1));
                        material.SetTextureOffset("_Pattern", new Vector2(.1f, .12f));
                    }
                    using var comparison = WhimShaderImportComparison.Render(report, original, material, Pulse);
                    for (int i = 0; i < comparison.images.Length; i++)
                        File.WriteAllBytes(Path.Combine(folder, name + "-" + i + ".png"), comparison.images[i].EncodeToPNG());
                    File.AppendAllText(Path.Combine(folder, name + ".txt"), "\n\n" + comparison.Summary);
                    Assert(comparison.covered > 14000 && comparison.images.Take(2).All(img =>
                    {
                        var pixels = img.GetPixels32();
                        return pixels.Count(c => c.g > 20 && c.r + c.g + c.b > 100) > 4000;
                    }), name + " · empty or error-shader preview");
                    Assert(comparison.mean < .0001f && comparison.peak < .01f && comparison.alpha < .001f,
                        name + " · forward comparison outside tolerance. " + comparison.Summary);
                    results.Add(name + " · " + comparison.Summary);
                }
                finally
                {
                    Object.DestroyImmediate(pattern);
                    Object.DestroyImmediate(material);
                    Object.DestroyImmediate(original);
                }
            }

            var rejected = WhimShaderLabImport.Convert(Source("Unsupported", Copper).Replace("SampleSH(lighting.normalWS)", "_Tint.rgb"), Pulse);
            Assert(!rejected.Ready && rejected.error.Contains("bakedGI"), "Custom baked GI must not silently disappear. " + rejected.error);
            CheckLitPasses(Source("Coated", Copper), Pulse, Assert);
            Probe("Copper", Source("Copper", Copper));
            Probe("Jade", Source("Jade", Jade, "#define _SPECULAR_SETUP 1"), specular: true);
            Probe("Enamel", Source("Enamel", Enamel), texture: true);
            return new { passed = true, folder, results };
        }

        static void CheckLitPasses(string program, Action pulse, Action<bool, string> check)
        {
            string forward = program.Replace("#pragma target 3.5",
                "#define _CLEARCOAT 1\n#pragma target 3.5\n#pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING")
                .Replace("s.metallic = 0.72;", "s.metallic = 0.72; s.clearCoatMask = 1; s.clearCoatSmoothness = 0.83; clip(s.albedo.r - 0.35);")
                .Replace("SurfaceData s = (SurfaceData)0;", "SurfaceData s; ZERO_INITIALIZE(SurfaceData, s);")
                .Replace("o.positionCS = TransformObjectToHClip(v.positionOS.xyz);",
                    "VertexPositionInputs mesh = GetVertexPositionInputs(v.positionOS.xyz); o.positionCS = mesh.positionCS;")
                .Replace("o.positionWS = TransformObjectToWorld(v.positionOS.xyz);", "o.positionWS = mesh.positionWS;");
            int start = program.IndexOf("Pass {", StringComparison.Ordinal);
            int last = program.IndexOf("ENDHLSL", StringComparison.Ordinal) + 7;
            string custom = program.Substring(start, last - start).Replace("UniversalForward", "CoatingMask")
                .Replace("#pragma multi_compile _ _ADDITIONAL_LIGHTS", "#pragma multi_compile _ _MAIN_LIGHT_SHADOWS")
                .Replace("s.albedo = _Tint.rgb;", "s.albedo = GetMainLight(lighting.shadowCoord).color * _Tint.rgb;") + "\n }";
            int afterPass = forward.IndexOf('}', forward.IndexOf("ENDHLSL", StringComparison.Ordinal)) + 1;
            var report = WhimShaderLabImport.Convert(forward.Insert(afterPass, "\n" + custom), pulse);
            check(report.Ready, report.error);
            var graph = WhimShaderApi.Clone(null, report.json);
            try
            {
                var target = WhimCustomPass.Target(graph);
                check(target.lightingVariants.enabled.Contains("_REFLECTION_PROBE_BLENDING") &&
                    !target.customPasses.Single().lightingVariants.enabled.Contains("_REFLECTION_PROBE_BLENDING") &&
                    target.customPasses.Single().lightingVariants.enabled.Contains("_MAIN_LIGHT_SHADOWS"),
                    "The custom pass must retain its own light and reflection variants.");
                check(graph.GetNodes<UnityPBRNode>().Count(n => n.clearCoat) == 1 &&
                    graph.GetNodes<WhimShaderPassSwitchNode>().Any() && graph.GetNodes<SceneLightingNode>().Any(),
                    "Coated forward and main-light custom branches after reopening");
            }
            finally { Object.DestroyImmediate(graph.owner); }
        }
    }
}
