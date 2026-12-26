#ifndef VIVIDRP_GPU_DRIVEN_COMMON_INCLUDED
#define VIVIDRP_GPU_DRIVEN_COMMON_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Input.hlsl"
#include "Packages/com.vivid.render-pipelines/Runtime/SubSystem/GPUDriven/VividGPUDrivenStructs.cs.hlsl"
#include "Packages/com.vivid.render-pipelines/Runtime/SubSystem/PrimitiveScene/VividPrimitiveSceneTypes.cs.hlsl"

#define VIVID_MATERIAL_PROGRAM_LEGACY_FALLBACK 0u
#define VIVID_MATERIAL_PROGRAM_KNOWN 1u
#define VIVID_MATERIAL_PROGRAM_KNOWN_FAILURE 2u
#define VIVID_MAX_MESHLET_INDICES MAX_MESHLET_INDICES
#define VIVID_INVALID_FORCED_MESH_LOD_NODE_DEPTH 0xffffffffu
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividMeshletDecode.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividMeshLODError.hlsl"

struct VividMeshletPositionQuant
{
    int3 OriginGrid;
    float Step;
};

static const uint VIVID_MESHLET_POS_QUANT_MASK = 0x1FFFFFu;

float3 DecodeVividMeshletQuantizedPosition(const uint2 packedPos, const VividMeshletPositionQuant quant)
{
    const uint qx = packedPos.x & VIVID_MESHLET_POS_QUANT_MASK;
    const uint qy = (packedPos.x >> 21u) | ((packedPos.y & 0x3FFu) << 11u);
    const uint qz = (packedPos.y >> 10u) & VIVID_MESHLET_POS_QUANT_MASK;
    const int3 globalGrid = quant.OriginGrid + int3(qx, qy, qz);
    return float3(globalGrid) * quant.Step;
}

static const uint VIVID_INDIRECT_DRAW_ARGS_STRIDE = 16u;
static const uint VIVID_INDIRECT_DRAW_ARGS_VERTEX_COUNT_OFFSET = 0u;
static const uint VIVID_INDIRECT_DRAW_ARGS_INSTANCE_COUNT_OFFSET = 4u;
static const uint VIVID_INDIRECT_DRAW_ARGS_START_VERTEX_OFFSET = 8u;
static const uint VIVID_INDIRECT_DRAW_ARGS_START_INSTANCE_OFFSET = 12u;

uint GetIndirectDrawArgsByteAddress(const uint drawArgsIndex)
{
    return drawArgsIndex * VIVID_INDIRECT_DRAW_ARGS_STRIDE;
}

struct VividMeshletListBuildJob
{
    uint InstanceID;
    uint MeshLODNodeOffset;
    uint MeshLODNodeCount;
    uint StreamingLeafMask; // one bit per record in this <=32-record job
};

StructuredBuffer<VividInstanceData> _InstanceData;
uint _InstanceDataCount;

StructuredBuffer<VividPrimitiveData> _VividPrimitiveData;
StructuredBuffer<VividPrimitiveTransformData> _VividPrimitiveTransformData;
StructuredBuffer<VividPrimitiveDrawSectionData> _VividPrimitiveDrawSectionData;
StructuredBuffer<VividPrimitiveGeometryData> _VividPrimitiveGeometryData;
StructuredBuffer<VividPrimitiveMaterialData> _VividPrimitiveMaterialData;
uint _VividPrimitiveCount;
uint _VividPrimitiveDrawSectionCount;
uint _VividPrimitiveGeometryCount;
uint _VividPrimitiveMaterialCount;
uint _VividPrimitiveSceneDirectEnabled;

StructuredBuffer<VividMaterialData> _MaterialData;
uint _MaterialDataCount;
StructuredBuffer<VividDualSlabMaterialData> _DualSlabMaterialData;
uint _DualSlabMaterialDataCount;
StructuredBuffer<uint4> _MaterialParameterData;
uint _MaterialParameterDataCount;
StructuredBuffer<VividMaterialResourceData> _MaterialResourceData;
uint _MaterialResourceDataCount;
StructuredBuffer<VividMaterialRuntimeHeader> _MaterialRuntimeHeaders;
uint _MaterialRuntimeHeaderCount;
StructuredBuffer<VividMaterialProgramData> _MaterialPrograms;
uint _MaterialProgramCount;
StructuredBuffer<uint> _MaterialRasterBinBase;
uint _MaterialRasterBinBaseCount;
StructuredBuffer<VividSurfaceBindingData> _SurfaceBindingData;
uint _SurfaceBindingDataCount;
StructuredBuffer<VividTerrainMaterialData> _TerrainMaterialData;
uint _TerrainMaterialDataCount;
StructuredBuffer<VividTerrainLayerGPUData> _TerrainLayerData;
uint _TerrainLayerDataCount;
StructuredBuffer<VividMeshLODNodePacked> _MeshLODNodes;
StructuredBuffer<VividMeshLODGroupPacked> _MeshLODGroups;
StructuredBuffer<VividMeshLODGroupOverflow> _MeshLODGroupOverflow;
StructuredBuffer<VividMeshlet> _Meshlets;
StructuredBuffer<uint2> _SharedVertexAuxBuffer;
uint _MeshLODNodeCount;
uint _MeshletCount;
uint _SharedVertexAuxCount;

float4 DecodeVividMeshletColor(const uint rgba8)
{
    const float inv255 = 1.0f / 255.0f;
    return float4(
        (float)(rgba8 & 0xFFu) * inv255,
        (float)((rgba8 >> 8u) & 0xFFu) * inv255,
        (float)((rgba8 >> 16u) & 0xFFu) * inv255,
        (float)((rgba8 >> 24u) & 0xFFu) * inv255);
}

float2 DecodeVividMeshletUV1(const uint packedUV1)
{
    return float2(
        f16tof32(packedUV1 & 0xFFFFu),
        f16tof32(packedUV1 >> 16u));
}

void PullMeshletVertexAux(const uint sharedVertexIndex, out float4 vertexColor, out float2 uv1)
{
    if (sharedVertexIndex < _SharedVertexAuxCount)
    {
        const uint2 packedAux = _SharedVertexAuxBuffer[sharedVertexIndex];
        vertexColor = DecodeVividMeshletColor(packedAux.x);
        uv1 = DecodeVividMeshletUV1(packedAux.y);
    }
    else
    {
        vertexColor = float4(1.0f, 1.0f, 1.0f, 1.0f);
        uv1 = float2(0.0f, 0.0f);
    }
}

#ifndef VIVID_WPO_DISABLE_GLOBALS_DECLARED
#define VIVID_WPO_DISABLE_GLOBALS_DECLARED
float4 _VividWpoDisableCameraPos;
float4 _VividPrevWpoDisableCameraPos;
float _VividGlobalWpoDisableDistance;
#endif

float VividUnpackSectionWpoDisableDistance(const uint packedSectionFlags)
{
    return f16tof32(packedSectionFlags >> 16u);
}

float VividCombineWpoDisableDistance(const float a, const float b)
{
    const float da = isfinite(a) && a > 0.0f ? a : 0.0f;
    const float db = isfinite(b) && b > 0.0f ? b : 0.0f;
    if (da > 0.0f && db > 0.0f)
        return min(da, db);
    return da > 0.0f ? da : db;
}

