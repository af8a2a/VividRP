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
    uint HasNormal;
    uint ReceiveDecals;
};

bool VividIsTerrainLegacyMaterial(const VividMaterialData materialData)
{
    const uint terrainFlagsMask =
        VIVIDMATERIALFLAGS_TERRAIN | VIVIDMATERIALFLAGS_TERRAIN_RUNTIME_VIRTUAL_TEXTURE;
    return (materialData.MaterialFlags & terrainFlagsMask) != 0u;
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
        if (VividSurfaceHasMask(layerBinding))
        {
            VividSlabMaterialData layerSlab = (VividSlabMaterialData)0;
            layerSlab.MetallicSmoothnessRemap = float4(0.0f, 1.0f, 0.0f, 1.0f);
            layerSlab.AmbientOcclusionRemap = float4(0.0f, 1.0f, 0.0f, 0.0f);
            layerSlab.MaskMode = layerData.MaskMode;
            VividApplySlabMaskSample(
                layerSlab,
                VividSampleMaskGrad(layerBinding, layerSampleContext),
                layerPerceptualRoughness,
                layerMetallic,
                layerAmbientOcclusion);
        }

        perceptualRoughness += layerPerceptualRoughness * weight;
        metallic += layerMetallic * weight;
        ambientOcclusion += layerAmbientOcclusion * weight;
    }

    output.BaseColor = baseColor;
    output.NormalTS = hasNormal ? SafeNormalize(normalTS) : float3(0.0f, 0.0f, 1.0f);
    output.PerceptualRoughness = saturate(perceptualRoughness);
    output.Metallic = saturate(metallic);
    output.AmbientOcclusion = saturate(ambientOcclusion);
    output.HasNormal = hasNormal ? 1u : 0u;
    output.ReceiveDecals = 1u;
    return true;
}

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
    output.ReceiveDecals = 1u;

    if (materialData.SurfaceBindingIndex >= _SurfaceBindingDataCount)
        return false;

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

    float3 baseColor = VividSampleBaseColorGrad(surfaceBinding, sampleContext).rgb * materialData.AlbedoColor.rgb;
    float3 normalTS = float3(0.0f, 0.0f, 1.0f);
    bool hasNormal = false;
    if (VividSurfaceHasNormal(surfaceBinding))
    {
        normalTS = VividUnpackSlabNormalScale(
            VividSampleNormalGrad(surfaceBinding, sampleContext),
            materialData.NormalsStrength);
        hasNormal = true;
    }

    float4 maskSample = VividSurfaceHasMask(surfaceBinding)
        ? VividSampleMaskGrad(surfaceBinding, sampleContext)
        : 1.0f.xxxx;

    bool sampledTerrainRVT = false;
    uint receiveDecals = 1u;
#if defined(VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE)
    if (materialData.Padding1 < _VividTerrainRVTRecordCount)
    {
        const uint recordFlags = _VividTerrainRVTRecords[materialData.Padding1].Padding0;
        if ((recordFlags & VIVID_TERRAIN_RVT_RECEIVE_DECALS) == 0u)
        {
            receiveDecals = 0u;
        }
    }

    sampledTerrainRVT = VividResolveTerrainRVT(
        materialData.Padding1,
        terrainUv,
        terrainUvDdx,
        terrainUvDdy,
        positionCS,
        baseColor,
        normalTS,
        maskSample);
    hasNormal = hasNormal || sampledTerrainRVT;
#endif

    float perceptualRoughness = materialData.Roughness;
    float metallic = materialData.Metallic;
    float ambientOcclusion = 1.0f;
    if (VividSurfaceHasMask(surfaceBinding) || sampledTerrainRVT)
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

    if ((materialData.MaterialFlags & VIVIDMATERIALFLAGS_TERRAIN_RUNTIME_VIRTUAL_TEXTURE) != 0u)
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

#endif // VIVIDRP_GPU_DRIVEN_TERRAIN_SURFACE_RESOLVE_INCLUDED
