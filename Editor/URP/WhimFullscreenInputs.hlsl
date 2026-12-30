#ifndef WHIM_FULLSCREEN_PREVIEW_INPUTS
#define WHIM_FULLSCREEN_PREVIEW_INPUTS
// Included only in the preview copy of the generated shader. Preview cameras have
// their own projection, so use the source camera's planes for native depth nodes.
TEXTURE2D(_WhimScene);
TEXTURE2D(_WhimOpaque);
TEXTURE2D(_WhimCameraColor);
SAMPLER(whim_camera_point_clamp_sampler);
SAMPLER(whim_camera_linear_clamp_sampler);
float4 _WhimClip; // near, far, orthographic, has geometry

float4 WhimSceneGeometry(float2 uv)
{
    if (_WhimClip.w == 0) return float4(0, 0, 0, UNITY_RAW_FAR_CLIP_VALUE);
    return SAMPLE_TEXTURE2D_LOD(_WhimScene, whim_camera_point_clamp_sampler, uv, 0);
}

float WhimEyeDepth(float raw)
{
    #if UNITY_REVERSED_Z
        float d = 1.0 - raw;
    #else
        float d = raw;
    #endif
    if (_WhimClip.z > 0.5) return lerp(_WhimClip.x, _WhimClip.y, d);
    return rcp(lerp(rcp(_WhimClip.x), rcp(_WhimClip.y), d));
}

#undef SHADERGRAPH_SAMPLE_SCENE_DEPTH
#undef SHADERGRAPH_SAMPLE_SCENE_NORMAL
#undef SHADERGRAPH_SAMPLE_SCENE_COLOR
#define SHADERGRAPH_SAMPLE_SCENE_DEPTH(uv) WhimSceneGeometry(uv).a
#define SHADERGRAPH_SAMPLE_SCENE_NORMAL(uv) WhimSceneGeometry(uv).xyz
#define SHADERGRAPH_SAMPLE_SCENE_COLOR(uv) SAMPLE_TEXTURE2D_LOD(_WhimOpaque, whim_camera_linear_clamp_sampler, uv, 0).rgb
#endif