float VividResolveEffectiveWpoPaddingWS(
    const float rawWpoPadWS,
    const float sectionWpoDisableDistance,
    const float4x4 objectToWorldMatrix,
    const float3 localBoundsMin,
    const float3 localBoundsMax)
{
    const float clampedPad = max(rawWpoPadWS, 0.0f);
    if (clampedPad <= 0.0f)
        return 0.0f;

    const float disableDist = VividCombineWpoDisableDistance(
        sectionWpoDisableDistance,
        _VividGlobalWpoDisableDistance);
    if (disableDist > 0.0f)
    {
        const float3 refCamPosWS = _VividWpoDisableCameraPos.w > 0.5f
            ? _VividWpoDisableCameraPos.xyz
            : _WorldSpaceCameraPos;
        const float3 localCenter = (localBoundsMin + localBoundsMax) * 0.5f;
        const float3 localExtent = max(localBoundsMax - localBoundsMin, 0.0f.xxx) * 0.5f;
        const float3 centerWS = mul(objectToWorldMatrix, float4(localCenter, 1.0f)).xyz;
        const float3x3 m3 = (float3x3)objectToWorldMatrix;
        const float3 worldExtent =
            abs(float3(m3[0][0], m3[1][0], m3[2][0])) * localExtent.x
            + abs(float3(m3[0][1], m3[1][1], m3[2][1])) * localExtent.y
            + abs(float3(m3[0][2], m3[1][2], m3[2][2])) * localExtent.z;
        const float3 delta = max(abs(refCamPosWS - centerWS) - worldExtent, 0.0f.xxx);
        const float aabbDist = length(delta);
        const float3 pivotWS = float3(
            objectToWorldMatrix[0][3],
            objectToWorldMatrix[1][3],
            objectToWorldMatrix[2][3]);
        const float pivotDist = length(refCamPosWS - pivotWS);
        // Take min(aabbDist, pivotDist) so off-center pivots never disable GPU WPO padding
        // while VividComputeWpoDistanceFade(instancePositionWS) is still non-zero.
        const float dist = min(aabbDist, pivotDist);
        // Conservative 0.5% margin prevents bounds underestimation near the fade cutoff.
        if (dist >= disableDist * 1.005f)
            return 0.0f;
    }

    return clampedPad;
}

float VividResolveEffectiveWpoPaddingWS(
    const float rawWpoPadWS,
    const float sectionWpoDisableDistance,
    const float4x4 objectToWorldMatrix)
{
    return VividResolveEffectiveWpoPaddingWS(
        rawWpoPadWS,
        sectionWpoDisableDistance,
        objectToWorldMatrix,
        0.0f.xxx,
        0.0f.xxx);
}

uint ExtractPrimitiveInstanceFlags(const uint primitiveFlags)
{
    uint instanceFlags = 0u;
    if ((primitiveFlags & VIVIDPRIMITIVEFLAGS_DISABLED) != 0u)
        instanceFlags |= (uint) VIVIDINSTANCEFLAGS_DISABLED;
    if ((primitiveFlags & VIVIDPRIMITIVEFLAGS_FLIP_WINDING_ORDER) != 0u)
        instanceFlags |= (uint) VIVIDINSTANCEFLAGS_FLIP_WINDING_ORDER;
    if ((primitiveFlags & VIVIDPRIMITIVEFLAGS_TWO_SIDED_SHADOWS) != 0u)
        instanceFlags |= (uint) VIVIDINSTANCEFLAGS_TWO_SIDED_SHADOWS;
    return instanceFlags;
}

VividInstanceData PullPrimitiveSceneInstanceData(const uint drawSectionIndex)
{
    VividInstanceData result = (VividInstanceData) 0;
    result.Flags = VIVIDINSTANCEFLAGS_DISABLED;
    if (drawSectionIndex >= _VividPrimitiveDrawSectionCount)
        return result;

    const VividPrimitiveDrawSectionData section = _VividPrimitiveDrawSectionData[drawSectionIndex];
    if ((section.Flags & VIVIDPRIMITIVEDRAWSECTIONFLAGS_VALID) == 0u
        || section.PrimitiveIndex >= _VividPrimitiveCount
        || section.GeometryIndex >= _VividPrimitiveGeometryCount
        || section.MaterialIndex >= _VividPrimitiveMaterialCount)
    {
        return result;
    }

    const VividPrimitiveData primitive = _VividPrimitiveData[section.PrimitiveIndex];
    const VividPrimitiveGeometryData geometry = _VividPrimitiveGeometryData[section.GeometryIndex];
    const VividPrimitiveMaterialData material = _VividPrimitiveMaterialData[section.MaterialIndex];
    if (primitive.Generation != section.PrimitiveGeneration
        || geometry.Generation != section.GeometryGeneration
        || material.Generation != section.MaterialGeneration
        || (primitive.Flags & VIVIDPRIMITIVEFLAGS_VALID) == 0u
        || material.LegacyMaterialIndex == 0xffffffffu
        || geometry.LegacyTopMeshLODStartIndex == 0xffffffffu)
    {
        return result;
    }

    const VividPrimitiveTransformData transformData = _VividPrimitiveTransformData[primitive.TransformIndex];
    const float wpoDisableDist = VividUnpackSectionWpoDisableDistance(section.Flags);
    const float effectiveWpoPadWS = VividResolveEffectiveWpoPaddingWS(
        section.LocalBoundsMax.w,
        wpoDisableDist,
        transformData.ObjectToWorldMatrix,
        section.LocalBoundsMin.xyz,
        section.LocalBoundsMax.xyz);
    result.ObjectToWorldMatrix = transformData.ObjectToWorldMatrix;
    result.WorldToObjectMatrix = transformData.WorldToObjectMatrix;
    result.AABBMin = float4(section.LocalBoundsMin.xyz, wpoDisableDist);
    result.AABBMax = float4(section.LocalBoundsMax.xyz, effectiveWpoPadWS);
    result.TopMeshLODStartIndex = geometry.LegacyTopMeshLODStartIndex;
    result.TotalMeshLODCount = geometry.LegacyTotalMeshLODCount;
    result.MaterialIndex = material.LegacyMaterialIndex;
    result.MeshLODLevelCount = geometry.LegacyMeshLODLevelCount;
    result.LODErrorScale = section.LocalBoundsMin.w;
    result.PassMask = (int) primitive.PassMask;
    result.Flags = (int) ExtractPrimitiveInstanceFlags(primitive.Flags);
    result.ShaderUserValue = primitive.ShaderUserValue;
    return result;
}

VividInstanceData PullInstanceData(const uint instanceIndex)
{
    if (_VividPrimitiveSceneDirectEnabled != 0u)
        return PullPrimitiveSceneInstanceData(instanceIndex);

    return _InstanceData[instanceIndex];
}

// Phase 3 SoA hot-path pull helpers: read only the tables and fields required by each GPU stage
// while preserving full fallback compatibility with legacy _InstanceData.

uint PullInstanceMaterialIndex(const uint instanceIndex)
{
    if (_VividPrimitiveSceneDirectEnabled != 0u)
    {
        if (instanceIndex >= _VividPrimitiveDrawSectionCount)
            return 0xffffffffu;

        const VividPrimitiveDrawSectionData section = _VividPrimitiveDrawSectionData[instanceIndex];
        if ((section.Flags & VIVIDPRIMITIVEDRAWSECTIONFLAGS_VALID) == 0u
            || section.MaterialIndex >= _VividPrimitiveMaterialCount)
        {
            return 0xffffffffu;
        }

        const VividPrimitiveMaterialData material = _VividPrimitiveMaterialData[section.MaterialIndex];
        return material.Generation == section.MaterialGeneration
            ? material.LegacyMaterialIndex
            : 0xffffffffu;
    }

    return _InstanceData[instanceIndex].MaterialIndex;
}

struct VividInstanceCullHeader
{
    float4x4 ObjectToWorldMatrix;
    float3 AABBMinOS;
    float LODErrorScale;
    float3 AABBMaxOS;
    float WpoPaddingWS;
    uint GeometryIndex;
    uint GeometryGeneration;
    uint MaterialIndex;
    uint MaterialGeneration;
};

struct VividInstanceLODTraversalData
{
    float4x4 ObjectToWorldMatrix;
    float LODErrorScale;
    float WpoPaddingWS;
    uint TopMeshLODStartIndex;
    uint TotalMeshLODCount;
    uint MeshLODLevelCount;
};

