using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;

namespace VividRP.Editor
{
    /// <summary>
    /// Pure-C# OpenVDB (<c>.vdb</c>) reader supporting standard OpenVDB v222+ <c>Tree_float_5_4_3</c> and
    /// <c>Tree_half_5_4_3</c> scalar grids (uncompressed and Zlib-compressed leaf buffers, zero native DLL dependencies).
    /// </summary>
    public static class VividOpenVdbReader
    {
        private const ulong VdbMagic = 0x0000000056444220UL; // " VDB\0\0\0\0"
        private const uint CompressZip = 1u << 0;
        private const uint CompressActiveMask = 1u << 1;
        private const uint CompressBlosc = 1u << 2;

        public sealed class VdbScalarGrid
        {
            public string Name;
            public string GridType;
            public Vector3Int MinIndex;
            public Vector3Int MaxIndex;
            public Vector3 VoxelSize = Vector3.one;
            public float BackgroundValue;
            // Leaf nodes keyed by leaf origin (multiple of 8), each 8x8x8 = 512 floats in OpenVDB x-major (z + 8*(y + 8*x)) order
            public readonly Dictionary<Vector3Int, float[]> Leaves = new();

            public Vector3Int Dimensions => Leaves.Count > 0
                ? new Vector3Int(
                    Mathf.Max(MaxIndex.x - MinIndex.x + 1, 1),
                    Mathf.Max(MaxIndex.y - MinIndex.y + 1, 1),
                    Mathf.Max(MaxIndex.z - MinIndex.z + 1, 1))
                : Vector3Int.zero;

            public float SampleIndexSpace(int ix, int iy, int iz)
            {
                int lx = ix >= 0 ? (ix & ~7) : -(((-ix + 7) & ~7));
                int ly = iy >= 0 ? (iy & ~7) : -(((-iy + 7) & ~7));
                int lz = iz >= 0 ? (iz & ~7) : -(((-iz + 7) & ~7));
                if (!Leaves.TryGetValue(new Vector3Int(lx, ly, lz), out var vals))
                    return BackgroundValue;

                int ox = ix - lx;
                int oy = iy - ly;
                int oz = iz - lz;
                // OpenVDB LeafNode<3> linear offset: (ox << 6) | (oy << 3) | oz
                return vals[(ox << 6) | (oy << 3) | oz];
            }
        }

        public static List<VdbScalarGrid> ReadFile(string vdbPath)
        {
            if (string.IsNullOrEmpty(vdbPath) || !File.Exists(vdbPath))
                throw new FileNotFoundException("OpenVDB file not found.", vdbPath);

            using var fs = new FileStream(vdbPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs, Encoding.UTF8, leaveOpen: false);

            ulong magic = br.ReadUInt64();
            if (magic != VdbMagic)
                throw new InvalidDataException($"'{Path.GetFileName(vdbPath)}' is not a valid OpenVDB (.vdb) file.");

            uint fileVersion = br.ReadUInt32();
            uint libMajor = br.ReadUInt32();
            uint libMinor = br.ReadUInt32();
            bool hasGridOffsets = br.ReadByte() != 0;

            // UUID string (36 bytes in v220+)
            if (fileVersion >= 220)
                br.ReadBytes(36);

            uint compression = fileVersion >= 222 ? br.ReadUInt32() : 0u;
            if ((compression & CompressBlosc) != 0u)
            {
                throw new NotSupportedException(
                    $"OpenVDB file '{Path.GetFileName(vdbPath)}' uses Blosc compression. " +
                    "Re-export with Zlib or Uncompressed compression (e.g. Houdini File Cache / Blender / vdb_tool) to import via VividRP's pure-C# reader.");
            }

            // Skip file-level metadata
            SkipMetadata(br);

            int gridCount = br.ReadInt32();
            var result = new List<VdbScalarGrid>(Mathf.Clamp(gridCount, 0, 16));

            for (int g = 0; g < gridCount; g++)
            {
                string uniqueName = ReadVdbString(br);
                string gridType = ReadVdbString(br);

                if (fileVersion >= 223)
                {
                    // Instance parent name
                    ReadVdbString(br);
                }

                long gridPos = br.ReadInt64();
                long blockPos = br.ReadInt64();
                long endPos = br.ReadInt64();

                uint gridCompression = compression;
                if (fileVersion >= 222)
                    gridCompression = br.ReadUInt32();

                var meta = ReadMetadataSummary(br);
                Vector3 voxelSize = ReadTransformVoxelSize(br);

                bool isFloat = gridType.Contains("float_5_4_3", StringComparison.OrdinalIgnoreCase);
                bool isHalf = gridType.Contains("half_5_4_3", StringComparison.OrdinalIgnoreCase);

                if ((isFloat || isHalf) && (gridCompression & CompressBlosc) == 0u)
                {
                    var grid = new VdbScalarGrid
                    {
                        Name = !string.IsNullOrEmpty(meta.Name) ? meta.Name : uniqueName,
                        GridType = gridType,
                        VoxelSize = voxelSize,
                        MinIndex = new Vector3Int(int.MaxValue, int.MaxValue, int.MaxValue),
                        MaxIndex = new Vector3Int(int.MinValue, int.MinValue, int.MinValue)
                    };

                    if (ReadTree543(br, grid, isHalf, gridCompression, fileVersion))
                    {
                        if (grid.Leaves.Count == 0 && meta.HasBBox)
                        {
                            grid.MinIndex = meta.BBoxMin;
                            grid.MaxIndex = meta.BBoxMax;
                        }
                        result.Add(grid);
                    }
                }

                if (hasGridOffsets && endPos > 0 && endPos <= fs.Length)
                    fs.Seek(endPos, SeekOrigin.Begin);
                else if (!hasGridOffsets)
                    break;
            }

            return result;
        }

