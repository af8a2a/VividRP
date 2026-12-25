#ifndef VIVIDRP_GPU_DRIVEN_TERRAIN_SURFACE_RESOLVE_INCLUDED
#define VIVIDRP_GPU_DRIVEN_TERRAIN_SURFACE_RESOLVE_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividMaterialSurface.hlsl"
#if defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/TerrainRuntimeVirtualTextureSampling.hlsl"
#endif

#define VIVID_MAX_TERRAIN_LAYERS 8u

struct VividTerrainResolvedSurface
{
    float3 BaseColor;
    float3 NormalTS;
    float PerceptualRoughness;
    float Metallic;
    float AmbientOcclusion;
    float Height;
    uint HasNormal;
    uint ReceiveDecals;
#if defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)
    VividTerrainRVTResolvedPageCache RVTPageCache;
#endif
};

bool VividIsTerrainLegacyMaterial(const VividMaterialData materialData)
{
    const uint terrainFlagsMask =
        VIVIDMATERIALFLAGS_TERRAIN
        | VIVIDMATERIALFLAGS_TERRAIN_RUNTIME_VIRTUAL_TEXTURE
        | VIVIDMATERIALFLAGS_TERRAIN_NANITE_TESSELLATION;
    return (materialData.MaterialFlags & terrainFlagsMask) != 0u;
}

bool VividIsTerrainNaniteTessellatedMaterial(const VividMaterialData materialData)
{
    return (materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN_NANITE_TESSELLATION) != 0u;
}

void VividLoadTerrainControlWeights(
    const VividTerrainMaterialData terrainMaterialData,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    out float weights[VIVID_MAX_TERRAIN_LAYERS])
{
    [unroll]
    for (uint layerIndex = 0u; layerIndex < VIVID_MAX_TERRAIN_LAYERS; ++layerIndex)
    {
        weights[layerIndex] = 0.0f;
    }

    [unroll]
    for (uint controlMapIndex = 0u; controlMapIndex < 2u; ++controlMapIndex)
    {
        const uint controlBindingIndex = controlMapIndex == 0u
            ? terrainMaterialData.ControlBindingIndex0
            : terrainMaterialData.ControlBindingIndex1;
        if (controlBindingIndex == 0xFFFFFFFFu || controlBindingIndex >= _SurfaceBindingDataCount)
            continue;

        const VividSurfaceBindingData controlBinding = PullSurfaceBindingData(controlBindingIndex);
        if (!VividSurfaceHasMask(controlBinding))
            continue;

        const VividSurfaceSampleContext controlSampleContext = VividCreateSurfaceSampleContextGrad(
            controlBinding,
            terrainUv,
            terrainUvDdx,
            terrainUvDdy,
            positionCS);
        const float4 controlWeights = VividSampleMaskGrad(controlBinding, controlSampleContext);
        const uint weightOffset = controlMapIndex * 4u;
        weights[weightOffset + 0u] = controlWeights.r;
        weights[weightOffset + 1u] = controlWeights.g;
        weights[weightOffset + 2u] = controlWeights.b;
        weights[weightOffset + 3u] = controlWeights.a;
    }

    const uint layerCount = min(terrainMaterialData.LayerCount, VIVID_MAX_TERRAIN_LAYERS);
    float weightSum = 0.0f;
    [unroll]
    for (uint i = 0u; i < VIVID_MAX_TERRAIN_LAYERS; ++i)
    {
        weights[i] = i < layerCount ? max(weights[i], 0.0f) : 0.0f;
        weightSum += weights[i];
    }

    if (weightSum > 1e-5f)
    {
        const float invWeightSum = rcp(weightSum);
        [unroll]
        for (uint j = 0u; j < VIVID_MAX_TERRAIN_LAYERS; ++j)
        {
            weights[j] *= invWeightSum;
        }
    }
    else if (layerCount > 0u)
    {
        weights[0] = 1.0f;
    }
}