bool TryPullInstanceCullHeader(
    const uint instanceIndex,
    const uint requiredPassMask,
    out VividInstanceCullHeader header)
{
    header = (VividInstanceCullHeader) 0;
    if (_VividPrimitiveSceneDirectEnabled != 0u)
    {
        if (instanceIndex >= _VividPrimitiveDrawSectionCount)
            return false;

        const VividPrimitiveDrawSectionData section = _VividPrimitiveDrawSectionData[instanceIndex];
        if ((section.Flags & VIVIDPRIMITIVEDRAWSECTIONFLAGS_VALID) == 0u
            || section.PrimitiveIndex >= _VividPrimitiveCount
            || section.GeometryIndex >= _VividPrimitiveGeometryCount
            || section.MaterialIndex >= _VividPrimitiveMaterialCount)
        {
            return false;
        }

        const VividPrimitiveData primitive = _VividPrimitiveData[section.PrimitiveIndex];
        if (primitive.Generation != section.PrimitiveGeneration
            || (primitive.Flags & VIVIDPRIMITIVEFLAGS_VALID) == 0u
            || (primitive.Flags & VIVIDPRIMITIVEFLAGS_DISABLED) != 0u
            || (primitive.PassMask & requiredPassMask) == 0u)
        {
            return false;
        }

        header.ObjectToWorldMatrix = _VividPrimitiveTransformData[primitive.TransformIndex].ObjectToWorldMatrix;
        header.AABBMinOS = section.LocalBoundsMin.xyz;
        header.LODErrorScale = section.LocalBoundsMin.w;
        header.AABBMaxOS = section.LocalBoundsMax.xyz;
        header.WpoPaddingWS = VividResolveEffectiveWpoPaddingWS(
            section.LocalBoundsMax.w,
            VividUnpackSectionWpoDisableDistance(section.Flags),
            header.ObjectToWorldMatrix,
            section.LocalBoundsMin.xyz,
            section.LocalBoundsMax.xyz);
        header.GeometryIndex = section.GeometryIndex;
        header.GeometryGeneration = section.GeometryGeneration;
        header.MaterialIndex = section.MaterialIndex;
        header.MaterialGeneration = section.MaterialGeneration;
        return true;
    }

    const VividInstanceData instanceData = _InstanceData[instanceIndex];
    if ((instanceData.Flags & VIVIDINSTANCEFLAGS_DISABLED) != 0u
        || ((uint) instanceData.PassMask & requiredPassMask) == 0u)
    {
        return false;
    }

    header.ObjectToWorldMatrix = instanceData.ObjectToWorldMatrix;
    header.AABBMinOS = instanceData.AABBMin.xyz;
    header.LODErrorScale = instanceData.LODErrorScale;
    header.AABBMaxOS = instanceData.AABBMax.xyz;
    header.WpoPaddingWS = VividResolveEffectiveWpoPaddingWS(
        instanceData.AABBMax.w,
        instanceData.AABBMin.w,
        instanceData.ObjectToWorldMatrix,
        instanceData.AABBMin.xyz,
        instanceData.AABBMax.xyz);
    header.GeometryIndex = instanceData.TopMeshLODStartIndex;
    header.GeometryGeneration = instanceData.TotalMeshLODCount;
    header.MaterialIndex = instanceData.MeshLODLevelCount;
    header.MaterialGeneration = 0u;
    return true;
}

bool TryPullInstanceLODTraversalFromCullHeader(
    const VividInstanceCullHeader header,
    out VividInstanceLODTraversalData lodData)
{
    lodData = (VividInstanceLODTraversalData) 0;
    lodData.ObjectToWorldMatrix = header.ObjectToWorldMatrix;
    lodData.LODErrorScale = header.LODErrorScale;
    lodData.WpoPaddingWS = header.WpoPaddingWS;

    if (_VividPrimitiveSceneDirectEnabled != 0u)
    {
        const VividPrimitiveGeometryData geometry = _VividPrimitiveGeometryData[header.GeometryIndex];
        const VividPrimitiveMaterialData material = _VividPrimitiveMaterialData[header.MaterialIndex];
        if (geometry.Generation != header.GeometryGeneration
            || material.Generation != header.MaterialGeneration
            || material.LegacyMaterialIndex == 0xffffffffu
            || geometry.LegacyTopMeshLODStartIndex == 0xffffffffu
            || geometry.LegacyTotalMeshLODCount == 0u)
        {
            return false;
        }

        lodData.TopMeshLODStartIndex = geometry.LegacyTopMeshLODStartIndex;
        lodData.TotalMeshLODCount = geometry.LegacyTotalMeshLODCount;
        lodData.MeshLODLevelCount = geometry.LegacyMeshLODLevelCount;
        return true;
    }

    if (header.GeometryGeneration == 0u)
        return false;

    lodData.TopMeshLODStartIndex = header.GeometryIndex;
    lodData.TotalMeshLODCount = header.GeometryGeneration;
    lodData.MeshLODLevelCount = header.MaterialIndex;
    return true;
}

bool TryPullInstanceLODTraversalData(
    const uint instanceIndex,
    out VividInstanceLODTraversalData lodData)
{
    lodData = (VividInstanceLODTraversalData) 0;
    if (_VividPrimitiveSceneDirectEnabled != 0u)
    {
        if (instanceIndex >= _VividPrimitiveDrawSectionCount)
            return false;

        const VividPrimitiveDrawSectionData section = _VividPrimitiveDrawSectionData[instanceIndex];
        if ((section.Flags & VIVIDPRIMITIVEDRAWSECTIONFLAGS_VALID) == 0u
            || section.PrimitiveIndex >= _VividPrimitiveCount
            || section.GeometryIndex >= _VividPrimitiveGeometryCount)
        {
            return false;
        }

        const VividPrimitiveData primitive = _VividPrimitiveData[section.PrimitiveIndex];
        const VividPrimitiveGeometryData geometry = _VividPrimitiveGeometryData[section.GeometryIndex];
        if (primitive.Generation != section.PrimitiveGeneration
            || geometry.Generation != section.GeometryGeneration
            || (primitive.Flags & VIVIDPRIMITIVEFLAGS_VALID) == 0u
            || geometry.LegacyTopMeshLODStartIndex == 0xffffffffu
            || geometry.LegacyTotalMeshLODCount == 0u)
        {
            return false;
        }

        lodData.ObjectToWorldMatrix = _VividPrimitiveTransformData[primitive.TransformIndex].ObjectToWorldMatrix;
        lodData.LODErrorScale = section.LocalBoundsMin.w;
        lodData.WpoPaddingWS = VividResolveEffectiveWpoPaddingWS(
            section.LocalBoundsMax.w,
            VividUnpackSectionWpoDisableDistance(section.Flags),
            lodData.ObjectToWorldMatrix,
            section.LocalBoundsMin.xyz,
            section.LocalBoundsMax.xyz);
        lodData.TopMeshLODStartIndex = geometry.LegacyTopMeshLODStartIndex;
        lodData.TotalMeshLODCount = geometry.LegacyTotalMeshLODCount;
        lodData.MeshLODLevelCount = geometry.LegacyMeshLODLevelCount;
        return true;
    }

    const VividInstanceData instanceData = _InstanceData[instanceIndex];
    if (instanceData.TotalMeshLODCount == 0u)
        return false;

    lodData.ObjectToWorldMatrix = instanceData.ObjectToWorldMatrix;
    lodData.LODErrorScale = instanceData.LODErrorScale;
    lodData.WpoPaddingWS = VividResolveEffectiveWpoPaddingWS(
        instanceData.AABBMax.w,
        instanceData.AABBMin.w,
        instanceData.ObjectToWorldMatrix,
        instanceData.AABBMin.xyz,
        instanceData.AABBMax.xyz);
    lodData.TopMeshLODStartIndex = instanceData.TopMeshLODStartIndex;
    lodData.TotalMeshLODCount = instanceData.TotalMeshLODCount;
    lodData.MeshLODLevelCount = instanceData.MeshLODLevelCount;
    return true;
}

struct VividInstanceLODBuildData
{
    float4x4 ObjectToWorldMatrix;
    float LODErrorScale;
    float WpoPaddingWS;
    uint TopMeshLODStartIndex;
    uint MeshLODLevelCount;
    uint BaseRendererListID;
    uint InstanceFlags;
    uint LegacyMaterialIndex;
};

