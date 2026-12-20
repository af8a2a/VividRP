#ifndef VIVIDRP_TOON_COMMON_INCLUDED
#define VIVIDRP_TOON_COMMON_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"

#define VIVID_PER_OBJECT_LAYOUT_ToonCharacter
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/PerObjectBufferLayouts.generated.hlsl"

// Graceful fallback before Unity regenerates PerObjectBufferLayouts.generated.hlsl on first domain reload.
#if !defined(VIVID_PER_OBJECT_ToonCharacter_SIGNATURE)
    #define VIVID_SETUP_PER_OBJECT_ToonCharacter()
    #define _ToonHeadForwardAndId        float4(0.0f, 0.0f, 1.0f, 0.0f)
    #define _ToonHeadRightAndShadowSlot  float4(1.0f, 0.0f, 0.0f, -1.0f)
    #define _ToonHeadUpAndBangScale      float4(0.0f, 1.0f, 0.0f, 1.0f)
    #define _ToonDynamicParams           float4(1.0f, 1.0f, 0.0f, 0.0f)
    #define _ToonOverrideTint            float4(1.0f, 1.0f, 1.0f, 1.0f)
#endif

// Global resources bound by ToonCharacterForwardPass / ToonOutlinePass / ToonEyeOverlayPass
Texture2D<float> _OpaqueDepthTexture;
Texture2D<float> _ToonBangDepthTexture;
Texture2D<float> _DirectionalShadowTexture;
Texture2D<float> _ToonGTAOTexture;
Texture2D<float4> _ToonRealtimeDiffuseGI;
Texture2D<float2> _ToonRealtimeDiffuseGICoverage;

float4 _ToonScreenSize;
// x = maxDirectLuminance, y = minAmbientFloor, z = outlineGlobalScale, w = rimGlobalScale
float4 _ToonGlobalParams0;
// x = bangShadowGlobalStrength, y = eyeOverlayGlobalAlpha, z = eyeOverlayMaxDepthGapMeters, w = maxLocalLightLuminance
float4 _ToonGlobalParams1;
// x = nearDist, y = midDist, z = farDist, w = referenceScreenHeight
float4 _ToonOutlineDistanceParams0;
// x = nearScale, y = farScale, z = minRasterWidthPx, w = farSoftenStrength
float4 _ToonOutlineDistanceParams1;
uint _ToonHasOpaqueDepth;
uint _ToonHasBangDepth;
uint _ToonHasGTAO;
uint _ToonHasRealtimeDiffuseGI;

void VividToonSetupPerObject()
{
    VIVID_SETUP_PER_OBJECT_ToonCharacter();
}

void VividToonGetHeadBasisWS(
    out float3 headForwardWS,
    out float3 headRightWS,
    out float3 headUpWS)
{
    headForwardWS = SafeNormalize(_ToonHeadForwardAndId.xyz);
    headRightWS = SafeNormalize(_ToonHeadRightAndShadowSlot.xyz);
    headUpWS = SafeNormalize(_ToonHeadUpAndBangScale.xyz);
}

float VividToonGetBangShadowScale()
{
    return max(_ToonHeadUpAndBangScale.w, 0.0f);
}

float4 VividToonGetDynamicParams()
{
    return _ToonDynamicParams;
}

float4 VividToonGetOverrideTint()
{
    return _ToonOverrideTint;
}

float2 VividToonComputeScreenUV(float2 positionCSxy)
{
    float2 invSize = _ToonScreenSize.zw;
    if (invSize.x <= 0.0f || invSize.y <= 0.0f)
        invSize = _ScreenSize.zw;
    return clamp(positionCSxy * invSize, 0.0005f.xx, 0.9995f.xx);
}

float2 VividToonGetInvScreenSize()
{
    return (_ToonScreenSize.z > 0.0f && _ToonScreenSize.w > 0.0f)
        ? _ToonScreenSize.zw
        : _ScreenSize.zw;
}

float2 VividToonGetScreenDimensions()
{
    return (_ToonScreenSize.x > 0.0f && _ToonScreenSize.y > 0.0f)
        ? _ToonScreenSize.xy
        : _ScreenSize.xy;
}

