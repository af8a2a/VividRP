#ifndef VIVID_SPARSE_VOLUME_SAMPLING_INCLUDED
#define VIVID_SPARSE_VOLUME_SAMPLING_INCLUDED

// ============================================================================
// VividRP Sparse Volume Texture (SVT) Sampling Library
// Verbatim logic port of UE 5.7.4:
//   E:/UnrealEngine/Engine/Shaders/Private/SparseVolumeTexture/SparseVolumeTextureCommon.ush
//
// Deviation Log vs UE 5.7.4:
//   1. Physical tile data uses a single R16G16_SFloat 3D atlas storing (Density, Temperature)
//      matching VividRP FluidSmoke FVolumeSampleContext directly.
//   2. Adds optional sub-frame temporal interpolation between Frame A (_SVTPageTableA) and
//      Frame B (_SVTPageTableB) indexing into the same shared PhysicalTileData 3D brick pool.
//   3. Frame B shares PhysicalTileData texel size with Frame A to keep VividSparseVolumeCB at 64 B.
// ============================================================================

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"

// Verbatim UE 5.7.4 brick & border constants (SparseVolumeTextureCommon.ush:8-14)
#define VIVID_SVT_TILE_RES        16
#define VIVID_SVT_TILE_BORDER     1
#define VIVID_SVT_TILE_RES_PADDED (VIVID_SVT_TILE_RES + 2 * VIVID_SVT_TILE_BORDER)

#define VIVID_SVT_ADDRESS_CLAMP  0u
#define VIVID_SVT_ADDRESS_WRAP   1u
#define VIVID_SVT_ADDRESS_MIRROR 2u

// 64 bytes - byte-for-byte mirror of Runtime/SubSystem/SparseVolume/VividSparseVolumeShaderParams.cs
CBUFFER_START(VividSparseVolumeCB)
    uint4  _SVTPackedUniformsA0;
    uint4  _SVTPackedUniformsA1;
    uint4  _SVTPackedUniformsB0;
    float4 _SVTBlendAndParams; // x = frameBlendAlpha, y = hasFrameB, z = addressMode, w = highestMipLevelB
CBUFFER_END

Texture3D<uint>   _SVTPageTableA;
Texture3D<uint>   _SVTPageTableB;
Texture3D<float2> _SVTPhysicalTileData;

struct FVividSparseVolumeUniforms
{
    float3 VolumePageResolution;
    float3 PageTableOffset;
    float3 TileDataTexelSize;
    int    FrameIndex;
    int    HighestMipLevel;
};

float VividSVTApplyAddressModeMirror(float v)
{
    float t = frac(v * 0.5f) * 2.0f;
    return 1.0f - abs(t - 1.0f);
}

float VividSVTApplyAddressMode(float v, uint AddressMode)
{
    const float MaxTextureSize = 65536.0f;
    if (AddressMode == VIVID_SVT_ADDRESS_WRAP)
        return frac(v);
    if (AddressMode == VIVID_SVT_ADDRESS_MIRROR)
        return VividSVTApplyAddressModeMirror(v);
    return clamp(v, 0.0f, 1.0f - (1.0f / MaxTextureSize));
}

float3 VividSVTApplyAddressMode3(float3 UVW, uint AddressU, uint AddressV, uint AddressW)
{
    return float3(
        VividSVTApplyAddressMode(UVW.x, AddressU),
        VividSVTApplyAddressMode(UVW.y, AddressV),
        VividSVTApplyAddressMode(UVW.z, AddressW));
}

FVividSparseVolumeUniforms VividSVTUnpackUniforms(const uint4 Packed0, const uint4 Packed1)
{
    FVividSparseVolumeUniforms Result;
    Result.VolumePageResolution = asfloat(Packed0.xyz);
    Result.PageTableOffset.x = float(Packed0.w & 0x7FFu);
    Result.PageTableOffset.y = float((Packed0.w >> 11u) & 0x7FFu);
    Result.PageTableOffset.z = float((Packed0.w >> 22u) & 0x3FFu);
    Result.TileDataTexelSize = asfloat(Packed1.xyz);
    Result.FrameIndex = int(Packed1.w & 0xFFFFu);
    Result.HighestMipLevel = int((Packed1.w >> 16u) & 0xFFFFu);
    return Result;
}

