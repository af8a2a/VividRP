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
        public const uint VersionV2 = 2u;
        public const uint Version = 3u;
        public const int HeaderSizeBytes = 64;
        public const int FrameEntrySizeBytes = 32;
        public const int MipSliceEntrySizeBytes = 16;
        public const int MaxMipLevels = 6;

        // Verbatim UE 5.7.4 SparseVolumeTextureCommon.ush constants
        public const int TileRes = 16;
        public const int TileBorder = 1;
        public const int TileResPadded = TileRes + 2 * TileBorder; // 18
        public const int VoxelsPerPaddedBrick = TileResPadded * TileResPadded * TileResPadded; // 5832
        public const int BytesPerPaddedBrick = VoxelsPerPaddedBrick * sizeof(uint); // 23328 B (packed half2)

        public const uint FlagDeflateCompressed = 1u << 0;
        public const uint FlagHasMipChain = 1u << 1;
        public const uint FlagPerMipPayloads = 1u << 2;
        private const int MipCountShift = 16;
        private const uint MipCountMask = 0xFFu;

        public static uint PackHeaderFlags(bool deflateCompressed, int mipLevelCount, bool perMipPayloads = true)
        {
            uint flags = deflateCompressed ? FlagDeflateCompressed : 0u;
            int clampedMips = Mathf.Clamp(mipLevelCount, 1, MaxMipLevels);
            if (clampedMips > 1)
                flags |= FlagHasMipChain;
            if (perMipPayloads)
                flags |= FlagPerMipPayloads;
            flags |= ((uint)clampedMips & MipCountMask) << MipCountShift;
            return flags;
        }

        public static bool HasPerMipPayloads(in FileHeader header)
        {
            return header.Version >= Version && (header.Flags & FlagPerMipPayloads) != 0u;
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

        /// <summary>
        /// Per-mip random-access slice descriptor for v3 <c>.vividsvt</c> files (16 bytes).
        /// Mip payloads are stored coarsest-to-finest per frame so any requested suffix
        /// <c>[maxMip .. minMip]</c> forms one contiguous disk byte range.
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct MipSliceEntry
        {
            public long PayloadOffset;
            public int CompressedBytes;
            public int ActiveBrickCount;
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
            return TryReadHeaderAndDirectory(filePath, out header, out directory, out _);
        }

        public static bool TryReadHeaderAndDirectory(
            string filePath,
            out FileHeader header,
            out FrameDirectoryEntry[] directory,
            out MipSliceEntry[] mipSlices)
        {
            header = default;
            directory = null;
            mipSlices = null;
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                return false;

            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (fs.Length < HeaderSizeBytes)
                return false;

            using var br = new BinaryReader(fs);
            header.Magic = br.ReadUInt32();
            header.Version = br.ReadUInt32();
            if (header.Magic != Magic || (header.Version != VersionV1 && header.Version != VersionV2 && header.Version != Version))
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

            if (HasPerMipPayloads(header))
            {
                int mipCount = GetMipLevelCount(header);
                int totalSlices = header.FrameCount * mipCount;
                mipSlices = new MipSliceEntry[totalSlices];
                for (int i = 0; i < totalSlices; i++)
                {
                    mipSlices[i] = new MipSliceEntry
                    {
                        PayloadOffset = br.ReadInt64(),
                        CompressedBytes = br.ReadInt32(),
                        ActiveBrickCount = br.ReadInt32()
                    };
                }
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
            return ReadFrameMipRangeIntoBuffers(
                stream,
                header,
                entry,
                mipSlices: null,
                frameIndex: 0,
                minMip: 0,
                maxMip: GetMipLevelCount(header) - 1,
                ref compressedScratch,
                ref uncompressedScratch,
                ref pageCoordsDest,
                ref brickVoxelsDest,
                out activeBrickCount,
                out _);
        }

        /// <summary>
        /// Demand-driven partial-mip frame reader: loads only mip levels in <c>[minMip .. maxMip]</c>
        /// (inclusive, where 0 is finest). On v3 containers, issues a single contiguous disk read for
        /// <c>[maxMip .. minMip]</c> without touching finer mip payloads; on legacy v1/v2 containers,
        /// filters bricks in memory so GPU tile pool savings still apply.
        /// </summary>
        public static bool ReadFrameMipRangeIntoBuffers(
            FileStream stream,
            in FileHeader header,
            in FrameDirectoryEntry entry,
            MipSliceEntry[] mipSlices,
            int frameIndex,
            int minMip,
            int maxMip,
            ref byte[] compressedScratch,
            ref byte[] uncompressedScratch,
            ref uint[] pageCoordsDest,
            ref uint[] brickVoxelsDest,
            out int activeBrickCount,
            out int diskBytesRead)
        {
            activeBrickCount = 0;
            diskBytesRead = 0;

            int mipCount = GetMipLevelCount(header);
            minMip = Mathf.Clamp(minMip, 0, mipCount - 1);
            maxMip = Mathf.Clamp(maxMip, minMip, mipCount - 1);
            bool isCompressed = (header.Flags & FlagDeflateCompressed) != 0u;

            if (HasPerMipPayloads(header) && mipSlices != null)
            {
                int baseSliceIdx = frameIndex * mipCount;
                if (baseSliceIdx < 0 || baseSliceIdx + mipCount > mipSlices.Length)
                    return false;

                int totalBricks = 0;
                int maxSingleMipUncomp = 0;
                for (int m = minMip; m <= maxMip; m++)
                {
                    int b = mipSlices[baseSliceIdx + m].ActiveBrickCount;
                    if (b < 0)
                        return false;
                    totalBricks += b;
                    int uncomp = b * (sizeof(uint) + BytesPerPaddedBrick);
                    if (uncomp > maxSingleMipUncomp)
                        maxSingleMipUncomp = uncomp;
                }

                activeBrickCount = totalBricks;
                if (totalBricks <= 0)
                    return true;

                // Mips are laid out coarsest-to-finest per frame: [maxMip .. minMip] is one contiguous range on disk.
                var coarsestSlice = mipSlices[baseSliceIdx + maxMip];
                var finestSlice = mipSlices[baseSliceIdx + minMip];
                long rangeStart = coarsestSlice.PayloadOffset;
                long rangeEnd = finestSlice.PayloadOffset + finestSlice.CompressedBytes;
                long rangeLenLong = rangeEnd - rangeStart;
                if (rangeLenLong <= 0 || rangeLenLong > int.MaxValue)
                    return false;

                int rangeLen = (int)rangeLenLong;
                if (compressedScratch == null || compressedScratch.Length < rangeLen)
                    compressedScratch = new byte[rangeLen];
                if (uncompressedScratch == null || uncompressedScratch.Length < maxSingleMipUncomp)
                    uncompressedScratch = new byte[maxSingleMipUncomp];
                if (pageCoordsDest == null || pageCoordsDest.Length < totalBricks)
                    pageCoordsDest = new uint[totalBricks];

                int totalVoxelUints = totalBricks * VoxelsPerPaddedBrick;
                if (brickVoxelsDest == null || brickVoxelsDest.Length < totalVoxelUints)
                    brickVoxelsDest = new uint[totalVoxelUints];

                if (!ReadExact(stream, rangeStart, compressedScratch, 0, rangeLen))
                    return false;
                diskBytesRead = rangeLen;

                int brickWriteIdx = 0;
                for (int m = maxMip; m >= minMip; m--)
                {
                    var slice = mipSlices[baseSliceIdx + m];
                    if (slice.ActiveBrickCount <= 0)
                        continue;

                    int relOffset = (int)(slice.PayloadOffset - rangeStart);
                    int mipUncompBytes = slice.ActiveBrickCount * (sizeof(uint) + BytesPerPaddedBrick);
                    if (relOffset < 0 || relOffset + slice.CompressedBytes > rangeLen)
                        return false;

                    if (isCompressed)
                    {
                        if (!DecompressDeflateExact(compressedScratch, relOffset, slice.CompressedBytes, uncompressedScratch, mipUncompBytes))
                            return false;
                    }
                    else
                    {
                        if (slice.CompressedBytes != mipUncompBytes)
                            return false;
                        Buffer.BlockCopy(compressedScratch, relOffset, uncompressedScratch, 0, mipUncompBytes);
                    }

                    int coordsBytes = slice.ActiveBrickCount * sizeof(uint);
                    int voxelsBytes = slice.ActiveBrickCount * BytesPerPaddedBrick;
                    Buffer.BlockCopy(uncompressedScratch, 0, pageCoordsDest, brickWriteIdx * sizeof(uint), coordsBytes);
                    Buffer.BlockCopy(uncompressedScratch, coordsBytes, brickVoxelsDest, brickWriteIdx * BytesPerPaddedBrick, voxelsBytes);
                    brickWriteIdx += slice.ActiveBrickCount;
                }

                return true;
            }

            // Legacy v1/v2 single-block fallback (also used when mipSlices is not supplied)
            if (HasPerMipPayloads(header))
            {
                // Caller invoked v3 without mipSlices -> read single-slice-less fallback unsupported
                return false;
            }

            int frameBricks = entry.ActiveBrickCount;
            if (frameBricks <= 0)
                return true;

            int expectedUncompressed = frameBricks * (sizeof(uint) + BytesPerPaddedBrick);
            if (entry.UncompressedPayloadBytes != expectedUncompressed || entry.CompressedPayloadBytes <= 0)
                return false;

            if (compressedScratch == null || compressedScratch.Length < entry.CompressedPayloadBytes)
                compressedScratch = new byte[entry.CompressedPayloadBytes];
            if (uncompressedScratch == null || uncompressedScratch.Length < expectedUncompressed)
                uncompressedScratch = new byte[expectedUncompressed];
            if (pageCoordsDest == null || pageCoordsDest.Length < frameBricks)
                pageCoordsDest = new uint[frameBricks];

            int voxelUintCount = frameBricks * VoxelsPerPaddedBrick;
            if (brickVoxelsDest == null || brickVoxelsDest.Length < voxelUintCount)
                brickVoxelsDest = new uint[voxelUintCount];

            if (!ReadExact(stream, entry.PayloadOffset, compressedScratch, 0, entry.CompressedPayloadBytes))
                return false;
            diskBytesRead = entry.CompressedPayloadBytes;

            if (isCompressed)
            {
                if (!DecompressDeflateExact(compressedScratch, 0, entry.CompressedPayloadBytes, uncompressedScratch, expectedUncompressed))
                    return false;
            }
            else
            {
                Buffer.BlockCopy(compressedScratch, 0, uncompressedScratch, 0, expectedUncompressed);
            }

            int legacyCoordsBytes = frameBricks * sizeof(uint);
            Buffer.BlockCopy(uncompressedScratch, 0, pageCoordsDest, 0, legacyCoordsBytes);
            Buffer.BlockCopy(uncompressedScratch, legacyCoordsBytes, brickVoxelsDest, 0, voxelUintCount * sizeof(uint));

            if (minMip == 0 && maxMip >= mipCount - 1)
            {
                activeBrickCount = frameBricks;
                return true;
            }

            // Filter bricks in-place to requested mip range [minMip .. maxMip]
            int kept = 0;
            for (int i = 0; i < frameBricks; i++)
            {
                int m = (int)(pageCoordsDest[i] >> 24);
                if (m < minMip || m > maxMip)
                    continue;
                if (kept != i)
                {
                    pageCoordsDest[kept] = pageCoordsDest[i];
                    Buffer.BlockCopy(
                        brickVoxelsDest,
                        i * BytesPerPaddedBrick,
                        brickVoxelsDest,
                        kept * BytesPerPaddedBrick,
                        BytesPerPaddedBrick);
                }
                kept++;
            }
            activeBrickCount = kept;
            return true;
        }

        private static bool ReadExact(FileStream stream, long offset, byte[] dest, int destOffset, int length)
        {
            stream.Seek(offset, SeekOrigin.Begin);
            int totalRead = 0;
            while (totalRead < length)
            {
                int n = stream.Read(dest, destOffset + totalRead, length - totalRead);
                if (n <= 0)
                    return false;
                totalRead += n;
            }
            return true;
        }

        private static bool DecompressDeflateExact(byte[] src, int srcOffset, int srcLen, byte[] dest, int expectedUncompressed)
        {
            using var ms = new MemoryStream(src, srcOffset, srcLen, writable: false);
            using var ds = new DeflateStream(ms, CompressionMode.Decompress, leaveOpen: false);
            int decompRead = 0;
            while (decompRead < expectedUncompressed)
            {
                int n = ds.Read(dest, decompRead, expectedUncompressed - decompRead);
                if (n <= 0)
                    return false;
                decompRead += n;
            }
            return true;
        }
    }
}