VividInstanceLODBuildData PullInstanceLODBuildData(const uint instanceIndex)
{
    VividInstanceLODBuildData result = (VividInstanceLODBuildData) 0;
    result.LegacyMaterialIndex = 0xffffffffu;
    if (_VividPrimitiveSceneDirectEnabled != 0u)
    {
        if (instanceIndex >= _VividPrimitiveDrawSectionCount)
            return result;

        const VividPrimitiveDrawSectionData section = _VividPrimitiveDrawSectionData[instanceIndex];
        if ((section.Flags & VIVIDPRIMITIVEDRAWSECTIONFLAGS_VALID) == 0u
            || section.PrimitiveIndex >= _VividPrimitiveCount
            || section.GeometryIndex >= _VividPrimitiveGeometryCount
            || section.MaterialIndex >= _VividPrimitiveMaterialCount)
        {
            return result;
        }

        const VividPrimitiveData primitive = _VividPrimitiveData[section.PrimitiveIndex];
        const VividPrimitiveGeometryData geometry = _VividPrimitiveGeometryData[section.GeometryIndex];
        const VividPrimitiveMaterialData material = _VividPrimitiveMaterialData[section.MaterialIndex];
        if (primitive.Generation != section.PrimitiveGeneration
            || geometry.Generation != section.GeometryGeneration
            || material.Generation != section.MaterialGeneration
            || (primitive.Flags & VIVIDPRIMITIVEFLAGS_VALID) == 0u
            || material.LegacyMaterialIndex == 0xffffffffu
            || geometry.LegacyTopMeshLODStartIndex == 0xffffffffu)
        {
            return result;
        }

        result.ObjectToWorldMatrix = _VividPrimitiveTransformData[primitive.TransformIndex].ObjectToWorldMatrix;
        result.LODErrorScale = section.LocalBoundsMin.w;
        result.WpoPaddingWS = VividResolveEffectiveWpoPaddingWS(
            section.LocalBoundsMax.w,
            VividUnpackSectionWpoDisableDistance(section.Flags),
            result.ObjectToWorldMatrix,
            section.LocalBoundsMin.xyz,
            section.LocalBoundsMax.xyz);
        result.TopMeshLODStartIndex = geometry.LegacyTopMeshLODStartIndex;
        result.MeshLODLevelCount = geometry.LegacyMeshLODLevelCount;
        result.BaseRendererListID = (uint) material.RendererListID;
        result.InstanceFlags = ExtractPrimitiveInstanceFlags(primitive.Flags);
        result.LegacyMaterialIndex = material.LegacyMaterialIndex;
        return result;
    }

    const VividInstanceData instanceData = _InstanceData[instanceIndex];
    const VividMaterialData materialData = _MaterialData[instanceData.MaterialIndex];
    result.ObjectToWorldMatrix = instanceData.ObjectToWorldMatrix;
    result.LODErrorScale = instanceData.LODErrorScale;
    result.WpoPaddingWS = VividResolveEffectiveWpoPaddingWS(
        instanceData.AABBMax.w,
        instanceData.AABBMin.w,
        instanceData.ObjectToWorldMatrix,
        instanceData.AABBMin.xyz,
        instanceData.AABBMax.xyz);
    result.TopMeshLODStartIndex = instanceData.TopMeshLODStartIndex;
    result.MeshLODLevelCount = instanceData.MeshLODLevelCount;
    result.BaseRendererListID = (uint) materialData.RendererListID;
    result.InstanceFlags = (uint) instanceData.Flags;
    result.LegacyMaterialIndex = instanceData.MaterialIndex;
    return result;
}

struct VividInstanceMeshletCullData
{
    float4x4 ObjectToWorldMatrix;
    float WpoPaddingWS;
    uint BaseRendererListID;
    uint InstanceFlags;
    uint TransformIndex;
    uint LegacyMaterialIndex;
};

VividInstanceMeshletCullData PullInstanceMeshletCullData(const uint instanceIndex)
{
    VividInstanceMeshletCullData result = (VividInstanceMeshletCullData) 0;
    result.LegacyMaterialIndex = 0xffffffffu;
    if (_VividPrimitiveSceneDirectEnabled != 0u)
    {
        if (instanceIndex >= _VividPrimitiveDrawSectionCount)
            return result;

        const VividPrimitiveDrawSectionData section = _VividPrimitiveDrawSectionData[instanceIndex];
        if ((section.Flags & VIVIDPRIMITIVEDRAWSECTIONFLAGS_VALID) == 0u
            || section.PrimitiveIndex >= _VividPrimitiveCount
            || section.MaterialIndex >= _VividPrimitiveMaterialCount)
        {
            return result;
        }

        const VividPrimitiveData primitive = _VividPrimitiveData[section.PrimitiveIndex];
        const VividPrimitiveMaterialData material = _VividPrimitiveMaterialData[section.MaterialIndex];
        if (primitive.Generation != section.PrimitiveGeneration
            || material.Generation != section.MaterialGeneration
            || (primitive.Flags & VIVIDPRIMITIVEFLAGS_VALID) == 0u
            || material.LegacyMaterialIndex == 0xffffffffu)
        {
            return result;
        }

        result.ObjectToWorldMatrix = _VividPrimitiveTransformData[primitive.TransformIndex].ObjectToWorldMatrix;
        result.WpoPaddingWS = VividResolveEffectiveWpoPaddingWS(
            section.LocalBoundsMax.w,
            VividUnpackSectionWpoDisableDistance(section.Flags),
            result.ObjectToWorldMatrix,
            section.LocalBoundsMin.xyz,
            section.LocalBoundsMax.xyz);
        result.BaseRendererListID = (uint) material.RendererListID;
        result.InstanceFlags = ExtractPrimitiveInstanceFlags(primitive.Flags);
        result.TransformIndex = primitive.TransformIndex;
        result.LegacyMaterialIndex = material.LegacyMaterialIndex;
        return result;
    }

    const VividInstanceData instanceData = _InstanceData[instanceIndex];
    const VividMaterialData materialData = _MaterialData[instanceData.MaterialIndex];
    result.ObjectToWorldMatrix = instanceData.ObjectToWorldMatrix;
    result.WpoPaddingWS = VividResolveEffectiveWpoPaddingWS(
        instanceData.AABBMax.w,
        instanceData.AABBMin.w,
        instanceData.ObjectToWorldMatrix,
        instanceData.AABBMin.xyz,
        instanceData.AABBMax.xyz);
    result.BaseRendererListID = (uint) materialData.RendererListID;
    result.InstanceFlags = (uint) instanceData.Flags;
    result.TransformIndex = instanceIndex;
    result.LegacyMaterialIndex = instanceData.MaterialIndex;
    return result;
}

float4x4 PullInstanceWorldToObjectMatrix(const uint instanceIndex, const uint transformIndex)
{
    if (_VividPrimitiveSceneDirectEnabled != 0u)
        return _VividPrimitiveTransformData[transformIndex].WorldToObjectMatrix;

    return _InstanceData[instanceIndex].WorldToObjectMatrix;
}

bool TryPullInstanceBoundsTransform(
    const uint instanceIndex,
    out float4x4 objectToWorldMatrix,
    out float wpoPaddingWS)
{
    objectToWorldMatrix = (float4x4) 0;
    wpoPaddingWS = 0.0f;
    if (_VividPrimitiveSceneDirectEnabled != 0u)
    {
        if (instanceIndex >= _VividPrimitiveDrawSectionCount)
            return false;

        const VividPrimitiveDrawSectionData section = _VividPrimitiveDrawSectionData[instanceIndex];
        if ((section.Flags & VIVIDPRIMITIVEDRAWSECTIONFLAGS_VALID) == 0u
            || section.PrimitiveIndex >= _VividPrimitiveCount)
        {
            return false;
        }

        const VividPrimitiveData primitive = _VividPrimitiveData[section.PrimitiveIndex];
        if (primitive.Generation != section.PrimitiveGeneration
            || (primitive.Flags & VIVIDPRIMITIVEFLAGS_VALID) == 0u)
        {
            return false;
        }

        objectToWorldMatrix = _VividPrimitiveTransformData[primitive.TransformIndex].ObjectToWorldMatrix;
        wpoPaddingWS = VividResolveEffectiveWpoPaddingWS(
            section.LocalBoundsMax.w,
            VividUnpackSectionWpoDisableDistance(section.Flags),
            objectToWorldMatrix,
            section.LocalBoundsMin.xyz,
            section.LocalBoundsMax.xyz);
        return true;
    }

    const VividInstanceData instanceData = _InstanceData[instanceIndex];
    objectToWorldMatrix = instanceData.ObjectToWorldMatrix;
    wpoPaddingWS = VividResolveEffectiveWpoPaddingWS(
        instanceData.AABBMax.w,
        instanceData.AABBMin.w,
        objectToWorldMatrix,
        instanceData.AABBMin.xyz,
        instanceData.AABBMax.xyz);
    return true;
}