bool VividTryEvaluateTerrainLayerBlendSurface(
    const VividMaterialData materialData,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    out VividTerrainResolvedSurface output)
{
    output = (VividTerrainResolvedSurface)0;
    output.NormalTS = float3(0.0f, 0.0f, 1.0f);
    output.PerceptualRoughness = 1.0f;
    output.AmbientOcclusion = 1.0f;
    output.Height = 0.5f;
    output.ReceiveDecals = 1u;

    if (materialData.Padding1 >= _TerrainMaterialDataCount)
        return false;

    const VividTerrainMaterialData terrainMaterialData = PullTerrainMaterialData(materialData.Padding1);
    float weights[VIVID_MAX_TERRAIN_LAYERS];
    VividLoadTerrainControlWeights(
        terrainMaterialData,
        terrainUv,
        terrainUvDdx,
        terrainUvDdy,
        positionCS,
        weights);

    float3 baseColor = 0.0f;
    float3 normalTS = 0.0f;
    bool hasNormal = false;
    float perceptualRoughness = 0.0f;
    float metallic = 0.0f;
    float ambientOcclusion = 0.0f;
    float blendedHeight = 0.0f;

    const uint layerCount = min(terrainMaterialData.LayerCount, VIVID_MAX_TERRAIN_LAYERS);
    [unroll]
    for (uint layerIndex = 0u; layerIndex < VIVID_MAX_TERRAIN_LAYERS; ++layerIndex)
    {
        const float weight = weights[layerIndex];
        if (layerIndex >= layerCount || weight <= 0.0f)
            continue;

        const uint globalLayerIndex = terrainMaterialData.LayerStartIndex + layerIndex;
        if (globalLayerIndex >= _TerrainLayerDataCount)
            continue;

        const VividTerrainLayerGPUData layerData = PullTerrainLayerData(globalLayerIndex);
        if (layerData.SurfaceBindingIndex >= _SurfaceBindingDataCount)
            continue;

        const VividSurfaceBindingData layerBinding = PullSurfaceBindingData(layerData.SurfaceBindingIndex);
        const float2 layerUv = terrainUv * layerData.TextureTilingOffset.xy + layerData.TextureTilingOffset.zw;
        const float2 layerUvDdx = terrainUvDdx * layerData.TextureTilingOffset.xy;
        const float2 layerUvDdy = terrainUvDdy * layerData.TextureTilingOffset.xy;
        const VividSurfaceSampleContext layerSampleContext = VividCreateSurfaceSampleContextGrad(
            layerBinding,
            layerUv,
            layerUvDdx,
            layerUvDdy,
            positionCS);

        baseColor += VividSampleBaseColorGrad(layerBinding, layerSampleContext).rgb * weight;

        float3 layerNormalTS = float3(0.0f, 0.0f, 1.0f);
        if (VividSurfaceHasNormal(layerBinding))
        {
            layerNormalTS = VividUnpackSlabNormalScale(
                VividSampleNormalGrad(layerBinding, layerSampleContext),
                layerData.NormalsStrength);
            hasNormal = true;
        }
        normalTS += layerNormalTS * weight;

        float layerPerceptualRoughness = layerData.Roughness;
        float layerMetallic = layerData.Metallic;
        float layerAmbientOcclusion = 1.0f;
        float layerHeight = 0.5f;
        if (VividSurfaceHasMask(layerBinding))
        {
            const float4 rawLayerMask = VividSampleMaskGrad(layerBinding, layerSampleContext);
            layerHeight = rawLayerMask.b;
            VividSlabMaterialData layerSlab = (VividSlabMaterialData)0;
            layerSlab.MetallicSmoothnessRemap = float4(0.0f, 1.0f, 0.0f, 1.0f);
            layerSlab.AmbientOcclusionRemap = float4(0.0f, 1.0f, 0.0f, 0.0f);
            layerSlab.MaskMode = layerData.MaskMode;
            VividApplySlabMaskSample(
                layerSlab,
                rawLayerMask,
                layerPerceptualRoughness,
                layerMetallic,
                layerAmbientOcclusion);
        }

        perceptualRoughness += layerPerceptualRoughness * weight;
        metallic += layerMetallic * weight;
        ambientOcclusion += layerAmbientOcclusion * weight;
        blendedHeight += layerHeight * weight;
    }

    output.BaseColor = baseColor;
    output.NormalTS = hasNormal ? SafeNormalize(normalTS) : float3(0.0f, 0.0f, 1.0f);
    output.PerceptualRoughness = saturate(perceptualRoughness);
    output.Metallic = saturate(metallic);
    output.AmbientOcclusion = saturate(ambientOcclusion);
    output.Height = saturate(blendedHeight);
    output.HasNormal = hasNormal ? 1u : 0u;
    output.ReceiveDecals = 1u;
    return true;
}

#if defined(VIVID_RESOLVE_TERRAIN_RVT) && defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)
// Ultra-lean single-mip Lod0 Composite Surface VT fallback for specialized Terrain RVT kernels.
// Uses anisotropic VTComputeRequestedMipLevelGrad (floor) + single VTResolveAddress/feedback
// while reusing VividSampleTerrainRVTPhysicalAtlasLod0 instead of pulling dual-mip SampleGrad
// (24 ops), ancestor transition loops, and 14-VGPR VividSurfaceSampleContext into the kernel.
void VividSampleTerrainCompositeVTFallbackLod0Core(
    const uint surfaceBindingIndex,
    const float4 tilingOffset,
    const float3 albedoColor,
    const float normalsStrength,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    out float3 compBaseColor,
    out float3 compNormalTS,
    out float4 compMask,
    out bool hasCompositeNormal,
    out bool hasCompositeMask)
{
    compBaseColor = albedoColor;
    compNormalTS = float3(0.0f, 0.0f, 1.0f);
    compMask = 1.0f.xxxx;
    hasCompositeNormal = false;
    hasCompositeMask = false;

    const VividSurfaceBindingData surfaceBinding = PullSurfaceBindingData(surfaceBindingIndex);
    if (surfaceBinding.Flags == 0u)
        return;

    const float2 uv = terrainUv * tilingOffset.xy + tilingOffset.zw;
    const float2 uvDdx = terrainUvDdx * tilingOffset.xy;
    const float2 uvDdy = terrainUvDdy * tilingOffset.xy;

    const float2 virtualUv = VividApplySurfaceBindingUV(surfaceBinding, uv);
    const float2 bindingScale = VividGetSurfaceBindingUVScale(surfaceBinding);
    const float requestedMipLevel = VTComputeRequestedMipLevelGrad(
        uvDdx * bindingScale,
        uvDdy * bindingScale,
        VividGetSurfaceVirtualTextureMaxMip(surfaceBinding));
    const uint reqMip = min((uint)floor(requestedMipLevel), (uint)max(VT_MIP_COUNT - 1, 0));

    const VTResolvedAddress resolved = VTResolveAddress(virtualUv, reqMip);
#if defined(VIVID_VT_ENABLE_FEEDBACK_RW)
    UNITY_BRANCH
    if (_VTFeedbackEnabled != 0 && VTShouldWriteFeedback(positionCS, virtualUv, reqMip))
    {
        VTWriteFeedbackRequest(virtualUv, reqMip, resolved.resident);
        VTWriteResolvedSampleStatusWeighted((uint)max(_VTFeedbackSampleRate, 1), resolved);
    }
#endif

    const float2 physicalUv = resolved.valid
        ? VTComputePageLocalPhysicalUv(virtualUv, resolved.resolvedMip)
        : 0.0f.xx;

    if (VividSurfaceHasBaseColor(surfaceBinding))
    {
        const uint layer0 = VividGetVirtualTextureResourceLayer(surfaceBinding.BaseColorResource);
        float3 sampledRgb;
        if (resolved.valid)
        {
            const uint g0 = VTGetLayerPhysicalGroup(layer0);
            const uint g0Count = VTGetPhysicalGroupLayerCount(g0);
            const uint s0 = resolved.physicalPageId * g0Count + min(VTGetLayerPhysicalLayer(layer0), g0Count - 1u);
            sampledRgb = VividSampleTerrainRVTPhysicalAtlasLod0(g0, physicalUv, s0).rgb;
        }
        else
        {
            sampledRgb = VTGetLayerFallback(layer0).rgb;
        }
        compBaseColor = VTApplyLayerColorSpace(sampledRgb, layer0) * albedoColor;
    }

    hasCompositeNormal = VividSurfaceHasNormal(surfaceBinding);
    if (hasCompositeNormal)
    {
        const uint layer1 = VividGetVirtualTextureResourceLayer(surfaceBinding.NormalResource);
        float4 rawN = float4(0.5f, 0.5f, 1.0f, 0.5f);
        if (resolved.valid)
        {
            const uint g1 = VTGetLayerPhysicalGroup(layer1);
            const uint g1Count = VTGetPhysicalGroupLayerCount(g1);
            const uint s1 = resolved.physicalPageId * g1Count + min(VTGetLayerPhysicalLayer(layer1), g1Count - 1u);
            rawN = VividSampleTerrainRVTPhysicalAtlasLod0(g1, physicalUv, s1);
        }
        const float2 nXY = (rawN.rg * 2.0f - 1.0f) * normalsStrength;
        compNormalTS = float3(nXY, sqrt(saturate(1.0f - dot(nXY, nXY))));
    }

    hasCompositeMask = VividSurfaceHasMask(surfaceBinding);
    if (hasCompositeMask)
    {
        const uint layer2 = VividGetVirtualTextureResourceLayer(surfaceBinding.MaskResource);
        if (resolved.valid)
        {
            const uint g2 = VTGetLayerPhysicalGroup(layer2);
            const uint g2Count = VTGetPhysicalGroupLayerCount(g2);
            const uint s2 = resolved.physicalPageId * g2Count + min(VTGetLayerPhysicalLayer(layer2), g2Count - 1u);
            compMask = VividSampleTerrainRVTPhysicalAtlasLod0(g2, physicalUv, s2);
        }
        else
        {
            compMask = VTGetLayerFallback(layer2);
        }
    }
}

