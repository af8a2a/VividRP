using System;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// Compact random-access binary streaming container (<c>.vividsvt</c>) for offline Sparse Volume Textures
    /// (OpenVDB / FluidSmoke baked frame sequences), aligned with UE 5.7.4 brick dimensions:
    /// <c>16x16x16</c> active voxels + 1-voxel neighbor border halo = <c>18x18x18</c> padded bricks (<c>R16G16_SFloat</c>).
    /// </summary>
    public static class VividSparseVolumeFormat
    {
        public const uint Magic = 0x54565356u; // "VSVT"
        public const uint VersionV1 = 1u;
        public const uint Version = 2u;
        public const int HeaderSizeBytes = 64;
        public const int FrameEntrySizeBytes = 32;
        public const int MaxMipLevels = 6;

        // Verbatim UE 5.7.4 SparseVolumeTextureCommon.ush constants
        public const int TileRes = 16;
        public const int TileBorder = 1;
        public const int TileResPadded = TileRes + 2 * TileBorder; // 18
        public const int VoxelsPerPaddedBrick = TileResPadded * TileResPadded * TileResPadded; // 5832
        public const int BytesPerPaddedBrick = VoxelsPerPaddedBrick * sizeof(uint); // 23328 B (packed half2)

        public const uint FlagDeflateCompressed = 1u << 0;
        public const uint FlagHasMipChain = 1u << 1;
        private const int MipCountShift = 16;
        private const uint MipCountMask = 0xFFu;

        public static uint PackHeaderFlags(bool deflateCompressed, int mipLevelCount)
        {
            uint flags = deflateCompressed ? FlagDeflateCompressed : 0u;
            int clampedMips = Mathf.Clamp(mipLevelCount, 1, MaxMipLevels);
            if (clampedMips > 1)
                flags |= FlagHasMipChain;
            flags |= ((uint)clampedMips & MipCountMask) << MipCountShift;
            return flags;
        }

        public static int GetMipLevelCount(in FileHeader header)
        {
            if (header.Version <= VersionV1)
                return 1;
            int count = (int)((header.Flags >> MipCountShift) & MipCountMask);
            return Mathf.Clamp(count > 0 ? count : 1, 1, MaxMipLevels);
        }

        public static int ComputeMipLevelCount(Vector3Int pageRes0)
        {
            int maxPage = Mathf.Max(pageRes0.x, Mathf.Max(pageRes0.y, pageRes0.z));
            int mips = 1;
            while (maxPage > 1 && mips < MaxMipLevels)
            {
                maxPage = (maxPage + 1) >> 1;
                mips++;
            }
            return mips;
        }

        /// <summary>
        /// Ceiling-divided resolution at <paramref name="mipLevel"/> so non-power-of-two volumes
        /// (e.g. 48^3 / 96^3) keep every trailing voxel and brick aligned with UE SVT page addressing.
        /// </summary>
        public static Vector3Int GetMipResolution(Vector3Int baseRes, int mipLevel)
        {
            if (mipLevel <= 0)
                return new Vector3Int(Mathf.Max(baseRes.x, 1), Mathf.Max(baseRes.y, 1), Mathf.Max(baseRes.z, 1));
            int add = (1 << mipLevel) - 1;
            return new Vector3Int(
                Mathf.Max((baseRes.x + add) >> mipLevel, 1),
                Mathf.Max((baseRes.y + add) >> mipLevel, 1),
                Mathf.Max((baseRes.z + add) >> mipLevel, 1));
        }

        /// <summary>
        /// Hardware 3D RenderTexture mip dimensions (D3D12 floor-shift rule: max(1, dim >> mip)).
        /// </summary>
        public static Vector3Int GetHardwareMipResolution(Vector3Int texBaseDims, int mipLevel)
        {
            if (mipLevel <= 0)
                return new Vector3Int(Mathf.Max(texBaseDims.x, 1), Mathf.Max(texBaseDims.y, 1), Mathf.Max(texBaseDims.z, 1));
            return new Vector3Int(
                Mathf.Max(texBaseDims.x >> mipLevel, 1),
                Mathf.Max(texBaseDims.y >> mipLevel, 1),
                Mathf.Max(texBaseDims.z >> mipLevel, 1));
        }

        /// <summary>
        /// Computes 3D PageTable RenderTexture mip-0 dimensions so every hardware mip level
        /// satisfies <c>hwMipDim >= CeilDiv(pageRes0, 1 &lt;&lt; mip)</c> (no out-of-bounds page loads on NPOT volumes).
        /// </summary>
        public static Vector3Int GetPageTableTextureDimensions(Vector3Int pageRes0, int mipLevelCount)
        {
            int px = Mathf.Max(pageRes0.x, 1);
            int py = Mathf.Max(pageRes0.y, 1);
            int pz = Mathf.Max(pageRes0.z, 1);
            if (mipLevelCount <= 1)
                return new Vector3Int(px, py, pz);

            return new Vector3Int(
                Mathf.NextPowerOfTwo(px),
                Mathf.NextPowerOfTwo(py),
                Mathf.NextPowerOfTwo(pz));
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FileHeader
        {
            public uint Magic;
            public uint Version;
            public int FrameCount;
            public float FrameRate;
            public int VolumeResX;
            public int VolumeResY;
            public int VolumeResZ;
            public int PageResX;
            public int PageResY;
            public int PageResZ;
            public float BoundsSizeX;
            public float BoundsSizeY;
            public float BoundsSizeZ;
            public uint MaxActiveBricksPerFrame;
            public uint Flags;
            public uint FrameTableOffset;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FrameDirectoryEntry
        {
            public long PayloadOffset;
            public int CompressedPayloadBytes;
            public int UncompressedPayloadBytes;
            public int ActiveBrickCount;
            public int Reserved0;
            public ulong Reserved1;
        }

        public static uint PackPageCoord(int x, int y, int z, int mipLevel = 0)
        {
            return ((uint)x & 0xFFu)
                 | (((uint)y & 0xFFu) << 8)
                 | (((uint)z & 0xFFu) << 16)
                 | (((uint)mipLevel & 0xFFu) << 24);
        }

        public static void UnpackPageCoord(uint packed, out int x, out int y, out int z, out int mipLevel)
        {
            x = (int)(packed & 0xFFu);
            y = (int)((packed >> 8) & 0xFFu);
            z = (int)((packed >> 16) & 0xFFu);
            mipLevel = (int)((packed >> 24) & 0xFFu);
        }

        public static uint PackHalf2(float density, float temperature)
        {
            ushort h0 = Mathf.FloatToHalf(density);
            ushort h1 = Mathf.FloatToHalf(temperature);
            return (uint)h0 | ((uint)h1 << 16);
        }

        public static bool TryReadHeaderAndDirectory(
            string filePath,
            out FileHeader header,
            out FrameDirectoryEntry[] directory)
        {
            header = default;
            directory = null;
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return false;

            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length < HeaderSizeBytes)
                return false;

            using var br = new BinaryReader(fs);
            header.Magic = br.ReadUInt32();
            header.Version = br.ReadUInt32();
            if (header.Magic != Magic || (header.Version != VersionV1 && header.Version != Version))
                return false;

            header.FrameCount = br.ReadInt32();
            header.FrameRate = br.ReadSingle();
            header.VolumeResX = br.ReadInt32();
            header.VolumeResY = br.ReadInt32();
            header.VolumeResZ = br.ReadInt32();
            header.PageResX = br.ReadInt32();
            header.PageResY = br.ReadInt32();
            header.PageResZ = br.ReadInt32();
            header.BoundsSizeX = br.ReadSingle();
            header.BoundsSizeY = br.ReadSingle();
            header.BoundsSizeZ = br.ReadSingle();
            header.MaxActiveBricksPerFrame = br.ReadUInt32();
            header.Flags = br.ReadUInt32();
            header.FrameTableOffset = br.ReadUInt32();

            if (header.FrameCount <= 0 || header.FrameCount > 100000)
                return false;

            fs.Seek(header.FrameTableOffset, SeekOrigin.Begin);
            directory = new FrameDirectoryEntry[header.FrameCount];
            for (int i = 0; i < header.FrameCount; i++)
            {
                directory[i] = new FrameDirectoryEntry
                {
                    PayloadOffset = br.ReadInt64(),
                    CompressedPayloadBytes = br.ReadInt32(),
                    UncompressedPayloadBytes = br.ReadInt32(),
                    ActiveBrickCount = br.ReadInt32(),
                    Reserved0 = br.ReadInt32(),
                    Reserved1 = br.ReadUInt64()
                };
            }

            return true;
        }

        /// <summary>
        /// Reads and decompresses a single frame's sparse page coordinates and padded <c>18x18x18</c> brick voxels
        /// directly into caller-owned reusable staging arrays (0 B steady-state GC when buffers are pre-sized).
        /// </summary>
        public static bool ReadFrameIntoBuffers(
            FileStream stream,
            in FileHeader header,
            in FrameDirectoryEntry entry,
            ref byte[] compressedScratch,
            ref byte[] uncompressedScratch,
            ref uint[] pageCoordsDest,
            ref uint[] brickVoxelsDest,
            out int activeBrickCount)
        {
            activeBrickCount = entry.ActiveBrickCount;
            if (activeBrickCount <= 0)
                return true;

            int expectedUncompressed = activeBrickCount * (sizeof(uint) + BytesPerPaddedBrick);
            if (entry.UncompressedPayloadBytes != expectedUncompressed || entry.CompressedPayloadBytes <= 0)
                return false;

            if (compressedScratch == null || compressedScratch.Length < entry.CompressedPayloadBytes)
                compressedScratch = new byte[entry.CompressedPayloadBytes];
            if (uncompressedScratch == null || uncompressedScratch.Length < expectedUncompressed)
                uncompressedScratch = new byte[expectedUncompressed];
            if (pageCoordsDest == null || pageCoordsDest.Length < activeBrickCount)
                pageCoordsDest = new uint[activeBrickCount];

            int voxelUintCount = activeBrickCount * VoxelsPerPaddedBrick;
            if (brickVoxelsDest == null || brickVoxelsDest.Length < voxelUintCount)
                brickVoxelsDest = new uint[voxelUintCount];

            stream.Seek(entry.PayloadOffset, SeekOrigin.Begin);
            int totalRead = 0;
            while (totalRead < entry.CompressedPayloadBytes)
            {
                int n = stream.Read(compressedScratch, totalRead, entry.CompressedPayloadBytes - totalRead);
                if (n <= 0)
                    return false;
                totalRead += n;
            }

            bool isCompressed = (header.Flags & FlagDeflateCompressed) != 0u;
            if (isCompressed)
            {
                using var ms = new MemoryStream(compressedScratch, 0, entry.CompressedPayloadBytes, writable: false);
                using var ds = new DeflateStream(ms, CompressionMode.Decompress, leaveOpen: false);
                int decompRead = 0;
                while (decompRead < expectedUncompressed)
                {
                    int n = ds.Read(uncompressedScratch, decompRead, expectedUncompressed - decompRead);
                    if (n <= 0)
                        return false;
                    decompRead += n;
                }
            }
            else
            {
                Buffer.BlockCopy(compressedScratch, 0, uncompressedScratch, 0, expectedUncompressed);
            }

            int coordsBytes = activeBrickCount * sizeof(uint);
            Buffer.BlockCopy(uncompressedScratch, 0, pageCoordsDest, 0, coordsBytes);
            Buffer.BlockCopy(uncompressedScratch, coordsBytes, brickVoxelsDest, 0, voxelUintCount * sizeof(uint));
            return true;
        }
    }
}
