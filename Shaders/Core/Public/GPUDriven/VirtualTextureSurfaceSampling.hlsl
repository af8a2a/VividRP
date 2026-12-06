#ifndef VIVIDRP_VIRTUAL_TEXTURE_SURFACE_SAMPLING_INCLUDED
#define VIVIDRP_VIRTUAL_TEXTURE_SURFACE_SAMPLING_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VirtualTexture/VirtualTexture.hlsl"

#define VIVID_GPU_DRIVEN_VT_RESOURCE_LAYER_MASK 0xFFu
#define VIVID_GPU_DRIVEN_VT_RESOURCE_MIP_SHIFT 8u

#define VIVID_VT_INVALID_PHYSICAL_PAGE_ID 0xFFFFFFFFu

struct VividSurfaceSampleContext
{
    float2 lowerPhysicalUv;
    float2 upperPhysicalUv;
    float2 lowerTexelDdx;
    float2 lowerTexelDdy;
    uint lowerPageId;
    uint upperPageId;
    float upperGradScale;
    float mipBlend; // < 0 means singleTap (avoid extra uint field)
};

bool VividSurfaceHasBaseColor(const VividSurfaceBindingData bindingData)
{
    return (bindingData.Flags & VIVIDSURFACEBINDINGFLAGS_BASE_COLOR) != 0u;
}

bool VividSurfaceHasNormal(const VividSurfaceBindingData bindingData)
{
    return (bindingData.Flags & VIVIDSURFACEBINDINGFLAGS_NORMAL) != 0u;
}

bool VividSurfaceHasMask(const VividSurfaceBindingData bindingData)
{
    return (bindingData.Flags & VIVIDSURFACEBINDINGFLAGS_MASK) != 0u;
}

bool VividSurfaceUsesClamp(const VividSurfaceBindingData bindingData)
{
    return bindingData.UVScaleBias.x < 0.0f;
}

float2 VividGetSurfaceBindingUVScale(const VividSurfaceBindingData bindingData)
{
    return abs(bindingData.UVScaleBias.xy);
}

float2 VividApplySurfaceBindingUV(const VividSurfaceBindingData bindingData, const float2 uv)
{
    float2 localUv = VividSurfaceUsesClamp(bindingData) ? saturate(uv) : frac(uv);
    return localUv * VividGetSurfaceBindingUVScale(bindingData) + bindingData.UVScaleBias.zw;
}

uint VividGetVirtualTextureResourceLayer(uint resource)
{
    return resource & VIVID_GPU_DRIVEN_VT_RESOURCE_LAYER_MASK;
}

uint VividGetVirtualTextureResourceMaxMip(uint resource)
{
    return resource >> VIVID_GPU_DRIVEN_VT_RESOURCE_MIP_SHIFT;
}

uint VividGetSurfaceVirtualTextureMaxMip(const VividSurfaceBindingData bindingData)
{
    if (VividSurfaceHasBaseColor(bindingData))
        return VividGetVirtualTextureResourceMaxMip(bindingData.BaseColorResource);
    if (VividSurfaceHasNormal(bindingData))
        return VividGetVirtualTextureResourceMaxMip(bindingData.NormalResource);
    if (VividSurfaceHasMask(bindingData))
        return VividGetVirtualTextureResourceMaxMip(bindingData.MaskResource);

    return 0u;
}

