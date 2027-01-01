#ifndef VIVIDRP_MICROCYLINDER_LIGHTING_INCLUDED
#define VIVIDRP_MICROCYLINDER_LIGHTING_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividMicrocylinderClosure.hlsl"

// Follow V along the leg. A millimetre-scale chord rejects the high-frequency
// relief of individual knit triangles without painting a knee mask into the UVs.
float VividMicrocylinderSectionOffset(float3 positionWS, float3 stepWS, out float3 deltaWS)
{
    deltaWS = 0.0f;
    float2 uv = ComputeNormalizedDeviceCoordinates(positionWS + stepWS, UNITY_MATRIX_VP);
    if (!all(uv >= 0.0f) || !all(uv < 1.0f))
        return 0.0f;
    uint2 coord = uint2(uv * _ScreenSize.xy);
    VividSubstratePixelHeader other = VividUnpackSubstratePixelHeader(
        _SubstrateClosureBuffer.Load(int4(coord, 0, 0)));
    if (other.mode != VIVID_SUBSTRATE_MODE_MICROCYLINDER || !VividIsSubstrateHeaderValid(other))
        return 0.0f;

    float rawDepth = _DepthTexture.Load(int3(coord, 0));
    float2 sampleUV = (float2(coord) + 0.5f) * _ScreenSize.zw;
    deltaWS = ComputeWorldSpacePosition(sampleUV, rawDepth, UNITY_MATRIX_I_VP) - positionWS;
    // Fade unreliable foreshortened taps, depth discontinuities and sub-pixel spans.
    float3 errorWS = deltaWS - stepWS;
    return 1.0f - smoothstep(0.0625f, 0.49f, dot(errorWS, errorWS) / dot(stepWS, stepWS));
}

float VividMicrocylinderLongitudinalCurvature(float3 positionWS, float3 N, float3 tangentWS)
{
    float3 V = cross(N, tangentWS);
    float lenSq = dot(V, V);
    if (lenSq < 1e-8f)
        return 0.0f;
    V *= rsqrt(lenSq);
    float3 stepWS = 0.005f * V;
    float3 a, b, c, d;
    float validA = VividMicrocylinderSectionOffset(positionWS, -2.0f * stepWS, a);
    float validB = VividMicrocylinderSectionOffset(positionWS, -stepWS, b);
    float validC = VividMicrocylinderSectionOffset(positionWS,  stepWS, c);
    float validD = VividMicrocylinderSectionOffset(positionWS,  2.0f * stepWS, d);
    return VividMicrocylinderBendCurvature(
        float2(dot(a, V), dot(a, N)), float2(dot(b, V), dot(b, N)),
        float2(dot(c, V), dot(c, N)), float2(dot(d, V), dot(d, N)),
        float4(validA, validB, validC, validD));
}

// Eq. 14 depends on both directions even through Q. Integrate over the emitter,
// rather than replacing it with a single representative direction or a GGX LTC.
float3 VividMicrocylinderArea(VividMicrocylinderCloth cloth, float3 N, float3 V,
    float3 positionWS, AreaLightData light)
{
    ApplyRectangularAreaLightBarnDoor(light, positionWS);
    float intensity = EvaluateAreaLightIntensity(light, positionWS);
    if (intensity <= 0.0f || light.width <= 0.0f)
        return 0.0f;

    bool rectangle = light.lightType == VIVID_AREA_LIGHT_TYPE_RECTANGLE;
    float3 center = light.positionWS - positionWS;
    float3 sum = 0.0f;
    // Deterministic 55-point Fibonacci lattice on a rectangle. Tube lights in
    // VividRP are zero-height lines, integrated per unit projected width.
    const uint rectangleSamples = 55u;
    uint count = rectangle ? rectangleSamples : 32u;
    [loop]
    for (uint j = 0u; j < count; ++j)
    {
        float x = (j + 0.5f) / (float)count - 0.5f;
        float y = ((j * 34u) % rectangleSamples + 0.5f) / (float)rectangleSamples - 0.5f;
        float3 toLight = center + x * light.width * light.rightWS;
        if (rectangle)
            toLight += y * light.height * light.upWS;
        float distSq = dot(toLight, toLight);
        if (distSq <= 0.0f)
            continue;

        float3 L = toLight * rsqrt(distSq);
        float projected = rectangle ? light.height * max(-dot(L, light.forwardWS), 0.0f)
                                    : length(cross(L, light.rightWS));
        sum += VividEvaluateMicrocylinder(cloth, N, V, L) * (projected / distSq);
    }
    return sum * (intensity * light.width / (float)count) * max(light.color, 0.0f);
}

