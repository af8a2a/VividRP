#ifndef VIVIDRP_SURFACE_SAMPLING_INCLUDED
#define VIVIDRP_SURFACE_SAMPLING_INCLUDED

#if defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_BINDLESS) && defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)
    #error "VividSurfaceSampling requires exactly one GPUDriven texture backend."
#elif defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_BINDLESS)
    #include_with_pragmas "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/BindlessSurfaceSampling.hlsl"
#elif defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)
    #include_with_pragmas "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VirtualTextureSurfaceSampling.hlsl"
#else
    #error "VividSurfaceSampling requires a GPUDriven texture backend macro."
#endif

// ============================================================================
// VividRP Modern HLSL / HLSL 2021 Surface Sampling Facade (VT & Bindless)
// ----------------------------------------------------------------------------
// - Compiles cleanly under both DXC HLSL 2018 (Unity 7000 current DXC
//   invocation) and true HLSL 2021 (-HV 2021).
// - Wraps `VividSurfaceBindingData` + `VividSurfaceSampleContext` behind a
//   zero-overhead `VividSurfaceSampler` handle and `VividSurface::` namespace
//   so callers do not manually unpack resource bindings, apply UV tiling, or
//   thread `(binding, context)` across every channel sample.
// - Under true HLSL 2021 (__HLSL_VERSION >= 2021), additionally enables typed
//   channel dispatch `VividSurface::Sample<VividSurface::BaseColor>(surface)`.
// ============================================================================

#ifndef VIVID_HLSL_2021
    #if defined(__HLSL_VERSION) && (__HLSL_VERSION >= 2021)
        #define VIVID_HLSL_2021 1
    #else
        #define VIVID_HLSL_2021 0
    #endif
#endif

struct VividSurfaceSampler
{
    VividSurfaceBindingData binding;
    VividSurfaceSampleContext context;

    static VividSurfaceSampler Create(
        const VividSurfaceBindingData bindingData,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy)
    {
        VividSurfaceSampler s;
        s.binding = bindingData;
        s.context = VividCreateSurfaceSampleContextGrad(bindingData, uv, uvDdx, uvDdy);
        return s;
    }

    static VividSurfaceSampler Create(
        const VividSurfaceBindingData bindingData,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy,
        const float4 positionCS)
    {
        VividSurfaceSampler s;
        s.binding = bindingData;
        s.context = VividCreateSurfaceSampleContextGrad(bindingData, uv, uvDdx, uvDdy, positionCS);
        return s;
    }

    static VividSurfaceSampler CreateTiled(
        const VividSurfaceBindingData bindingData,
        const float4 tilingOffset,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy)
    {
        return Create(
            bindingData,
            uv * tilingOffset.xy + tilingOffset.zw,
            uvDdx * tilingOffset.xy,
            uvDdy * tilingOffset.xy);
    }

    static VividSurfaceSampler CreateTiled(
        const VividSurfaceBindingData bindingData,
        const float4 tilingOffset,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy,
        const float4 positionCS)
    {
        return Create(
            bindingData,
            uv * tilingOffset.xy + tilingOffset.zw,
            uvDdx * tilingOffset.xy,
            uvDdy * tilingOffset.xy,
            positionCS);
    }

#if defined(VIVIDRP_GPU_DRIVEN_COMMON_INCLUDED)
    static VividSurfaceBindingData ExtractBinding(const VividMaterialResourceData res)
    {
        VividSurfaceBindingData b;
        b.BaseColorResource = res.BaseColorResource;
        b.NormalResource = res.NormalResource;
        b.MaskResource = res.MaskResource;
        b.Flags = res.SurfaceBindingFlags;
        b.UVScaleBias = res.UVScaleBias;
        return b;
    }

    static VividSurfaceSampler FromMaterialResource(
        const VividMaterialResourceData res,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy)
    {
        return CreateTiled(
            ExtractBinding(res),
            res.TextureTilingOffset,
            uv,
            uvDdx,
            uvDdy);
    }

    static VividSurfaceSampler FromMaterialResource(
        const VividMaterialResourceData res,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy,
        const float4 positionCS)
    {
        return CreateTiled(
            ExtractBinding(res),
            res.TextureTilingOffset,
            uv,
            uvDdx,
            uvDdy,
            positionCS);
    }

    static VividSurfaceSampler FromResourceSlot(
        const uint resourceAddress,
        const uint resourceSlot,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy)
    {
        return FromMaterialResource(
            PullMaterialResourceData(resourceAddress + resourceSlot),
            uv,
            uvDdx,
            uvDdy);
    }

