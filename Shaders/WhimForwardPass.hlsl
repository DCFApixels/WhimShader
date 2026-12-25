// Fragment framing adapted from URP 17.7.0 PBRForwardPass.hlsl / UnlitPass.hlsl.
// Copyright Unity Technologies ApS. Unity Companion License; see Unity-NOTICE.md.
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DistanceFog.hlsl"

PackedVaryings vert(Attributes input)
{
    return PackVaryings(BuildVaryings(input));
}

void frag(PackedVaryings packedInput, out half4 outColor : SV_Target0
#ifdef _WRITE_RENDERING_LAYERS
    , out uint outRenderingLayers : SV_Target1
#endif
)
{
    Varyings input = UnpackVaryings(packedInput);
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
#if defined(WHIM_INSPECT_GEOMETRY) || defined(WHIM_INSPECT_VERTEX)
    // Inspect generated facets before Vertex, or interpolated normals after Vertex.
    // Keep this path independent of fragment graph shading and alpha clipping.
    float3 face = cross(ddy(input.positionWS), ddx(input.positionWS));
    face *= rsqrt(max(dot(face, face), 1e-24));
#if defined(WHIM_INSPECT_GEOMETRY)
    outColor = half4(0.52 + 0.46 * face, 1);
#else
    float3 normal = dot(input.normalWS, input.normalWS) > 1e-8 ? normalize(input.normalWS) : face;
    outColor = half4(normal * 0.5 + 0.5, 1);
#endif
#else
    // WhimVaryings initializes the lighting context before evaluating any nodes.
    SurfaceDescription surface = BuildSurfaceDescription(input);
#if defined(_SURFACE_TYPE_TRANSPARENT)
    bool transparent = true;
#else
    bool transparent = false;
#endif
#if defined(_ALPHATEST_ON)
    half alpha = AlphaDiscard(surface.Alpha, surface.AlphaClipThreshold);
#elif defined(_SURFACE_TYPE_TRANSPARENT)
    half alpha = surface.Alpha;
#else
    half alpha = 1;
#endif
#if defined(LOD_FADE_CROSSFADE) && USE_UNITY_CROSSFADE
    LODFadeCrossFade(input.positionCS);
#endif
#if defined(WHIM_CUSTOM_PASS)
    // Renderer features can consume data masks. Preserve graph RGB and Alpha
    // independently of the main material's surface type, fog and exposure.
    outColor = half4(surface.WhimColor, surface.Alpha);
    #if defined(WHIM_CUSTOM_PREMULTIPLY)
        outColor.rgb *= outColor.a;
    #endif
#else
    float3 color = surface.WhimColor;
    // No UniversalFragmentUnlit/PBR here: nodes already supplied final radiance.
    color = ClampExposed(GetPreExposureMultiplier() * BlendDistanceFog(color, input.positionCS));
#if defined(_ALPHAPREMULTIPLY_ON)
    color *= alpha;
#elif defined(_ALPHAMODULATE_ON)
    color = AlphaModulate(color, alpha);
#endif
    outColor = half4(color, OutputAlpha(alpha, transparent));
#endif
#endif
#ifdef _WRITE_RENDERING_LAYERS
    outRenderingLayers = EncodeMeshRenderingLayer();
#endif
}
