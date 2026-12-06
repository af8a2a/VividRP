#ifndef VIVIDRP_VIRTUAL_TEXTURE_SAMPLING_INCLUDED
#define VIVIDRP_VIRTUAL_TEXTURE_SAMPLING_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VirtualTexture/VirtualTexture.hlsl"

// ============================================================================
// VividRP Modern HLSL / HLSL 2021 Virtual Texture Sampling Facade
// ----------------------------------------------------------------------------
// - Compiles cleanly under both DXC HLSL 2018 (Unity 7000 current DXC
//   invocation) and true HLSL 2021 (-HV 2021).
// - Zero-overhead OOP page handle (`VividVTPageSample`) & concise `VividVT::`
//   namespace entrypoints:
//     * Resolves mip range and lower/upper page table entries once, skipping
//       redundant upper-mip lookup when single-tap.
//     * Unifies access feedback and weighted resolved-sample status recording
//       behind a single `_VTFeedbackEnabled` and sample-rate guard.
//     * Supports implicit-gradient (pixel shader), explicit-gradient (compute /
//       VBuffer / custom derivatives), and single-mip (Terrain RVT / LOD 0)
//       sampling with optional LOD0 trilinear or anisotropic `SampleGrad`.
// - When compiled with true HLSL 2021 (__HLSL_VERSION >= 2021), additionally
//   enables:
//     * `sample[layerIndex]` indexing via `operator[]`.
//     * Typed channel sampling `VividVT::Sample<VividVT::BaseColor>(...)`,
//       `VividVT::Sample<VividVT::Normal>(...)`,
//       `VividVT::Sample<VividVT::PackedNormal>(...)`,
//       `VividVT::Sample<VividVT::Mask>(...)`,
//       `VividVT::Sample<VividVT::Raw>(...)`.
//     * Compile-time layer sampling `VividVT::SampleLayer<LayerIndex>(...)`.
// ============================================================================

#ifndef VIVID_HLSL_2021
    #if defined(__HLSL_VERSION) && (__HLSL_VERSION >= 2021)
        #define VIVID_HLSL_2021 1
    #else
        #define VIVID_HLSL_2021 0
    #endif
#endif

// ----------------------------------------------------------------------------
// 1. Resolved Virtual Texture Page Sample Handle
// ----------------------------------------------------------------------------
struct VividVTPageSample
{
    float2 virtualUv;
    float2 virtualUvDdx;
    float2 virtualUvDdy;
    VTMipRange mipRange;
    VTResolvedAddress lower;
    VTResolvedAddress upper;
    bool useExplicitGrad;

    static VividVTPageSample Resolve(float2 uv)
    {
        VividVTPageSample s;
        s.virtualUv = uv;
        s.virtualUvDdx = 0.0.xx;
        s.virtualUvDdy = 0.0.xx;
        s.mipRange = VTComputeRequestedMipRange(uv);
        s.lower = VTResolveAddress(uv, s.mipRange.lowerMip);
        s.upper = s.lower;
        if (s.mipRange.upperMip != s.mipRange.lowerMip)
            s.upper = VTResolveAddress(uv, s.mipRange.upperMip);
        s.useExplicitGrad = false;
        return s;
    }

    static VividVTPageSample ResolveGrad(
        float2 uv,
        float2 uvDdx,
        float2 uvDdy,
        uint maxMip,
        bool sampleWithGrad)
    {
        VividVTPageSample s;
        s.virtualUv = uv;
        s.virtualUvDdx = uvDdx;
        s.virtualUvDdy = uvDdy;
        s.mipRange = VTComputeRequestedMipRangeGrad(uv, uvDdx, uvDdy, maxMip);
        s.lower = VTResolveAddress(uv, s.mipRange.lowerMip);
        s.upper = s.lower;
        if (s.mipRange.upperMip != s.mipRange.lowerMip)
            s.upper = VTResolveAddress(uv, s.mipRange.upperMip);
        s.useExplicitGrad = sampleWithGrad;
        return s;
    }