    static VividSurfaceSampler FromResourceSlot(
        const uint resourceAddress,
        const uint resourceSlot,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy,
        const float4 positionCS)
    {
        return FromMaterialResource(
            PullMaterialResourceData(resourceAddress + resourceSlot),
            uv,
            uvDdx,
            uvDdy,
            positionCS);
    }
#endif

    bool HasBaseColor() { return VividSurfaceHasBaseColor(binding); }
    bool HasNormal()    { return VividSurfaceHasNormal(binding); }
    bool HasMask()      { return VividSurfaceHasMask(binding); }

    float4 BaseColor()  { return VividSampleBaseColorGrad(binding, context); }
    float4 Normal()     { return VividSampleNormalGrad(binding, context); }
    float4 Mask()       { return VividSampleMaskGrad(binding, context); }
    float4 Raw()        { return VividSampleRawGrad(binding, context); }
};

namespace VividSurface
{
    VividSurfaceSampler Create(
        const VividSurfaceBindingData bindingData,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy)
    {
        return VividSurfaceSampler::Create(bindingData, uv, uvDdx, uvDdy);
    }

    VividSurfaceSampler Create(
        const VividSurfaceBindingData bindingData,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy,
        const float4 positionCS)
    {
        return VividSurfaceSampler::Create(bindingData, uv, uvDdx, uvDdy, positionCS);
    }

    VividSurfaceSampler CreateTiled(
        const VividSurfaceBindingData bindingData,
        const float4 tilingOffset,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy)
    {
        return VividSurfaceSampler::CreateTiled(bindingData, tilingOffset, uv, uvDdx, uvDdy);
    }

    VividSurfaceSampler CreateTiled(
        const VividSurfaceBindingData bindingData,
        const float4 tilingOffset,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy,
        const float4 positionCS)
    {
        return VividSurfaceSampler::CreateTiled(bindingData, tilingOffset, uv, uvDdx, uvDdy, positionCS);
    }

#if defined(VIVIDRP_GPU_DRIVEN_COMMON_INCLUDED)
    VividSurfaceSampler FromResource(
        const VividMaterialResourceData res,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy)
    {
        return VividSurfaceSampler::FromMaterialResource(res, uv, uvDdx, uvDdy);
    }

    VividSurfaceSampler FromResource(
        const VividMaterialResourceData res,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy,
        const float4 positionCS)
    {
        return VividSurfaceSampler::FromMaterialResource(res, uv, uvDdx, uvDdy, positionCS);
    }

    VividSurfaceSampler FromResourceSlot(
        const uint resourceAddress,
        const uint resourceSlot,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy)
    {
        return VividSurfaceSampler::FromResourceSlot(resourceAddress, resourceSlot, uv, uvDdx, uvDdy);
    }

    VividSurfaceSampler FromResourceSlot(
        const uint resourceAddress,
        const uint resourceSlot,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy,
        const float4 positionCS)
    {
        return VividSurfaceSampler::FromResourceSlot(resourceAddress, resourceSlot, uv, uvDdx, uvDdy, positionCS);
    }
#endif

#if VIVID_HLSL_2021
    struct BaseColor {};
    struct Normal {};
    struct Mask {};
    struct Raw {};

    template<typename TChannel>
    struct ChannelTraits {};

    template<>
    struct ChannelTraits<BaseColor>
    {
        static float4 Sample(const VividSurfaceSampler s) { return s.BaseColor(); }
    };

    template<>
    struct ChannelTraits<Normal>
    {
        static float4 Sample(const VividSurfaceSampler s) { return s.Normal(); }
    };

    template<>
    struct ChannelTraits<Mask>
    {
        static float4 Sample(const VividSurfaceSampler s) { return s.Mask(); }
    };

    template<>
    struct ChannelTraits<Raw>
    {
        static float4 Sample(const VividSurfaceSampler s) { return s.Raw(); }
    };

    template<typename TChannel>
    float4 Sample(const VividSurfaceSampler s)
    {
        return ChannelTraits<TChannel>::Sample(s);
    }

    template<typename TChannel>
    float4 Sample(
        const VividSurfaceBindingData bindingData,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy,
        const float4 positionCS)
    {
        return ChannelTraits<TChannel>::Sample(Create(bindingData, uv, uvDdx, uvDdy, positionCS));
    }

    template<typename TChannel>
    float4 Sample(
        const VividSurfaceBindingData bindingData,
        const float2 uv,
        const float2 uvDdx,
        const float2 uvDdy)
    {
        return ChannelTraits<TChannel>::Sample(Create(bindingData, uv, uvDdx, uvDdy));
    }
#endif
}

#endif // VIVIDRP_SURFACE_SAMPLING_INCLUDED