// Verbatim UE 5.7.4 SparseVolumeTextureGetVoxelCoord (SparseVolumeTextureCommon.ush:93-106)
float3 VividSVTGetVoxelCoord(Texture3D<uint> PageTable, FVividSparseVolumeUniforms Uniforms, float3 PageTableCoord, int MipLevel)
{
    const uint PackedPhysicalTileCoord = PageTable.Load(int4(floor(PageTableCoord), MipLevel)).x;
    const int3 PhysicalTileCoord = int3(
        PackedPhysicalTileCoord & 0xFFu,
        (PackedPhysicalTileCoord >> 8u) & 0xFFu,
        (PackedPhysicalTileCoord >> 16u) & 0xFFu);
    const uint TileMipLevel = PackedPhysicalTileCoord >> 24u;

    const float TileRcpMipLevelFactor = rcp(float(1u << (TileMipLevel - uint(MipLevel))));
    const float3 FracTileCoord = frac(PageTableCoord * TileRcpMipLevelFactor);

    const float3 VoxelCoord = float3(PhysicalTileCoord) * float(VIVID_SVT_TILE_RES_PADDED)
                            + (FracTileCoord * float(VIVID_SVT_TILE_RES) + float(VIVID_SVT_TILE_BORDER));
    return VoxelCoord;
}

// Verbatim UE 5.7.4 SparseVolumeTextureSamplePageTable (SparseVolumeTextureCommon.ush:108-122)
float3 VividSVTSamplePageTable(
    Texture3D<uint> PageTable,
    FVividSparseVolumeUniforms Uniforms,
    float3 UVW,
    uint AddressU,
    uint AddressV,
    uint AddressW,
    int MipLevel)
{
    UVW = VividSVTApplyAddressMode3(UVW, AddressU, AddressV, AddressW);
    MipLevel = clamp(MipLevel, 0, Uniforms.HighestMipLevel);

    const float RcpMipLevelFactor = rcp(float(1u << (uint)MipLevel));
    const float3 VolumePageCoord = UVW * Uniforms.VolumePageResolution;
    const float3 MipPageTableOffset = floor(Uniforms.PageTableOffset * RcpMipLevelFactor);
    const float3 PageTableCoord = VolumePageCoord * RcpMipLevelFactor - MipPageTableOffset;

    const float3 VoxelCoord = VividSVTGetVoxelCoord(PageTable, Uniforms, PageTableCoord, MipLevel);
    return VoxelCoord * Uniforms.TileDataTexelSize;
}

// Verbatim UE 5.7.4 software trilinear mip blending (SparseVolumeTextureCommon.ush:149-174)
float2 VividSVTSampleFrameTrilinearMip(
    Texture3D<uint> PageTable,
    FVividSparseVolumeUniforms Uniforms,
    float3 UVW,
    uint AddressMode,
    float MipLevel)
{
    const float ClampedMip = clamp(MipLevel, 0.0f, (float)Uniforms.HighestMipLevel);
    const int LowerMip = (int)floor(ClampedMip);
    const float MipFrac = ClampedMip - (float)LowerMip;

    const float3 VoxelUvw0 = VividSVTSamplePageTable(PageTable, Uniforms, UVW, AddressMode, AddressMode, AddressMode, LowerMip);
    const float2 Sample0 = _SVTPhysicalTileData.SampleLevel(sampler_LinearClamp, VoxelUvw0, 0.0f);

    if (MipFrac > 1e-4f && LowerMip < Uniforms.HighestMipLevel)
    {
        const float3 VoxelUvw1 = VividSVTSamplePageTable(PageTable, Uniforms, UVW, AddressMode, AddressMode, AddressMode, LowerMip + 1);
        const float2 Sample1 = _SVTPhysicalTileData.SampleLevel(sampler_LinearClamp, VoxelUvw1, 0.0f);
        return lerp(Sample0, Sample1, MipFrac);
    }

    return Sample0;
}

// Unified FVolumeSampleContext hook: samples (Density, Temperature) from resident SVT page tables + physical tile pool.
float2 VividSVTSampleDensityTemperature(float3 uvw, float mipLevel)
{
    uint addrMode = (uint)(_SVTBlendAndParams.z + 0.5f);

    FVividSparseVolumeUniforms uniformsA = VividSVTUnpackUniforms(_SVTPackedUniformsA0, _SVTPackedUniformsA1);
    float2 sampleA = VividSVTSampleFrameTrilinearMip(_SVTPageTableA, uniformsA, uvw, addrMode, mipLevel);

    float blendAlpha = saturate(_SVTBlendAndParams.x);
    if (_SVTBlendAndParams.y > 0.5f && blendAlpha > 1e-4f)
    {
        uint4 packedB1 = uint4(_SVTPackedUniformsA1.xyz, ((uint)_SVTBlendAndParams.w) << 16u);
        FVividSparseVolumeUniforms uniformsB = VividSVTUnpackUniforms(_SVTPackedUniformsB0, packedB1);
        float2 sampleB = VividSVTSampleFrameTrilinearMip(_SVTPageTableB, uniformsB, uvw, addrMode, mipLevel);
        return lerp(sampleA, sampleB, blendAlpha);
    }

    return sampleA;
}

#endif // VIVID_SPARSE_VOLUME_SAMPLING_INCLUDED
