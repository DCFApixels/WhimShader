using System;
using System.Linq;
using UnityEditor.Graphing;
using UnityEditor.Rendering.Universal.ShaderGraph;
using UnityEditor.ShaderGraph;
using UnityEditor.ShaderGraph.Internal;
using UnityEngine;
using Object = UnityEngine.Object;

namespace DCFApixels.WhimShader
{
    public static partial class WhimShaderExpansionValidation
    {
        const string Waves = @"Shader ""Demo/Waves"" {
 Properties {
    [MainTexture] _MainTex (""Base Map"", 2D) = ""white"" {}
    [HDR] _Tint (""Color"", Color) = (1,0.25,0.4,1)
    _Gain (""Gain"", Range(0, 2)) = 0.7
    _W (""Size"", Vector) = (1, 2, 0, 0)
 }
 SubShader { Tags { ""RenderPipeline""=""UniversalPipeline"" ""Queue""=""Transparent"" }
 Pass {
 Cull Off ZWrite Off ZTest LEqual Blend SrcAlpha OneMinusSrcAlpha
 HLSLPROGRAM
 #pragma vertex vert
 #pragma fragment frag
 #include ""Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl""
 TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);
 CBUFFER_START(UnityPerMaterial)
 float4 _MainTex_ST, _Tint, _W;
 float _Gain;
 CBUFFER_END
 struct Attributes {float4 positionOS:POSITION; float2 uv:TEXCOORD0;};
 struct Varyings {float4 pos:SV_POSITION; float2 uv:TEXCOORD0;};
 Varyings vert(Attributes v) {
 Varyings o;
 float3 p = v.positionOS.xyz;
 p.y += sin(_Time.y)*_Gain;
 o.pos = TransformObjectToHClip(p);
 o.uv = TRANSFORM_TEX(v.uv, _MainTex);
 return o;
 }
 half4 frag(Varyings i) : SV_Target {
 half4 color = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv);
 return color * _Tint * _Gain;
 }
 ENDHLSL
 }
 }
}";

        static void CheckUnlitImport(ValidationMemoryGuard guard, Action<bool, string> check)
        {
            void Pulse() => guard.Check();
            var report = WhimShaderLabImport.Convert(Waves, Pulse);
            if (!report.Ready) throw new Exception(report.Summary());
            check(report.retained.Count == 0 && report.converted.Count > 5 && report.review.Count > 0,
                "Unlit report separates native conversion from render state notes. " + string.Join(", ", report.retained));
            var graph = WhimShaderApi.Clone(null, report.json);
            try
            {
                check(!graph.GetNodes<UnityPBRNode>().Any() && !graph.GetNodes<WhimShaderCustomFunctionNode>().Any(),
                    "Unlit import reopens without lighting or fallback functions");
                var target = graph.activeTargets.OfType<UniversalTarget>().Single();
                check(target.surfaceType == SurfaceType.Transparent && target.alphaMode == AlphaMode.Alpha &&
                    target.renderFace == RenderFace.Both && target.zWriteControl == ZWriteControl.ForceDisabled &&
                    target.zTestMode == ZTestMode.LEqual, "Cull, alpha blend, ZWrite and ZTest survive reopening");
                var gain = graph.properties.OfType<Vector1ShaderProperty>().Single();
                var tint = graph.properties.OfType<ColorShaderProperty>().Single();
                check(gain.referenceName == "_Gain" && gain.displayName == "Gain" && gain.value == .7f &&
                    gain.rangeValues == new Vector2(0, 2) && gain.floatType == FloatType.Slider &&
                    tint.colorMode == ColorMode.HDR && tint.value.g == .25f &&
                    graph.properties.OfType<Vector4ShaderProperty>().Single().value.y == 2,
                    "Range, HDR color, vector defaults and property names survive serialization");
                check(graph.properties.OfType<Texture2DShaderProperty>().Single().useTilingAndOffset &&
                    graph.GetNodes<SplitTextureTransformNode>().Count() == 1 &&
                    graph.GetNodes<UVNode>().Any() && !graph.GetNodes<WhimShaderRawSampleNode>().Single().transformUV,
                    "TRANSFORM_TEX is applied once before the raw sample");
                check(graph.GetNodes<TimeNode>().Count() == 1 && graph.GetNodes<SineNode>().Any() &&
                    graph.GetNodes<CustomInterpolatorNode>().Single().e_targetBlockNode != null &&
                    graph.GetNodes<BlockNode>().Single(b => b.descriptor == BlockFields.VertexDescription.Position)
                        .GetInputNodeFromSlot(0) != null, "Vertex displacement, Time and typed interpolation survive reopening");
                check(graph.GetNodes<BlockNode>().Single(b => b.descriptor == WhimSurfaceBlocks.Color).GetInputNodeFromSlot(0) != null &&
                    graph.GetNodes<BlockNode>().Single(b => b.descriptor == BlockFields.SurfaceDescription.Alpha).GetInputNodeFromSlot(0) is SplitNode,
                    "Unlit color and alpha both remain connected");
                Pulse();
                var shader = WhimShaderSwitcherNode.Generate(graph, graph.outputNode, GenerationMode.ForReals,
                    "WhimShader/ReopenedImport", true).generatedShader;
                check(shader.Contains("_MainTex_ST") && shader.Contains("_Tint") && shader.Contains("WSI_TEXCOORD0") &&
                    shader.Contains("SAMPLE_TEXTURE2D") && shader.Contains("sin("), "Reopened import generates both shader stages");
                CheckWaveMath(graph, check);
            }
            finally { Object.DestroyImmediate(graph.owner); }

            var legacy = Waves.Replace("HLSLPROGRAM", "CGPROGRAM").Replace("ENDHLSL", "ENDCG")
                .Replace("Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl", "UnityCG.cginc")
                .Replace("TEXTURE2D(_MainTex); SAMPLER(sampler_MainTex);", "sampler2D _MainTex;")
                .Replace("CBUFFER_START(UnityPerMaterial)", "").Replace("CBUFFER_END", "")
                .Replace("TransformObjectToHClip(p)", "UnityObjectToClipPos(p)")
                .Replace("SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, i.uv)", "tex2D(_MainTex, i.uv)")
                .Replace("return color * _Tint * _Gain;", "for (int k=0; k<2; k++) { color *= _Gain; } return color * _Tint;");
            var residual = WhimShaderLabImport.Convert(legacy, Pulse);
            if (!residual.Ready) throw new Exception(residual.Summary());
            check(residual.retained.Count > 0 && residual.Summary().Contains("Kept in Custom Function"),
                "CG tex2D and a retained HLSL loop are identified in the report");

            void Reject(string source, string reason)
            {
                var failed = WhimShaderLabImport.Convert(source, Pulse);
                check(!failed.Ready && failed.json == null && failed.error.Contains(reason),
                    "No partial graph for " + reason + ". " + failed.error);
            }
            Reject(Waves.Replace("Pass {", "Pass {} Pass {"), "one Unlit Pass");
            Reject(Waves.Replace("Cull Off", "Cull [_Cull]"), "Cull");
            Reject(Waves.Replace("#pragma vertex", "#pragma shader_feature _FOO\n#pragma vertex"), "shader_feature");
            Reject(Waves.Replace("TransformObjectToHClip(p)", "float4(p, 1)"), "TransformObjectToHClip");
            CheckUnlitFeatures(Pulse, check);
        }
    }
}
