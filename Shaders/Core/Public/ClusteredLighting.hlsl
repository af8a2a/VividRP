#ifndef VIVIDRP_CLUSTERED_LIGHTING_INCLUDED
#define VIVIDRP_CLUSTERED_LIGHTING_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Input.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividLightGridCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Private/Lighting/ShaderConfig.cs.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Private/Lighting/ShaderVariablesGlobalLightLoop.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Private/Lighting/LightLoop.cs.hlsl"

// UE-style SM6 Tile-Wave LightGrid buffers (global localLightSlot ordered [SP|SA|UP|UA])
StructuredBuffer<uint2> _NumCulledLightsGrid;
StructuredBuffer<uint>  _CulledLightDataGrid;

// Standalone ReflectionProbeCluster buffers (sharing identical ZParams coordinates)
StructuredBuffer<uint>  _NumCulledProbesGrid;
StructuredBuffer<uint>  _CulledProbeDataGrid;

// Legacy BigTile fallback declaration for ClusterDebug compatibility
StructuredBuffer<uint> g_vBigTileLightList;

#ifndef VIVIDRP_DECAL_CLUSTER_BUFFERS_DECLARED
#define VIVIDRP_DECAL_CLUSTER_BUFFERS_DECLARED
StructuredBuffer<uint> _DecalClusterOffset;
StructuredBuffer<uint> _DecalClusterIndexList;
#endif

float4 _LightGridZParams;
uint _ClusteredPunctualLightGridEnabled;
uint _ClusteredAreaLightGridEnabled;
uint _ClusteredReflectionProbeGridEnabled;
uint _ClusteredDecalGridEnabled;
uint _UseDedicatedDecalClusterGrid;
uint _NumTileBigTileX;
uint _NumTileBigTileY;
int _ClusterTileSize;
int _BigTileSize;
int _ClusterSliceCount;
int _ClusterTileCountX;
int _ClusterTileCountY;
float _ClusterNearClip;
float _ClusterFarClip;
int _ClusterIsOrthographic;

struct VividClusteredLightCell
{
    uint offset;
    uint count;
    uint shadowedCount;
    uint unshadowedOffset;
};

struct VividLocalLightCell
{
    uint baseOffset;
    uint shadowedPunctualCount;
    uint shadowedAreaCount;
    uint unshadowedPunctualCount;
    uint unshadowedAreaCount;
};

struct VividBigTileLightCell
{
    uint offset;
    uint count;
};

struct VividClusteredLighting
{
    static float GetViewDepthWS(float3 positionWS)
    {
        float3 positionVS = TransformWorldToView(positionWS);
        return max(-positionVS.z, max(_ClusterNearClip, 0.0001));
    }

    static float GetViewDepth(float2 uv, float deviceDepth)
    {
        float3 positionWS = ComputeWorldSpacePosition(uv, deviceDepth, UNITY_MATRIX_I_VP);
        return GetViewDepthWS(positionWS);
    }

    static uint GetTileCountX()
    {
        return max(_NumTileClusteredX, max((uint)_ClusterTileCountX, 1u));
    }

    static uint GetTileCountY()
    {
        return max(_NumTileClusteredY, max((uint)_ClusterTileCountY, 1u));
    }

    static uint GetSliceCount()
    {
        return _ClusterSliceCount > 0
            ? (uint)_ClusterSliceCount
            : (g_iLog2NumClusters > 0 ? (1u << g_iLog2NumClusters) : 32u);
    }

    static uint2 GetTileCoord(uint2 pixelCoord)
    {
        uint tileSize = max((uint)_ClusterTileSize, 1u);
        uint tileCountX = GetTileCountX();
        uint tileCountY = GetTileCountY();

        return uint2(
            min(pixelCoord.x / tileSize, tileCountX - 1u),
            min(pixelCoord.y / tileSize, tileCountY - 1u));
    }

    static uint GetBigTileSize()
    {
        return max((uint)_BigTileSize, 1u);
    }

