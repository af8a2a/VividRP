#ifndef VIVID_BEER_SHADOW_MAP_INCLUDED
#define VIVID_BEER_SHADOW_MAP_INCLUDED

// ============================================================================
// VividRP Beer Shadow Map (BSM) for HeterogeneousVolumes Translucent / Particle Interleaving
// Verbatim logic port of UE 5.7.4:
//   - HeterogeneousVolumesBeerShadowMapUtils.ush (SHA256: D22D7300485497CE)
//   - HeterogeneousVolumesAdaptiveVolumetricShadowMapSampling.ush (INTERPOLANT_TYPE_EXPONENTIAL_FIT + 4-tap bilinear)
//
// Deviation Log vs UE 5.7.4:
//   1. ExpandBeerShadowMapData fixes UE line 50 typo `max(Data0.Tau[0], Data0.Tau[0])` -> `max(Data0.Tau[0], Data1.Tau[0])`.
//   2. Interpolate adds an explicit `WorldHitT >= Data.T[1]` clamp and `1e-5f` floor on `Tau0/Tau1` inside `-log(...)`
//      to guarantee zero Inf/NaN when smoke reaches full opacity (`Tau1 == 0`).
//   3. World distances are in Unity meters matching VividHeterogeneousVolumeRayMarch.hlsl.
// ============================================================================

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"

#define VIVID_BEER_SHADOW_MAP_COMBINE_METHOD_FIRST  0
#define VIVID_BEER_SHADOW_MAP_COMBINE_METHOD_EXPAND 1

struct FVividBeerShadowMapData
{
    float T[2];
    float Tau[2];
};

FVividBeerShadowMapData VividInitializeBeerShadowMapData(float Transmittance, float MaxTraceDistance)
{
    FVividBeerShadowMapData Data;
    Data.T[0] = MaxTraceDistance;
    Data.T[1] = 0.0f;
    Data.Tau[0] = Transmittance;
    Data.Tau[1] = Transmittance;
    return Data;
}

FVividBeerShadowMapData VividUnpackBeerShadowMapData(float4 PackedData)
{
    FVividBeerShadowMapData Data;
    Data.T[0] = PackedData.r;
    Data.T[1] = PackedData.g;
    Data.Tau[0] = PackedData.b;
    Data.Tau[1] = PackedData.a;
    return Data;
}

float4 VividPackBeerShadowMapData(FVividBeerShadowMapData Data)
{
    float4 PackedData;
    PackedData.r = Data.T[0];
    PackedData.g = Data.T[1];
    PackedData.b = Data.Tau[0];
    PackedData.a = Data.Tau[1];
    return PackedData;
}

bool VividIsValidBeerShadowMapData(FVividBeerShadowMapData Data)
{
    return Data.T[1] > Data.T[0];
}

FVividBeerShadowMapData VividExpandBeerShadowMapData(FVividBeerShadowMapData Data0, FVividBeerShadowMapData Data1)
{
    FVividBeerShadowMapData Result;
    Result.T[0] = min(Data0.T[0], Data1.T[0]);
    Result.T[1] = max(Data0.T[1], Data1.T[1]);
    Result.Tau[0] = max(Data0.Tau[0], Data1.Tau[0]);
    Result.Tau[1] = min(Data0.Tau[1], Data1.Tau[1]);
    return Result;
}

FVividBeerShadowMapData VividFirstBeerShadowMapData(FVividBeerShadowMapData Data0, FVividBeerShadowMapData Data1)
{
    bool bIsValid0 = VividIsValidBeerShadowMapData(Data0);
    bool bIsValid1 = VividIsValidBeerShadowMapData(Data1);

    if (bIsValid0 && bIsValid1)
    {
        if (Data0.T[0] < Data1.T[0])
            return Data0;
        else
            return Data1;
    }
    else if (bIsValid0)
    {
        return Data0;
    }
    return Data1;
}

FVividBeerShadowMapData VividCombineBeerShadowMapData(
    FVividBeerShadowMapData Data0,
    FVividBeerShadowMapData Data1,
    int CombineMethod)
{
    if (!VividIsValidBeerShadowMapData(Data0))
        return Data1;

    if (!VividIsValidBeerShadowMapData(Data1))
        return Data0;

    if (CombineMethod == VIVID_BEER_SHADOW_MAP_COMBINE_METHOD_FIRST)
        return VividFirstBeerShadowMapData(Data0, Data1);

    return VividExpandBeerShadowMapData(Data0, Data1);
}

// Verbatim UE INTERPOLANT_TYPE_EXPONENTIAL_FIT (HeterogeneousVolumesAdaptiveVolumetricShadowMapSampling.ush:119-126)
// with zero-transmittance NaN/Inf safety guard.
float VividBeerShadowMapInterpolate(FVividBeerShadowMapData Data, float WorldHitT)
{
    if (!VividIsValidBeerShadowMapData(Data) || WorldHitT <= Data.T[0])
        return 1.0f;

    if (WorldHitT >= Data.T[1])
        return saturate(Data.Tau[1]);

    float DeltaX = max(Data.T[1] - Data.T[0], 0.0f);
    if (DeltaX <= 1e-5f)
        return saturate(Data.Tau[1]);

    float Tau0 = max(Data.Tau[0], 1e-5f);
    float Tau1 = clamp(Data.Tau[1], 1e-5f, Tau0);
    float SigmaT = -log(Tau1 * rcp(Tau0)) * rcp(DeltaX);
    float X = clamp(WorldHitT - Data.T[0], 0.0f, DeltaX);
    float Transmittance = saturate(Data.Tau[0] * exp(-X * SigmaT));
    return isfinite(Transmittance) ? Transmittance : saturate(Data.Tau[1]);
}