bool TryPullInstanceShadowRasterData(
    const uint instanceIndex,
    out float4x4 objectToWorldMatrix,
    out uint materialIndex,
    out float effectiveWpoPadWS)
{
    objectToWorldMatrix = (float4x4) 0;
    materialIndex = 0xffffffffu;
    effectiveWpoPadWS = 0.0f;
    if (_VividPrimitiveSceneDirectEnabled != 0u)
    {
        if (instanceIndex >= _VividPrimitiveDrawSectionCount)
            return false;

        const VividPrimitiveDrawSectionData section = _VividPrimitiveDrawSectionData[instanceIndex];
        if ((section.Flags & VIVIDPRIMITIVEDRAWSECTIONFLAGS_VALID) == 0u
            || section.PrimitiveIndex >= _VividPrimitiveCount
            || section.MaterialIndex >= _VividPrimitiveMaterialCount)
        {
            return false;
        }

        const VividPrimitiveData primitive = _VividPrimitiveData[section.PrimitiveIndex];
        const VividPrimitiveMaterialData material = _VividPrimitiveMaterialData[section.MaterialIndex];
        if (primitive.Generation != section.PrimitiveGeneration
            || material.Generation != section.MaterialGeneration
            || (primitive.Flags & VIVIDPRIMITIVEFLAGS_VALID) == 0u
            || material.LegacyMaterialIndex == 0xffffffffu)
        {
            return false;
        }

        objectToWorldMatrix = _VividPrimitiveTransformData[primitive.TransformIndex].ObjectToWorldMatrix;
        materialIndex = material.LegacyMaterialIndex;
        effectiveWpoPadWS = VividResolveEffectiveWpoPaddingWS(
            section.LocalBoundsMax.w,
            VividUnpackSectionWpoDisableDistance(section.Flags),
            objectToWorldMatrix,
            section.LocalBoundsMin.xyz,
            section.LocalBoundsMax.xyz);
        return true;
    }

    const VividInstanceData instanceData = _InstanceData[instanceIndex];
    objectToWorldMatrix = instanceData.ObjectToWorldMatrix;
    materialIndex = instanceData.MaterialIndex;
    effectiveWpoPadWS = VividResolveEffectiveWpoPaddingWS(
        instanceData.AABBMax.w,
        instanceData.AABBMin.w,
        objectToWorldMatrix,
        instanceData.AABBMin.xyz,
        instanceData.AABBMax.xyz);
    return true;
}

bool TryPullInstanceShadowRasterData(
    const uint instanceIndex,
    out float4x4 objectToWorldMatrix,
    out uint materialIndex)
{
    float unusedWpoPadWS;
    return TryPullInstanceShadowRasterData(
        instanceIndex,
        objectToWorldMatrix,
        materialIndex,
        unusedWpoPadWS);
}

bool TryPullInstanceMainRasterData(
    const uint instanceIndex,
    out float4x4 objectToWorldMatrix,
    out float4x4 worldToObjectMatrix,
    out uint materialIndex,
    out float effectiveWpoPadWS)
{
    objectToWorldMatrix = (float4x4) 0;
    worldToObjectMatrix = (float4x4) 0;
    materialIndex = 0xffffffffu;
    effectiveWpoPadWS = 0.0f;
    if (_VividPrimitiveSceneDirectEnabled != 0u)
    {
        if (instanceIndex >= _VividPrimitiveDrawSectionCount)
            return false;

        const VividPrimitiveDrawSectionData section = _VividPrimitiveDrawSectionData[instanceIndex];
        if ((section.Flags & VIVIDPRIMITIVEDRAWSECTIONFLAGS_VALID) == 0u
            || section.PrimitiveIndex >= _VividPrimitiveCount
            || section.MaterialIndex >= _VividPrimitiveMaterialCount)
        {
            return false;
        }

        const VividPrimitiveData primitive = _VividPrimitiveData[section.PrimitiveIndex];
        const VividPrimitiveMaterialData material = _VividPrimitiveMaterialData[section.MaterialIndex];
        if (primitive.Generation != section.PrimitiveGeneration
            || material.Generation != section.MaterialGeneration
            || (primitive.Flags & VIVIDPRIMITIVEFLAGS_VALID) == 0u
            || material.LegacyMaterialIndex == 0xffffffffu)
        {
            return false;
        }

        const VividPrimitiveTransformData transformData = _VividPrimitiveTransformData[primitive.TransformIndex];
        objectToWorldMatrix = transformData.ObjectToWorldMatrix;
        worldToObjectMatrix = transformData.WorldToObjectMatrix;
        materialIndex = material.LegacyMaterialIndex;
        effectiveWpoPadWS = VividResolveEffectiveWpoPaddingWS(
            section.LocalBoundsMax.w,
            VividUnpackSectionWpoDisableDistance(section.Flags),
            objectToWorldMatrix,
            section.LocalBoundsMin.xyz,
            section.LocalBoundsMax.xyz);
        return true;
    }

    const VividInstanceData instanceData = _InstanceData[instanceIndex];
    objectToWorldMatrix = instanceData.ObjectToWorldMatrix;
    worldToObjectMatrix = instanceData.WorldToObjectMatrix;
    materialIndex = instanceData.MaterialIndex;
    effectiveWpoPadWS = VividResolveEffectiveWpoPaddingWS(
        instanceData.AABBMax.w,
        instanceData.AABBMin.w,
        objectToWorldMatrix,
        instanceData.AABBMin.xyz,
        instanceData.AABBMax.xyz);
    return true;
}

bool TryPullInstanceMainRasterData(
    const uint instanceIndex,
    out float4x4 objectToWorldMatrix,
    out float4x4 worldToObjectMatrix,
    out uint materialIndex)
{
    float unusedWpoPadWS;
    return TryPullInstanceMainRasterData(
        instanceIndex,
        objectToWorldMatrix,
        worldToObjectMatrix,
        materialIndex,
        unusedWpoPadWS);
}

struct VividInstanceResolveData
{
    float4x4 ObjectToWorldMatrix;
    float4x4 WorldToObjectMatrix;
    uint BaseRendererListID;
    uint InstanceFlags;
};

bool TryPullInstanceResolveData(
    const uint instanceIndex,
    out VividInstanceResolveData data)
{
    data = (VividInstanceResolveData) 0;
    if (_VividPrimitiveSceneDirectEnabled != 0u)
    {
        if (instanceIndex >= _VividPrimitiveDrawSectionCount)
            return false;

        const VividPrimitiveDrawSectionData section = _VividPrimitiveDrawSectionData[instanceIndex];
        if ((section.Flags & VIVIDPRIMITIVEDRAWSECTIONFLAGS_VALID) == 0u
            || section.PrimitiveIndex >= _VividPrimitiveCount
            || section.MaterialIndex >= _VividPrimitiveMaterialCount)
        {
            return false;
        }

        const VividPrimitiveData primitive = _VividPrimitiveData[section.PrimitiveIndex];
        const VividPrimitiveMaterialData material = _VividPrimitiveMaterialData[section.MaterialIndex];
        if (primitive.Generation != section.PrimitiveGeneration
            || material.Generation != section.MaterialGeneration
            || (primitive.Flags & VIVIDPRIMITIVEFLAGS_VALID) == 0u
            || material.LegacyMaterialIndex == 0xffffffffu)
        {
            return false;
        }

        const VividPrimitiveTransformData transformData = _VividPrimitiveTransformData[primitive.TransformIndex];
        data.ObjectToWorldMatrix = transformData.ObjectToWorldMatrix;
        data.WorldToObjectMatrix = transformData.WorldToObjectMatrix;
        data.BaseRendererListID = (uint) material.RendererListID;
        data.InstanceFlags = ExtractPrimitiveInstanceFlags(primitive.Flags);
        return true;
    }

    const VividInstanceData instanceData = _InstanceData[instanceIndex];
    const VividMaterialData materialData = _MaterialData[instanceData.MaterialIndex];
    data.ObjectToWorldMatrix = instanceData.ObjectToWorldMatrix;
    data.WorldToObjectMatrix = instanceData.WorldToObjectMatrix;
    data.BaseRendererListID = (uint) materialData.RendererListID;
    data.InstanceFlags = (uint) instanceData.Flags;
    return true;
}