    static uint GetBigTileCountX()
    {
        return max(_NumTileBigTileX, 1u);
    }

    static uint GetBigTileCountY()
    {
        return max(_NumTileBigTileY, 1u);
    }

    static uint2 GetBigTileCoord(uint2 pixelCoord)
    {
        uint tileSize = GetBigTileSize();
        uint tileCountX = GetBigTileCountX();
        uint tileCountY = GetBigTileCountY();

        return uint2(
            min(pixelCoord.x / tileSize, tileCountX - 1u),
            min(pixelCoord.y / tileSize, tileCountY - 1u));
    }

    static uint FlattenBigTileIndex(uint2 tileCoord)
    {
        return tileCoord.y * GetBigTileCountX() + tileCoord.x;
    }

    static uint GetSliceIndex(uint2 pixelCoord, float viewDepth)
    {
        return GetSliceIndex(viewDepth);
    }

    static uint GetSliceIndex(float viewDepth)
    {
        uint sliceCount = GetSliceCount();
        float nearPlane = max(_ClusterNearClip > 0.0 ? _ClusterNearClip : g_fNearPlane, 0.0001);
        float farPlane = max(_ClusterFarClip > nearPlane ? _ClusterFarClip : g_fFarPlane, nearPlane + 0.0001);
        return VividComputeLightGridZSlice(
            viewDepth,
            _LightGridZParams,
            nearPlane,
            farPlane,
            sliceCount,
            (uint)_ClusterIsOrthographic);
    }

    static uint FlattenClusterIndex(uint2 tileCoord, uint sliceIndex)
    {
        return VividFlattenLightGridCellIndex(tileCoord, sliceIndex, GetTileCountX(), GetTileCountY());
    }

    static uint GetLayeredOffsetBufferIndex(uint lightCategory, uint2 tileCoord, uint sliceIndex)
    {
        uint numTilesX = GetTileCountX();
        uint numTilesY = GetTileCountY();
        uint numSlices = GetSliceCount();
        return ((lightCategory * numSlices + sliceIndex) * numTilesY + tileCoord.y) * numTilesX + tileCoord.x;
    }

    static VividClusteredLightCell GetEmptyLightCell()
    {
        return (VividClusteredLightCell)0;
    }

    static VividClusteredLightCell UnpackLightCell(uint packedOffset)
    {
        VividClusteredLightCell lightCell = (VividClusteredLightCell)0;
        lightCell.offset = packedOffset & LIGHT_CLUSTER_PACKING_OFFSET_MASK;
        lightCell.count = (packedOffset >> LIGHT_CLUSTER_PACKING_OFFSET_BITS) & LIGHT_CLUSTER_PACKING_COUNT_MASK;
        lightCell.shadowedCount = 0u;
        lightCell.unshadowedOffset = lightCell.offset;
        return lightCell;
    }

    static VividLocalLightCell LoadLocalLightCell(uint2 tileCoord, uint sliceIndex)
    {
        VividLocalLightCell cell = (VividLocalLightCell)0;
        if (_ClusteredPunctualLightGridEnabled == 0u && _ClusteredAreaLightGridEnabled == 0u)
            return cell;

        uint flatCellIdx = FlattenClusterIndex(tileCoord, sliceIndex);
        uint2 header = _NumCulledLightsGrid[flatCellIdx];
        cell.baseOffset = header.x;
        VividUnpackLightCellCounts(
            header.y,
            cell.shadowedPunctualCount,
            cell.shadowedAreaCount,
            cell.unshadowedPunctualCount,
            cell.unshadowedAreaCount);
        return cell;
    }

    static VividLocalLightCell LoadLocalLightCell(uint2 pixelCoord, float viewDepth)
    {
        return LoadLocalLightCell(GetTileCoord(pixelCoord), GetSliceIndex(viewDepth));
    }