    static VividVTPageSample ResolveGrad(
        float2 uv,
        float2 uvDdx,
        float2 uvDdy,
        uint maxMip)
    {
        return ResolveGrad(uv, uvDdx, uvDdy, maxMip, true);
    }

    static VividVTPageSample ResolveGrad(
        float2 uv,
        float2 uvDdx,
        float2 uvDdy)
    {
        return ResolveGrad(
            uv,
            uvDdx,
            uvDdy,
            (uint)max(VT_MIP_COUNT - 1, 0),
            true);
    }

    static VividVTPageSample ResolveLevel(float2 uv, uint mipLevel)
    {
        uint clampedMip = min(mipLevel, (uint)max(VT_MIP_COUNT - 1, 0));
        VividVTPageSample s;
        s.virtualUv = uv;
        s.virtualUvDdx = 0.0.xx;
        s.virtualUvDdy = 0.0.xx;
        s.mipRange.level = (float)clampedMip;
        s.mipRange.lowerMip = clampedMip;
        s.mipRange.upperMip = clampedMip;
        s.mipRange.blend = 0.0;
        s.lower = VTResolveAddress(uv, clampedMip);
        s.upper = s.lower;
        s.useExplicitGrad = false;
        return s;
    }

    bool IsValid()
    {
        return lower.valid || upper.valid;
    }

    bool IsResident()
    {
        return lower.resident && lower.valid;
    }

    bool IsResidentAtRequestedMip()
    {
        return lower.resident && lower.valid && lower.resolvedMip == mipRange.lowerMip;
    }

    bool IsFallback()
    {
        return lower.fallback || upper.fallback;
    }

    bool IsPendingUpload()
    {
        return lower.pendingUpload || upper.pendingUpload;
    }

    bool IsSingleTap()
    {
        return mipRange.upperMip == mipRange.lowerMip
            || VTResolvedAddressMatches(lower, upper);
    }

    uint BorderMip()
    {
        return lower.valid
            ? lower.resolvedMip
            : (upper.valid ? upper.resolvedMip : mipRange.lowerMip);
    }

    void WriteFeedback(float4 positionSS)
    {
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
        UNITY_BRANCH
        if (_VTFeedbackEnabled == 0)
            return;

        uint maxMipIndex = (uint)max(VT_MIP_COUNT - 1, 0);
        uint clampedLowerMip = min(mipRange.lowerMip, maxMipIndex);
        if (!VTShouldWriteFeedback(positionSS, virtualUv, clampedLowerMip))
            return;

        uint sampleRate = (uint)max(_VTFeedbackSampleRate, 1);
        VTWriteFeedbackRequest(virtualUv, clampedLowerMip, lower.resident);
        VTWriteResolvedSampleStatusWeighted(sampleRate, lower);

        if (mipRange.upperMip != mipRange.lowerMip)
        {
            uint clampedUpperMip = min(mipRange.upperMip, maxMipIndex);
            if (_VTFeedbackViewParams.w != 0.0
                || VTShouldWriteFeedback(positionSS, virtualUv, clampedUpperMip))
            {
                VTWriteFeedbackRequest(virtualUv, clampedUpperMip, upper.resident);
                if (!VTResolvedAddressMatches(lower, upper))
                    VTWriteResolvedSampleStatusWeighted(sampleRate, upper);
            }
        }
#endif
    }

    void WriteFeedback()
    {
        WriteFeedback(0.0.xxxx);
    }

    float4 SampleLayerLod0(uint layerIndex)
    {
        return VTSamplePhysicalCacheTrilinearLayer(
            virtualUv,
            lower,
            upper,
            mipRange.blend,
            layerIndex);
    }

    float4 SampleLayerGrad(uint layerIndex)
    {
        return VTSamplePhysicalCacheTrilinearLayerGrad(
            virtualUv,
            virtualUvDdx,
            virtualUvDdy,
            lower,
            upper,
            mipRange.blend,
            layerIndex);
    }