bool TryPullInstanceResolveDataWithMaterial(
    const uint instanceIndex,
    out VividInstanceResolveData data,
    out uint materialIndex)
{
    data = (VividInstanceResolveData) 0;
    materialIndex = 0xffffffffu;
    if (_VividPrimitiveSceneDirectEnabled != 0u)
    {
        if (instanceIndex >= _VividPrimitiveDrawSectionCount)
            return false;

        const VividPrimitiveDrawSectionData section = _VividPrimitiveDrawSectionData[instanceIndex];
        if ((section.Flags & VIVIDPRIMITIVEDRAWSECTIONFLAGS_VALID) == 0u
            || section.PrimitiveIndex >= _VividPrimitiveCount
            || section.MaterialIndex >= _VividPrimitiveMaterialCount)
        {
            return false;
        }

        const VividPrimitiveData primitive = _VividPrimitiveData[section.PrimitiveIndex];
        const VividPrimitiveMaterialData material = _VividPrimitiveMaterialData[section.MaterialIndex];
        if (primitive.Generation != section.PrimitiveGeneration
            || material.Generation != section.MaterialGeneration
            || (primitive.Flags & VIVIDPRIMITIVEFLAGS_VALID) == 0u
            || material.LegacyMaterialIndex == 0xffffffffu)
        {
            return false;
        }

        const VividPrimitiveTransformData transformData = _VividPrimitiveTransformData[primitive.TransformIndex];
        data.ObjectToWorldMatrix = transformData.ObjectToWorldMatrix;
        data.WorldToObjectMatrix = transformData.WorldToObjectMatrix;
        data.BaseRendererListID = (uint) material.RendererListID;
        data.InstanceFlags = ExtractPrimitiveInstanceFlags(primitive.Flags);
        materialIndex = material.LegacyMaterialIndex;
        return true;
    }

    const VividInstanceData instanceData = _InstanceData[instanceIndex];
    materialIndex = instanceData.MaterialIndex;
    const VividMaterialData materialData = _MaterialData[materialIndex];
    data.ObjectToWorldMatrix = instanceData.ObjectToWorldMatrix;
    data.WorldToObjectMatrix = instanceData.WorldToObjectMatrix;
    data.BaseRendererListID = (uint) materialData.RendererListID;
    data.InstanceFlags = (uint) instanceData.Flags;
    return true;
}

VividMaterialData PullMaterialData(const uint materialIndex)
{
    return _MaterialData[materialIndex];
}

VividDualSlabMaterialData PullDualSlabMaterialData(const uint materialIndex)
{
    return _DualSlabMaterialData[materialIndex];
}

uint VividLoadMaterialParameterWord(
    const uint parameterAddress,
    const uint wordOffset)
{
    const uint4 lane = _MaterialParameterData[
        parameterAddress + (wordOffset >> 2u)];
    return lane[wordOffset & 3u];
}

bool VividLoadMaterialBool(
    const uint parameterAddress,
    const uint wordOffset)
{
    return VividLoadMaterialParameterWord(parameterAddress, wordOffset) != 0u;
}

float VividLoadMaterialFloat(
    const uint parameterAddress,
    const uint wordOffset)
{
    return asfloat(VividLoadMaterialParameterWord(parameterAddress, wordOffset));
}

float2 VividLoadMaterialFloat2(
    const uint parameterAddress,
    const uint wordOffset)
{
    return asfloat(uint2(
        VividLoadMaterialParameterWord(parameterAddress, wordOffset),
        VividLoadMaterialParameterWord(parameterAddress, wordOffset + 1u)));
}

float3 VividLoadMaterialFloat3(
    const uint parameterAddress,
    const uint wordOffset)
{
    return asfloat(uint3(
        VividLoadMaterialParameterWord(parameterAddress, wordOffset),
        VividLoadMaterialParameterWord(parameterAddress, wordOffset + 1u),
        VividLoadMaterialParameterWord(parameterAddress, wordOffset + 2u)));
}

float4 VividLoadMaterialFloat4(
    const uint parameterAddress,
    const uint wordOffset)
{
    if ((wordOffset & 3u) == 0u)
    {
        return asfloat(_MaterialParameterData[parameterAddress + (wordOffset >> 2u)]);
    }

    const uint baseLane = parameterAddress + (wordOffset >> 2u);
    const uint4 lane0 = _MaterialParameterData[baseLane];
    const uint4 lane1 = _MaterialParameterData[baseLane + 1u];
    const uint r = wordOffset & 3u;
    if (r == 1u)
        return asfloat(uint4(lane0.y, lane0.z, lane0.w, lane1.x));
    if (r == 2u)
        return asfloat(uint4(lane0.z, lane0.w, lane1.x, lane1.y));
    return asfloat(uint4(lane0.w, lane1.x, lane1.y, lane1.z));
}

VividMaterialResourceData PullMaterialResourceData(const uint resourceIndex)
{
    return _MaterialResourceData[resourceIndex];
}

VividSlabMaterialData VividCreateSlabMaterialData(
    const VividMaterialResourceData resourceData)
{
    VividSlabMaterialData slabData = (VividSlabMaterialData) 0;
    slabData.TextureTilingOffset = resourceData.TextureTilingOffset;
    slabData.MetallicSmoothnessRemap =
        resourceData.MetallicSmoothnessRemap;
    slabData.AmbientOcclusionRemap = resourceData.AmbientOcclusionRemap;
    slabData.NormalsStrength = resourceData.NormalsStrength;
    slabData.MaskMode = resourceData.MaskMode;
    return slabData;
}

VividSlabMaterialData VividCreateSlabMaterialData(
    const VividMaterialData materialData)
{
    VividSlabMaterialData slabData;
    slabData.AlbedoColor = materialData.AlbedoColor;
    slabData.TextureTilingOffset = materialData.TextureTilingOffset;
    slabData.MetallicSmoothnessRemap = materialData.MetallicSmoothnessRemap;
    slabData.AmbientOcclusionRemap = materialData.AmbientOcclusionRemap;
    slabData.NormalsStrength = materialData.NormalsStrength;
    slabData.Roughness = materialData.Roughness;
    slabData.Metallic = materialData.Metallic;
    slabData.MaskMode = materialData.Padding0;
    return slabData;
}

VividSlabMaterialData VividGetBaseSlabMaterialData(
    const VividDualSlabMaterialData materialData)
{
    VividSlabMaterialData slabData;
    slabData.AlbedoColor = materialData.BaseAlbedoColor;
    slabData.TextureTilingOffset = materialData.BaseTextureTilingOffset;
    slabData.MetallicSmoothnessRemap = materialData.BaseMetallicSmoothnessRemap;
    slabData.AmbientOcclusionRemap = materialData.BaseAmbientOcclusionRemap;
    slabData.NormalsStrength = materialData.BaseNormalsStrength;
    slabData.Roughness = materialData.BaseRoughness;
    slabData.Metallic = materialData.BaseMetallic;
    slabData.MaskMode = materialData.BaseMaskMode;
    return slabData;
}

VividSlabMaterialData VividGetTopSlabMaterialData(
    const VividDualSlabMaterialData materialData)
{
    VividSlabMaterialData slabData;
    slabData.AlbedoColor = materialData.TopAlbedoColor;
    slabData.TextureTilingOffset = materialData.TopTextureTilingOffset;
    slabData.MetallicSmoothnessRemap = materialData.TopMetallicSmoothnessRemap;
    slabData.AmbientOcclusionRemap = materialData.TopAmbientOcclusionRemap;
    slabData.NormalsStrength = materialData.TopNormalsStrength;
    slabData.Roughness = materialData.TopRoughness;
    slabData.Metallic = materialData.TopMetallic;
    slabData.MaskMode = materialData.TopMaskMode;
    return slabData;
}

VividMaterialRuntimeHeader PullMaterialRuntimeHeader(const uint materialIndex)
{
    return _MaterialRuntimeHeaders[materialIndex];
}

VividMaterialProgramData PullMaterialProgramData(const uint programIndex)
{
    return _MaterialPrograms[programIndex];
}

uint VividGetMaterialProgramStatus(
    const uint materialIndex,
    out VividMaterialRuntimeHeader runtimeHeader,
    out VividMaterialProgramData programData)
{
    runtimeHeader = (VividMaterialRuntimeHeader) 0;
    runtimeHeader.ProgramID = VIVIDMATERIALPROGRAMID_INVALID;
    programData = (VividMaterialProgramData) 0;
    if (materialIndex >= _MaterialRuntimeHeaderCount)
        return VIVID_MATERIAL_PROGRAM_KNOWN_FAILURE;

    runtimeHeader = PullMaterialRuntimeHeader(materialIndex);
    if (runtimeHeader.ProgramID == VIVIDMATERIALPROGRAMID_INVALID)
        return VIVID_MATERIAL_PROGRAM_LEGACY_FALLBACK;
    if (runtimeHeader.ProgramID >= _MaterialProgramCount)
        return VIVID_MATERIAL_PROGRAM_KNOWN_FAILURE;

    programData = PullMaterialProgramData(runtimeHeader.ProgramID);
    return VIVID_MATERIAL_PROGRAM_KNOWN;
}

