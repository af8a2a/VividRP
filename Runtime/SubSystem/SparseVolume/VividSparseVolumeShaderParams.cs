using System.Runtime.InteropServices;
using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// Sparse Volume Texture constant buffer (64 bytes = 3 x uint4 + 1 x float4), byte-for-byte mirror of
    /// <c>CBUFFER_START(VividSparseVolumeCB)</c> in
    /// <c>Packages/com.vivid.render-pipelines/Shaders/Core/Public/SparseVolume/VividSparseVolumeSampling.hlsl</c>.
    /// Packs UE 5.7.4 <c>FSparseVolumeTextureUniforms</c> for Frame A and Frame B plus sub-frame temporal blend factor.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct VividSparseVolumeCB
    {
        public const int ExpectedStride = 64;

        // Offset 0: UE Packed0 for Frame A (xyz = asuint(VolumePageResolution), w = packed PageTableOffset 11/11/10)
        public uint _SVTPackedA0X;
        public uint _SVTPackedA0Y;
        public uint _SVTPackedA0Z;
        public uint _SVTPackedA0W;

        // Offset 16: UE Packed1 for Frame A (xyz = asuint(TileDataTexelSize), w = FrameIndex | (HighestMipLevel << 16))
        public uint _SVTPackedA1X;
        public uint _SVTPackedA1Y;
        public uint _SVTPackedA1Z;
        public uint _SVTPackedA1W;

        // Offset 32: UE Packed0 for Frame B (same layout as Frame A; shares PhysicalTileData TexelSize with Frame A)
        public uint _SVTPackedB0X;
        public uint _SVTPackedB0Y;
        public uint _SVTPackedB0Z;
        public uint _SVTPackedB0W;

        // Offset 48: x = frameBlendAlpha [0..1], y = hasFrameB (>0.5), z = addressMode (0=Clamp), w = highestMipLevelB
        public Vector4 _SVTBlendAndParams;

        public static int Stride => Marshal.SizeOf<VividSparseVolumeCB>();

        public static uint FloatToUIntBits(float value)
        {
            return System.BitConverter.SingleToUInt32Bits(value);
        }

        public static uint PackPageTableOffset(Vector3Int offset)
        {
            return ((uint)offset.x & 0x7FFu)
                 | (((uint)offset.y & 0x7FFu) << 11)
                 | (((uint)offset.z & 0x3FFu) << 22);
        }

        public static VividSparseVolumeCB Create(
            Vector3Int pageRes,
            Vector3Int physicalAtlasTexelSize,
            int frameIndexA,
            bool hasFrameB,
            float frameBlendAlpha,
            int highestMipLevel = 0)
        {
            float invW = 1.0f / Mathf.Max(physicalAtlasTexelSize.x, 1);
            float invH = 1.0f / Mathf.Max(physicalAtlasTexelSize.y, 1);
            float invD = 1.0f / Mathf.Max(physicalAtlasTexelSize.z, 1);

            uint px = FloatToUIntBits(Mathf.Max(pageRes.x, 1));
            uint py = FloatToUIntBits(Mathf.Max(pageRes.y, 1));
            uint pz = FloatToUIntBits(Mathf.Max(pageRes.z, 1));
            uint offsetZero = PackPageTableOffset(Vector3Int.zero);

            return new VividSparseVolumeCB
            {
                _SVTPackedA0X = px,
                _SVTPackedA0Y = py,
                _SVTPackedA0Z = pz,
                _SVTPackedA0W = offsetZero,
                _SVTPackedA1X = FloatToUIntBits(invW),
                _SVTPackedA1Y = FloatToUIntBits(invH),
                _SVTPackedA1Z = FloatToUIntBits(invD),
                _SVTPackedA1W = ((uint)Mathf.Max(frameIndexA, 0) & 0xFFFFu) | (((uint)Mathf.Max(highestMipLevel, 0) & 0xFFFFu) << 16),
                _SVTPackedB0X = px,
                _SVTPackedB0Y = py,
                _SVTPackedB0Z = pz,
                _SVTPackedB0W = offsetZero,
                _SVTBlendAndParams = new Vector4(Mathf.Clamp01(frameBlendAlpha), hasFrameB ? 1.0f : 0.0f, 0.0f, highestMipLevel)
            };
        }
    }
}