        private static bool ReadTree543(
            BinaryReader br,
            VdbScalarGrid grid,
            bool isHalf,
            uint compression,
            uint fileVersion)
        {
            // Tree buffer count (usually 1)
            uint bufferCount = br.ReadUInt32();
            if (bufferCount == 0)
                return false;

            grid.BackgroundValue = isHalf ? Mathf.HalfToFloat(br.ReadUInt16()) : br.ReadSingle();
            uint numTiles = br.ReadUInt32();
            uint numChildren = br.ReadUInt32();

            // Root tiles
            for (uint t = 0; t < numTiles; t++)
            {
                br.ReadInt32(); br.ReadInt32(); br.ReadInt32(); // origin
                if (isHalf) br.ReadUInt16(); else br.ReadSingle(); // value
                br.ReadByte(); // active state
            }

            // Root children -> InternalNode<5> (32^3 = 32768 entries, bitmask = 512 ulongs)
            var leafOrigins = new List<Vector3Int>(256);
            for (uint c = 0; c < numChildren; c++)
            {
                int rx = br.ReadInt32();
                int ry = br.ReadInt32();
                int rz = br.ReadInt32();
                ReadInternalNode(br, new Vector3Int(rx, ry, rz), log2Dim: 5, childTotalLog2: 7, isHalf, compression, leafOrigins);
            }

            // Read LeafNode<3> value buffers in exact DFS topology order (OpenVDB buffer stream layout)
            bool useZip = (compression & CompressZip) != 0u;
            bool useActiveMask = (compression & CompressActiveMask) != 0u;
            int elemBytes = isHalf ? 2 : 4;
            int rawLeafBytes = 512 * elemBytes;

            for (int i = 0; i < leafOrigins.Count; i++)
            {
                var origin = leafOrigins[i];
                // LeafNode value mask (64 bytes = 8 ulongs = 512 bits)
                ulong[] valueMask = new ulong[8];
                for (int w = 0; w < 8; w++)
                    valueMask[w] = br.ReadUInt64();

                // Read leaf voxel values (v222+ includes optional half/zip/mask compression header)
                byte codec = 0;
                if (fileVersion >= 222)
                    codec = br.ReadByte();

                float[] voxels = new float[512];
                for (int k = 0; k < 512; k++)
                    voxels[k] = grid.BackgroundValue;

                if (codec == 6) // No data / constant background
                {
                    // All background
                }
                else
                {
                    byte[] rawBuf;
                    if (useZip)
                    {
                        int compressedLen = br.ReadInt32();
                        if (compressedLen > 0)
                        {
                            byte[] comp = br.ReadBytes(compressedLen);
                            rawBuf = DecompressZlib(comp, rawLeafBytes);
                        }
                        else
                        {
                            rawBuf = br.ReadBytes(rawLeafBytes);
                        }
                    }
                    else if (useActiveMask && codec == 1)
                    {
                        rawBuf = br.ReadBytes(rawLeafBytes);
                    }
                    else
                    {
                        rawBuf = br.ReadBytes(rawLeafBytes);
                    }

                    if (rawBuf != null && rawBuf.Length >= rawLeafBytes)
                    {
                        for (int k = 0; k < 512; k++)
                        {
                            voxels[k] = isHalf
                                ? Mathf.HalfToFloat(BitConverter.ToUInt16(rawBuf, k * 2))
                                : BitConverter.ToSingle(rawBuf, k * 4);
                        }
                    }
                }

                grid.Leaves[origin] = voxels;
                grid.MinIndex = Vector3Int.Min(grid.MinIndex, origin);
                grid.MaxIndex = Vector3Int.Max(grid.MaxIndex, origin + new Vector3Int(7, 7, 7));
            }

            return true;
        }