// Hue-preserving soft radiance compression so PBR physical sun intensities do not blow out anime albedo.
float3 VividToonSoftClampRadiance(float3 radiance, float maxLuminance)
{
    radiance = max(radiance, 0.0f.xxx);
    if (maxLuminance <= 1e-4f)
        return radiance;

    float lum = dot(radiance, float3(0.2126f, 0.7152f, 0.0722f));
    if (lum <= 1e-5f)
        return radiance;

    float compressedLum = lum * rcp(1.0f + lum / maxLuminance);
    return radiance * (compressedLum / lum);
}

float VividToonRawDepthToLinearEyeDepth(float rawDepth)
{
    if (unity_OrthoParams.w > 0.5f)
    {
        float nearPlane = _ProjectionParams.y;
        float farPlane = _ProjectionParams.z;
    #if UNITY_REVERSED_Z
        return lerp(farPlane, nearPlane, rawDepth);
    #else
        return lerp(nearPlane, farPlane, rawDepth);
    #endif
    }

    return LinearEyeDepth(rawDepth, _ZBufferParams);
}

float VividToonSampleOpaqueLinearEyeDepth(float2 screenUV)
{
    if (_ToonHasOpaqueDepth == 0u)
        return _ProjectionParams.z;

    float rawDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, saturate(screenUV), 0).r;
    return VividToonRawDepthToLinearEyeDepth(rawDepth);
}

float VividToonSampleGTAO(float2 screenUV)
{
    if (_ToonHasGTAO == 0u)
        return 1.0f;

    return saturate(_ToonGTAOTexture.SampleLevel(sampler_LinearClamp, saturate(screenUV), 0).r);
}

float4 VividToonSampleRealtimeDiffuseGI(float2 screenUV)
{
    if (_ToonHasRealtimeDiffuseGI == 0u)
        return 0.0f.xxxx;

    float2 uv = saturate(screenUV);
    if (_ToonHasRealtimeDiffuseGI >= 2u)
    {
        float3 coveredRgb = max(_ToonRealtimeDiffuseGI.SampleLevel(sampler_LinearClamp, uv, 0).rgb, 0.0f.xxx);
        if (_ToonHasRealtimeDiffuseGI == 3u)
            coveredRgb *= VividGetOneOverPreExposure();
        float packedCov = _ToonRealtimeDiffuseGICoverage.SampleLevel(sampler_LinearClamp, uv, 0).g;
        float coverage = saturate((packedCov * 255.0f - 1.0f) * (1.0f / 254.0f));
        float3 rgb = (coverage >= (253.5f / 254.0f))
            ? coveredRgb
            : (coverage > 1e-4f ? coveredRgb / coverage : 0.0f.xxx);
        return float4(rgb, coverage);
    }

    float4 gi = _ToonRealtimeDiffuseGI.SampleLevel(sampler_LinearClamp, uv, 0);
    return float4(max(gi.rgb, 0.0f.xxx), saturate(gi.a));
}

// Preserves stylized chromatic richness in indirect GI so real-time Lumen/Sky bounce light
// harmonizes with anime palettes instead of turning shadowed folds muddy gray.
float3 VividToonStylizeIndirectIrradiance(float3 irradiance, float3 shadowTint, float chromaPreserve)
{
    irradiance = max(irradiance, 0.0f.xxx);
    float c = saturate(chromaPreserve);
    if (c <= 1e-4f)
        return irradiance;

    float lum = dot(irradiance, float3(0.2126f, 0.7152f, 0.0722f));
    if (lum <= 1e-5f)
        return irradiance;

    // Gentle saturation lift + subtle hue harmonization toward artist shadow tint while conserving luminance.
    float3 boosted = max(lerp(lum.xxx, irradiance, 1.0f + 0.30f * c), 0.0f.xxx);
    float3 tintRef = lerp(1.0f.xxx, max(shadowTint, 0.15f.xxx), 0.30f * c);
    float3 tinted = boosted * tintRef;
    float newLum = max(dot(tinted, float3(0.2126f, 0.7152f, 0.0722f)), 1e-5f);
    return tinted * (lum / newLum);
}

float2 VividToonViewDirXYToScreenOffsetDir(float2 dirVS)
{
#if UNITY_UV_STARTS_AT_TOP
    return float2(dirVS.x, -dirVS.y);
#else
    return dirVS;
#endif
}

