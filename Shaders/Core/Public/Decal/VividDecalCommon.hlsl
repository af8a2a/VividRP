#ifndef VIVIDRP_DECAL_COMMON_INCLUDED
#define VIVIDRP_DECAL_COMMON_INCLUDED

#define VIVID_DECAL_INVALID_TEXTURE_INDEX 0xFFFFFFFFu

// Blend modes (4 bits)
#define VIVID_DECAL_BLEND_MODE_STANDARD          0u
#define VIVID_DECAL_BLEND_MODE_STAIN             1u
#define VIVID_DECAL_BLEND_MODE_WETNESS           2u
#define VIVID_DECAL_BLEND_MODE_EMISSIVE_ADDITIVE 3u

// Per-channel write mask bits (8 bits)
#define VIVID_DECAL_WRITE_BASE_COLOR       (1u << 0)
#define VIVID_DECAL_WRITE_NORMAL           (1u << 1)
#define VIVID_DECAL_WRITE_ROUGHNESS        (1u << 2)
#define VIVID_DECAL_WRITE_METALLIC         (1u << 3)
#define VIVID_DECAL_WRITE_AO               (1u << 4)
#define VIVID_DECAL_WRITE_EMISSIVE         (1u << 5)
#define VIVID_DECAL_WRITE_WETNESS_COAT     (1u << 6)
#define VIVID_DECAL_WRITE_NORMAL_OVERRIDE  (1u << 7)

// Material texture flags (4 bits)
#define VIVID_DECAL_TEXFLAG_SEPARATE_METALLIC_ROUGHNESS (1u << 0)

// Instance flags (3 bits)
#define VIVID_DECAL_INSTANCE_FLAG_ACTIVE              (1u << 0)
#define VIVID_DECAL_INSTANCE_FLAG_OVERRIDE_LAYER_MASK (1u << 1)
#define VIVID_DECAL_INSTANCE_FLAG_RUNTIME_RING        (1u << 2)

// Cluster packing (matches LightGridPass 26-bit offset + 6-bit count)
#define VIVID_DECAL_CLUSTER_OFFSET_BITS 26u
#define VIVID_DECAL_CLUSTER_OFFSET_MASK 0x03FFFFFFu
#define VIVID_DECAL_CLUSTER_COUNT_MASK  63u
#define VIVID_DECAL_MAX_PER_CLUSTER     63u
#define VIVID_DECAL_RESOLVE_TILE_SIZE   8u

// Must match C# VividDecalMaterialGpuData (112 bytes, 16-byte aligned).
struct VividDecalMaterialGpuData
{
    float4 baseColor;
    float4 emissiveAndAo;
    float4 materialParams;
    float4 fadeAndCoatParams;
    uint4  textureIndices;
    float4 uvScaleBias;
    uint   flagsAndWriteMask;
    float  edgeBlendDistance;
    float2 fadeDistanceParams;
};

// Must match C# VividDecalInstanceGpuData (128 bytes, 16-byte aligned).
struct VividDecalInstanceGpuData
{
    float4 worldToDecalRow0;
    float4 worldToDecalRow1;
    float4 worldToDecalRow2;
    float4 worldRightAndHalfExtentX;
    float4 worldUpAndHalfExtentY;
    float4 worldForwardAndHalfExtentZ;
    float4 worldCenterAndRadius;
    uint   materialIndex;
    uint   sortKey;
    uint   flagsAndLayerMask;
    uint   packedTintColor;
};

// Must match C# VividDecalLifetimeGpuData (8 bytes).
struct VividDecalLifetimeGpuData
{
    float expireTime;
    float invFadeOutDuration;
};

// Must match C# VividVisibleDecalCullBounds (96 bytes, 16-byte aligned).
struct VividVisibleDecalCullBounds
{
    float4 viewCenterAndRadius;
    float4 viewAxisXAndMinZ;
    float4 viewAxisYAndMaxZ;
    float4 viewAxisZAndFade;
    float4 screenMinMaxPixel;
    uint4  meta; // x = instanceIndex, y = sortKey, z = reserved, w = reserved
};

uint VividDecalGetBlendMode(uint materialFlagsAndWriteMask)
{
    return materialFlagsAndWriteMask & 0xFu;
}

uint VividDecalGetChannelWriteMask(uint materialFlagsAndWriteMask)
{
    return (materialFlagsAndWriteMask >> 4u) & 0xFFu;
}

uint VividDecalGetDefaultLayerMask(uint materialFlagsAndWriteMask)
{
    return (materialFlagsAndWriteMask >> 12u) & 0xFFu;
}

uint VividDecalGetTextureFlags(uint materialFlagsAndWriteMask)
{
    return (materialFlagsAndWriteMask >> 20u) & 0xFu;
}

bool VividDecalIsInstanceActive(uint instanceFlagsAndLayerMask)
{
    return (instanceFlagsAndLayerMask & VIVID_DECAL_INSTANCE_FLAG_ACTIVE) != 0u;
}

uint VividDecalGetEffectiveLayerMask(uint instanceFlagsAndLayerMask, uint materialFlagsAndWriteMask)
{
    if ((instanceFlagsAndLayerMask & VIVID_DECAL_INSTANCE_FLAG_OVERRIDE_LAYER_MASK) != 0u)
        return (instanceFlagsAndLayerMask >> 3u) & 0xFFu;

    return VividDecalGetDefaultLayerMask(materialFlagsAndWriteMask);
}

float VividDecalGetInstanceOpacityFade(uint instanceFlagsAndLayerMask)
{
    return f16tof32((instanceFlagsAndLayerMask >> 16u) & 0xFFFFu);
}

float4 VividDecalUnpackTintColor(uint packedTint)
{
    return float4(
        (packedTint & 0xFFu) * (1.0f / 255.0f),
        ((packedTint >> 8u) & 0xFFu) * (1.0f / 255.0f),
        ((packedTint >> 16u) & 0xFFu) * (1.0f / 255.0f),
        ((packedTint >> 24u) & 0xFFu) * (1.0f / 255.0f));
}

float3 VividTransformWorldToDecal(VividDecalInstanceGpuData inst, float3 positionWS)
{
    return float3(
        dot(inst.worldToDecalRow0.xyz, positionWS) + inst.worldToDecalRow0.w,
        dot(inst.worldToDecalRow1.xyz, positionWS) + inst.worldToDecalRow1.w,
        dot(inst.worldToDecalRow2.xyz, positionWS) + inst.worldToDecalRow2.w);
}

float3 VividTransformWorldDirToDecal(VividDecalInstanceGpuData inst, float3 dirWS)
{
    return float3(
        dot(inst.worldToDecalRow0.xyz, dirWS),
        dot(inst.worldToDecalRow1.xyz, dirWS),
        dot(inst.worldToDecalRow2.xyz, dirWS));
}

uint VividPackDecalClusterOffset(uint offset, uint count)
{
    return (offset & VIVID_DECAL_CLUSTER_OFFSET_MASK)
         | (min(count, VIVID_DECAL_CLUSTER_COUNT_MASK) << VIVID_DECAL_CLUSTER_OFFSET_BITS);
}

uint VividGetDecalClusterCellIndex(uint2 tileCoord, uint sliceIndex, uint tileCountX, uint tileCountY)
{
    return (sliceIndex * tileCountY + tileCoord.y) * tileCountX + tileCoord.x;
}

#endif // VIVIDRP_DECAL_COMMON_INCLUDED
