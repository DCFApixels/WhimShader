// Scene light traversal adapted from URP 17.7.0 Lighting.hlsl.
// Copyright Unity Technologies ApS. Unity Companion License; see Unity-NOTICE.md.
#ifndef WHIM_LIGHTING_INCLUDED
#define WHIM_LIGHTING_INCLUDED

struct WhimSceneLightingData
{
    float3 mainDirection;
    float3 mainColor;
    float mainDistanceAttenuation;
    float mainShadowAttenuation;
    float3 additionalDiffuse;
    float3 bakedGI;
    float3 vertexLighting;
    float4 shadowMask;
    float directAO;
    float indirectAO;
};

#if !defined(WHIM_SURFACE_CONTEXT) || defined(SHADERGRAPH_PREVIEW)
float3 _WhimPreviewLightDirectionWS;
#else
// URP normally chooses the workflow, highlights, environment and coat with
// shader-wide defines. Here their arguments are constants at each call site.
// Keep URP's light sampling, BRDFs, shadowing, GI, AO and final composition.
URP_LIGHT_ACCUM3 WhimDirectPBR(BRDFData baseBRDF, BRDFData coat, Light light, InputData data,
    uint layers, bool highlights, half mask, half coatFresnel)
{
#ifdef _LIGHT_LAYERS
    if (!IsMatchingLightLayer(light.layerMask, layers)) return 0;
#endif
    half3 n = data.normalWS, v = data.viewDirectionWS;
    URP_LIGHT_ACCUM3 color = LightingPhysicallyBased(baseBRDF, coat, light, n, v, 0, !highlights);
    if (highlights && mask > 0)
    {
        half spec = kDielectricSpec.r * DirectBRDFSpecular(coat, n, light.direction, v);
        half attenuation = light.distanceAttenuation * light.shadowAttenuation * saturate(dot(n, light.direction));
        color = color * (1 - mask * coatFresnel) + light.color * (attenuation * spec * mask);
    }
    return color;
}