bool VividTryPullMaterialRuntimeHeader(
    const uint materialIndex,
    out VividMaterialRuntimeHeader runtimeHeader)
{
    runtimeHeader = (VividMaterialRuntimeHeader) 0;
    runtimeHeader.ProgramID = VIVIDMATERIALPROGRAMID_INVALID;
    if (materialIndex >= _MaterialRuntimeHeaderCount)
        return false;

    runtimeHeader = PullMaterialRuntimeHeader(materialIndex);
    return runtimeHeader.ProgramID != VIVIDMATERIALPROGRAMID_INVALID
        && runtimeHeader.ProgramID < _MaterialProgramCount;
}

VividSurfaceBindingData PullSurfaceBindingData(const uint surfaceBindingIndex)
{
    return _SurfaceBindingData[surfaceBindingIndex];
}

VividTerrainMaterialData PullTerrainMaterialData(const uint terrainMaterialIndex)
{
    return _TerrainMaterialData[terrainMaterialIndex];
}

VividTerrainLayerGPUData PullTerrainLayerData(const uint terrainLayerIndex)
{
    return _TerrainLayerData[terrainLayerIndex];
}

VividMeshLODGroup PullMeshLODGroup(const uint groupIndex)
{
    const VividMeshLODGroupPacked packed = _MeshLODGroups[groupIndex];
    float2 values;
    if ((packed.RadiusError & 0x80000000u) != 0u)
        values = _MeshLODGroupOverflow[packed.RadiusError & 0x7fffffffu].RadiusError;
    else
        values = float2(f16tof32(packed.RadiusError & 0xffffu), f16tof32(packed.RadiusError >> 16u));
    VividMeshLODGroup group;
    group.Bounds = float4(packed.CenterX, packed.CenterY, packed.CenterZ, values.x);
    group.Error = values.y;
    return group;
}

VividDecodedMeshLODNode PullMeshLODNode(const uint nodeIndex)
{
    const VividMeshLODNodePacked node = _MeshLODNodes[nodeIndex];
    const VividMeshLODGroup own = PullMeshLODGroup(node.GroupIndex);
    VividMeshLODGroup parent = (VividMeshLODGroup)0;
    if (node.ParentGroupIndex != 0xffffffffu)
        parent = PullMeshLODGroup(node.ParentGroupIndex);
    return DecodeVividMeshLODNode(node, own, parent);
}

VividDecodedMeshlet PullMeshletData(const uint meshletIndex)
{
    return DecodeVividMeshlet(_Meshlets[meshletIndex]);
}

float LengthSq(const float3 value)
{
    return dot(value, value);
}

float3 TransformPosition(const float4x4 matrixValue, const float3 positionOS)
{
    return mul(matrixValue, float4(positionOS, 1.0f)).xyz;
}

float4 TransformSphere(const float4 sphereOS, const float4x4 objectToWorldMatrix)
{
    const float3 centerWS = TransformPosition(objectToWorldMatrix, sphereOS.xyz);
    const float radiusOS = sphereOS.w;

    const float3 xWS = TransformPosition(objectToWorldMatrix, sphereOS.xyz + float3(radiusOS, 0.0f, 0.0f));
    const float3 yWS = TransformPosition(objectToWorldMatrix, sphereOS.xyz + float3(0.0f, radiusOS, 0.0f));
    const float3 zWS = TransformPosition(objectToWorldMatrix, sphereOS.xyz + float3(0.0f, 0.0f, radiusOS));

    const float radiusWS = max(length(xWS - centerWS), max(length(yWS - centerWS), length(zWS - centerWS)));
    return float4(centerWS, radiusWS);
}

float VividGetInstanceWpoPaddingWS(const VividInstanceData instanceData)
{
    return VividResolveEffectiveWpoPaddingWS(
        instanceData.AABBMax.w,
        instanceData.AABBMin.w,
        instanceData.ObjectToWorldMatrix,
        instanceData.AABBMin.xyz,
        instanceData.AABBMax.xyz);
}

float4 ComputeInstanceBoundingSphereWS(const VividInstanceData instanceData)
{
    const float3 aabbMinOS = instanceData.AABBMin.xyz;
    const float3 aabbMaxOS = instanceData.AABBMax.xyz;
    const float3 centerOS = (aabbMinOS + aabbMaxOS) * 0.5f;
    const float radiusOS = length(aabbMaxOS - centerOS);
    float4 sphereWS = TransformSphere(float4(centerOS, radiusOS), instanceData.ObjectToWorldMatrix);
    sphereWS.w += VividGetInstanceWpoPaddingWS(instanceData);
    return sphereWS;
}

bool FrustumVsSphere(const VividGPUCullingContext cullingContext, const float4 sphereWS)
{
    [unroll]
    for (uint planeIndex = 0; planeIndex < 6; ++planeIndex)
    {
        const float4 plane = cullingContext.FrustumPlanes[planeIndex];
        if (dot(plane.xyz, sphereWS.xyz) + plane.w < -sphereWS.w)
        {
            return false;
        }
    }

    return true;
}

bool DoLightSphereCulling(
    const float4 receiverBoundingSphereLS,
    const float4 casterBoundingSphereWS,
    const float3x3 worldToLightSpaceRotation
)
{
    const float3 casterCenterLS = mul(worldToLightSpaceRotation, casterBoundingSphereWS.xyz);
    const float casterRadius = casterBoundingSphereWS.w;

    const float3 receiverCenterLS = receiverBoundingSphereLS.xyz;
    const float receiverRadius = receiverBoundingSphereLS.w;
    const float3 receiverToCasterLS = casterCenterLS - receiverCenterLS;

    const float intersectionMaxDistance = casterRadius + receiverRadius;
    const float zSqAtSphereIntersection =
        intersectionMaxDistance * intersectionMaxDistance - dot(receiverToCasterLS.xy, receiverToCasterLS.xy);

    UNITY_FLATTEN
    if (zSqAtSphereIntersection < 0.0f)
    {
        return false;
    }

    UNITY_FLATTEN
    if (receiverToCasterLS.z < 0.0f && receiverToCasterLS.z * receiverToCasterLS.z > zSqAtSphereIntersection)
    {
        return false;
    }

    return true;
}

bool LightSphereCulling(const VividGPUCullingContext cullingContext, const float4 casterBoundingSphereWS)
{
    UNITY_BRANCH
    if (cullingContext.CullingSphereLS.w <= 0.0f)
    {
        return true;
    }

    const float3x3 worldToLightSpaceRotation = (float3x3) cullingContext.ViewMatrix;
    return DoLightSphereCulling(cullingContext.CullingSphereLS, casterBoundingSphereWS, worldToLightSpaceRotation);
}

uint ResolveRendererListID(
    const uint baseRendererListID,
    const uint instanceFlags,
    const uint passMask)
{
    uint rendererListID = baseRendererListID;

    if ((passMask & VIVIDINSTANCEPASSMASK_SHADOWS) != 0u &&
        (instanceFlags & VIVIDINSTANCEFLAGS_TWO_SIDED_SHADOWS) != 0u)
    {
        rendererListID &= ~VIVIDRENDERERLISTID_CULL_FRONT;
        rendererListID |= VIVIDRENDERERLISTID_CULL_OFF;
    }
    else if ((instanceFlags & VIVIDINSTANCEFLAGS_FLIP_WINDING_ORDER) != 0u &&
        (rendererListID & VIVIDRENDERERLISTID_CULL_OFF) == 0u)
    {
        if ((rendererListID & VIVIDRENDERERLISTID_CULL_FRONT) != 0u)
        {
            rendererListID &= ~VIVIDRENDERERLISTID_CULL_FRONT;
        }
        else
        {
            rendererListID |= VIVIDRENDERERLISTID_CULL_FRONT;
        }
    }

    return rendererListID;
}

uint GetRendererListID(
    const VividInstanceData instanceData,
    const VividMaterialData materialData,
    const uint passMask)
{
    return ResolveRendererListID(
        (uint) materialData.RendererListID,
        (uint) instanceData.Flags,
        passMask);
}

uint GetRendererListID(const VividInstanceData instanceData, const VividMaterialData materialData)
{
    return GetRendererListID(instanceData, materialData, VIVIDINSTANCEPASSMASK_MAIN);
}