    static VividClusteredLightCell LoadPunctualLightCell(uint2 tileCoord, uint sliceIndex)
    {
        if (_ClusteredPunctualLightGridEnabled == 0u)
            return GetEmptyLightCell();

        VividLocalLightCell local = LoadLocalLightCell(tileCoord, sliceIndex);
        VividClusteredLightCell cell = (VividClusteredLightCell)0;
        cell.offset = local.baseOffset;
        cell.shadowedCount = local.shadowedPunctualCount;
        cell.unshadowedOffset = local.baseOffset + local.shadowedPunctualCount + local.shadowedAreaCount;
        cell.count = local.shadowedPunctualCount + local.unshadowedPunctualCount;
        return cell;
    }

    static VividClusteredLightCell LoadPunctualLightCell(uint2 pixelCoord, float viewDepth)
    {
        if (_ClusteredPunctualLightGridEnabled == 0u)
            return GetEmptyLightCell();

        return LoadPunctualLightCell(GetTileCoord(pixelCoord), GetSliceIndex(viewDepth));
    }

    static VividClusteredLightCell LoadPunctualLightCell(uint2 pixelCoord, float3 positionWS)
    {
        return LoadPunctualLightCell(pixelCoord, GetViewDepthWS(positionWS));
    }

    static VividClusteredLightCell LoadAreaLightCell(uint2 tileCoord, uint sliceIndex)
    {
        if (_ClusteredAreaLightGridEnabled == 0u)
            return GetEmptyLightCell();

        VividLocalLightCell local = LoadLocalLightCell(tileCoord, sliceIndex);
        VividClusteredLightCell cell = (VividClusteredLightCell)0;
        cell.offset = local.baseOffset + local.shadowedPunctualCount;
        cell.shadowedCount = local.shadowedAreaCount;
        cell.unshadowedOffset = local.baseOffset + local.shadowedPunctualCount + local.shadowedAreaCount + local.unshadowedPunctualCount;
        cell.count = local.shadowedAreaCount + local.unshadowedAreaCount;
        return cell;
    }

    static VividClusteredLightCell LoadAreaLightCell(uint2 pixelCoord, float viewDepth)
    {
        if (_ClusteredAreaLightGridEnabled == 0u)
            return GetEmptyLightCell();

        return LoadAreaLightCell(GetTileCoord(pixelCoord), GetSliceIndex(viewDepth));
    }

    static VividClusteredLightCell LoadAreaLightCell(uint2 pixelCoord, float3 positionWS)
    {
        return LoadAreaLightCell(pixelCoord, GetViewDepthWS(positionWS));
    }

    static VividClusteredLightCell LoadReflectionProbeCell(uint2 tileCoord, uint sliceIndex)
    {
        if (_ClusteredReflectionProbeGridEnabled == 0u)
            return GetEmptyLightCell();

        uint flatCellIdx = FlattenClusterIndex(tileCoord, sliceIndex);
        uint packed = _NumCulledProbesGrid[flatCellIdx];
        VividClusteredLightCell cell = (VividClusteredLightCell)0;
        cell.offset = packed & 0x00FFFFFFu;
        cell.count = packed >> 24u;
        cell.shadowedCount = 0u;
        cell.unshadowedOffset = cell.offset;
        return cell;
    }

    static VividClusteredLightCell LoadReflectionProbeCell(uint2 pixelCoord, float viewDepth)
    {
        if (_ClusteredReflectionProbeGridEnabled == 0u)
            return GetEmptyLightCell();

        return LoadReflectionProbeCell(GetTileCoord(pixelCoord), GetSliceIndex(viewDepth));
    }

    static VividClusteredLightCell LoadReflectionProbeCell(uint2 pixelCoord, float3 positionWS)
    {
        return LoadReflectionProbeCell(pixelCoord, GetViewDepthWS(positionWS));
    }

    static VividClusteredLightCell LoadDecalCell(uint2 tileCoord, uint sliceIndex)
    {
        if (_ClusteredDecalGridEnabled == 0u || _UseDedicatedDecalClusterGrid == 0u)
            return GetEmptyLightCell();

        uint flatCellIdx = FlattenClusterIndex(tileCoord, sliceIndex);
        return UnpackLightCell(_DecalClusterOffset[flatCellIdx]);
    }