        private static void ReadInternalNode(
            BinaryReader br,
            Vector3Int origin,
            int log2Dim,
            int childTotalLog2,
            bool isHalf,
            uint compression,
            List<Vector3Int> leafOrigins)
        {
            int size = 1 << (3 * log2Dim);
            int wordCount = size >> 6;

            ulong[] childMask = new ulong[wordCount];
            for (int w = 0; w < wordCount; w++)
                childMask[w] = br.ReadUInt64();

            // Skip value mask
            for (int w = 0; w < wordCount; w++)
                br.ReadUInt64();

            // Skip internal node tile values (compressed or raw)
            int elemBytes = isHalf ? 2 : 4;
            int rawBytes = size * elemBytes;
            bool useZip = (compression & CompressZip) != 0u;
            if (useZip)
            {
                int compLen = br.ReadInt32();
                if (compLen > 0)
                    br.ReadBytes(compLen);
                else
                    br.ReadBytes(rawBytes);
            }
            else
            {
                br.ReadBytes(rawBytes);
            }

            int dim = 1 << log2Dim;
            int childStep = 1 << childTotalLog2;

            for (int w = 0; w < wordCount; w++)
            {
                ulong bits = childMask[w];
                if (bits == 0UL)
                    continue;

                for (int b = 0; b < 64; b++)
                {
                    if ((bits & (1UL << b)) == 0UL)
                        continue;

                    int idx = (w << 6) | b;
                    int oz = idx & (dim - 1);
                    int oy = (idx >> log2Dim) & (dim - 1);
                    int ox = idx >> (2 * log2Dim);
                    var childOrigin = new Vector3Int(
                        origin.x + ox * childStep,
                        origin.y + oy * childStep,
                        origin.z + oz * childStep);

                    if (log2Dim == 5)
                    {
                        // Recurse into InternalNode<4> (16^3, child is LeafNode<3> of size 8 = 2^3)
                        ReadInternalNode(br, childOrigin, log2Dim: 4, childTotalLog2: 3, isHalf, compression, leafOrigins);
                    }
                    else
                    {
                        // Child is LeafNode<3> (8^3); leaf topology mask is stored in DFS before buffers
                        // Skip leaf topology header (valueMask is read during buffer phase)
                        leafOrigins.Add(childOrigin);
                    }
                }
            }
        }

        private static byte[] DecompressZlib(byte[] zlibBytes, int expectedLen)
        {
            if (zlibBytes == null || zlibBytes.Length < 2)
                return null;

            // Strip 2-byte RFC 1950 zlib header (CMF, FLG) before raw DeflateStream
            int offset = 2;
            int len = Mathf.Max(0, zlibBytes.Length - offset);
            using var ms = new MemoryStream(zlibBytes, offset, len, writable: false);
            using var ds = new DeflateStream(ms, CompressionMode.Decompress);
            byte[] output = new byte[expectedLen];
            int total = 0;
            while (total < expectedLen)
            {
                int r = ds.Read(output, total, expectedLen - total);
                if (r <= 0)
                    break;
                total += r;
            }
            return output;
        }