VividSurfaceSampleContext VividBuildCompactSurfaceSampleContext(
    const float2 virtualUv,
    const float2 virtualUvDdx,
    const float2 virtualUvDdy,
    const VTMipRange requestedMips,
    VTResolvedAddress lowerResolved,
    VTResolvedAddress upperResolved,
    bool singleTap)
{
    VividSurfaceSampleContext context = (VividSurfaceSampleContext)0;
    context.lowerPageId = VIVID_VT_INVALID_PHYSICAL_PAGE_ID;
    context.upperPageId = VIVID_VT_INVALID_PHYSICAL_PAGE_ID;
    context.upperGradScale = 1.0f;
    context.mipBlend = -1.0f;

    lowerResolved = VTResolveTransitionedAddress(virtualUv, lowerResolved);
    if (singleTap)
    {
        upperResolved = lowerResolved;
    }
    else
    {
        upperResolved = VTResolveTransitionedAddress(virtualUv, upperResolved);
        if (VTResolvedAddressMatches(lowerResolved, upperResolved))
            singleTap = true;
    }

    if (lowerResolved.valid)
    {
        context.lowerPageId = lowerResolved.physicalPageId;
        context.lowerPhysicalUv = VTComputePageLocalPhysicalUv(virtualUv, lowerResolved.resolvedMip);
        context.lowerTexelDdx = VTComputeResolvedTexelGradient(virtualUvDdx, lowerResolved.resolvedMip);
        context.lowerTexelDdy = VTComputeResolvedTexelGradient(virtualUvDdy, lowerResolved.resolvedMip);
    }

    if (!singleTap && upperResolved.valid)
    {
        context.upperPageId = upperResolved.physicalPageId;
        context.upperPhysicalUv = VTComputePageLocalPhysicalUv(virtualUv, upperResolved.resolvedMip);
        if (lowerResolved.valid)
        {
            context.upperGradScale = exp2((float)lowerResolved.resolvedMip - (float)upperResolved.resolvedMip);
        }
        else
        {
            context.lowerTexelDdx = VTComputeResolvedTexelGradient(virtualUvDdx, upperResolved.resolvedMip);
            context.lowerTexelDdy = VTComputeResolvedTexelGradient(virtualUvDdy, upperResolved.resolvedMip);
            context.upperGradScale = 1.0f;
        }
        context.mipBlend = saturate(requestedMips.blend);
    }
    else
    {
        context.upperPageId = context.lowerPageId;
        context.upperPhysicalUv = context.lowerPhysicalUv;
        context.mipBlend = -1.0f;
    }

    return context;
}

VividSurfaceSampleContext VividCreateSurfaceSampleContextGrad(
    const VividSurfaceBindingData bindingData,
    const float2 uv,
    const float2 uvDdx,
    const float2 uvDdy)
{
    VividSurfaceSampleContext context = (VividSurfaceSampleContext)0;
    context.lowerPageId = VIVID_VT_INVALID_PHYSICAL_PAGE_ID;
    context.upperPageId = VIVID_VT_INVALID_PHYSICAL_PAGE_ID;
    context.upperGradScale = 1.0f;
    context.mipBlend = -1.0f;
    if (bindingData.Flags == 0u)
        return context;

    float2 virtualUv = VividApplySurfaceBindingUV(bindingData, uv);
    float2 bindingScale = VividGetSurfaceBindingUVScale(bindingData);
    float2 virtualUvDdx = uvDdx * bindingScale;
    float2 virtualUvDdy = uvDdy * bindingScale;
    VTMipRange requestedMips = VTComputeRequestedMipRangeGrad(
        virtualUv,
        virtualUvDdx,
        virtualUvDdy,
        VividGetSurfaceVirtualTextureMaxMip(bindingData));
    VTResolvedAddress lowerResolved = VTResolveAddress(virtualUv, requestedMips.lowerMip);
    VTResolvedAddress upperResolved = lowerResolved;
    bool singleTap = true;
    if (requestedMips.upperMip != requestedMips.lowerMip)
    {
        upperResolved = VTResolveAddress(virtualUv, requestedMips.upperMip);
        singleTap = VTResolvedAddressMatches(lowerResolved, upperResolved);
    }

    return VividBuildCompactSurfaceSampleContext(
        virtualUv,
        virtualUvDdx,
        virtualUvDdy,
        requestedMips,
        lowerResolved,
        upperResolved,
        singleTap);
}