void VividSampleTerrainCompositeVTFallbackLod0ByIndex(
    const uint materialIndex,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    out float3 compBaseColor,
    out float3 compNormalTS,
    out float4 compMask,
    out bool hasCompositeNormal,
    out bool hasCompositeMask)
{
    VividSampleTerrainCompositeVTFallbackLod0Core(
        _MaterialData[materialIndex].SurfaceBindingIndex,
        _MaterialData[materialIndex].TextureTilingOffset,
        _MaterialData[materialIndex].AlbedoColor.rgb,
        _MaterialData[materialIndex].NormalsStrength,
        terrainUv,
        terrainUvDdx,
        terrainUvDdy,
        positionCS,
        compBaseColor,
        compNormalTS,
        compMask,
        hasCompositeNormal,
        hasCompositeMask);
}

// Single-pass zero-VividMaterialData Terrain RVT + optional fused analytic displacement height/grad evaluator.
bool VividTryEvaluateTerrainRVTSurfaceFused(
    const uint materialIndex,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    const bool computeDispGrad,
    const float dispMipBias,
    out float3 outBaseColor,
    out float3 outNormalTS,
    out float outPerceptualRoughness,
    out float outMetallic,
    out float outAmbientOcclusion,
    out float outHeight,
    out uint outHasNormal,
    out uint outReceiveDecals,
    out float2 outDispGradUV,
    out bool outHasDispGrad)
{
    outBaseColor = 0.0f.xxx;
    outNormalTS = float3(0.0f, 0.0f, 1.0f);
    outPerceptualRoughness = _MaterialData[materialIndex].Roughness;
    outMetallic = _MaterialData[materialIndex].Metallic;
    outAmbientOcclusion = 1.0f;
    outHeight = 0.5f;
    outHasNormal = 0u;
    outReceiveDecals = 1u;
    outDispGradUV = 0.0f.xx;
    outHasDispGrad = false;

    if (_MaterialData[materialIndex].SurfaceBindingIndex >= _SurfaceBindingDataCount)
        return false;

    const uint matFlags = _MaterialData[materialIndex].MaterialFlags;
    const uint rvtRecordIndex = _MaterialData[materialIndex].Padding1;

    float3 baseColor = 0.0f.xxx;
    float3 normalTS = 0.0f.xxx;
    float4 maskSample = 0.0f.xxxx;
    float rvtRemainingWeight = 1.0f;
    float2 dispGradUV = 0.0f.xx;
    bool sampledTerrainRVT = false;
    uint receiveDecals = 1u;

    if ((matFlags & VIVIDMATERIALFLAGS_TERRAIN_RUNTIME_VIRTUAL_TEXTURE) != 0u)
    {
        if (rvtRecordIndex < _VividTerrainRVTRecordCount)
        {
            const uint recordFlags = _VividTerrainRVTRecords[rvtRecordIndex].Padding0;
            if ((recordFlags & VIVID_TERRAIN_RVT_RECEIVE_DECALS) == 0u)
                receiveDecals = 0u;
        }

        sampledTerrainRVT = VividResolveTerrainRVTFrontToBackFused(
            rvtRecordIndex,
            terrainUv,
            terrainUvDdx,
            terrainUvDdy,
            positionCS,
            computeDispGrad,
            dispMipBias,
            baseColor,
            normalTS,
            maskSample,
            rvtRemainingWeight,
            dispGradUV);
    }

    bool hasCompositeNormal = false;
    bool hasCompositeMask = false;
    UNITY_BRANCH
    if (rvtRemainingWeight > 1e-4f)
    {
        float3 compBaseColor;
        float3 compNormalTS;
        float4 compMask;
        VividSampleTerrainCompositeVTFallbackLod0ByIndex(
            materialIndex,
            terrainUv,
            terrainUvDdx,
            terrainUvDdy,
            positionCS,
            compBaseColor,
            compNormalTS,
            compMask,
            hasCompositeNormal,
            hasCompositeMask);

        if (sampledTerrainRVT)
        {
            baseColor += compBaseColor * rvtRemainingWeight;
            normalTS += compNormalTS * rvtRemainingWeight;
            maskSample += compMask * rvtRemainingWeight;
        }
        else
        {
            baseColor = compBaseColor;
            normalTS = compNormalTS;
            maskSample = compMask;
        }
    }

    const bool hasNormal = hasCompositeNormal || sampledTerrainRVT;
    const bool hasMask = hasCompositeMask || sampledTerrainRVT;

    float perceptualRoughness = _MaterialData[materialIndex].Roughness;
    float metallic = _MaterialData[materialIndex].Metallic;
    float ambientOcclusion = 1.0f;
    if (hasMask)
    {
        VividSlabMaterialData slabData = (VividSlabMaterialData)0;
        slabData.MetallicSmoothnessRemap = _MaterialData[materialIndex].MetallicSmoothnessRemap;
        slabData.AmbientOcclusionRemap = _MaterialData[materialIndex].AmbientOcclusionRemap;
        slabData.MaskMode = _MaterialData[materialIndex].Padding0;
        VividApplySlabMaskSample(
            slabData,
            maskSample,
            perceptualRoughness,
            metallic,
            ambientOcclusion);
    }

    outBaseColor = baseColor;
    outNormalTS = hasNormal ? SafeNormalize(normalTS) : float3(0.0f, 0.0f, 1.0f);
    outPerceptualRoughness = saturate(perceptualRoughness);
    outMetallic = saturate(metallic);
    outAmbientOcclusion = saturate(ambientOcclusion);
    outHeight = hasMask ? saturate(maskSample.b) : 0.5f;
    outHasNormal = hasNormal ? 1u : 0u;
    outReceiveDecals = receiveDecals;
    outDispGradUV = dispGradUV;
    outHasDispGrad = sampledTerrainRVT && computeDispGrad;
    return true;
}