static const uint VIVID_MATERIAL_RASTER_BIN_INDEX_MASK = 0x00FFFFFFu;
static const uint VIVID_MATERIAL_RASTER_BIN_ALLOW_STATIC_OPAQUE_FALLBACK = 0x80000000u;
static const uint VIVID_MATERIAL_RASTER_BIN_ALLOW_STATIC_MASKED_SW_FALLBACK = 0x40000000u;

bool VividMaterialAllowsStaticOpaqueFallback(
    const uint materialIndex,
    const float effectiveWpoPadWS)
{
    return effectiveWpoPadWS <= 0.0f
        && materialIndex < _MaterialRasterBinBaseCount
        && (_MaterialRasterBinBase[materialIndex]
            & VIVID_MATERIAL_RASTER_BIN_ALLOW_STATIC_OPAQUE_FALLBACK) != 0u;
}

bool VividMaterialAllowsStaticMaskedSwFallback(
    const uint materialIndex,
    const float effectiveWpoPadWS)
{
    return effectiveWpoPadWS <= 0.0f
        && materialIndex < _MaterialRasterBinBaseCount
        && (_MaterialRasterBinBase[materialIndex]
            & VIVID_MATERIAL_RASTER_BIN_ALLOW_STATIC_MASKED_SW_FALLBACK) != 0u;
}

uint ResolveMainRasterBin(
    const uint materialIndex,
    const uint resolvedRendererListID,
    const uint rasterBinCount,
    const float effectiveWpoPadWS)
{
    const uint clampedBase = min(resolvedRendererListID, VIVIDRENDERERLISTID_COUNT - 1u);
    if (rasterBinCount <= VIVIDRENDERERLISTID_COUNT
        || materialIndex >= _MaterialRasterBinBaseCount)
    {
        return clampedBase;
    }

    const uint packedBinBase = _MaterialRasterBinBase[materialIndex];
    if (effectiveWpoPadWS <= 0.0f
        && (resolvedRendererListID & VIVIDRENDERERLISTID_ALPHA_TEST) == 0u
        && (packedBinBase & VIVID_MATERIAL_RASTER_BIN_ALLOW_STATIC_OPAQUE_FALLBACK) != 0u)
    {
        return clampedBase;
    }

    const uint binBase = packedBinBase & VIVID_MATERIAL_RASTER_BIN_INDEX_MASK;
    if (binBase < VIVIDRENDERERLISTID_COUNT)
    {
        return clampedBase;
    }

    const uint cullSlot = (resolvedRendererListID & VIVIDRENDERERLISTID_CULL_OFF) != 0u
        ? 2u
        : ((resolvedRendererListID & VIVIDRENDERERLISTID_CULL_FRONT) != 0u ? 1u : 0u);
    const uint binIndex = binBase + cullSlot;
    return binIndex < rasterBinCount ? binIndex : clampedBase;
}

uint ResolveMainRasterBin(
    const uint materialIndex,
    const uint resolvedRendererListID,
    const uint rasterBinCount)
{
    return ResolveMainRasterBin(
        materialIndex,
        resolvedRendererListID,
        rasterBinCount,
        1.0f);
}

float3 GetViewForwardDir(const float4x4 viewMatrix)
{
    // View forward in view space is (0, 0, -1). Rotating it by the inverse rotation of the view
    // matrix (i.e. transpose of the upper 3x3, since rotations are orthogonal) yields the world-
    // space forward. In HLSL `mul(v, M3x3)` is equivalent to `mul(transpose(M3x3), v)`, so
    // multiplying (0,0,-1) on the left by the upper 3x3 gives -row2.xyz.
    return normalize(-float3(viewMatrix._m20, viewMatrix._m21, viewMatrix._m22));
}

bool ShouldSelectMeshLODNode(
    const VividGPULODSelectionContext lodSelectionContext,
    const VividDecodedMeshLODNode meshLODNode,
    const float4x4 objectToWorldMatrix,
    const uint meshLODLevelCount,
    const float lodErrorScale,
    const uint forcedMeshLODNodeDepth,
    const float meshLODErrorThreshold,
    const bool streamingLeaf
)
{
    if (forcedMeshLODNodeDepth != VIVID_INVALID_FORCED_MESH_LOD_NODE_DEPTH)
    {
        const bool isLeaf = streamingLeaf || meshLODNode.LevelIndex == meshLODLevelCount - 1;
        return meshLODNode.LevelIndex == forcedMeshLODNodeDepth ||
               (meshLODNode.LevelIndex < forcedMeshLODNodeDepth && isLeaf);
    }

    const float4x4 localToClip = mul(lodSelectionContext.ViewProjectionMatrix, objectToWorldMatrix);
    const float budget = meshLODErrorThreshold * lodErrorScale;
    // Parent and own tests use bit-identical shared group data and complementary
    // comparisons. Equality selects the coarse side of the cut exactly once.
    const bool parentRefines = meshLODNode.ParentError < 0.0f || VividLODProjectedError(
        meshLODNode.ParentBounds, meshLODNode.ParentError, localToClip, lodSelectionContext.ScreenSizePixels) > budget;
    const bool isLeaf = streamingLeaf || meshLODNode.LevelIndex == meshLODLevelCount - 1;
    const bool ownRefines = !isLeaf && VividLODProjectedError(
        meshLODNode.Bounds, meshLODNode.Error, localToClip, lodSelectionContext.ScreenSizePixels) > budget;
    return parentRefines && !ownRefines;
}

bool ShouldSelectMeshLODNode(
    const VividGPULODSelectionContext lodSelectionContext,
    const VividDecodedMeshLODNode meshLODNode,
    const VividInstanceData instanceData,
    const uint forcedMeshLODNodeDepth,
    const float meshLODErrorThreshold,
    const bool streamingLeaf
)
{
    return ShouldSelectMeshLODNode(
        lodSelectionContext,
        meshLODNode,
        instanceData.ObjectToWorldMatrix,
        instanceData.MeshLODLevelCount,
        instanceData.LODErrorScale,
        forcedMeshLODNodeDepth,
        meshLODErrorThreshold,
        streamingLeaf);
}

bool ShouldSelectMeshLODNode(const VividGPULODSelectionContext context,
    const VividDecodedMeshLODNode node, const VividInstanceData instance, uint forcedDepth, float budget)
{
    return ShouldSelectMeshLODNode(context, node, instance, forcedDepth, budget, false);
}

bool ShouldSelectShadowMeshLODNode(
    const VividDecodedMeshLODNode node,
    const uint meshLODLevelCount,
    const float lodErrorScale,
    float pixelsPerObjectUnit,
    uint forcedDepth,
    float pixelErrorBudget,
    bool streamingLeaf)
{
    if (forcedDepth != VIVID_INVALID_FORCED_MESH_LOD_NODE_DEPTH)
    {
        bool leaf = streamingLeaf || node.LevelIndex == meshLODLevelCount - 1;
        return node.LevelIndex == forcedDepth || (node.LevelIndex < forcedDepth && leaf);
    }
    float budget = pixelErrorBudget * lodErrorScale;
    bool parentRefines = node.ParentError < 0.0f || node.ParentError * pixelsPerObjectUnit > budget;
    bool ownRefines = !streamingLeaf && node.LevelIndex != meshLODLevelCount - 1
        && node.Error * pixelsPerObjectUnit > budget;
    return parentRefines && !ownRefines;
}

bool ShouldSelectShadowMeshLODNode(
    const VividDecodedMeshLODNode node, const VividInstanceData instance,
    float pixelsPerObjectUnit, uint forcedDepth, float pixelErrorBudget, bool streamingLeaf)
{
    return ShouldSelectShadowMeshLODNode(
        node,
        instance.MeshLODLevelCount,
        instance.LODErrorScale,
        pixelsPerObjectUnit,
        forcedDepth,
        pixelErrorBudget,
        streamingLeaf);
}

bool ShouldSelectShadowMeshLODNode(const VividDecodedMeshLODNode node, const VividInstanceData instance,
    float pixelsPerObjectUnit, uint forcedDepth, float budget)
{
    return ShouldSelectShadowMeshLODNode(node, instance, pixelsPerObjectUnit, forcedDepth, budget, false);
}

#endif // VIVIDRP_GPU_DRIVEN_COMMON_INCLUDED