bool TryEvaluateDeferredMicrocylinderLighting(VividSubstratePixelHeader header, VividSurfaceSummaryData summary,
    uint2 pixelCoord, float3 positionWS, out VividSimpleSlabDeferredLighting result, out float3 diffuseBounce)
{
    result = (VividSimpleSlabDeferredLighting)0;
    diffuseBounce = 0.0f;
    VividOpenPBROpaqueInputs skin;
    VividMicrocylinderCloth cloth;
    VividMicrocylinderCurvature curve;
    if (_VividOpenPBRLutsReady == 0u || !VividTryLoadSubstrateMicrocylinder(
        _SubstrateClosureBuffer, pixelCoord, header, skin, cloth, curve))
        return false;

    // Only the transmitted skin receives diffuse GI and Burley diffusion.
    // Neither GGX environment prefiltering nor screen-space SSS represents yarn scattering.
    if (!TryEvaluateDeferredOpaqueInputs(skin, summary, pixelCoord, positionWS, result, diffuseBounce))
        return false;
    result.indirectSpecularLighting = 0.0f;
    result.specularLighting = 0.0f;

    float3 N = skin.normalWS;
    float3 V = SafeNormalize(GetWorldSpaceCameraViewDir(positionWS));
    UNITY_BRANCH
    if (curve.maxWidth > cloth.yarnU.gammaS)
    {
        float curvature = VividMicrocylinderLongitudinalCurvature(positionWS, N, cloth.tangentWS);
        cloth.yarnU.gammaS = VividMicrocylinderSurfaceWidth(cloth.yarnU.gammaS, curve, curvature);
    }
    VividDirectionalLightRange directionals = VividLight::Directionals();
    DirectionalLightData sun;
    uint index;
    [loop]
    while (directionals.Next(sun, index))
    {
        float shadow = EvaluateDeferredDirectionalShadowAttenuation(pixelCoord, index, sun);
        if (shadow > 0.0f)
            result.specularLighting += VividEvaluateMicrocylinder(cloth, N, V, SafeNormalize(sun.directionWS))
                * max(sun.color, 0.0f) * shadow;
    }

    VividLightCluster cluster = VividLight::Cluster(pixelCoord, positionWS);
    VividDeferredLocalShadowContext shadows = CreateDeferredLocalShadowContext(pixelCoord, cluster);
    VividLocalLightRange punctuals = cluster.Punctuals();
    PunctualLightData light;
    bool isShadowed;
    [loop]
    while (punctuals.NextPunctual(light, index, isShadowed))
    {
        float3 L;
        float4 distances;
        GetVividPunctualLightVectors(positionWS, light, L, distances);
        if (distances.y <= VIVID_SIMPLE_SLAB_MIN_PUNCTUAL_DISTANCE_SQ)
            continue;
        float attenuation = VividPunctualLightAttenuationWithDistanceModification(
            light, positionWS - light.positionWS, distances);
        if (isShadowed)
            attenuation *= EvaluateDeferredLocalShadowAttenuation(shadows, index, light);
        if (attenuation > 0.0f)
            result.specularLighting += VividEvaluateMicrocylinder(cloth, N, V, L)
                * max(light.color, 0.0f) * attenuation;
    }

    VividLocalLightRange areas = cluster.Areas();
    [loop]
    while (areas.NextSlot(index, isShadowed))
    {
        float shadow = isShadowed ? EvaluateDeferredAreaShadowAttenuation(shadows, index) : 1.0f;
        if (shadow > 0.0f)
            result.specularLighting += VividMicrocylinderArea(cloth, N, V, positionWS, VividLight::FetchArea(index))
                * shadow;
    }
    return true;
}

#endif