float3 WhimConfiguredPBR(InputData inputData, SurfaceData surface, bool specularWorkflow,
    bool highlights, bool reflections)
{
    BRDFData baseBRDF;
    if (specularWorkflow)
    {
        half r = ReflectivitySpecular(surface.specular);
        InitializeBRDFDataDirect(surface.albedo, surface.albedo * (1 - r), surface.specular,
            r, 1 - r, surface.smoothness, surface.alpha, baseBRDF);
    }
    else InitializeBRDFData(surface, baseBRDF);
#if defined(DEBUG_DISPLAY)
    float4 debugColor;
    if (CanDebugOverrideOutputColor(inputData, surface, baseBRDF, debugColor))
        return CompensateDebugColorForPreExposure(debugColor).rgb;
#endif
    half mask = surface.clearCoatMask;
    BRDFData coat = (BRDFData)0;
    if (mask > 0) InitializeBRDFDataClearCoat(mask, surface.clearCoatSmoothness, baseBRDF, coat);
    half4 shadows = CalculateShadowMask(inputData);
    AmbientOcclusionFactor ao = CreateAmbientOcclusionFactor(inputData, surface);
    uint layers = GetMeshRenderingLayer();
    Light mainLight = GetMainLight(inputData, shadows, ao);
    half3 n = inputData.normalWS, v = inputData.viewDirectionWS;
    MixRealtimeAndBakedGI(mainLight, n, inputData.bakedGI);
    LightingData lighting = CreateLightingData(inputData, surface);
    half fresnel = Pow4(1.0 - saturate(dot(n, v)));
    half coatFresnel = kDielectricSpec.x + kDielectricSpec.a * fresnel;
    half3 ray = reflect(-v, n);
    half3 env = 0;
    if (reflections)
        env = GlossyEnvironmentReflection(ray, inputData.positionWS, baseBRDF.perceptualRoughness, 1, inputData.normalizedScreenSpaceUV);
    lighting.giColor = EnvironmentBRDF(baseBRDF, inputData.bakedGI, env, fresnel);
    if (IsOnlyAOLightingFeatureEnabled()) lighting.giColor = 1;
    if (reflections && mask > 0)
    {
        half3 coatEnv = GlossyEnvironmentReflection(ray, inputData.positionWS, coat.perceptualRoughness, 1, inputData.normalizedScreenSpaceUV);
        lighting.giColor = lighting.giColor * (1 - mask * coatFresnel) + EnvironmentBRDFClearCoat(coat, mask, coatEnv, fresnel);
    }
    lighting.giColor *= ao.indirectAmbientOcclusion;
    lighting.mainLightColor = WhimDirectPBR(baseBRDF, coat, mainLight, inputData, layers, highlights, mask, coatFresnel);
#if defined(_ADDITIONAL_LIGHTS)
    uint pixelLightCount = GetAdditionalLightsCount();
#if USE_CLUSTER_LIGHT_LOOP
    [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
    {
        CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
        Light light = GetAdditionalLight(lightIndex, inputData, shadows, ao);
        lighting.additionalLightsColor += WhimDirectPBR(baseBRDF, coat, light, inputData, layers, highlights, mask, coatFresnel);
    }
#endif
    LIGHT_LOOP_BEGIN(pixelLightCount)
        Light light = GetAdditionalLight(lightIndex, inputData, shadows, ao);
        lighting.additionalLightsColor += WhimDirectPBR(baseBRDF, coat, light, inputData, layers, highlights, mask, coatFresnel);
    LIGHT_LOOP_END
#endif
#if defined(_ADDITIONAL_LIGHTS_VERTEX)
    lighting.vertexLightingColor += inputData.vertexLighting * baseBRDF.diffuse;
#endif
    URP_LIGHT_ACCUM3 result = CalculateFinalColor(lighting, surface.alpha).rgb;
#if !defined(_EXPOSURE) && REAL_IS_HALF && !defined(UNITY_PLATFORM_META_QUEST)
    result = min(result, HALF_MAX);
#endif
    return result;
}
#endif

float3 WhimUnityPBR(float3 baseColor, float3 normalWS, float metallic,
    float smoothness, float occlusion, float3 emission, float3 viewDirectionWS,
    bool specularWorkflow, float3 specular, bool highlights, bool reflections, float mask, float coatSmoothness,
    bool standard)
{
#if defined(WHIM_SURFACE_CONTEXT) && !defined(SHADERGRAPH_PREVIEW)
    InputData inputData = WhimInputForNormal(normalWS);
    SurfaceData surface = (SurfaceData)0;
    surface.albedo = baseColor;
    surface.metallic = saturate(metallic);
    surface.specular = saturate(specular);
    surface.smoothness = saturate(smoothness);
    surface.occlusion = saturate(occlusion);
    surface.emission = emission;
    surface.alpha = 1; // Final Alpha owns blending; never premultiply a lighting node.
    surface.normalTS = half3(0, 0, 1);
    surface.clearCoatMask = saturate(mask);
    surface.clearCoatSmoothness = saturate(coatSmoothness);
#if defined(_DBUFFER)
    ApplyDecalToSurfaceData(inputData.positionCS, surface, inputData);
    // Decals can change the normal, so evaluate directional GI for that normal.
    InputData decalGI = WhimInputForNormal(inputData.normalWS);
    inputData.bakedGI = decalGI.bakedGI;
    inputData.shadowMask = decalGI.shadowMask;
#endif
    if (standard) return UniversalFragmentPBR(inputData, surface).rgb;
    return WhimConfiguredPBR(inputData, surface, specularWorkflow, highlights, reflections);
#else
    float3 n = normalWS * rsqrt(max(dot(normalWS, normalWS), 1e-8));
    float3 l = _WhimPreviewLightDirectionWS;
    float3 h = l + viewDirectionWS;
    h *= rsqrt(max(dot(h, h), 1e-8));
    float ndotl = saturate(dot(n, l));
    bool lit = highlights && ndotl > 0 && dot(n, viewDirectionWS) > 0;
    float spec = lit
        ? pow(saturate(dot(n, h)), exp2(1 + 10 * saturate(smoothness))) : 0;
    float3 f0 = specularWorkflow ? saturate(specular) : lerp(float3(0.04, 0.04, 0.04), baseColor, saturate(metallic));
    float reflectivity = specularWorkflow ? max(f0.r, max(f0.g, f0.b)) : saturate(metallic);
    float3 color = baseColor * (1 - reflectivity) * (0.2 * saturate(occlusion) + ndotl) + f0 * spec;
    if (lit && mask > 0)
    {
        float coat = pow(saturate(dot(n, h)), exp2(1 + 10 * saturate(coatSmoothness)));
        color = lerp(color, color * 0.96 + 0.04 * coat, saturate(mask));
    }
    return color + emission;
#endif
}

float3 WhimUnityPBR(float3 baseColor, float3 normalWS, float metallic,
    float smoothness, float occlusion, float3 emission, float3 viewDirectionWS)
{
    return WhimUnityPBR(baseColor, normalWS, metallic, smoothness, occlusion, emission, viewDirectionWS,
        false, 0, true, true, 0, 1, true);
}

// Existing ShaderLab exports include this file and call the six-argument form.
#if defined(WHIM_SURFACE_CONTEXT) && !defined(SHADERGRAPH_PREVIEW)
float3 WhimUnityPBR(float3 baseColor, float3 normalWS, float metallic,
    float smoothness, float occlusion, float3 emission)
{
    return WhimUnityPBR(baseColor, normalWS, metallic, smoothness, occlusion, emission, WhimFragmentInput.viewDirectionWS);
}
#endif

WhimSceneLightingData WhimSceneLighting(float3 normalWS)
{
    WhimSceneLightingData result = (WhimSceneLightingData)0;
#if defined(WHIM_SURFACE_CONTEXT) && !defined(SHADERGRAPH_PREVIEW)
    InputData inputData = WhimInputForNormal(normalWS);
    SurfaceData surface = (SurfaceData)0;
    surface.occlusion = 1;
    half4 shadowMask = CalculateShadowMask(inputData);
    AmbientOcclusionFactor ao = CreateAmbientOcclusionFactor(inputData, surface);
    uint meshRenderingLayers = GetMeshRenderingLayer();
    Light mainLight = GetMainLight(inputData, shadowMask, ao);
    MixRealtimeAndBakedGI(mainLight, inputData.normalWS, inputData.bakedGI);
    result.mainDirection = mainLight.direction;
    result.mainColor = mainLight.color;
    result.mainDistanceAttenuation = mainLight.distanceAttenuation;
    result.mainShadowAttenuation = mainLight.shadowAttenuation;
#ifdef _LIGHT_LAYERS
    if (!IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers)) result.mainColor = 0;
#endif
    result.bakedGI = inputData.bakedGI;
    result.shadowMask = shadowMask;
    result.directAO = ao.directAmbientOcclusion;
    result.indirectAO = ao.indirectAmbientOcclusion;
#if defined(_ADDITIONAL_LIGHTS)
    uint pixelLightCount = GetAdditionalLightsCount();
#if USE_CLUSTER_LIGHT_LOOP
    [loop] for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); lightIndex++)
    {
        CLUSTER_LIGHT_LOOP_SUBTRACTIVE_LIGHT_CHECK
        Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, ao);
#ifdef _LIGHT_LAYERS
        if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
#endif
        result.additionalDiffuse += light.color * light.distanceAttenuation * light.shadowAttenuation
            * saturate(dot(inputData.normalWS, light.direction));
    }
#endif
    LIGHT_LOOP_BEGIN(pixelLightCount)
        Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, ao);
#ifdef _LIGHT_LAYERS
        if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
#endif
        result.additionalDiffuse += light.color * light.distanceAttenuation * light.shadowAttenuation
            * saturate(dot(inputData.normalWS, light.direction));
    LIGHT_LOOP_END
#endif
#if defined(_ADDITIONAL_LIGHTS_VERTEX)
    result.vertexLighting = inputData.vertexLighting;
#endif
#else
    result.mainDirection = _WhimPreviewLightDirectionWS;
    result.mainColor = 1;
    result.mainDistanceAttenuation = 1;
    result.mainShadowAttenuation = 1;
    result.bakedGI = 0.2;
    result.shadowMask = 1;
    result.directAO = 1;
    result.indirectAO = 1;
#endif
    return result;
}
#endif