// View-space constant-width screen-space depth-offset Rim Light.
// Must sample pre-outline _OpaqueDepthTexture so extruded outline depth does not suppress rim detection.
float VividToonEvaluateDepthRim(
    float2 screenUV,
    float3 normalVS,
    float selfLinearZ,
    float widthPx,
    float depthThreshold,
    float distanceFalloff)
{
    if (_ToonHasOpaqueDepth == 0u || widthPx <= 1e-4f)
        return 0.0f;

    float2 dirVS = normalVS.xy;
    float dirLenSq = dot(dirVS, dirVS);
    if (dirLenSq <= 1e-6f)
        return 0.0f;
    dirVS *= rsqrt(dirLenSq);
    float2 screenDir = VividToonViewDirXYToScreenOffsetDir(dirVS);

    // Projection scale compensates for camera FOV; distance attenuation keeps distant characters clean.
    float projScale = clamp(abs(UNITY_MATRIX_P[1][1]) * 0.57735f, 0.35f, 3.0f);
    float distScale = lerp(1.0f, clamp(2.0f / max(selfLinearZ, 0.35f), 0.25f, 1.5f), saturate(distanceFalloff));
    float2 invScreen = VividToonGetInvScreenSize();
    float2 offsetUV = screenUV + screenDir * (widthPx * distScale * projScale) * invScreen;

    if (offsetUV.x < 0.0f || offsetUV.x > 1.0f || offsetUV.y < 0.0f || offsetUV.y > 1.0f)
        return 0.0f;

    float sampleLinearZ = VividToonSampleOpaqueLinearEyeDepth(offsetUV);
    float depthDiff = sampleLinearZ - selfLinearZ;
    float scaledThreshold = max(depthThreshold, 0.005f) * (1.0f + selfLinearZ * 0.08f);
    return smoothstep(scaledThreshold * 0.65f, scaledThreshold * 1.35f, depthDiff);
}

float3 VividToonApplyHitFlash(float3 color, float hitFlash)
{
    float flash = saturate(hitFlash);
    return lerp(color, max(color, 1.0f.xxx) * 1.45f + float3(0.45f, 0.45f, 0.45f), flash);
}

// Reoriented Normal Mapping (RNM) tangent-space detail normal blend.
// Preserves macro surface curvature while overlaying tileable fabric/knit/skin micro-relief.
float3 VividToonBlendDetailNormalTS(float3 baseNormalTS, float3 detailNormalTS)
{
    float3 t = baseNormalTS + float3(0.0f, 0.0f, 1.0f);
    float3 u = detailNormalTS * float3(-1.0f, -1.0f, 1.0f);
    return SafeNormalize(t * dot(t, u) - u * t.z);
}

// View-space spherical MatCap UV with slight inset (0.48) to prevent border bleeding.
float2 VividToonComputeMatCapUV(float3 normalWS)
{
    float3 normalVS = TransformWorldToViewDir(normalWS, true);
    return normalVS.xy * 0.48f + 0.5f;
}

// Standard VividRP RMO PBR detail map packing (linear sRGB=Off):
//   R = Perceptual Roughness [0..1]
//   G = Metallic             [0..1]
//   B = Ambient Occlusion    [0..1]
//   A = Semantic Mask        [0..1] (author as 1.0 when neutral/unused):
//       - ToonSkin (Body):     Skin SSS weight / bare-skin mask (1:bare skin, 0.25..0.6:sheer stocking, 0:opaque hem/boot)
//       - ToonLit (Stocking):  Sheerness / skin-transmission mask (1:sheer nylon, 0:opaque cuff/seam/toe)
//       - ToonLit (Cloth/etc): Optional MatCap / holographic laser accent mask
struct VividToonRMOData
{
    float perceptualRoughness;
    float metallic;
    float occlusion;
    float alphaMask;
};

VividToonRMOData VividToonUnpackRMO(
    float4 rmoSample,
    float roughnessMin,
    float roughnessMax,
    float metallicMin,
    float metallicMax,
    float aoMin,
    float aoMax)
{
    VividToonRMOData d;
    d.perceptualRoughness = clamp(lerp(roughnessMin, roughnessMax, saturate(rmoSample.r)), 0.06f, 0.98f);
    d.metallic = saturate(lerp(metallicMin, metallicMax, saturate(rmoSample.g)));
    d.occlusion = saturate(lerp(aoMin, aoMax, saturate(rmoSample.b)));
    d.alphaMask = saturate(rmoSample.a);
    return d;
}

#endif // VIVIDRP_TOON_COMMON_INCLUDED