    static uint LoadDecalIndex(VividClusteredLightCell decalCell, uint localIndex)
    {
        return _DecalClusterIndexList[decalCell.offset + localIndex];
    }

    static VividClusteredLightCell LoadDecalCell(uint2 pixelCoord, float viewDepth)
    {
        if (_ClusteredDecalGridEnabled == 0u || _UseDedicatedDecalClusterGrid == 0u)
            return GetEmptyLightCell();

        return LoadDecalCell(GetTileCoord(pixelCoord), GetSliceIndex(viewDepth));
    }

    static VividClusteredLightCell LoadDecalCell(uint2 pixelCoord, float3 positionWS)
    {
        return LoadDecalCell(pixelCoord, GetViewDepthWS(positionWS));
    }

    static uint LoadLightIndex(VividClusteredLightCell lightCell, uint localIndex)
    {
        uint listIdx = (localIndex < lightCell.shadowedCount)
            ? (lightCell.offset + localIndex)
            : (lightCell.unshadowedOffset + (localIndex - lightCell.shadowedCount));
        return _CulledLightDataGrid[listIdx];
    }

    static uint LoadReflectionProbeIndex(VividClusteredLightCell probeCell, uint localIndex)
    {
        return _CulledProbeDataGrid[probeCell.offset + localIndex];
    }

    static VividBigTileLightCell LoadBigTileLightCell(uint bigTileIndex)
    {
        return (VividBigTileLightCell)0;
    }

    static VividBigTileLightCell LoadBigTileLightCell(uint2 pixelCoord)
    {
        return (VividBigTileLightCell)0;
    }

    static uint LoadBigTileLightIndex(VividBigTileLightCell lightCell, uint localIndex)
    {
        return 0u;
    }
};

float GetClusterViewDepthWS(float3 positionWS)
{
    return VividClusteredLighting::GetViewDepthWS(positionWS);
}

float GetClusterViewDepth(float2 uv, float deviceDepth)
{
    return VividClusteredLighting::GetViewDepth(uv, deviceDepth);
}

uint GetClusterTileCountX()
{
    return VividClusteredLighting::GetTileCountX();
}

uint GetClusterTileCountY()
{
    return VividClusteredLighting::GetTileCountY();
}

uint GetClusterSliceCountInternal()
{
    return VividClusteredLighting::GetSliceCount();
}

uint2 GetClusterTileCoord(uint2 pixelCoord)
{
    return VividClusteredLighting::GetTileCoord(pixelCoord);
}

uint GetClusterSliceIndex(uint2 pixelCoord, float viewDepth)
{
    return VividClusteredLighting::GetSliceIndex(pixelCoord, viewDepth);
}

uint GetClusterSliceIndex(float viewDepth)
{
    return VividClusteredLighting::GetSliceIndex(viewDepth);
}

uint2 UnpackClusterLightRange(uint packedOffset)
{
    VividClusteredLightCell lightCell = VividClusteredLighting::UnpackLightCell(packedOffset);
    return uint2(lightCell.offset, lightCell.count);
}

uint GetClusterLightIndex(uint lightStart, uint lightOffset)
{
    return _CulledLightDataGrid[lightStart + lightOffset];
}

uint GetClusterIndex(uint2 pixelCoord, float viewDepth)
{
    uint2 tileCoord = VividClusteredLighting::GetTileCoord(pixelCoord);
    uint sliceIndex = VividClusteredLighting::GetSliceIndex(viewDepth);
    return VividClusteredLighting::FlattenClusterIndex(tileCoord, sliceIndex);
}

uint GetClusterIndex(uint2 pixelCoord, float3 positionWS)
{
    return GetClusterIndex(pixelCoord, VividClusteredLighting::GetViewDepthWS(positionWS));
}

#endif
