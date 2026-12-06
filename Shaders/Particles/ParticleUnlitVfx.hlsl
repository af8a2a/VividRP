#ifndef VIVIDRP_PARTICLE_UNLIT_VFX_INCLUDED
#define VIVIDRP_PARTICLE_UNLIT_VFX_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleCommon.hlsl"

// Shared UnityPerMaterial CBUFFER for VividRP Unlit particle & trail VFX shaders:
// 1. Noise-based dissolve with HDR edge glow
// 2. Noise-based UV distortion & color perturbation
// 3. Detail color map layer with HDR tint & independent UV scrolling
// 4. Depth-based soft particle fade contrast
// 5. HDR color tint on main & detail color maps
CBUFFER_START(UnityPerMaterial)
    VIVID_PARTICLE_COMMON_CBUFFER_FIELDS
    float4 _UnlitColor;
    float4 _UnlitColorMap_ST;
    float4 _MainUVScroll;
    float4 _DetailColor;
    float4 _DetailColorMap_ST;
    float4 _DetailUVScroll;
    float4 _NoiseColorTint;
    float4 _NoiseMap_ST;
    float4 _NoiseUVScroll;
    float4 _DissolveEdgeColor;
    float4 _DissolveMap_ST;
    float4 _DissolveUVScroll;
    float4 _EmissionColor;
    float4 _EmissionMap_ST;
    float _DetailEnabled;
    float _DetailBlendMode;
    float _DetailBlendWeight;
    float _DetailAlphaMode;
    float _NoiseDistortionEnabled;
    float _NoiseUVDistortion;
    float _NoiseColorStrength;
    float _NoiseAffectDetail;
    float _NoiseAffectDissolve;
    float _DissolveEnabled;
    float _DissolveProgress;
    float _DissolveEdgeWidth;
    float _DissolveSoftness;
    float _DissolveUseCustomData;
    float _SoftParticlesContrast;
CBUFFER_END

TEXTURE2D(_UnlitColorMap);
SAMPLER(sampler_UnlitColorMap);
TEXTURE2D(_EmissionMap);
SAMPLER(sampler_EmissionMap);

#if defined(_DETAIL_COLOR_MAP_ON)
TEXTURE2D(_DetailColorMap);
SAMPLER(sampler_DetailColorMap);
#endif

#if defined(_NOISE_DISTORTION_ON)
TEXTURE2D(_NoiseMap);
SAMPLER(sampler_NoiseMap);
#endif

#if defined(_DISSOLVE_ON)
TEXTURE2D(_DissolveMap);
SAMPLER(sampler_DissolveMap);
#endif

struct VividParticleUnlitVfxResult
{
    float3 rgb;
    float alpha;
    float3 dissolveGlow;
    float2 uvDistortion;
};

float2 VividTransformScrollingUV(float2 rawUV, float4 st, float2 scrollSpeed)
{
    return rawUV * st.xy + st.zw + scrollSpeed * _Time.y;
}