void VividSampleTerrainCompositeVTFallbackLod0(
    const VividMaterialData materialData,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    out float3 compBaseColor,
    out float3 compNormalTS,
    out float4 compMask,
    out bool hasCompositeNormal,
    out bool hasCompositeMask)
{
    VividSampleTerrainCompositeVTFallbackLod0Core(
        materialData.SurfaceBindingIndex,
        materialData.TextureTilingOffset,
        materialData.AlbedoColor.rgb,
        materialData.NormalsStrength,
        terrainUv,
        terrainUvDdx,
        terrainUvDdy,
        positionCS,
        compBaseColor,
        compNormalTS,
        compMask,
        hasCompositeNormal,
        hasCompositeMask);
}
#endif

bool VividTryEvaluateTerrainRVTSurface(
    const VividMaterialData materialData,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    out VividTerrainResolvedSurface output)
{
    output = (VividTerrainResolvedSurface)0;
    output.NormalTS = float3(0.0f, 0.0f, 1.0f);
    output.PerceptualRoughness = materialData.Roughness;
    output.Metallic = materialData.Metallic;
    output.AmbientOcclusion = 1.0f;
    output.Height = 0.5f;
    output.ReceiveDecals = 1u;

    if (materialData.SurfaceBindingIndex >= _SurfaceBindingDataCount)
        return false;

    float3 baseColor = 0.0f.xxx;
    float3 normalTS = 0.0f.xxx;
    float4 maskSample = 0.0f.xxxx;
    float rvtRemainingWeight = 1.0f;
    bool sampledTerrainRVT = false;
    uint receiveDecals = 1u;

#if defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)
    if ((materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN_RUNTIME_VIRTUAL_TEXTURE) != 0u)
    {
        if (materialData.Padding1 < _VividTerrainRVTRecordCount)
        {
            const uint recordFlags = _VividTerrainRVTRecords[materialData.Padding1].Padding0;
            if ((recordFlags & VIVID_TERRAIN_RVT_RECEIVE_DECALS) == 0u)
            {
                receiveDecals = 0u;
            }
        }

        sampledTerrainRVT = VividResolveTerrainRVTFrontToBack(
            materialData.Padding1,
            terrainUv,
            terrainUvDdx,
            terrainUvDdy,
            positionCS,
            baseColor,
            normalTS,
            maskSample,
            rvtRemainingWeight,
            output.RVTPageCache);
    }
#endif

    // Only sample the coarse Composite Surface VT when RVT did not fully cover this pixel.
    bool hasCompositeNormal = false;
    bool hasCompositeMask = false;
    UNITY_BRANCH
    if (rvtRemainingWeight > 1e-4f)
    {
        float3 compBaseColor;
        float3 compNormalTS;
        float4 compMask;
#if defined(VIVID_RESOLVE_TERRAIN_RVT) && defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)
        VividSampleTerrainCompositeVTFallbackLod0(
            materialData,
            terrainUv,
            terrainUvDdx,
            terrainUvDdy,
            positionCS,
            compBaseColor,
            compNormalTS,
            compMask,
            hasCompositeNormal,
            hasCompositeMask);
#else
        const VividSurfaceBindingData surfaceBinding = PullSurfaceBindingData(materialData.SurfaceBindingIndex);
        const float2 uv = terrainUv * materialData.TextureTilingOffset.xy + materialData.TextureTilingOffset.zw;
        const float2 uvDdx = terrainUvDdx * materialData.TextureTilingOffset.xy;
        const float2 uvDdy = terrainUvDdy * materialData.TextureTilingOffset.xy;
        const VividSurfaceSampleContext sampleContext = VividCreateSurfaceSampleContextGrad(
            surfaceBinding,
            uv,
            uvDdx,
            uvDdy,
            positionCS);

        compBaseColor = VividSampleBaseColorGrad(surfaceBinding, sampleContext).rgb * materialData.AlbedoColor.rgb;
        compNormalTS = float3(0.0f, 0.0f, 1.0f);
        hasCompositeNormal = VividSurfaceHasNormal(surfaceBinding);
        if (hasCompositeNormal)
        {
            compNormalTS = VividUnpackSlabNormalScale(
                VividSampleNormalGrad(surfaceBinding, sampleContext),
                materialData.NormalsStrength);
        }

        hasCompositeMask = VividSurfaceHasMask(surfaceBinding);
        compMask = hasCompositeMask
            ? VividSampleMaskGrad(surfaceBinding, sampleContext)
            : 1.0f.xxxx;
#endif

        if (sampledTerrainRVT)
        {
            baseColor += compBaseColor * rvtRemainingWeight;
            normalTS += compNormalTS * rvtRemainingWeight;
            maskSample += compMask * rvtRemainingWeight;
        }
        else
        {
            baseColor = compBaseColor;
            normalTS = compNormalTS;
            maskSample = compMask;
        }
    }

    const bool hasNormal = hasCompositeNormal || sampledTerrainRVT;
    const bool hasMask = hasCompositeMask || sampledTerrainRVT;

    float perceptualRoughness = materialData.Roughness;
    float metallic = materialData.Metallic;
    float ambientOcclusion = 1.0f;
    if (hasMask)
    {
        VividSlabMaterialData slabData = (VividSlabMaterialData)0;
        slabData.MetallicSmoothnessRemap = materialData.MetallicSmoothnessRemap;
        slabData.AmbientOcclusionRemap = materialData.AmbientOcclusionRemap;
        slabData.MaskMode = materialData.Padding0;
        VividApplySlabMaskSample(
            slabData,
            maskSample,
            perceptualRoughness,
            metallic,
            ambientOcclusion);
    }

    output.BaseColor = baseColor;
    output.NormalTS = hasNormal ? SafeNormalize(normalTS) : float3(0.0f, 0.0f, 1.0f);
    output.PerceptualRoughness = saturate(perceptualRoughness);
    output.Metallic = saturate(metallic);
    output.AmbientOcclusion = saturate(ambientOcclusion);
    output.Height = hasMask ? saturate(maskSample.b) : 0.5f;
    output.HasNormal = hasNormal ? 1u : 0u;
    output.ReceiveDecals = receiveDecals;
    return true;
}