// ============================================================================
// Camera-Space Global Beer Shadow Map Sampling (for Particles & Translucents)
// NOTE: Never call inside HeterogeneousVolumeLiveShading.compute (avoids D3D12 SRV/UAV hazard).
// ============================================================================

// x: active (>0.5), y: invFullWidth, z: invFullHeight, w: maxTraceDistanceMeters
float4 _VividHvBeerShadowMapParams;
Texture2D<float4> _VividHvBeerShadowMap;
Texture2D<float4> _VividHvScreenRadiance;

float VividSampleHeterogeneousVolumeTransmittance(float3 positionRWS, float2 screenPixelCoord)
{
    if (_VividHvBeerShadowMapParams.x <= 0.5f)
        return 1.0f;

    uint texW = 0u, texH = 0u;
    _VividHvBeerShadowMap.GetDimensions(texW, texH);
    if (texW == 0u || texH == 0u)
        return 1.0f;

    float2 uv = saturate(screenPixelCoord * _VividHvBeerShadowMapParams.yz);
    float worldHitT = length(positionRWS - GetCurrentViewPosition());

    // 4-tap bilinear filtering of evaluated transmittance (UE BeerShadowMap_SampleTransmittanceSimple:736-756)
    // avoids mixing raw T[0]/T[1] depths across smoke silhouette edges.
    float2 texelCoord = uv * float2((float)texW, (float)texH) - 0.5f;
    int2 baseCoord = (int2)floor(texelCoord);
    float2 weight = frac(texelCoord);
    int2 maxCoord = int2((int)texW - 1, (int)texH - 1);

    int2 c00 = clamp(baseCoord, int2(0, 0), maxCoord);
    int2 c10 = clamp(baseCoord + int2(1, 0), int2(0, 0), maxCoord);
    int2 c01 = clamp(baseCoord + int2(0, 1), int2(0, 0), maxCoord);
    int2 c11 = clamp(baseCoord + int2(1, 1), int2(0, 0), maxCoord);

    float t00 = VividBeerShadowMapInterpolate(VividUnpackBeerShadowMapData(_VividHvBeerShadowMap.Load(int3(c00, 0))), worldHitT);
    float t10 = VividBeerShadowMapInterpolate(VividUnpackBeerShadowMapData(_VividHvBeerShadowMap.Load(int3(c10, 0))), worldHitT);
    float t01 = VividBeerShadowMapInterpolate(VividUnpackBeerShadowMapData(_VividHvBeerShadowMap.Load(int3(c01, 0))), worldHitT);
    float t11 = VividBeerShadowMapInterpolate(VividUnpackBeerShadowMapData(_VividHvBeerShadowMap.Load(int3(c11, 0))), worldHitT);

    float ty0 = lerp(t00, t10, weight.x);
    float ty1 = lerp(t01, t11, weight.x);
    return saturate(lerp(ty0, ty1, weight.y));
}

// Applies camera-space BeerShadowMap depth-interleaved smoke occlusion to hardware-blended
// transparent surfaces rendered AFTER HeterogeneousVolumeComposite (Particles, Transparent Unlit, SheerFabric).
// blendMode: 0 = Alpha (SrcAlpha OneMinusSrcAlpha), 1 = Premultiply (One OneMinusSrcAlpha),
//            2 = Additive (SrcAlpha/One One), 3 = Multiply (DstColor Zero).
void VividApplyHeterogeneousVolumeOcclusionToTransparent(
    inout float3 rgb,
    inout float alpha,
    float3 positionRWS,
    float2 screenPixelCoord,
    float surfaceType,
    float blendMode)
{
    if (surfaceType <= 0.5f || _VividHvBeerShadowMapParams.x <= 0.5f)
        return;

    float hvTrans = VividSampleHeterogeneousVolumeTransmittance(positionRWS, screenPixelCoord);
    if (hvTrans >= 0.9999f)
        return;

    if (blendMode > 2.5f) // Multiply
    {
        rgb = lerp(1.0f.xxx, rgb, hvTrans);
    }
    else if (blendMode > 1.5f) // Additive
    {
        rgb *= hvTrans;
        alpha *= hvTrans;
    }
    else if (blendMode > 0.5f) // Premultiply
    {
        rgb *= hvTrans;
        alpha *= hvTrans;
    }
    else // Straight Alpha
    {
        alpha *= hvTrans;
    }
}

// Applies foreground HeterogeneousVolume smoke transmittance & inscattering to opaque-write
// refractive surfaces (e.g. Glass with Blend One Zero) sitting inside or behind smoke.
float3 VividApplyHeterogeneousVolumeToOpaqueRefraction(
    float3 surfacePreExposed,
    float3 positionRWS,
    float2 screenPixelCoord)
{
    if (_VividHvBeerShadowMapParams.x <= 0.5f)
        return surfacePreExposed;

    float hvTrans = VividSampleHeterogeneousVolumeTransmittance(positionRWS, screenPixelCoord);
    if (hvTrans >= 0.9999f)
        return surfacePreExposed;

    float2 uv = saturate(screenPixelCoord * _VividHvBeerShadowMapParams.yz);
    float4 totalSmoke = _VividHvScreenRadiance.SampleLevel(sampler_LinearClamp, uv, 0.0f);
    float totalOpacity = max(1.0f - saturate(totalSmoke.a), 1e-4f);
    float frontFraction = saturate((1.0f - hvTrans) / totalOpacity);
    float3 frontRadiance = all(isfinite(totalSmoke.rgb)) ? max(totalSmoke.rgb, 0.0f) * frontFraction : 0.0f;

    return surfacePreExposed * hvTrans + frontRadiance;
}

#endif // VIVID_BEER_SHADOW_MAP_INCLUDED