VividParticleUnlitVfxResult VividEvaluateParticleUnlitVfx(
    float2 rawUV,
    float4 instanceColor,
    float4 customData1)
{
    VividParticleUnlitVfxResult result;
    result.rgb = 0.0;
    result.alpha = 1.0;
    result.dissolveGlow = 0.0;

    float2 uvDistortion = 0.0;
    float noiseScalar = 0.5;
    bool noiseActive = false;

#if defined(_NOISE_DISTORTION_ON)
    if (_NoiseDistortionEnabled > 0.5)
    {
        float2 noiseUV = VividTransformScrollingUV(rawUV, _NoiseMap_ST, _NoiseUVScroll.xy);
        float4 noiseSample = SAMPLE_TEXTURE2D(_NoiseMap, sampler_NoiseMap, noiseUV);
        uvDistortion = (noiseSample.rg * 2.0 - 1.0) * _NoiseUVDistortion;
        noiseScalar = saturate(noiseSample.r);
        noiseActive = true;
    }
#endif

    // Main map with HDR tint
    float2 mainUV = VividTransformScrollingUV(rawUV, _UnlitColorMap_ST, _MainUVScroll.xy) + uvDistortion;
    result.uvDistortion = uvDistortion;
    float4 mainSample = SAMPLE_TEXTURE2D(_UnlitColorMap, sampler_UnlitColorMap, mainUV);
    float3 rgb = mainSample.rgb * _UnlitColor.rgb;
    float alpha = lerp(_AlphaRemapMin, _AlphaRemapMax, mainSample.a) * _UnlitColor.a;

    // Optional detail color map layer with independent HDR tint & UV scrolling
#if defined(_DETAIL_COLOR_MAP_ON)
    if (_DetailEnabled > 0.5)
    {
        float2 detailOffset = _NoiseAffectDetail > 0.5 ? uvDistortion : 0.0;
        float2 detailUV = VividTransformScrollingUV(rawUV, _DetailColorMap_ST, _DetailUVScroll.xy) + detailOffset;
        float4 detailSample = SAMPLE_TEXTURE2D(_DetailColorMap, sampler_DetailColorMap, detailUV);
        float3 detailRgb = detailSample.rgb * _DetailColor.rgb;
        float detailAlpha = saturate(detailSample.a * _DetailColor.a);
        float weight = saturate(_DetailBlendWeight);

        if (_DetailBlendMode < 0.5)
        {
            // Multiply
            rgb = lerp(rgb, rgb * detailRgb, weight);
        }
        else if (_DetailBlendMode < 1.5)
        {
            // Additive
            rgb += detailRgb * (detailAlpha * weight);
        }
        else if (_DetailBlendMode < 2.5)
        {
            // Alpha Blend
            rgb = lerp(rgb, detailRgb, detailAlpha * weight);
        }
        else
        {
            // Screen (HDR-safe: standard screen in [0,1], preserves HDR energy above 1)
            float3 baseClamped = saturate(rgb);
            float3 detailClamped = saturate(detailRgb);
            float3 screenColor = 1.0 - (1.0 - baseClamped) * (1.0 - detailClamped);
            float3 hdrExcess = max(rgb - 1.0.xxx, 0.0.xxx) + max(detailRgb - 1.0.xxx, 0.0.xxx);
            rgb = lerp(rgb, screenColor + hdrExcess, weight);
        }

        if (_DetailAlphaMode > 0.5 && _DetailAlphaMode < 1.5)
        {
            // Multiply alpha
            alpha *= lerp(1.0, detailAlpha, weight);
        }
        else if (_DetailAlphaMode >= 1.5)
        {
            // Add alpha
            alpha = saturate(alpha + detailAlpha * weight);
        }
    }
#endif

    // Noise-based color perturbation
#if defined(_NOISE_DISTORTION_ON)
    if (noiseActive && _NoiseColorStrength > 1e-4)
    {
        float strength = saturate(_NoiseColorStrength);
        float3 perturbedTint = lerp(1.0.xxx, _NoiseColorTint.rgb * (noiseScalar * 2.0), strength);
        rgb = max(rgb * perturbedTint, 0.0.xxx);
    }
#endif

    rgb *= instanceColor.rgb;
    alpha *= instanceColor.a;

    // Noise-based dissolve with HDR burn/glow edge
#if defined(_DISSOLVE_ON)
    if (_DissolveEnabled > 0.5)
    {
        float progress = saturate(_DissolveProgress + (_DissolveUseCustomData > 0.5 ? customData1.x : 0.0));
        float2 dissolveOffset = _NoiseAffectDissolve > 0.5 ? uvDistortion : 0.0;
        float2 dissolveUV = VividTransformScrollingUV(rawUV, _DissolveMap_ST, _DissolveUVScroll.xy) + dissolveOffset;
        float dissolveNoise = SAMPLE_TEXTURE2D(_DissolveMap, sampler_DissolveMap, dissolveUV).r;

        float softness = max(_DissolveSoftness, 1e-4);
        float edgeWidth = max(_DissolveEdgeWidth, 0.0);
        float threshold = lerp(-softness - edgeWidth, 1.0 + softness, progress);
        float dissolveAlpha = smoothstep(threshold - softness, threshold + softness, dissolveNoise);

        clip(dissolveAlpha - 0.001);

        if (edgeWidth > 1e-4 && any(_DissolveEdgeColor.rgb > 0.0))
        {
            float activeEnvelope = smoothstep(0.0, 0.02, progress) * (1.0 - smoothstep(0.98, 1.0, progress));
            float edgeOuter = 1.0 - smoothstep(threshold, threshold + edgeWidth + softness, dissolveNoise);
            float edgeMask = saturate(edgeOuter * dissolveAlpha) * activeEnvelope;
            result.dissolveGlow = _DissolveEdgeColor.rgb * (edgeMask * _DissolveEdgeColor.a) * instanceColor.rgb;
        }

        alpha *= dissolveAlpha;
    }
#endif

    result.rgb = rgb;
    result.alpha = alpha;
    return result;
}

float3 VividSampleParticleUnlitEmission(float2 rawUV, float2 uvDistortion)
{
    if (all(_EmissionColor.rgb <= 0.0))
        return 0.0;

    float2 emissionUV = rawUV * _EmissionMap_ST.xy + _EmissionMap_ST.zw + uvDistortion;
    return max(_EmissionColor.rgb * SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, emissionUV).rgb, 0.0);
}

void VividApplySoftParticleBlend(
    inout float3 linearRgb,
    inout float alpha,
    float softFade,
    float surfaceType,
    float blendMode)
{
    bool isTransparent = surfaceType > 0.5;
    if (!isTransparent)
        return;

    bool isPremultiply = blendMode > 0.5 && blendMode <= 1.5;
    bool isAdditive = blendMode > 1.5 && blendMode <= 2.5;
    bool isMultiply = blendMode > 2.5;

    alpha *= softFade;
    if (isAdditive || isPremultiply)
        linearRgb *= softFade;
    else if (isMultiply)
        linearRgb = lerp(1.0.xxx, linearRgb, softFade);
}

#endif // VIVIDRP_PARTICLE_UNLIT_VFX_INCLUDED