VividSurfaceSampleContext VividCreateSurfaceSampleContextGrad(
    const VividSurfaceBindingData bindingData,
    const float2 uv,
    const float2 uvDdx,
    const float2 uvDdy,
    const float4 positionCS)
{
    VividSurfaceSampleContext context = (VividSurfaceSampleContext)0;
    context.lowerPageId = VIVID_VT_INVALID_PHYSICAL_PAGE_ID;
    context.upperPageId = VIVID_VT_INVALID_PHYSICAL_PAGE_ID;
    context.upperGradScale = 1.0f;
    context.mipBlend = -1.0f;
    if (bindingData.Flags == 0u)
        return context;

    float2 virtualUv = VividApplySurfaceBindingUV(bindingData, uv);
    float2 bindingScale = VividGetSurfaceBindingUVScale(bindingData);
    float2 virtualUvDdx = uvDdx * bindingScale;
    float2 virtualUvDdy = uvDdy * bindingScale;
    VTMipRange requestedMips = VTComputeRequestedMipRangeGrad(
        virtualUv,
        virtualUvDdx,
        virtualUvDdy,
        VividGetSurfaceVirtualTextureMaxMip(bindingData));
    VTResolvedAddress lowerResolved = VTResolveAddress(virtualUv, requestedMips.lowerMip);
    VTResolvedAddress upperResolved = lowerResolved;
    bool singleTap = true;
    if (requestedMips.upperMip != requestedMips.lowerMip)
    {
        upperResolved = VTResolveAddress(virtualUv, requestedMips.upperMip);
        singleTap = VTResolvedAddressMatches(lowerResolved, upperResolved);
    }

#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    UNITY_BRANCH
    if (_VTFeedbackEnabled != 0)
    {
        uint maxMipIndex = (uint)max(VT_MIP_COUNT - 1, 0);
        uint clampedLowerMip = min(requestedMips.lowerMip, maxMipIndex);
        if (VTShouldWriteFeedback(positionCS, virtualUv, clampedLowerMip))
        {
            uint sampleRate = (uint)max(_VTFeedbackSampleRate, 1);
            VTWriteFeedbackRequest(virtualUv, clampedLowerMip, lowerResolved.resident);
            VTWriteResolvedSampleStatusWeighted(sampleRate, lowerResolved);

            if (requestedMips.upperMip != requestedMips.lowerMip)
            {
                uint clampedUpperMip = min(requestedMips.upperMip, maxMipIndex);
                if (_VTFeedbackViewParams.w != 0.0 || VTShouldWriteFeedback(positionCS, virtualUv, clampedUpperMip))
                {
                    VTWriteFeedbackRequest(virtualUv, clampedUpperMip, upperResolved.resident);
                    if (!singleTap)
                        VTWriteResolvedSampleStatusWeighted(sampleRate, upperResolved);
                }
            }
        }
    }
#endif

    return VividBuildCompactSurfaceSampleContext(
        virtualUv,
        virtualUvDdx,
        virtualUvDdy,
        requestedMips,
        lowerResolved,
        upperResolved,
        singleTap);
}

float4 VividSampleVirtualTextureLayerPreparedRaw(
    const uint physicalPageId,
    const float2 physicalUv,
    const float2 texelDdx,
    const float2 texelDdy,
    const uint layerIndex,
    const uint physicalGroup,
    const uint groupLayerCount,
    const uint physicalLayer)
{
    if (physicalPageId == VIVID_VT_INVALID_PHYSICAL_PAGE_ID)
        return VTGetLayerFallback(layerIndex);

    uint physicalSlice = physicalPageId * groupLayerCount + physicalLayer;
    return VTSamplePhysicalCacheGroupGradPrepared(
        physicalGroup,
        physicalUv,
        physicalSlice,
        texelDdx,
        texelDdy);
}

float4 VividSampleVirtualTextureLayerRaw(
    uint resource,
    const VividSurfaceSampleContext context,
    float4 fallback)
{
    if (resource == 0xFFFFFFFFu)
        return fallback;

    uint layerIndex = VividGetVirtualTextureResourceLayer(resource);
    uint physicalGroup = VTGetLayerPhysicalGroup(layerIndex);
    uint groupLayerCount = VTGetPhysicalGroupLayerCount(physicalGroup);
    uint physicalLayer = min(VTGetLayerPhysicalLayer(layerIndex), groupLayerCount - 1u);

    float4 lowerColor = VividSampleVirtualTextureLayerPreparedRaw(
        context.lowerPageId,
        context.lowerPhysicalUv,
        context.lowerTexelDdx,
        context.lowerTexelDdy,
        layerIndex,
        physicalGroup,
        groupLayerCount,
        physicalLayer);

    if (context.mipBlend < 0.0f)
        return lowerColor;

    float4 upperColor = VividSampleVirtualTextureLayerPreparedRaw(
        context.upperPageId,
        context.upperPhysicalUv,
        context.lowerTexelDdx * context.upperGradScale,
        context.lowerTexelDdy * context.upperGradScale,
        layerIndex,
        physicalGroup,
        groupLayerCount,
        physicalLayer);

    if (context.lowerPageId == VIVID_VT_INVALID_PHYSICAL_PAGE_ID)
        lowerColor = upperColor;
    if (context.upperPageId == VIVID_VT_INVALID_PHYSICAL_PAGE_ID)
        upperColor = lowerColor;

    return lerp(lowerColor, upperColor, context.mipBlend);
}

