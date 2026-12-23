using System;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor.TerrainTools
{
    /// <summary>
    /// Computes deterministic Geometry, per-Chunk Geometry, and Surface content hashes for
    /// Unity TerrainData so VividTerrain can detect staleness and skip unaffected rebuild stages.
    /// </summary>
    internal static class VividTerrainContentHashUtility
    {
        private const uint GeometryHashSchemaVersion = 1u;
        private const uint SurfaceHashSchemaVersion = 1u;
        private const ulong FnvOffsetBasis = 14695981039346656037UL;
        private const ulong FnvPrime = 1099511628211UL;

        internal static string ComputeGeometryHash(
            TerrainData terrainData,
            in VividTerrainBakeSettings settings,
            float[,] heights = null,
            bool[,] holes = null)
        {
            if (terrainData == null)
            {
                return string.Empty;
            }

            int heightmapResolution = terrainData.heightmapResolution;
            if (heightmapResolution < 2)
            {
                return string.Empty;
            }

            heights ??= terrainData.GetHeights(0, 0, heightmapResolution, heightmapResolution);
            if (holes == null && terrainData.holesResolution > 0)
            {
                holes = terrainData.GetHoles(0, 0, terrainData.holesResolution, terrainData.holesResolution);
            }

            return ComputeGeometryHashFromRawData(
                terrainData.size,
                heightmapResolution,
                in settings,
                heights,
                holes);
        }

        /// <summary>
        /// Thread-safe geometry hash calculation over pre-snapshotted raw CPU arrays.
        /// </summary>
        internal static string ComputeGeometryHashFromRawData(
            Vector3 terrainSize,
            int heightmapResolution,
            in VividTerrainBakeSettings settings,
            float[,] heights,
            bool[,] holes)
        {
            if (heights == null || heightmapResolution < 2)
            {
                return string.Empty;
            }

            var hasher = new Hash128();
            AppendUInt(ref hasher, GeometryHashSchemaVersion);
            AppendUInt(ref hasher, VividTerrainData.CurrentBakeVersion);
            AppendBakeSettings(ref hasher, in settings);
            AppendVector3(ref hasher, terrainSize);
            hasher.Append(heightmapResolution);

            ulong heightMix = FnvOffsetBasis;
            for (int y = 0; y < heightmapResolution; y++)
            {
                for (int x = 0; x < heightmapResolution; x++)
                {
                    heightMix = MixUInt(heightMix, (uint) BitConverter.SingleToInt32Bits(heights[y, x]));
                }
            }

            AppendULong(ref hasher, heightMix);

            ulong holesMix = FnvOffsetBasis;
            if (holes != null)
            {
                int holesY = holes.GetLength(0);
                int holesX = holes.GetLength(1);
                hasher.Append(holesX);
                hasher.Append(holesY);
                for (int y = 0; y < holesY; y++)
                {
                    for (int x = 0; x < holesX; x++)
                    {
                        holesMix = MixByte(holesMix, holes[y, x] ? (byte) 1 : (byte) 0);
                    }
                }
            }
            else
            {
                hasher.Append(0);
                hasher.Append(0);
            }

            AppendULong(ref hasher, holesMix);
            return hasher.ToString();
        }

        internal static ulong ComputeChunkGeometryHash(
            float[,] heights,
            bool[,] holes,
            Vector3 terrainSize,
            int heightmapResolution,
            in VividTerrainBakeSettings settings,
            Vector2Int chunkCoordinate,
            Vector2Int heightmapSampleMin,
            Vector2Int heightmapSampleMax)
        {
            ulong hash = FnvOffsetBasis;
            hash = MixUInt(hash, GeometryHashSchemaVersion);
            hash = MixUInt(hash, VividTerrainData.CurrentBakeVersion);
            hash = MixInt(hash, settings.HeightSampleStride);
            hash = MixInt(hash, settings.ChunkQuadCount);
            hash = MixByte(hash, settings.OptimizeVertexCache ? (byte) 1 : (byte) 0);
            hash = MixInt(hash, settings.MaxMeshLODLevelCount);
            hash = MixFloat(hash, terrainSize.x);
            hash = MixFloat(hash, terrainSize.y);
            hash = MixFloat(hash, terrainSize.z);
            hash = MixInt(hash, heightmapResolution);
            hash = MixInt(hash, chunkCoordinate.x);
            hash = MixInt(hash, chunkCoordinate.y);
            hash = MixInt(hash, heightmapSampleMin.x);
            hash = MixInt(hash, heightmapSampleMin.y);
            hash = MixInt(hash, heightmapSampleMax.x);
            hash = MixInt(hash, heightmapSampleMax.y);

            // Include a 1-texel neighborhood around chunk samples because finite-difference normals read +/-1 neighbors.
            int minX = Mathf.Max(0, heightmapSampleMin.x - 1);
            int maxX = Mathf.Min(heightmapResolution - 1, heightmapSampleMax.x + 1);
            int minY = Mathf.Max(0, heightmapSampleMin.y - 1);
            int maxY = Mathf.Min(heightmapResolution - 1, heightmapSampleMax.y + 1);
            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    hash = MixFloat(hash, heights[y, x]);
                }
            }

            if (holes != null)
            {
                int holesResolutionY = holes.GetLength(0);
                int holesResolutionX = holes.GetLength(1);
                int heightmapQuadCount = Mathf.Max(1, heightmapResolution - 1);
                int holeStartX = Mathf.Clamp(
                    Mathf.FloorToInt(heightmapSampleMin.x / (float) heightmapQuadCount * holesResolutionX),
                    0,
                    holesResolutionX - 1);
                int holeStartY = Mathf.Clamp(
                    Mathf.FloorToInt(heightmapSampleMin.y / (float) heightmapQuadCount * holesResolutionY),
                    0,
                    holesResolutionY - 1);
                int holeEndX = Mathf.Clamp(
                    Mathf.CeilToInt(heightmapSampleMax.x / (float) heightmapQuadCount * holesResolutionX),
                    holeStartX + 1,
                    holesResolutionX);
                int holeEndY = Mathf.Clamp(
                    Mathf.CeilToInt(heightmapSampleMax.y / (float) heightmapQuadCount * holesResolutionY),
                    holeStartY + 1,
                    holesResolutionY);

                hash = MixInt(hash, holesResolutionX);
                hash = MixInt(hash, holesResolutionY);
                for (int y = holeStartY; y < holeEndY; y++)
                {
                    for (int x = holeStartX; x < holeEndX; x++)
                    {
                        hash = MixByte(hash, holes[y, x] ? (byte) 1 : (byte) 0);
                    }
                }
            }
            else
            {
                hash = MixInt(hash, 0);
            }

            return hash != 0UL ? hash : 1UL;
        }

        internal static string ComputeSurfaceHash(
            TerrainData terrainData,
            Material sourceMaterial,
            int compositeMaxResolution)
        {
            if (terrainData == null)
            {
                return string.Empty;
            }

            int resolvedCompositeMaxResolution = compositeMaxResolution > 0
                ? compositeMaxResolution
                : VividTerrainCompositeSource.DefaultMaxResolution;

            var hasher = new Hash128();
            AppendUInt(ref hasher, SurfaceHashSchemaVersion);
            AppendUInt(ref hasher, VividTerrainData.CurrentBakeVersion);
            AppendVector3(ref hasher, terrainData.size);
            hasher.Append(resolvedCompositeMaxResolution);
            AppendObjectIdentity(ref hasher, sourceMaterial);

            TerrainLayer[] layers = terrainData.terrainLayers;
            int layerCount = layers != null ? layers.Length : 0;
            hasher.Append(layerCount);
            for (int i = 0; i < layerCount; i++)
            {
                TerrainLayer layer = layers[i];
                if (layer == null)
                {
                    hasher.Append(0);
                    continue;
                }

                hasher.Append(1);
                AppendTextureIdentity(ref hasher, layer.diffuseTexture);
                AppendTextureIdentity(ref hasher, layer.normalMapTexture);
                AppendTextureIdentity(ref hasher, layer.maskMapTexture);
                AppendVector2(ref hasher, layer.tileSize);
                AppendVector2(ref hasher, layer.tileOffset);
                AppendColor(ref hasher, layer.specular);
                hasher.Append(layer.metallic);
                hasher.Append(layer.smoothness);
                hasher.Append(layer.normalScale);
            }

            int alphamapWidth = terrainData.alphamapWidth;
            int alphamapHeight = terrainData.alphamapHeight;
            int alphamapLayers = terrainData.alphamapLayers;
            hasher.Append(alphamapWidth);
            hasher.Append(alphamapHeight);
            hasher.Append(alphamapLayers);

            if (alphamapWidth > 0 && alphamapHeight > 0 && alphamapLayers > 0)
            {
                int hashedLayers = Mathf.Min(alphamapLayers, VividTerrainData.MaximumSurfaceLayerCount);
                ulong alphaMix = FnvOffsetBasis;
                const int rowBatchSize = 64;
                for (int firstRow = 0; firstRow < alphamapHeight; firstRow += rowBatchSize)
                {
                    int rowCount = Mathf.Min(rowBatchSize, alphamapHeight - firstRow);
                    float[,,] weights = terrainData.GetAlphamaps(0, firstRow, alphamapWidth, rowCount);
                    for (int y = 0; y < rowCount; y++)
                    {
                        for (int x = 0; x < alphamapWidth; x++)
                        {
                            for (int l = 0; l < hashedLayers; l++)
                            {
                                byte encoded = (byte) Mathf.RoundToInt(Mathf.Clamp01(weights[y, x, l]) * byte.MaxValue);
                                alphaMix = MixByte(alphaMix, encoded);
                            }
                        }
                    }
                }

                AppendULong(ref hasher, alphaMix);
            }

            return hasher.ToString();
        }

        internal static VividTerrainOutdatedFlags EvaluateOutdatedFlags(
            VividTerrainData bakedData,
            TerrainData sourceTerrainData,
            Material sourceMaterial,
            int compositeMaxResolution = 0)
        {
            if (bakedData == null || sourceTerrainData == null || !bakedData.IsValid)
            {
                return VividTerrainOutdatedFlags.All;
            }

            if (!bakedData.HasContentHashes)
            {
                return VividTerrainOutdatedFlags.None;
            }

            VividTerrainOutdatedFlags flags = VividTerrainOutdatedFlags.None;

            string currentGeometryHash = ComputeGeometryHash(sourceTerrainData, bakedData.BakeSettings);
            if (!string.Equals(bakedData.GeometryContentHash, currentGeometryHash, StringComparison.Ordinal))
            {
                flags |= VividTerrainOutdatedFlags.Geometry;
            }

            string currentSurfaceHash = ComputeSurfaceHash(sourceTerrainData, sourceMaterial, compositeMaxResolution);
            if (!string.Equals(bakedData.SurfaceContentHash, currentSurfaceHash, StringComparison.Ordinal))
            {
                flags |= VividTerrainOutdatedFlags.Surface;
            }

            return flags;
        }

        private static void AppendBakeSettings(ref Hash128 hasher, in VividTerrainBakeSettings settings)
        {
            hasher.Append(settings.HeightSampleStride);
            hasher.Append(settings.ChunkQuadCount);
            hasher.Append(settings.OptimizeVertexCache ? 1 : 0);
            hasher.Append(settings.MaxMeshLODLevelCount);
        }

        private static void AppendVector2(ref Hash128 hasher, Vector2 value)
        {
            hasher.Append(value.x);
            hasher.Append(value.y);
        }

        private static void AppendVector3(ref Hash128 hasher, Vector3 value)
        {
            hasher.Append(value.x);
            hasher.Append(value.y);
            hasher.Append(value.z);
        }

        private static void AppendColor(ref Hash128 hasher, Color value)
        {
            hasher.Append(value.r);
            hasher.Append(value.g);
            hasher.Append(value.b);
            hasher.Append(value.a);
        }

        private static void AppendObjectIdentity(ref Hash128 hasher, UnityEngine.Object obj)
        {
            if (obj == null)
            {
                hasher.Append(0);
                return;
            }

            hasher.Append(1);
            string assetPath = AssetDatabase.GetAssetPath(obj);
            if (!string.IsNullOrEmpty(assetPath))
            {
                hasher.Append(AssetDatabase.AssetPathToGUID(assetPath));
            }
            else
            {
                AppendULong(ref hasher, EntityId.ToULong(obj.GetEntityId()));
            }
        }

        private static void AppendTextureIdentity(ref Hash128 hasher, Texture2D texture)
        {
            if (texture == null)
            {
                hasher.Append(0);
                return;
            }

            hasher.Append(1);
            string assetPath = AssetDatabase.GetAssetPath(texture);
            if (!string.IsNullOrEmpty(assetPath))
            {
                hasher.Append(AssetDatabase.AssetPathToGUID(assetPath));
                Hash128 depHash = AssetDatabase.GetAssetDependencyHash(assetPath);
                hasher.Append(depHash.ToString());
            }
            else
            {
                AppendULong(ref hasher, EntityId.ToULong(texture.GetEntityId()));
                hasher.Append(texture.width);
                hasher.Append(texture.height);
            }
        }

        private static void AppendUInt(ref Hash128 hasher, uint value)
        {
            hasher.Append(ref value);
        }

        private static void AppendULong(ref Hash128 hasher, ulong value)
        {
            hasher.Append(ref value);
        }

        private static ulong MixByte(ulong hash, byte value)
        {
            hash ^= value;
            return hash * FnvPrime;
        }

        private static ulong MixInt(ulong hash, int value)
        {
            return MixUInt(hash, (uint) value);
        }

        private static ulong MixUInt(ulong hash, uint value)
        {
            hash ^= value;
            return hash * FnvPrime;
        }

        private static ulong MixFloat(ulong hash, float value)
        {
            return MixUInt(hash, (uint) BitConverter.SingleToInt32Bits(value));
        }
    }
}