bool VividTryEvaluateTerrainSurface(
    const VividMaterialData materialData,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float4 positionCS,
    out VividTerrainResolvedSurface output)
{
    if ((materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN) != 0u)
    {
        return VividTryEvaluateTerrainLayerBlendSurface(
            materialData,
            terrainUv,
            terrainUvDdx,
            terrainUvDdy,
            positionCS,
            output);
    }

    if ((materialData.MaterialFlags
            & (VIVIDMATERIALFLAGS_TERRAIN_RUNTIME_VIRTUAL_TEXTURE
                | VIVIDMATERIALFLAGS_TERRAIN_NANITE_TESSELLATION)) != 0u)
    {
        return VividTryEvaluateTerrainRVTSurface(
            materialData,
            terrainUv,
            terrainUvDdx,
            terrainUvDdy,
            positionCS,
            output);
    }

    output = (VividTerrainResolvedSurface)0;
    return false;
}

float VividSampleTerrainHeightLodEx(
    const VividMaterialData materialData,
    const float2 terrainUv,
    const float mipBias,
    out bool sampledHighRes)
{
    sampledHighRes = false;
    const float gradScale = mipBias > 0.0f
        ? exp2(clamp(mipBias, 0.0f, 12.0f)) * (1.0f / 2048.0f)
        : 0.0f;
    const float2 uvDdx = float2(gradScale, 0.0f);
    const float2 uvDdy = float2(0.0f, gradScale);

#if !defined(VIVID_RESOLVE_TERRAIN_RVT)
    if ((materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN) != 0u)
    {
        if (materialData.Padding1 >= _TerrainMaterialDataCount)
            return 0.5f;

        const VividTerrainMaterialData terrainMaterialData = PullTerrainMaterialData(materialData.Padding1);
        float weights[VIVID_MAX_TERRAIN_LAYERS];
        [unroll]
        for (uint wi = 0u; wi < VIVID_MAX_TERRAIN_LAYERS; ++wi)
            weights[wi] = 0.0f;

        [unroll]
        for (uint controlMapIndex = 0u; controlMapIndex < 2u; ++controlMapIndex)
        {
            const uint controlBindingIndex = controlMapIndex == 0u
                ? terrainMaterialData.ControlBindingIndex0
                : terrainMaterialData.ControlBindingIndex1;
            if (controlBindingIndex == 0xFFFFFFFFu || controlBindingIndex >= _SurfaceBindingDataCount)
                continue;

            const VividSurfaceBindingData controlBinding = PullSurfaceBindingData(controlBindingIndex);
            if (!VividSurfaceHasMask(controlBinding))
                continue;

            const VividSurfaceSampleContext controlCtx = VividCreateSurfaceSampleContextGrad(
                controlBinding,
                terrainUv,
                uvDdx,
                uvDdy);
            const float4 controlWeights = VividSampleMaskGrad(controlBinding, controlCtx);
            const uint weightOffset = controlMapIndex * 4u;
            weights[weightOffset + 0u] = controlWeights.r;
            weights[weightOffset + 1u] = controlWeights.g;
            weights[weightOffset + 2u] = controlWeights.b;
            weights[weightOffset + 3u] = controlWeights.a;
        }

        const uint layerCount = min(terrainMaterialData.LayerCount, VIVID_MAX_TERRAIN_LAYERS);
        float weightSum = 0.0f;
        [unroll]
        for (uint i = 0u; i < VIVID_MAX_TERRAIN_LAYERS; ++i)
        {
            weights[i] = i < layerCount ? max(weights[i], 0.0f) : 0.0f;
            weightSum += weights[i];
        }
        if (weightSum > 1e-5f)
        {
            const float invSum = rcp(weightSum);
            [unroll]
            for (uint j = 0u; j < VIVID_MAX_TERRAIN_LAYERS; ++j)
                weights[j] *= invSum;
        }
        else if (layerCount > 0u)
        {
            weights[0] = 1.0f;
        }

        float heightSum = 0.0f;
        [unroll]
        for (uint layerIndex = 0u; layerIndex < VIVID_MAX_TERRAIN_LAYERS; ++layerIndex)
        {
            const float weight = weights[layerIndex];
            if (layerIndex >= layerCount || weight <= 0.0f)
                continue;

            const uint globalLayerIndex = terrainMaterialData.LayerStartIndex + layerIndex;
            if (globalLayerIndex >= _TerrainLayerDataCount)
            {
                heightSum += 0.5f * weight;
                continue;
            }

            const VividTerrainLayerGPUData layerData = PullTerrainLayerData(globalLayerIndex);
            if (layerData.SurfaceBindingIndex >= _SurfaceBindingDataCount)
            {
                heightSum += 0.5f * weight;
                continue;
            }

            const VividSurfaceBindingData layerBinding = PullSurfaceBindingData(layerData.SurfaceBindingIndex);
            if (!VividSurfaceHasMask(layerBinding))
            {
                heightSum += 0.5f * weight;
                continue;
            }

            const float2 layerUv = terrainUv * layerData.TextureTilingOffset.xy + layerData.TextureTilingOffset.zw;
            const VividSurfaceSampleContext layerCtx = VividCreateSurfaceSampleContextGrad(
                layerBinding,
                layerUv,
                uvDdx * layerData.TextureTilingOffset.xy,
                uvDdy * layerData.TextureTilingOffset.xy);
            heightSum += VividSampleMaskGrad(layerBinding, layerCtx).b * weight;
        }

        sampledHighRes = true;
        float resolvedHeight = saturate(heightSum);
        if ((materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN_INVERT_DISPLACEMENT_HEIGHT) != 0u)
            resolvedHeight = 1.0f - resolvedHeight;
        return resolvedHeight;
    }
#endif

    float4 maskSample = float4(0.0f, 1.0f, 0.5f, 0.0f);
    float rvtRemainingWeight = 1.0f;

#if defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE) && !defined(VIVID_RESOLVE_TERRAIN_LAYER_BLEND)
    if ((materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN_RUNTIME_VIRTUAL_TEXTURE) != 0u)
    {
        float4 rvtMask;
        sampledHighRes = VividResolveTerrainRVTHeightFrontToBack(
            materialData.Padding1,
            terrainUv,
            mipBias,
            rvtMask,
            rvtRemainingWeight);
        if (sampledHighRes)
        {
            maskSample = rvtMask;
        }
    }
#endif

    if (rvtRemainingWeight > 1e-4f)
    {
        float4 compositeMask = float4(0.0f, 1.0f, 0.5f, 0.0f);
        if (materialData.SurfaceBindingIndex < _SurfaceBindingDataCount)
        {
            const VividSurfaceBindingData surfaceBinding = PullSurfaceBindingData(materialData.SurfaceBindingIndex);
            if (VividSurfaceHasMask(surfaceBinding))
            {
                const float2 uv = terrainUv * materialData.TextureTilingOffset.xy + materialData.TextureTilingOffset.zw;
                const VividSurfaceSampleContext sampleCtx = VividCreateSurfaceSampleContextGrad(
                    surfaceBinding,
                    uv,
                    uvDdx * materialData.TextureTilingOffset.xy,
                    uvDdy * materialData.TextureTilingOffset.xy);
                compositeMask = VividSampleMaskGrad(surfaceBinding, sampleCtx);
            }
        }
        maskSample = sampledHighRes
            ? (maskSample + compositeMask * rvtRemainingWeight)
            : compositeMask;
    }

    float resolvedHeight = saturate(maskSample.b);
    if ((materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN_INVERT_DISPLACEMENT_HEIGHT) != 0u)
        resolvedHeight = 1.0f - resolvedHeight;
    return resolvedHeight;
}