        private struct MetaSummary
        {
            public string Name;
            public bool HasBBox;
            public Vector3Int BBoxMin;
            public Vector3Int BBoxMax;
        }

        private static MetaSummary ReadMetadataSummary(BinaryReader br)
        {
            var summary = new MetaSummary();
            uint count = br.ReadUInt32();
            for (uint i = 0; i < count; i++)
            {
                string key = ReadVdbString(br);
                string typeName = ReadVdbString(br);
                uint byteLen = br.ReadUInt32();
                byte[] payload = br.ReadBytes((int)byteLen);

                if (key == "name" && typeName == "string" && payload.Length > 0)
                    summary.Name = Encoding.UTF8.GetString(payload);
                else if (key == "file_bbox_min" && typeName == "vec3i" && payload.Length >= 12)
                {
                    summary.BBoxMin = new Vector3Int(
                        BitConverter.ToInt32(payload, 0),
                        BitConverter.ToInt32(payload, 4),
                        BitConverter.ToInt32(payload, 8));
                    summary.HasBBox = true;
                }
                else if (key == "file_bbox_max" && typeName == "vec3i" && payload.Length >= 12)
                {
                    summary.BBoxMax = new Vector3Int(
                        BitConverter.ToInt32(payload, 0),
                        BitConverter.ToInt32(payload, 4),
                        BitConverter.ToInt32(payload, 8));
                }
            }
            return summary;
        }

        private static void SkipMetadata(BinaryReader br)
        {
            uint count = br.ReadUInt32();
            for (uint i = 0; i < count; i++)
            {
                ReadVdbString(br);
                ReadVdbString(br);
                uint byteLen = br.ReadUInt32();
                if (byteLen > 0)
                    br.BaseStream.Seek(byteLen, SeekOrigin.Current);
            }
        }

        private static Vector3 ReadTransformVoxelSize(BinaryReader br)
        {
            string mapType = ReadVdbString(br);
            if (mapType == "UniformScaleMap")
            {
                double s = br.ReadDouble();
                // Skip remaining scale/inv/etc. (OpenVDB UniformScaleMap stores 4 doubles: scale, voxelSize, invScale, scaleSq -> actually Vec3d*3)
                br.ReadBytes(8 * 2); // y,z of scale Vec3d
                // Standard UniformScaleMap serialization: Vec3d mScaleValues, Vec3d mVoxelSize, Vec3d mScaleValuesInverse, Vec3d mInvScaleSqr, Vec3d mInvTwiceScale
                br.ReadBytes(8 * 12);
                float f = (float)Math.Max(Math.Abs(s), 1e-4);
                return new Vector3(f, f, f);
            }

            if (mapType == "UniformScaleTranslateMap" || mapType == "ScaleTranslateMap")
            {
                double sx = br.ReadDouble();
                double sy = br.ReadDouble();
                double sz = br.ReadDouble();
                // Skip remaining Vec3d fields (translation + cached inverses = 5 more Vec3d)
                br.ReadBytes(8 * 15);
                return new Vector3(
                    (float)Math.Max(Math.Abs(sx), 1e-4),
                    (float)Math.Max(Math.Abs(sy), 1e-4),
                    (float)Math.Max(Math.Abs(sz), 1e-4));
            }

            if (mapType == "AffineMap")
            {
                double[] mat = new double[16];
                for (int i = 0; i < 16; i++)
                    mat[i] = br.ReadDouble();
                float sx = (float)Math.Sqrt(mat[0] * mat[0] + mat[1] * mat[1] + mat[2] * mat[2]);
                float sy = (float)Math.Sqrt(mat[4] * mat[4] + mat[5] * mat[5] + mat[6] * mat[6]);
                float sz = (float)Math.Sqrt(mat[8] * mat[8] + mat[9] * mat[9] + mat[10] * mat[10]);
                return new Vector3(Mathf.Max(sx, 1e-4f), Mathf.Max(sy, 1e-4f), Mathf.Max(sz, 1e-4f));
            }

            return Vector3.one * 0.05f;
        }

        private static string ReadVdbString(BinaryReader br)
        {
            uint len = br.ReadUInt32();
            if (len == 0)
                return string.Empty;
            byte[] bytes = br.ReadBytes((int)len);
            return Encoding.UTF8.GetString(bytes);
        }
    }
}
