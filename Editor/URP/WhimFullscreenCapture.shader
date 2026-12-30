Shader "Hidden/WhimShader/FullscreenCapture"
{
    SubShader
    {
        Pass
        {
            ZWrite Off ZTest Always Cull Off
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/PackNormalsTexture.hlsl"

            float4 _WhimExtent;
            TEXTURE2D(_SourceDepth);
            TEXTURE2D(_SourceNormal);
            TEXTURE2D(_SourceOpaque);
            struct Output
            {
                float4 geometry : SV_Target0;
                float4 opaque : SV_Target1;
            };

            float4 Vert(uint id : SV_VertexID) : SV_POSITION { return GetFullScreenTriangleVertexPosition(id); }

            Output Frag(float4 position : SV_POSITION)
            {
                float2 uv = position.xy * _WhimExtent.zw;
                float3 normal = SAMPLE_TEXTURE2D_LOD(_SourceNormal, sampler_PointClamp, uv, 0).xyz;
                float depth = SAMPLE_TEXTURE2D_LOD(_SourceDepth, sampler_PointClamp, uv, 0).r;
                Output result;
                result.geometry = float4(UnpackNormalWSFromTexture(normal), depth);
                result.opaque = SAMPLE_TEXTURE2D_LOD(_SourceOpaque, sampler_LinearClamp, uv, 0);
                return result;
            }
            ENDHLSL
        }
    }
}