float VividSampleTerrainHeightLod(
    const VividMaterialData materialData,
    const float2 terrainUv,
    const float mipBias)
{
    bool unusedHighRes;
    return VividSampleTerrainHeightLodEx(materialData, terrainUv, mipBias, unusedHighRes);
}

// Reinforces shading normal and crevice AO from the displaced heightfield so 3D
// Nanite micro-displacement reads clearly under direct lighting even from steep angles.
#if defined(VIVID_RESOLVE_TERRAIN_RVT) && defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)
// Low-VGPR displacement shading for specialized Terrain RVT using precomputed fadeWeight
// and Mikkelsen UV-to-world gradient basis (dispGradU/dispGradV) collapsed before RVT sampling.
void VividApplyTerrainDisplacementShadingPrecomputed(
    const uint materialIndex,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float fadeWeight,
    const float3 dispGradU,
    const float3 dispGradV,
    const VividTerrainResolvedSurface terrainSurface,
    inout float3 normalWS,
    inout float ambientOcclusion)
{
    if (fadeWeight <= 0.0f)
        return;

    const float4 dispParams = _MaterialData[materialIndex].TerrainDisplacementParams;
    const float magnitude = max(dispParams.x, 0.0f);
    if (magnitude <= 1e-5f)
        return;

    const uint matFlags = _MaterialData[materialIndex].MaterialFlags;
    const float midLevel = saturate(dispParams.y);
    const float mipBias = clamp(dispParams.z, 0.0f, 6.0f);
    const bool invertHeight = (matFlags & VIVIDMATERIALFLAGS_TERRAIN_INVERT_DISPLACEMENT_HEIGHT) != 0u;
    const float resolvedHeight = terrainSurface.Height;

    if ((matFlags & VIVIDMATERIALFLAGS_TERRAIN_RUNTIME_VIRTUAL_TEXTURE) != 0u
        && (matFlags & VIVIDMATERIALFLAGS_TERRAIN) == 0u)
    {
        float rawHeight = resolvedHeight;
        float2 gradTerrainUV = 0.0f.xx;
        const bool highResC = VividResolveTerrainRVTHeightAndGrad(
            _MaterialData[materialIndex].Padding1,
            terrainUv,
            terrainUvDdx,
            terrainUvDdy,
            mipBias,
            terrainSurface.RVTPageCache,
            resolvedHeight,
            rawHeight,
            gradTerrainUV);

        const float effectiveHeight = invertHeight ? (1.0f - rawHeight) : rawHeight;
        if (invertHeight)
            gradTerrainUV = -gradTerrainUV;

        const float creviceRange = max(midLevel, 0.15f);
        const float creviceT = saturate(effectiveHeight / creviceRange);
        const float cavityStrength = saturate(magnitude * 3.5f) * 0.38f * fadeWeight;
        ambientOcclusion *= lerp(1.0f - cavityStrength, 1.0f, creviceT * creviceT);

        if (!highResC)
            return;

        const float3 surfGrad = dispGradU * gradTerrainUV.x + dispGradV * gradTerrainUV.y;
        const float gradLen = length(surfGrad);
        if (gradLen > 0.0f)
        {
            const float3 clampedGrad = gradLen > 0.75f ? surfGrad * (0.75f / gradLen) : surfGrad;
            normalWS = SafeNormalize(normalWS - clampedGrad);
        }
        return;
    }

    const float fallbackHeight = invertHeight ? (1.0f - resolvedHeight) : resolvedHeight;
    const float creviceRange = max(midLevel, 0.15f);
    const float creviceT = saturate(fallbackHeight / creviceRange);
    const float cavityStrength = saturate(magnitude * 3.5f) * 0.38f * fadeWeight;
    ambientOcclusion *= lerp(1.0f - cavityStrength, 1.0f, creviceT * creviceT);
}
#endif