float4 VividSampleVirtualTextureLayer(
    uint resource,
    const VividSurfaceSampleContext context,
    float4 fallback)
{
    if (resource == 0xFFFFFFFFu)
        return fallback;

    uint layerIndex = VividGetVirtualTextureResourceLayer(resource);
    float4 value = VividSampleVirtualTextureLayerRaw(resource, context, fallback);
    return VTApplyLayerEncoding(value, layerIndex);
}

float4 VividSampleBaseColorGrad(
    const VividSurfaceBindingData bindingData,
    const VividSurfaceSampleContext context)
{
    if (!VividSurfaceHasBaseColor(bindingData))
        return 1.0f.xxxx;

    uint layerIndex = VividGetVirtualTextureResourceLayer(bindingData.BaseColorResource);
    float4 color = VividSampleVirtualTextureLayerRaw(bindingData.BaseColorResource, context, 1.0f.xxxx);
    color.rgb = VTApplyLayerColorSpace(color.rgb, layerIndex);
    return color;
}

float4 VividSampleNormalGrad(
    const VividSurfaceBindingData bindingData,
    const VividSurfaceSampleContext context)
{
    float4 normalRG = VividSurfaceHasNormal(bindingData)
        ? VividSampleVirtualTextureLayerRaw(
            bindingData.NormalResource,
            context,
            float4(0.5f, 0.5f, 1.0f, 0.5f))
        : float4(0.5f, 0.5f, 1.0f, 0.5f);

    // The VT cache stores normals as NormalRG/BC5. Preserve the surface
    // sampling contract used by bindless textures, where X is read from A
    // and Y from G by the shared StandardLit normal unpack path.
    return float4(1.0f, normalRG.g, 1.0f, normalRG.r);
}

float4 VividSampleMaskGrad(
    const VividSurfaceBindingData bindingData,
    const VividSurfaceSampleContext context)
{
    return VividSurfaceHasMask(bindingData)
        ? VividSampleVirtualTextureLayerRaw(bindingData.MaskResource, context, 1.0f.xxxx)
        : 1.0f.xxxx;
}

// Raw is a semantic sampling class. It currently reuses the mask layer as its
// physical no-color-space carrier so VT color conversion is never applied.
float4 VividSampleRawGrad(
    const VividSurfaceBindingData bindingData,
    const VividSurfaceSampleContext context)
{
    return VividSampleMaskGrad(bindingData, context);
}

float4 VividSampleBaseColorGrad(
    const VividSurfaceBindingData bindingData,
    const float2 uv,
    const float2 uvDdx,
    const float2 uvDdy)
{
    VividSurfaceSampleContext context = VividCreateSurfaceSampleContextGrad(bindingData, uv, uvDdx, uvDdy);
    return VividSampleBaseColorGrad(bindingData, context);
}

float4 VividSampleNormalGrad(
    const VividSurfaceBindingData bindingData,
    const float2 uv,
    const float2 uvDdx,
    const float2 uvDdy)
{
    VividSurfaceSampleContext context = VividCreateSurfaceSampleContextGrad(bindingData, uv, uvDdx, uvDdy);
    return VividSampleNormalGrad(bindingData, context);
}

float4 VividSampleMaskGrad(
    const VividSurfaceBindingData bindingData,
    const float2 uv,
    const float2 uvDdx,
    const float2 uvDdy)
{
    VividSurfaceSampleContext context = VividCreateSurfaceSampleContextGrad(bindingData, uv, uvDdx, uvDdy);
    return VividSampleMaskGrad(bindingData, context);
}

float4 VividSampleRawGrad(
    const VividSurfaceBindingData bindingData,
    const float2 uv,
    const float2 uvDdx,
    const float2 uvDdy)
{
    VividSurfaceSampleContext context = VividCreateSurfaceSampleContextGrad(bindingData, uv, uvDdx, uvDdy);
    return VividSampleRawGrad(bindingData, context);
}

float4 VividSampleBaseColor(const VividSurfaceBindingData bindingData, const float2 uv)
{
    // Legacy implicit-gradient convenience overload. It intentionally skips feedback.
    // Dynamic material/program dispatch must compute derivatives before branching and
    // call VividSampleBaseColorGrad instead.
    VividSurfaceSampleContext context = VividCreateSurfaceSampleContextGrad(
        bindingData,
        uv,
        ddx(uv),
        ddy(uv));
    return VividSampleBaseColorGrad(bindingData, context);
}

#endif // VIVIDRP_VIRTUAL_TEXTURE_SURFACE_SAMPLING_INCLUDED
