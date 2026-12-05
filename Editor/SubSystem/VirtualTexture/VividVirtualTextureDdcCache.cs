using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor
{
    /// <summary>
    /// Content-addressed Derived Data Cache (DDC) for compiled <c>.vividvt.stream</c> binaries.
    /// Stores stream files under <c>Library/VividRP/VTCache/&lt;contentHash&gt;.stream</c> so compiled
    /// binaries stay out of <c>Assets/</c> and Git, survive asset moves/renames, and skip redundant
    /// BCn/Zstd encoding when matching entries exist in local or optional shared read-only DDC.
    /// </summary>
    internal static class VividVirtualTextureDdcCache
    {
        internal const string LocalCacheRelativeFolder = "Library/VividRP/VTCache";
        internal const string SharedDdcEnvironmentVariable = "VIVIDRP_VT_SHARED_DDC";
        internal const string SharedDdcEditorPrefKey = "VividRP.VirtualTexture.SharedDdcDirectory";

        private const uint SidecarMagic = 0x43445456u; // "VTDC"
        private const int SidecarSchemaVersion = 1;

        internal static string GetProjectRoot()
        {
            return Path.GetFullPath(Path.Combine(Application.dataPath, ".."));
        }

        internal static string GetLocalStreamRelativePath(string contentHashHex, bool legacyRgba32 = false)
        {
            if (string.IsNullOrWhiteSpace(contentHashHex))
                throw new ArgumentException("Content hash must be non-empty.", nameof(contentHashHex));

            string prefix = legacyRgba32 ? "legacy_" : string.Empty;
            return $"{LocalCacheRelativeFolder}/{prefix}{contentHashHex}.stream";
        }

        internal static string ResolveAbsolutePath(string relativeOrAbsolutePath)
        {
            if (string.IsNullOrWhiteSpace(relativeOrAbsolutePath))
                return string.Empty;

            string normalized = relativeOrAbsolutePath.Replace('\\', '/');
            return Path.IsPathRooted(normalized)
                ? Path.GetFullPath(normalized)
                : Path.GetFullPath(Path.Combine(GetProjectRoot(), normalized));
        }

        internal static string GetSharedReadOnlyDdcDirectory()
        {
            string envDir = Environment.GetEnvironmentVariable(SharedDdcEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(envDir))
                return envDir.Trim();

            string prefDir = EditorPrefs.GetString(SharedDdcEditorPrefKey, string.Empty);
            return string.IsNullOrWhiteSpace(prefDir) ? string.Empty : prefDir.Trim();
        }

        internal static string ComputeContentHashHex(
            in VividVirtualTextureAssetBuilder.Parameters parameters,
            string desktopEncodingVersion,
            string gpuEncoderVersion,
            int pageSize,
            int borderSize,
            int pageCountX,
            int pageCountY,
            int mipCount,
            VividVirtualTextureLayerDescriptor[] layers)
        {
            using var sha = SHA256.Create();
            using var ms = new MemoryStream(512);
            using (var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                writer.Write(VividVirtualTextureBuiltData.CurrentContainerSchemaVersion);
                writer.Write(desktopEncodingVersion ?? string.Empty);
                writer.Write(gpuEncoderVersion ?? string.Empty);
                writer.Write((int)parameters.BuildProfile);
                if (parameters.BuildProfile == VividVirtualTextureBuildProfile.GPUDrivenSurface
                    || parameters.BuildProfile == VividVirtualTextureBuildProfile.SingleTextureLayer)
                {
                    writer.Write("LinearBaseColorToSRGB-v1");
                }
                if (parameters.BuildProfile == VividVirtualTextureBuildProfile.SingleTextureLayer)
                    writer.Write((int)parameters.SingleLayerSemantic);
                writer.Write(pageSize);
                writer.Write(borderSize);
                writer.Write(pageCountX);
                writer.Write(pageCountY);
                writer.Write(mipCount);
                writer.Write((int)parameters.AddressMode);
                writer.Write((int)parameters.StorageProfile);
                writer.Write((int)parameters.MaskStorage);
                writer.Write((int)parameters.BCQuality);
                writer.Write((int)parameters.StreamCompression);
                if (parameters.StreamCompression == VividVirtualTextureStreamCompression.Zstd)
                    writer.Write("Zstd-1.5.7");
                writer.Write(Mathf.Clamp(parameters.ZstdLevel > 0 ? parameters.ZstdLevel : 3, 1, 3));
                writer.Write(Mathf.Clamp(parameters.ChunkTargetKiB > 0 ? parameters.ChunkTargetKiB : 256, 128, 256));

                WriteColor32(writer, parameters.FallbackColor);
                WriteColor32(writer, parameters.NormalFallbackColor);
                WriteColor32(writer, parameters.MaskFallbackColor);

                int layerCount = layers?.Length ?? 0;
                writer.Write(layerCount);
                for (int i = 0; i < layerCount; i++)
                {
                    VividVirtualTextureLayerDescriptor layer = layers[i];
                    writer.Write((int)layer.Semantic);
                    writer.Write((int)layer.Format);
                    writer.Write(layer.SRGB);
                    writer.Write(layer.PhysicalGroup);
                    writer.Write((int)layer.Encoding);
                    WriteColor32(writer, layer.FallbackColor);
                }

                WriteTextureFingerprint(writer, parameters.SourceTexture);
                WriteTextureFingerprint(writer, parameters.NormalTexture);
                WriteTextureFingerprint(writer, parameters.MaskTexture);
            }

            byte[] digest = sha.ComputeHash(ms.GetBuffer(), 0, (int)ms.Length);
            var sb = new StringBuilder(32);
            for (int i = 0; i < 16; i++)
                sb.Append(digest[i].ToString("x2"));
            return sb.ToString();
        }

        internal static bool TryReadCachedDesktopMetadata(
            string localStreamRelativePath,
            uint expectedContentVersion,
            int expectedChunkCount,
            int expectedTileCount,
            out VividVirtualTextureChunkDescriptor[] chunks,
            out VividVirtualTextureTileDescriptor[] tiles,
            out long streamDataByteSize64)
        {
            chunks = null;
            tiles = null;
            streamDataByteSize64 = 0;

            string localStreamAbs = ResolveAbsolutePath(localStreamRelativePath);
            string localMetaAbs = GetSidecarMetadataPath(localStreamAbs);

            if (!File.Exists(localStreamAbs) || !File.Exists(localMetaAbs))
            {
                TryHydrateFromSharedDdc(localStreamAbs, localMetaAbs);
            }

            if (!File.Exists(localStreamAbs) || !File.Exists(localMetaAbs))
                return false;

            if (!TryReadSidecarMetadata(
                    localMetaAbs,
                    expectedContentVersion,
                    expectedChunkCount,
                    expectedTileCount,
                    out chunks,
                    out tiles,
                    out streamDataByteSize64))
            {
                return false;
            }

            if (!ValidateDesktopStreamHeader(
                    localStreamAbs,
                    streamDataByteSize64,
                    expectedContentVersion,
                    expectedChunkCount))
            {
                chunks = null;
                tiles = null;
                streamDataByteSize64 = 0;
                return false;
            }

            return true;
        }

        internal static void WriteDesktopMetadataAtomic(
            string localStreamAbsolutePath,
            uint contentVersion,
            long streamDataByteSize64,
            VividVirtualTextureChunkDescriptor[] chunks,
            VividVirtualTextureTileDescriptor[] tiles)
        {
            if (string.IsNullOrWhiteSpace(localStreamAbsolutePath) || chunks == null || tiles == null)
                return;

            string metaPath = GetSidecarMetadataPath(localStreamAbsolutePath);
            string dir = Path.GetDirectoryName(metaPath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            string tempPath = $"{metaPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: false))
                {
                    writer.Write(SidecarMagic);
                    writer.Write(SidecarSchemaVersion);
                    writer.Write(VividVirtualTextureBuiltData.CurrentContainerSchemaVersion);
                    writer.Write(contentVersion);
                    writer.Write(streamDataByteSize64);
                    writer.Write(chunks.Length);
                    for (int i = 0; i < chunks.Length; i++)
                    {
                        VividVirtualTextureChunkDescriptor c = chunks[i];
                        writer.Write(c.FirstMip);
                        writer.Write(c.MipCount);
                        writer.Write(c.FirstTile);
                        writer.Write(c.TileCount);
                        writer.Write(c.FileOffset);
                        writer.Write(c.StoredByteSize);
                        writer.Write(c.DecodedByteSize);
                        writer.Write((int)c.Compression);
                        writer.Write(c.DecodedPayloadCRC);
                        writer.Write((int)c.Flags);
                    }

                    writer.Write(tiles.Length);
                    for (int i = 0; i < tiles.Length; i++)
                    {
                        VividVirtualTextureTileDescriptor t = tiles[i];
                        writer.Write(t.Mip);
                        writer.Write(t.X);
                        writer.Write(t.Y);
                        writer.Write(t.ChunkIndex);
                        writer.Write(t.ByteOffset);
                        writer.Write(t.ByteSize);
                    }
                }

                MoveTempFileIntoPlace(tempPath, metaPath);
            }
            catch (IOException)
            {
                TryDeleteFileQuietly(tempPath);
            }
            catch (UnauthorizedAccessException)
            {
                TryDeleteFileQuietly(tempPath);
            }
        }

        internal static void MoveTempFileIntoPlace(string tempPath, string destinationPath)
        {
            if (string.IsNullOrWhiteSpace(tempPath) || string.IsNullOrWhiteSpace(destinationPath))
                return;

            string dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);

            try
            {
                File.Move(tempPath, destinationPath, overwrite: true);
            }
            catch (IOException)
            {
                if (File.Exists(destinationPath))
                {
                    TryDeleteFileQuietly(tempPath);
                    return;
                }
                throw;
            }
        }

        internal static bool TryEnsureStreamExistsFromSharedDdc(string localStreamAbsolutePath)
        {
            if (string.IsNullOrWhiteSpace(localStreamAbsolutePath))
                return false;
            if (File.Exists(localStreamAbsolutePath))
                return true;

            string localMetaAbs = GetSidecarMetadataPath(localStreamAbsolutePath);
            TryHydrateFromSharedDdc(localStreamAbsolutePath, localMetaAbs);
            return File.Exists(localStreamAbsolutePath);
        }

        private static string GetSidecarMetadataPath(string streamAbsolutePath)
        {
            return streamAbsolutePath + ".meta.bin";
        }

        private static void TryHydrateFromSharedDdc(string localStreamAbs, string localMetaAbs)
        {
            string sharedDir = GetSharedReadOnlyDdcDirectory();
            if (string.IsNullOrWhiteSpace(sharedDir) || !Directory.Exists(sharedDir))
                return;

            string streamFileName = Path.GetFileName(localStreamAbs);
            string metaFileName = Path.GetFileName(localMetaAbs);
            if (string.IsNullOrWhiteSpace(streamFileName) || string.IsNullOrWhiteSpace(metaFileName))
                return;

            string sharedStream = Path.Combine(sharedDir, streamFileName);
            string sharedMeta = Path.Combine(sharedDir, metaFileName);
            if (!File.Exists(sharedStream))
                return;

            string localDir = Path.GetDirectoryName(localStreamAbs);
            if (!string.IsNullOrWhiteSpace(localDir))
                Directory.CreateDirectory(localDir);

            string tempStream = $"{localStreamAbs}.{Guid.NewGuid():N}.tmp";
            string tempMeta = $"{localMetaAbs}.{Guid.NewGuid():N}.tmp";
            try
            {
                if (!File.Exists(localStreamAbs))
                {
                    File.Copy(sharedStream, tempStream, overwrite: true);
                    MoveTempFileIntoPlace(tempStream, localStreamAbs);
                }

                if (!File.Exists(localMetaAbs) && File.Exists(sharedMeta))
                {
                    File.Copy(sharedMeta, tempMeta, overwrite: true);
                    MoveTempFileIntoPlace(tempMeta, localMetaAbs);
                }
            }
            catch (IOException)
            {
                TryDeleteFileQuietly(tempStream);
                TryDeleteFileQuietly(tempMeta);
            }
            catch (UnauthorizedAccessException)
            {
                TryDeleteFileQuietly(tempStream);
                TryDeleteFileQuietly(tempMeta);
            }
        }

        private static bool TryReadSidecarMetadata(
            string metaPath,
            uint expectedContentVersion,
            int expectedChunkCount,
            int expectedTileCount,
            out VividVirtualTextureChunkDescriptor[] chunks,
            out VividVirtualTextureTileDescriptor[] tiles,
            out long streamDataByteSize64)
        {
            chunks = null;
            tiles = null;
            streamDataByteSize64 = 0;
            try
            {
                using var fs = new FileStream(metaPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var reader = new BinaryReader(fs, Encoding.UTF8, leaveOpen: false);

                if (reader.ReadUInt32() != SidecarMagic)
                    return false;
                if (reader.ReadInt32() != SidecarSchemaVersion)
                    return false;
                if (reader.ReadInt32() != VividVirtualTextureBuiltData.CurrentContainerSchemaVersion)
                    return false;
                if (reader.ReadUInt32() != expectedContentVersion)
                    return false;

                streamDataByteSize64 = reader.ReadInt64();
                if (streamDataByteSize64 <= 0)
                    return false;

                int chunkCount = reader.ReadInt32();
                if (chunkCount != expectedChunkCount || chunkCount < 0)
                    return false;

                chunks = new VividVirtualTextureChunkDescriptor[chunkCount];
                for (int i = 0; i < chunkCount; i++)
                {
                    int firstMip = reader.ReadInt32();
                    int mipCount = reader.ReadInt32();
                    int firstTileIndex = reader.ReadInt32();
                    int tileCount = reader.ReadInt32();
                    long byteOffset64 = reader.ReadInt64();
                    int byteSize = reader.ReadInt32();
                    int decodedByteSize = reader.ReadInt32();
                    var compression = (VividVirtualTextureStreamCompression)reader.ReadInt32();
                    uint crc = reader.ReadUInt32();
                    var flags = (VividVirtualTextureChunkFlags)reader.ReadInt32();
                    chunks[i] = new VividVirtualTextureChunkDescriptor(
                        firstMip,
                        mipCount,
                        firstTileIndex,
                        tileCount,
                        byteOffset64,
                        byteSize,
                        decodedByteSize,
                        compression,
                        crc,
                        flags);
                }

                int tileCountTotal = reader.ReadInt32();
                if (tileCountTotal != expectedTileCount || tileCountTotal < 0)
                    return false;

                tiles = new VividVirtualTextureTileDescriptor[tileCountTotal];
                for (int i = 0; i < tileCountTotal; i++)
                {
                    int mip = reader.ReadInt32();
                    int x = reader.ReadInt32();
                    int y = reader.ReadInt32();
                    int chunkIndex = reader.ReadInt32();
                    int byteOffset = reader.ReadInt32();
                    int byteSize = reader.ReadInt32();
                    tiles[i] = new VividVirtualTextureTileDescriptor(mip, x, y, chunkIndex, byteOffset, byteSize);
                }

                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is EndOfStreamException || ex is UnauthorizedAccessException)
            {
                chunks = null;
                tiles = null;
                streamDataByteSize64 = 0;
                return false;
            }
        }

        private static bool ValidateDesktopStreamHeader(
            string path,
            long expectedByteSize64,
            uint expectedContentVersion,
            int expectedChunkCount)
        {
            try
            {
                var header = new byte[32];
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (stream.Length != expectedByteSize64 || stream.Read(header, 0, header.Length) != header.Length)
                    return false;

                return header[0] == (byte)'V'
                       && header[1] == (byte)'I'
                       && header[2] == (byte)'V'
                       && header[3] == (byte)'I'
                       && header[4] == (byte)'D'
                       && header[5] == (byte)'V'
                       && header[6] == (byte)'T'
                       && header[7] == (byte)'2'
                       && BitConverter.ToInt32(header, 8) == VividVirtualTextureBuiltData.CurrentContainerSchemaVersion
                       && BitConverter.ToUInt32(header, 12) == expectedContentVersion
                       && BitConverter.ToInt32(header, 16) == expectedChunkCount;
            }
            catch (IOException)
            {
                return false;
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static void WriteColor32(BinaryWriter writer, Color32 color)
        {
            writer.Write(color.r);
            writer.Write(color.g);
            writer.Write(color.b);
            writer.Write(color.a);
        }

        private static void WriteTextureFingerprint(BinaryWriter writer, Texture2D texture)
        {
            if (texture == null)
            {
                writer.Write(false);
                return;
            }

            writer.Write(true);
            writer.Write(texture.width);
            writer.Write(texture.height);
            writer.Write((int)texture.graphicsFormat);
            writer.Write(texture.mipmapCount);
            writer.Write(texture.isDataSRGB);
            writer.Write(texture.imageContentsHash.ToString());

            string assetPath = AssetDatabase.GetAssetPath(texture);
            if (!string.IsNullOrEmpty(assetPath))
            {
                writer.Write(AssetDatabase.GetAssetDependencyHash(assetPath).ToString());
            }
            else
            {
                writer.Write(string.Empty);
            }
        }

        private static void TryDeleteFileQuietly(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                    File.Delete(path);
            }
            catch
            {
            }
        }
    }
}