void VividApplyTerrainDisplacementShading(
    const VividMaterialData materialData,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float3 positionWS,
    const float3 positionWSDdx,
    const float3 positionWSDdy,
    const float3 geometryNormalWS,
    const VividTerrainResolvedSurface terrainSurface,
    inout float3 normalWS,
    inout float ambientOcclusion)
{
    const float magnitude = max(materialData.TerrainDisplacementParams.x, 0.0f);
    if (magnitude <= 1e-5f)
        return;

    const float fadeDist = materialData.TerrainDisplacementParams.w;
    float fadeWeight = 1.0f;
    if (isfinite(fadeDist) && fadeDist > 0.0f)
    {
        const float dist = length(positionWS - _WorldSpaceCameraPos);
        if (dist >= fadeDist)
            return;
        const float fadeStart = fadeDist * 0.85f;
        if (dist > fadeStart)
        {
            const float t = saturate((fadeDist - dist) / max(fadeDist - fadeStart, 1e-4f));
            fadeWeight = t * t * (3.0f - 2.0f * t);
        }
    }

    const float midLevel = saturate(materialData.TerrainDisplacementParams.y);
    const float mipBias = clamp(materialData.TerrainDisplacementParams.z, 0.0f, 6.0f);
    const bool invertHeight = (materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN_INVERT_DISPLACEMENT_HEIGHT) != 0u;
    const float resolvedHeight = terrainSurface.Height;

#if defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE) && !defined(VIVID_RESOLVE_TERRAIN_LAYER_BLEND)
    if ((materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN_RUNTIME_VIRTUAL_TEXTURE) != 0u
        && (materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN) == 0u)
    {
        // Fast single-pass 4-tap analytic height + gradient directly on the resolved RVT page
        // (reuses terrainSurface.RVTPageCache for 0 extra page table loads on cache hit).
        float rawHeight = resolvedHeight;
        float2 gradTerrainUV = 0.0f.xx;
        const bool highResC = VividResolveTerrainRVTHeightAndGrad(
            materialData.Padding1,
            terrainUv,
            terrainUvDdx,
            terrainUvDdy,
            mipBias,
            terrainSurface.RVTPageCache,
            resolvedHeight,
            rawHeight,
            gradTerrainUV);

        const float effectiveHeight = invertHeight ? (1.0f - rawHeight) : rawHeight;
        if (invertHeight)
            gradTerrainUV = -gradTerrainUV;

        // 1. Height-driven crevice cavity AO
        const float creviceRange = max(midLevel, 0.15f);
        const float creviceT = saturate(effectiveHeight / creviceRange);
        const float cavityStrength = saturate(magnitude * 3.5f) * 0.38f * fadeWeight;
        ambientOcclusion *= lerp(1.0f - cavityStrength, 1.0f, creviceT * creviceT);

        // 2. Analytic 4-tap box-filtered height gradient projected via Mikkelsen 2010
        if (!highResC)
            return;

        const float uvStepLen = max(length(terrainUvDdx), length(terrainUvDdy));
        const float wsStepLen = max(length(positionWSDdx), length(positionWSDdy));
        if (uvStepLen <= 1e-7f || wsStepLen <= 1e-5f)
            return;

        const float3 rx = cross(positionWSDdy, geometryNormalWS);
        const float3 ry = cross(geometryNormalWS, positionWSDdx);
        const float det = dot(positionWSDdx, rx);
        if (abs(det) <= 1e-10f)
            return;

        const float dispScale = magnitude * fadeWeight * 0.25f;
        const float dHx = dot(gradTerrainUV, terrainUvDdx) * dispScale;
        const float dHy = dot(gradTerrainUV, terrainUvDdy) * dispScale;
        const float3 surfGrad = (rx * dHx + ry * dHy) * (sign(det) * rcp(max(abs(det), 1e-6f)));
        const float gradLen = length(surfGrad);
        const float3 clampedGrad = gradLen > 0.75f ? surfGrad * (0.75f / gradLen) : surfGrad;
        normalWS = SafeNormalize(normalWS - clampedGrad);
        return;
    }
#endif

#if defined(VIVID_RESOLVE_TERRAIN_RVT)
    // Non-RVT Composite Terrain fallback (Bindless or RVT disabled): coarse CompositeSurface
    // never triggers high-res finite-difference normal reinforcement, only cavity AO.
    {
        const float fallbackHeight = invertHeight ? (1.0f - resolvedHeight) : resolvedHeight;
        const float creviceRange = max(midLevel, 0.15f);
        const float creviceT = saturate(fallbackHeight / creviceRange);
        const float cavityStrength = saturate(magnitude * 3.5f) * 0.38f * fadeWeight;
        ambientOcclusion *= lerp(1.0f - cavityStrength, 1.0f, creviceT * creviceT);
        return;
    }
#else
    // Non-RVT (LayerBlend / Bindless) fallback path: centered finite differences.
    bool highResC = false;
    const float hCenter = VividSampleTerrainHeightLodEx(materialData, terrainUv, mipBias, highResC);
    const float fallbackHeight = invertHeight ? (1.0f - resolvedHeight) : resolvedHeight;
    const float effectiveHeight = highResC ? hCenter : fallbackHeight;

    // 1. Height-driven crevice cavity AO (matches DisplacedLitSlab recessed joint darkening)
    const float creviceRange = max(midLevel, 0.15f);
    const float creviceT = saturate(effectiveHeight / creviceRange);
    const float cavityStrength = saturate(magnitude * 3.5f) * 0.38f * fadeWeight;
    ambientOcclusion *= lerp(1.0f - cavityStrength, 1.0f, creviceT * creviceT);

    // 2. Smooth centered finite-difference displaced height gradient normal reinforcement.
    if (!highResC)
        return;

    const float uvStepLen = max(length(terrainUvDdx), length(terrainUvDdy));
    const float wsStepLen = max(length(positionWSDdx), length(positionWSDdy));
    if (uvStepLen <= 1e-7f || wsStepLen <= 1e-5f)
        return;

    bool highResXp = false;
    bool highResXm = false;
    bool highResYp = false;
    bool highResYm = false;
    const float hXp = VividSampleTerrainHeightLodEx(materialData, terrainUv + terrainUvDdx, mipBias, highResXp);
    const float hXm = VividSampleTerrainHeightLodEx(materialData, terrainUv - terrainUvDdx, mipBias, highResXm);
    const float hYp = VividSampleTerrainHeightLodEx(materialData, terrainUv + terrainUvDdy, mipBias, highResYp);
    const float hYm = VividSampleTerrainHeightLodEx(materialData, terrainUv - terrainUvDdy, mipBias, highResYm);
    if (!highResXp || !highResXm || !highResYp || !highResYm)
        return;

    const float3 rx = cross(positionWSDdy, geometryNormalWS);
    const float3 ry = cross(geometryNormalWS, positionWSDdx);
    const float det = dot(positionWSDdx, rx);
    if (abs(det) <= 1e-10f)
        return;

    const float dispScale = magnitude * fadeWeight * 0.25f;
    const float dHx = (hXp - hXm) * (0.5f * dispScale);
    const float dHy = (hYp - hYm) * (0.5f * dispScale);
    const float3 surfGrad = (rx * dHx + ry * dHy) * (sign(det) * rcp(max(abs(det), 1e-6f)));
    const float gradLen = length(surfGrad);
    const float3 clampedGrad = gradLen > 0.75f ? surfGrad * (0.75f / gradLen) : surfGrad;
    normalWS = SafeNormalize(normalWS - clampedGrad);
#endif
}

void VividApplyTerrainDisplacementShading(
    const VividMaterialData materialData,
    const float2 terrainUv,
    const float2 terrainUvDdx,
    const float2 terrainUvDdy,
    const float3 positionWS,
    const float3 positionWSDdx,
    const float3 positionWSDdy,
    const float3 geometryNormalWS,
    const float resolvedHeight,
    inout float3 normalWS,
    inout float ambientOcclusion)
{
    VividTerrainResolvedSurface surface = (VividTerrainResolvedSurface)0;
    surface.Height = resolvedHeight;
    VividApplyTerrainDisplacementShading(
        materialData,
        terrainUv,
        terrainUvDdx,
        terrainUvDdy,
        positionWS,
        positionWSDdx,
        positionWSDdy,
        geometryNormalWS,
        surface,
        normalWS,
        ambientOcclusion);
}

#endif // VIVIDRP_GPU_DRIVEN_TERRAIN_SURFACE_RESOLVE_INCLUDED