    float4 SampleLayer(uint layerIndex)
    {
        return useExplicitGrad
            ? SampleLayerGrad(layerIndex)
            : SampleLayerLod0(layerIndex);
    }

    float4 SampleLayerDirectLod0(uint layerIndex)
    {
        return VTSamplePhysicalCacheLayer(virtualUv, lower, layerIndex);
    }

    float4 SampleLayerColor(uint layerIndex)
    {
        float4 color = SampleLayer(layerIndex);
        color.rgb = VTApplyLayerColorSpace(color.rgb, layerIndex);
        return color;
    }

    float4 SampleBaseColor()
    {
        uint layerIndex = VTResolveLayerIndex(VT_BASE_COLOR_LAYER, 0u);
        return SampleLayerColor(layerIndex);
    }

    float3 SampleNormalTS()
    {
        if (VT_NORMAL_LAYER < 0)
            return float3(0.0, 0.0, 1.0);

        uint layerIndex = VTResolveLayerIndex(VT_NORMAL_LAYER, 0u);
        float3 encodedNormal = SampleLayer(layerIndex).xyz;
        return normalize(encodedNormal * 2.0 - 1.0);
    }

    float4 SamplePackedNormal()
    {
        if (VT_NORMAL_LAYER < 0)
            return float4(1.0, 0.5, 1.0, 0.5);

        uint layerIndex = VTResolveLayerIndex(VT_NORMAL_LAYER, 0u);
        float4 normalRG = SampleLayer(layerIndex);
        return float4(1.0, normalRG.g, 1.0, normalRG.r);
    }

    float4 SampleMask()
    {
        if (VT_MASK_LAYER < 0)
            return 1.0.xxxx;

        uint layerIndex = VTResolveLayerIndex(VT_MASK_LAYER, 0u);
        return SampleLayer(layerIndex);
    }

    float4 SampleRaw()
    {
        return SampleMask();
    }

#if VIVID_HLSL_2021
    float4 operator[](uint layerIndex)
    {
        return SampleLayer(layerIndex);
    }
#endif
};

// ----------------------------------------------------------------------------
// 2. Concise Namespace Entrypoints (+ True HLSL 2021 Typed Sampling Layer)
// ----------------------------------------------------------------------------
namespace VividVT
{
    VividVTPageSample Resolve(float2 uv)
    {
        return VividVTPageSample::Resolve(uv);
    }

    VividVTPageSample Resolve(float2 uv, float4 positionSS)
    {
        VividVTPageSample s = VividVTPageSample::Resolve(uv);
        s.WriteFeedback(positionSS);
        return s;
    }

    VividVTPageSample ResolveGrad(float2 uv, float2 uvDdx, float2 uvDdy)
    {
        return VividVTPageSample::ResolveGrad(uv, uvDdx, uvDdy);
    }

    VividVTPageSample ResolveGrad(
        float2 uv,
        float2 uvDdx,
        float2 uvDdy,
        uint maxMip)
    {
        return VividVTPageSample::ResolveGrad(uv, uvDdx, uvDdy, maxMip, true);
    }

    VividVTPageSample ResolveGrad(
        float2 uv,
        float2 uvDdx,
        float2 uvDdy,
        uint maxMip,
        float4 positionSS)
    {
        VividVTPageSample s = VividVTPageSample::ResolveGrad(uv, uvDdx, uvDdy, maxMip, true);
        s.WriteFeedback(positionSS);
        return s;
    }

    VividVTPageSample ResolveGradLod0(float2 uv, float2 uvDdx, float2 uvDdy)
    {
        return VividVTPageSample::ResolveGrad(
            uv,
            uvDdx,
            uvDdy,
            (uint)max(VT_MIP_COUNT - 1, 0),
            false);
    }

    VividVTPageSample ResolveLevel(float2 uv, uint mipLevel)
    {
        return VividVTPageSample::ResolveLevel(uv, mipLevel);
    }

    VividVTPageSample ResolveLevel(float2 uv, uint mipLevel, float4 positionSS)
    {
        VividVTPageSample s = VividVTPageSample::ResolveLevel(uv, mipLevel);
        s.WriteFeedback(positionSS);
        return s;
    }

    float4 SampleBaseColor(float2 uv, float4 positionSS)
    {
        VividVTPageSample s = Resolve(uv, positionSS);
        return s.SampleBaseColor();
    }

    float4 SampleBaseColor(float2 uv)
    {
        return SampleBaseColor(uv, 0.0.xxxx);
    }

    float4 SampleBaseColorGrad(float2 uv, float2 uvDdx, float2 uvDdy, float4 positionSS)
    {
        VividVTPageSample s = ResolveGrad(uv, uvDdx, uvDdy, (uint)max(VT_MIP_COUNT - 1, 0), positionSS);
        return s.SampleBaseColor();
    }

    float3 SampleNormalTS(float2 uv, float4 positionSS)
    {
        VividVTPageSample s = Resolve(uv, positionSS);
        return s.SampleNormalTS();
    }

    float4 SampleMask(float2 uv, float4 positionSS)
    {
        VividVTPageSample s = Resolve(uv, positionSS);
        return s.SampleMask();
    }

    float4 SampleLayer(float2 uv, uint layerIndex, float4 positionSS)
    {
        VividVTPageSample s = Resolve(uv, positionSS);
        return s.SampleLayer(layerIndex);
    }

#if VIVID_HLSL_2021
    // Channel tag types for compile-time typed VT sampling:
    //   VividVT::Sample<VividVT::BaseColor>(vtSample)
    //   VividVT::Sample<VividVT::Normal>(vtSample).xyz
    //   VividVT::Sample<VividVT::Mask>(uv, positionSS)
    struct BaseColor {};
    struct Normal {};
    struct PackedNormal {};
    struct Mask {};
    struct Raw {};

    template<typename TChannel>
    struct ChannelTraits {};

    template<>
    struct ChannelTraits<BaseColor>
    {
        static float4 Load(VividVTPageSample s) { return s.SampleBaseColor(); }
    };

    template<>
    struct ChannelTraits<Normal>
    {
        static float4 Load(VividVTPageSample s) { return float4(s.SampleNormalTS(), 1.0); }
    };

    template<>
    struct ChannelTraits<PackedNormal>
    {
        static float4 Load(VividVTPageSample s) { return s.SamplePackedNormal(); }
    };

    template<>
    struct ChannelTraits<Mask>
    {
        static float4 Load(VividVTPageSample s) { return s.SampleMask(); }
    };

    template<>
    struct ChannelTraits<Raw>
    {
        static float4 Load(VividVTPageSample s) { return s.SampleRaw(); }
    };

    template<typename TChannel>
    float4 Sample(VividVTPageSample s)
    {
        return ChannelTraits<TChannel>::Load(s);
    }

    template<typename TChannel>
    float4 Sample(float2 uv, float4 positionSS)
    {
        return ChannelTraits<TChannel>::Load(Resolve(uv, positionSS));
    }

    template<typename TChannel>
    float4 Sample(float2 uv)
    {
        return ChannelTraits<TChannel>::Load(Resolve(uv));
    }

    template<typename TChannel>
    float4 SampleGrad(
        float2 uv,
        float2 uvDdx,
        float2 uvDdy,
        float4 positionSS)
    {
        return ChannelTraits<TChannel>::Load(
            ResolveGrad(uv, uvDdx, uvDdy, (uint)max(VT_MIP_COUNT - 1, 0), positionSS));
    }

    template<uint LayerIndex>
    float4 SampleLayer(VividVTPageSample s)
    {
        return s.SampleLayer(LayerIndex);
    }
#endif
}

#endif // VIVIDRP_VIRTUAL_TEXTURE_SAMPLING_INCLUDED
