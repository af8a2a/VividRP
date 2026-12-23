using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using VividRP.Editor.GPUDriven;
using VividRP.Editor.GPUDriven.Meshlets;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;
using Object = UnityEngine.Object;

namespace VividRP.Editor.TerrainTools
{
    internal static class VividTerrainBaker
    {
        internal struct Parameters
        {
            public TerrainData SourceTerrainData;
            public Material SourceMaterial;
            public string SourceTerrainDataGUID;
            public long SourceTerrainDataLocalFileID;
            public VividTerrainBakeSettings Settings;
            public int CompositeMaxResolution;
            public Action<float, string> ProgressHandler;
            public Action<string> LogErrorHandler;
        }

        internal readonly struct IncrementalRebuildResult
        {
            public IncrementalRebuildResult(
                VividTerrainData data,
                int rebuiltChunkCount,
                int reusedChunkCount,
                bool rebuiltSurface,
                bool wasFullGeometryRebuild)
            {
                Data = data;
                RebuiltChunkCount = rebuiltChunkCount;
                ReusedChunkCount = reusedChunkCount;
                RebuiltSurface = rebuiltSurface;
                WasFullGeometryRebuild = wasFullGeometryRebuild;
            }

            public VividTerrainData Data { get; }

            public int RebuiltChunkCount { get; }

            public int ReusedChunkCount { get; }

            public bool RebuiltSurface { get; }

            public bool WasFullGeometryRebuild { get; }
        }

        internal sealed class AsyncGeometryBuildOutput
        {
            public string SourceTerrainDataGUID;
            public string SourceTerrainDataName;
            public int HeightmapResolution;
            public Vector3 TerrainSize;
            public Vector2Int ChunkGridSize;
            public VividTerrainBakeSettings Settings;
            public bool CanReuseExistingChunkGrid;
            public bool WasFullGeometryRebuild;
            public bool HasDirtyHeightmapRegion;
            public RectInt DirtyHeightmapRegion;
            public float[,] HeightsSnapshot;
            public string GeometryContentHash;
            public AsyncChunkOutput[] RebuiltChunks;
            public int ReusedChunkCount;
        }

        internal sealed class AsyncChunkOutput
        {
            public int ChunkIndex;
            public Vector2Int Coordinate;
            public Vector2Int HeightmapSampleMin;
            public Vector2Int HeightmapSampleMax;
            public Bounds LocalBounds;
            public ulong ContentHash;
            public VividMeshletCollectionBuilder.BuiltPayload MeshletPayload;
        }

        /// <summary>
        /// Thread-safe background worker entry point for terrain chunk meshlet building.
        /// Touches zero UnityEngine.Object / Mesh / AssetDatabase APIs.
        /// </summary>
        internal static AsyncGeometryBuildOutput BuildAsyncGeometryOnWorkerThread(
            string terrainName,
            string sourceTerrainDataGUID,
            long sourceTerrainDataLocalFileID,
            float[,] heights,
            bool[,] holes,
            Vector3 terrainSize,
            int heightmapResolution,
            VividTerrainBakeSettings settings,
            bool canReuseExistingChunkGrid,
            ulong[] existingChunkHashes,
            int[] explicitDirtyChunks,
            bool forceAllChunks,
            bool hasDirtyHeightmapRegion,
            RectInt dirtyHeightmapRegion,
            System.Threading.CancellationToken cancellationToken)
        {
            int sampleStride = settings.HeightSampleStride;
            int sampledQuadCount = Mathf.CeilToInt((heightmapResolution - 1) / (float) sampleStride);
            int chunkGridSizeX = Mathf.CeilToInt(sampledQuadCount / (float) settings.ChunkQuadCount);
            int chunkGridSizeY = Mathf.CeilToInt(sampledQuadCount / (float) settings.ChunkQuadCount);
            var chunkGridSize = new Vector2Int(chunkGridSizeX, chunkGridSizeY);
            int totalChunkCount = chunkGridSizeX * chunkGridSizeY;

            HashSet<int> explicitLookup = canReuseExistingChunkGrid && !forceAllChunks && explicitDirtyChunks != null && explicitDirtyChunks.Length > 0
                ? new HashSet<int>(explicitDirtyChunks)
                : null;

            var dirtyChunkInfos = new List<(int index, int x, int y, Vector2Int sampleMin, Vector2Int sampleMax, ulong hash)>();
            for (int chunkY = 0; chunkY < chunkGridSizeY; chunkY++)
            {
                for (int chunkX = 0; chunkX < chunkGridSizeX; chunkX++)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    int chunkIndex = chunkY * chunkGridSizeX + chunkX;
                    int sampleQuadStartX = chunkX * settings.ChunkQuadCount;
                    int sampleQuadStartY = chunkY * settings.ChunkQuadCount;
                    int quadCountX = Mathf.Min(settings.ChunkQuadCount, sampledQuadCount - sampleQuadStartX);
                    int quadCountY = Mathf.Min(settings.ChunkQuadCount, sampledQuadCount - sampleQuadStartY);
                    var sampleMin = new Vector2Int(
                        ToHeightmapSample(sampleQuadStartX, sampleStride, heightmapResolution),
                        ToHeightmapSample(sampleQuadStartY, sampleStride, heightmapResolution));
                    var sampleMax = new Vector2Int(
                        ToHeightmapSample(sampleQuadStartX + quadCountX, sampleStride, heightmapResolution),
                        ToHeightmapSample(sampleQuadStartY + quadCountY, sampleStride, heightmapResolution));

                    ulong chunkHash = VividTerrainContentHashUtility.ComputeChunkGeometryHash(
                        heights,
                        holes,
                        terrainSize,
                        heightmapResolution,
                        in settings,
                        new Vector2Int(chunkX, chunkY),
                        sampleMin,
                        sampleMax);

                    bool needsRebuild = !canReuseExistingChunkGrid
                        || forceAllChunks
                        || existingChunkHashes == null
                        || chunkIndex >= existingChunkHashes.Length
                        || existingChunkHashes[chunkIndex] == 0UL
                        || existingChunkHashes[chunkIndex] != chunkHash
                        || (explicitLookup != null && explicitLookup.Contains(chunkIndex));

                    if (needsRebuild)
                    {
                        dirtyChunkInfos.Add((chunkIndex, chunkX, chunkY, sampleMin, sampleMax, chunkHash));
                    }
                }
            }

            var rebuiltChunks = new AsyncChunkOutput[dirtyChunkInfos.Count];
            for (int i = 0; i < dirtyChunkInfos.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var info = dirtyChunkInfos[i];
                int sampleQuadStartX = info.x * settings.ChunkQuadCount;
                int sampleQuadStartY = info.y * settings.ChunkQuadCount;
                int quadCountX = Mathf.Min(settings.ChunkQuadCount, sampledQuadCount - sampleQuadStartX);
                int quadCountY = Mathf.Min(settings.ChunkQuadCount, sampledQuadCount - sampleQuadStartY);

                BuildRawChunkArrays(
                    heights,
                    holes,
                    terrainSize,
                    heightmapResolution,
                    sampleStride,
                    sampleQuadStartX,
                    sampleQuadStartY,
                    quadCountX,
                    quadCountY,
                    out Vector3[] vertices,
                    out Vector3[] normals,
                    out Vector4[] tangents,
                    out Vector2[] uvs,
                    out uint[] indices,
                    out Bounds rawBounds);

                VividMeshletCollectionBuilder.BuiltPayload payload = null;
                if (indices.Length > 0)
                {
                    var rawInput = new VividMeshletCollectionBuilder.RawMeshInput(
                        $"{terrainName}_Chunk_{info.x}_{info.y}",
                        vertices,
                        normals,
                        tangents,
                        uvs,
                        indices,
                        rawBounds);

                    payload = VividMeshletCollectionBuilder.BuildFromRawData(
                        in rawInput,
                        new VividMeshletCollectionBuilder.Parameters
                        {
                            SourceMeshGUID = sourceTerrainDataGUID,
                            SourceMeshLocalFileID = sourceTerrainDataLocalFileID,
                            SubMeshIndex = 0,
                            OptimizeVertexCache = settings.OptimizeVertexCache,
                            MaxMeshLODLevelCount = settings.MaxMeshLODLevelCount,
                            TargetError = 0.01f,
                            TargetErrorSloppy = 0.001f,
                            NormalWeight = VividMeshOptimizer.DefaultNormalWeight,
                            UVWeight = VividMeshOptimizer.DefaultUVWeight,
                            MinTriangleReductionPerStep = 0.8f,
                            DisableSloppySimplification = true,
                            PreserveFinestLODLevels = true,
                        });
                }

                rebuiltChunks[i] = new AsyncChunkOutput
                {
                    ChunkIndex = info.index,
                    Coordinate = new Vector2Int(info.x, info.y),
                    HeightmapSampleMin = info.sampleMin,
                    HeightmapSampleMax = info.sampleMax,
                    LocalBounds = VividMeshletVertexPacking.ExpandBoundsForQuantization(rawBounds),
                    ContentHash = info.hash,
                    MeshletPayload = payload,
                };
            }

            cancellationToken.ThrowIfCancellationRequested();

            string geometryHash = VividTerrainContentHashUtility.ComputeGeometryHashFromRawData(
                terrainSize,
                heightmapResolution,
                in settings,
                heights,
                holes);

            return new AsyncGeometryBuildOutput
            {
                SourceTerrainDataGUID = sourceTerrainDataGUID ?? string.Empty,
                SourceTerrainDataName = terrainName ?? string.Empty,
                HeightmapResolution = heightmapResolution,
                TerrainSize = terrainSize,
                ChunkGridSize = chunkGridSize,
                Settings = settings,
                CanReuseExistingChunkGrid = canReuseExistingChunkGrid,
                WasFullGeometryRebuild = !canReuseExistingChunkGrid || forceAllChunks || rebuiltChunks.Length == totalChunkCount,
                HasDirtyHeightmapRegion = hasDirtyHeightmapRegion,
                DirtyHeightmapRegion = dirtyHeightmapRegion,
                HeightsSnapshot = heights,
                GeometryContentHash = geometryHash,
                RebuiltChunks = rebuiltChunks,
                ReusedChunkCount = totalChunkCount - rebuiltChunks.Length,
            };
        }

        /// <summary>
        /// Main-thread commit for an AsyncGeometryBuildOutput built on a worker thread.
        /// </summary>
        internal static IncrementalRebuildResult CommitAsyncGeometryBuildOutput(
            VividTerrainData targetData,
            AsyncGeometryBuildOutput output)
        {
            if (targetData == null)
            {
                throw new ArgumentNullException(nameof(targetData));
            }

            if (output == null)
            {
                throw new ArgumentNullException(nameof(output));
            }

            string assetPath = AssetDatabase.GetAssetPath(targetData);
            if (string.IsNullOrWhiteSpace(assetPath))
            {
                throw new InvalidOperationException(
                    $"VividTerrainData '{targetData.name}' is not a persistent asset.");
            }

            assetPath = assetPath.Replace('\\', '/');
            int totalChunkCount = output.ChunkGridSize.x * output.ChunkGridSize.y;
            bool canReuseGrid = output.CanReuseExistingChunkGrid
                && targetData.ChunkGridSize == output.ChunkGridSize
                && targetData.Chunks.Count == totalChunkCount;

            var updatedChunks = new VividTerrainChunkData[totalChunkCount];
            if (canReuseGrid)
            {
                for (int i = 0; i < totalChunkCount; i++)
                {
                    updatedChunks[i] = targetData.Chunks[i];
                }
            }

            var newlyCreatedSubAssets = new List<Object>();
            var obsoleteSubAssets = new List<Object>();

            for (int i = 0; i < output.RebuiltChunks.Length; i++)
            {
                AsyncChunkOutput built = output.RebuiltChunks[i];
                VividMeshletCollectionAsset meshletAsset = null;
                if (built.MeshletPayload != null)
                {
                    meshletAsset = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                    meshletAsset.name = $"Chunk_{built.Coordinate.x}_{built.Coordinate.y}_Meshlets";
                    VividMeshletCollectionBuilder.ApplyBuiltPayload(meshletAsset, built.MeshletPayload);
                    newlyCreatedSubAssets.Add(meshletAsset);
                }

                if (canReuseGrid)
                {
                    VividMeshletCollectionAsset oldMeshlets = targetData.Chunks[built.ChunkIndex].MeshletCollection;
                    if (oldMeshlets != null)
                    {
                        obsoleteSubAssets.Add(oldMeshlets);
                    }
                }

                updatedChunks[built.ChunkIndex] = new VividTerrainChunkData(
                    built.Coordinate,
                    built.HeightmapSampleMin,
                    built.HeightmapSampleMax,
                    built.LocalBounds,
                    meshletAsset,
                    built.ContentHash);
            }

            if (!canReuseGrid)
            {
                Object[] allExistingSubAssets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
                for (int i = 0; i < allExistingSubAssets.Length; i++)
                {
                    Object subAsset = allExistingSubAssets[i];
                    if (subAsset != null && subAsset != targetData)
                    {
                        obsoleteSubAssets.Add(subAsset);
                    }
                }
            }

            Texture2D normalizedHeightTexture;
            if (canReuseGrid
                && targetData.NormalizedHeightTexture != null
                && targetData.NormalizedHeightTexture.width == output.HeightmapResolution
                && targetData.NormalizedHeightTexture.height == output.HeightmapResolution
                && targetData.NormalizedHeightTexture.graphicsFormat == GraphicsFormat.R16_UNorm)
            {
                normalizedHeightTexture = targetData.NormalizedHeightTexture;
                UpdateNormalizedHeightTextureInPlace(
                    normalizedHeightTexture,
                    output.HeightsSnapshot,
                    output.HasDirtyHeightmapRegion && !output.WasFullGeometryRebuild,
                    output.DirtyHeightmapRegion);
            }
            else
            {
                normalizedHeightTexture = CreateNormalizedHeightTexture(output.SourceTerrainDataName, output.HeightsSnapshot);
                newlyCreatedSubAssets.Add(normalizedHeightTexture);
                if (canReuseGrid && targetData.NormalizedHeightTexture != null)
                {
                    obsoleteSubAssets.Add(targetData.NormalizedHeightTexture);
                }
            }

            Bounds terrainBounds = CalculateTerrainBounds(updatedChunks, output.TerrainSize);
            targetData.UpdateGeometryData(
                output.SourceTerrainDataGUID,
                output.SourceTerrainDataName,
                output.HeightmapResolution,
                output.TerrainSize,
                terrainBounds,
                output.ChunkGridSize,
                output.Settings,
                updatedChunks,
                normalizedHeightTexture,
                output.GeometryContentHash);

            for (int i = 0; i < obsoleteSubAssets.Count; i++)
            {
                Object oldSub = obsoleteSubAssets[i];
                if (oldSub != null)
                {
                    AssetDatabase.RemoveObjectFromAsset(oldSub);
                    Object.DestroyImmediate(oldSub, allowDestroyingAssets: true);
                }
            }

            for (int i = 0; i < newlyCreatedSubAssets.Count; i++)
            {
                Object newSub = newlyCreatedSubAssets[i];
                if (newSub != null)
                {
                    AssetDatabase.AddObjectToAsset(newSub, targetData);
                }
            }

            EditorUtility.SetDirty(targetData);
            AssetDatabase.SaveAssetIfDirty(targetData);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
            VividTerrainData reloaded = AssetDatabase.LoadAssetAtPath<VividTerrainData>(assetPath) ?? targetData;
            return new IncrementalRebuildResult(
                reloaded,
                output.RebuiltChunks.Length,
                output.ReusedChunkCount,
                rebuiltSurface: false,
                output.WasFullGeometryRebuild);
        }

        internal static bool CanReuseChunkGridForAsync(
            VividTerrainData existingData,
            TerrainData sourceTerrainData,
            in VividTerrainBakeSettings settings)
        {
            if (existingData == null || sourceTerrainData == null || sourceTerrainData.heightmapResolution < 2)
            {
                return false;
            }

            int sampleStride = settings.HeightSampleStride;
            int sampledQuadCount = Mathf.CeilToInt((sourceTerrainData.heightmapResolution - 1) / (float) sampleStride);
            var chunkGridSize = new Vector2Int(
                Mathf.CeilToInt(sampledQuadCount / (float) settings.ChunkQuadCount),
                Mathf.CeilToInt(sampledQuadCount / (float) settings.ChunkQuadCount));
            return CanReuseExistingChunkGrid(
                existingData,
                sourceTerrainData,
                in settings,
                chunkGridSize,
                chunkGridSize.x * chunkGridSize.y);
        }

        internal static bool[,] ReadHolesSnapshot(TerrainData terrainData)
        {
            return ReadHoles(terrainData);
        }

        internal static VividTerrainData BakeToAsset(string assetPath, in Parameters parameters)
        {
            if (string.IsNullOrWhiteSpace(assetPath))
            {
                throw new ArgumentException("A terrain asset path is required.", nameof(assetPath));
            }

            assetPath = assetPath.Replace('\\', '/');
            if (AssetDatabase.LoadMainAssetAtPath(assetPath) != null)
            {
                throw new InvalidOperationException($"An asset already exists at '{assetPath}'.");
            }

            var data = ScriptableObject.CreateInstance<VividTerrainData>();
            data.name = System.IO.Path.GetFileNameWithoutExtension(assetPath);
            bool mainAssetCreated = false;
            var createdVirtualTexturePaths = new List<string>();

            try
            {
                Parameters generateParameters = parameters;
                Action<float, string> progressHandler = parameters.ProgressHandler;
                generateParameters.ProgressHandler = (progress, message) =>
                    progressHandler?.Invoke(progress * 0.6f, message);
                Generate(data, generateParameters);
                progressHandler?.Invoke(0.6f, "Building terrain streamed virtual textures");
                BuildStreamedVirtualTextures(
                    data,
                    parameters.SourceTerrainData,
                    parameters.SourceTerrainDataGUID,
                    assetPath,
                    parameters.CompositeMaxResolution,
                    progressHandler,
                    createdVirtualTexturePaths,
                    reuseExistingAssets: false,
                    existingData: null);
                AssetDatabase.CreateAsset(data, assetPath);
                mainAssetCreated = true;

                if (data.NormalizedHeightTexture != null)
                    AssetDatabase.AddObjectToAsset(data.NormalizedHeightTexture, data);

                for (int chunkIndex = 0; chunkIndex < data.Chunks.Count; chunkIndex++)
                {
                    VividMeshletCollectionAsset meshlets = data.Chunks[chunkIndex].MeshletCollection;
                    if (meshlets != null)
                    {
                        AssetDatabase.AddObjectToAsset(meshlets, data);
                    }
                }

                EditorUtility.SetDirty(data);
                AssetDatabase.SaveAssetIfDirty(data);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                return AssetDatabase.LoadAssetAtPath<VividTerrainData>(assetPath);
            }
            catch
            {
                if (mainAssetCreated)
                {
                    AssetDatabase.DeleteAsset(assetPath);
                }
                else
                {
                    DestroyGeneratedData(data);
                }

                DeleteCreatedAssets(createdVirtualTexturePaths);

                throw;
            }
        }

        internal static VividTerrainData RebuildAssetInPlace(
            VividTerrainData targetData,
            in Parameters parameters)
        {
            if (targetData == null)
            {
                throw new ArgumentNullException(nameof(targetData));
            }

            string assetPath = AssetDatabase.GetAssetPath(targetData);
            if (string.IsNullOrWhiteSpace(assetPath))
            {
                throw new InvalidOperationException(
                    $"VividTerrainData '{targetData.name}' is not a persistent asset and cannot be rebuilt in place."
                );
            }

            assetPath = assetPath.Replace('\\', '/');
            var stagingData = ScriptableObject.CreateInstance<VividTerrainData>();
            stagingData.name = targetData.name;
            var createdVirtualTexturePaths = new List<string>();
            bool transferredOwnershipToTarget = false;

            try
            {
                Parameters generateParameters = parameters;
                Action<float, string> progressHandler = parameters.ProgressHandler;
                generateParameters.ProgressHandler = (progress, message) =>
                    progressHandler?.Invoke(progress * 0.6f, message);
                Generate(stagingData, generateParameters);

                progressHandler?.Invoke(0.6f, "Refreshing terrain streamed virtual textures");
                BuildStreamedVirtualTextures(
                    stagingData,
                    parameters.SourceTerrainData,
                    parameters.SourceTerrainDataGUID,
                    assetPath,
                    parameters.CompositeMaxResolution,
                    progressHandler,
                    createdVirtualTexturePaths,
                    reuseExistingAssets: true,
                    existingData: targetData);

                Object[] allSubAssets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
                var obsoleteSubAssets = new List<Object>();
                for (int i = 0; i < allSubAssets.Length; i++)
                {
                    Object subAsset = allSubAssets[i];
                    if (subAsset != null && subAsset != targetData)
                    {
                        obsoleteSubAssets.Add(subAsset);
                    }
                }

                CopyDataFromStaging(stagingData, targetData);
                transferredOwnershipToTarget = true;

                for (int i = 0; i < obsoleteSubAssets.Count; i++)
                {
                    AssetDatabase.RemoveObjectFromAsset(obsoleteSubAssets[i]);
                    Object.DestroyImmediate(obsoleteSubAssets[i], allowDestroyingAssets: true);
                }

                if (targetData.NormalizedHeightTexture != null)
                {
                    AssetDatabase.AddObjectToAsset(targetData.NormalizedHeightTexture, targetData);
                }

                for (int chunkIndex = 0; chunkIndex < targetData.Chunks.Count; chunkIndex++)
                {
                    VividMeshletCollectionAsset meshlets = targetData.Chunks[chunkIndex].MeshletCollection;
                    if (meshlets != null)
                    {
                        AssetDatabase.AddObjectToAsset(meshlets, targetData);
                    }
                }

                EditorUtility.SetDirty(targetData);
                AssetDatabase.SaveAssetIfDirty(targetData);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                return AssetDatabase.LoadAssetAtPath<VividTerrainData>(assetPath);
            }
            catch
            {
                if (!transferredOwnershipToTarget)
                {
                    DestroyGeneratedData(stagingData);
                    stagingData = null;
                }

                DeleteCreatedAssets(createdVirtualTexturePaths);
                throw;
            }
            finally
            {
                if (stagingData != null)
                {
                    Object.DestroyImmediate(stagingData);
                }
            }
        }

        internal static IncrementalRebuildResult RebuildIncrementalInPlace(
            VividTerrainData targetData,
            in Parameters parameters,
            VividTerrainOutdatedFlags requestedFlags,
            IReadOnlyCollection<int> dirtyChunkIndices = null,
            bool forceAllChunks = false,
            bool hasDirtyHeightmapRegion = false,
            RectInt dirtyHeightmapRegion = default)
        {
            if (targetData == null)
            {
                throw new ArgumentNullException(nameof(targetData));
            }

            TerrainData terrainData = parameters.SourceTerrainData;
            if (terrainData == null)
            {
                throw new ArgumentNullException(nameof(parameters.SourceTerrainData));
            }

            string assetPath = AssetDatabase.GetAssetPath(targetData);
            if (string.IsNullOrWhiteSpace(assetPath))
            {
                throw new InvalidOperationException(
                    $"VividTerrainData '{targetData.name}' is not a persistent asset and cannot be rebuilt incrementally."
                );
            }

            int heightmapResolution = terrainData.heightmapResolution;
            if (heightmapResolution < 2)
            {
                throw new InvalidOperationException(
                    $"TerrainData '{terrainData.name}' has invalid heightmap resolution {heightmapResolution}."
                );
            }

            assetPath = assetPath.Replace('\\', '/');
            VividTerrainBakeSettings settings = new(
                parameters.Settings.HeightSampleStride,
                parameters.Settings.ChunkQuadCount,
                parameters.Settings.OptimizeVertexCache,
                parameters.Settings.MaxMeshLODLevelCount
            );
            int sampleStride = settings.HeightSampleStride;
            int sampledQuadCount = Mathf.CeilToInt((heightmapResolution - 1) / (float) sampleStride);
            int chunkGridSizeX = Mathf.CeilToInt(sampledQuadCount / (float) settings.ChunkQuadCount);
            int chunkGridSizeY = Mathf.CeilToInt(sampledQuadCount / (float) settings.ChunkQuadCount);
            var chunkGridSize = new Vector2Int(chunkGridSizeX, chunkGridSizeY);
            int totalChunkCount = chunkGridSizeX * chunkGridSizeY;

            bool sizeChanged = targetData.Size != terrainData.size;
            bool canReuseChunkGrid = CanReuseExistingChunkGrid(
                targetData,
                terrainData,
                in settings,
                chunkGridSize,
                totalChunkCount);

            VividTerrainOutdatedFlags effectiveFlags = requestedFlags;
            if (!canReuseChunkGrid)
            {
                effectiveFlags |= VividTerrainOutdatedFlags.Geometry;
                forceAllChunks = true;
            }

            if (sizeChanged)
            {
                effectiveFlags |= VividTerrainOutdatedFlags.Surface;
            }

            if (effectiveFlags == VividTerrainOutdatedFlags.None)
            {
                return new IncrementalRebuildResult(
                    targetData,
                    rebuiltChunkCount: 0,
                    reusedChunkCount: targetData.Chunks.Count,
                    rebuiltSurface: false,
                    wasFullGeometryRebuild: false);
            }

            bool rebuildGeometry = (effectiveFlags & VividTerrainOutdatedFlags.Geometry) != 0;
            bool rebuildSurface = (effectiveFlags & VividTerrainOutdatedFlags.Surface) != 0;
            int rebuiltChunkCount = 0;
            int reusedChunkCount = targetData.Chunks.Count;
            bool wasFullGeometryRebuild = false;

            var newlyCreatedSubAssets = new List<Object>();
            var obsoleteSubAssets = new List<Object>();
            var createdVirtualTexturePaths = new List<string>();
            bool committedSubAssets = false;

            try
            {
                if (rebuildGeometry)
                {
                    float[,] heights = terrainData.GetHeights(0, 0, heightmapResolution, heightmapResolution);
                    bool[,] holes = ReadHoles(terrainData);
                    Vector3 terrainSize = terrainData.size;

                    var chunksToRebuild = ResolveDirtyChunkSet(
                        targetData,
                        heights,
                        holes,
                        terrainSize,
                        heightmapResolution,
                        in settings,
                        sampledQuadCount,
                        chunkGridSize,
                        canReuseChunkGrid,
                        forceAllChunks,
                        dirtyChunkIndices,
                        out ulong[] computedChunkHashes);

                    wasFullGeometryRebuild = !canReuseChunkGrid || forceAllChunks || chunksToRebuild.Count == totalChunkCount;
                    var updatedChunks = new VividTerrainChunkData[totalChunkCount];
                    rebuiltChunkCount = 0;
                    reusedChunkCount = 0;

                    int progressIndex = 0;
                    int progressTotal = Mathf.Max(1, chunksToRebuild.Count);
                    float geometryProgressWeight = rebuildSurface ? 0.6f : 1.0f;

                    for (int chunkY = 0; chunkY < chunkGridSizeY; chunkY++)
                    {
                        for (int chunkX = 0; chunkX < chunkGridSizeX; chunkX++)
                        {
                            int chunkIndex = chunkY * chunkGridSizeX + chunkX;
                            if (!chunksToRebuild.Contains(chunkIndex))
                            {
                                updatedChunks[chunkIndex] = targetData.Chunks[chunkIndex];
                                reusedChunkCount++;
                                continue;
                            }

                            parameters.ProgressHandler?.Invoke(
                                progressIndex / (float) progressTotal * geometryProgressWeight,
                                $"Rebuilding terrain chunk ({chunkX}, {chunkY}) [{progressIndex + 1}/{progressTotal}]");

                            VividTerrainChunkData rebuiltChunk = BakeSingleChunk(
                                terrainData.name,
                                parameters.SourceTerrainDataGUID,
                                parameters.SourceTerrainDataLocalFileID,
                                heights,
                                holes,
                                terrainSize,
                                heightmapResolution,
                                in settings,
                                sampledQuadCount,
                                chunkX,
                                chunkY,
                                computedChunkHashes[chunkIndex],
                                parameters.LogErrorHandler);

                            if (rebuiltChunk.MeshletCollection != null)
                            {
                                newlyCreatedSubAssets.Add(rebuiltChunk.MeshletCollection);
                            }

                            if (canReuseChunkGrid)
                            {
                                VividMeshletCollectionAsset previousMeshlets = targetData.Chunks[chunkIndex].MeshletCollection;
                                if (previousMeshlets != null)
                                {
                                    obsoleteSubAssets.Add(previousMeshlets);
                                }
                            }

                            updatedChunks[chunkIndex] = rebuiltChunk;
                            rebuiltChunkCount++;
                            progressIndex++;
                        }
                    }

                    if (!canReuseChunkGrid)
                    {
                        Object[] allExistingSubAssets = AssetDatabase.LoadAllAssetsAtPath(assetPath);
                        for (int i = 0; i < allExistingSubAssets.Length; i++)
                        {
                            Object subAsset = allExistingSubAssets[i];
                            if (subAsset != null && subAsset != targetData)
                            {
                                obsoleteSubAssets.Add(subAsset);
                            }
                        }
                    }

                    Texture2D normalizedHeightTexture;
                    if (canReuseChunkGrid && targetData.NormalizedHeightTexture != null)
                    {
                        normalizedHeightTexture = targetData.NormalizedHeightTexture;
                        UpdateNormalizedHeightTextureInPlace(
                            normalizedHeightTexture,
                            heights,
                            hasDirtyHeightmapRegion && !wasFullGeometryRebuild,
                            dirtyHeightmapRegion);
                    }
                    else
                    {
                        normalizedHeightTexture = CreateNormalizedHeightTexture(terrainData.name, heights);
                        newlyCreatedSubAssets.Add(normalizedHeightTexture);
                        if (canReuseChunkGrid && targetData.NormalizedHeightTexture != null)
                        {
                            obsoleteSubAssets.Add(targetData.NormalizedHeightTexture);
                        }
                    }

                    Bounds terrainBounds = CalculateTerrainBounds(updatedChunks, terrainSize);
                    string geometryHash = VividTerrainContentHashUtility.ComputeGeometryHash(
                        terrainData,
                        in settings,
                        heights,
                        holes);

                    targetData.UpdateGeometryData(
                        parameters.SourceTerrainDataGUID,
                        terrainData.name,
                        heightmapResolution,
                        terrainSize,
                        terrainBounds,
                        chunkGridSize,
                        settings,
                        updatedChunks,
                        normalizedHeightTexture,
                        geometryHash);

                    for (int i = 0; i < obsoleteSubAssets.Count; i++)
                    {
                        Object oldSub = obsoleteSubAssets[i];
                        if (oldSub != null)
                        {
                            AssetDatabase.RemoveObjectFromAsset(oldSub);
                            Object.DestroyImmediate(oldSub, allowDestroyingAssets: true);
                        }
                    }

                    for (int i = 0; i < newlyCreatedSubAssets.Count; i++)
                    {
                        Object newSub = newlyCreatedSubAssets[i];
                        if (newSub != null)
                        {
                            AssetDatabase.AddObjectToAsset(newSub, targetData);
                        }
                    }

                    committedSubAssets = true;
                }

                if (rebuildSurface)
                {
                    float surfaceProgressStart = rebuildGeometry ? 0.6f : 0.0f;
                    Action<float, string> progressHandler = parameters.ProgressHandler;
                    Action<float, string> surfaceProgress = progressHandler != null
                        ? (progress, message) => progressHandler(
                            Mathf.Lerp(surfaceProgressStart, 1.0f, progress),
                            message)
                        : null;

                    VividTerrainLayerData[] capturedLayers = CaptureLayers(terrainData.terrainLayers);
                    var surfaceStaging = ScriptableObject.CreateInstance<VividTerrainData>();
                    try
                    {
                        surfaceStaging.Initialize(
                            parameters.SourceTerrainDataGUID,
                            terrainData.name,
                            heightmapResolution,
                            terrainData.size,
                            targetData.LocalBounds,
                            targetData.ChunkGridSize,
                            settings,
                            parameters.SourceMaterial,
                            capturedLayers,
                            Array.Empty<VividTerrainChunkData>(),
                            CaptureControlMaps(terrainData),
                            null);

                        BuildStreamedVirtualTextures(
                            surfaceStaging,
                            terrainData,
                            parameters.SourceTerrainDataGUID,
                            assetPath,
                            parameters.CompositeMaxResolution,
                            surfaceProgress,
                            createdVirtualTexturePaths,
                            reuseExistingAssets: true,
                            existingData: targetData);

                        var finalLayers = new VividTerrainLayerData[surfaceStaging.Layers.Count];
                        var layerVts = new VividVirtualTextureAsset[surfaceStaging.Layers.Count];
                        for (int i = 0; i < finalLayers.Length; i++)
                        {
                            finalLayers[i] = surfaceStaging.Layers[i];
                            layerVts[i] = finalLayers[i].StreamedVirtualTexture;
                        }

                        var finalControls = new Texture2D[surfaceStaging.ControlMaps.Count];
                        for (int i = 0; i < finalControls.Length; i++)
                        {
                            finalControls[i] = surfaceStaging.ControlMaps[i];
                        }

                        var finalControlVts = new VividVirtualTextureAsset[surfaceStaging.ControlVirtualTextures.Count];
                        for (int i = 0; i < finalControlVts.Length; i++)
                        {
                            finalControlVts[i] = surfaceStaging.ControlVirtualTextures[i];
                        }

                        string surfaceHash = VividTerrainContentHashUtility.ComputeSurfaceHash(
                            terrainData,
                            parameters.SourceMaterial,
                            parameters.CompositeMaxResolution);

                        targetData.UpdateSurfaceData(
                            parameters.SourceMaterial,
                            finalLayers,
                            finalControls,
                            layerVts,
                            finalControlVts,
                            surfaceStaging.CompositeVirtualTexture,
                            surfaceHash);
                    }
                    finally
                    {
                        Object.DestroyImmediate(surfaceStaging);
                    }
                }

                parameters.ProgressHandler?.Invoke(1.0f, "Terrain rebuild complete");
                EditorUtility.SetDirty(targetData);
                AssetDatabase.SaveAssetIfDirty(targetData);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                VividTerrainData reloaded = AssetDatabase.LoadAssetAtPath<VividTerrainData>(assetPath) ?? targetData;
                return new IncrementalRebuildResult(
                    reloaded,
                    rebuiltChunkCount,
                    reusedChunkCount,
                    rebuildSurface,
                    wasFullGeometryRebuild);
            }
            catch
            {
                if (!committedSubAssets)
                {
                    for (int i = 0; i < newlyCreatedSubAssets.Count; i++)
                    {
                        if (newlyCreatedSubAssets[i] != null)
                        {
                            Object.DestroyImmediate(newlyCreatedSubAssets[i]);
                        }
                    }
                }

                DeleteCreatedAssets(createdVirtualTexturePaths);
                throw;
            }
        }

        internal static void Generate(VividTerrainData destination, in Parameters parameters)
        {
            if (destination == null)
            {
                throw new ArgumentNullException(nameof(destination));
            }

            TerrainData terrainData = parameters.SourceTerrainData;
            if (terrainData == null)
            {
                throw new ArgumentNullException(nameof(parameters.SourceTerrainData));
            }

            int heightmapResolution = terrainData.heightmapResolution;
            if (heightmapResolution < 2)
            {
                throw new InvalidOperationException(
                    $"TerrainData '{terrainData.name}' has invalid heightmap resolution {heightmapResolution}."
                );
            }

            VividTerrainBakeSettings settings = new(
                parameters.Settings.HeightSampleStride,
                parameters.Settings.ChunkQuadCount,
                parameters.Settings.OptimizeVertexCache,
                parameters.Settings.MaxMeshLODLevelCount
            );
            int sampleStride = settings.HeightSampleStride;
            int sampledQuadCount = Mathf.CeilToInt((heightmapResolution - 1) / (float) sampleStride);
            int chunkGridSizeX = Mathf.CeilToInt(sampledQuadCount / (float) settings.ChunkQuadCount);
            int chunkGridSizeY = Mathf.CeilToInt(sampledQuadCount / (float) settings.ChunkQuadCount);
            var chunkGridSize = new Vector2Int(chunkGridSizeX, chunkGridSizeY);

            float[,] heights = terrainData.GetHeights(0, 0, heightmapResolution, heightmapResolution);
            bool[,] holes = ReadHoles(terrainData);
            Vector3 terrainSize = terrainData.size;
            var chunks = new List<VividTerrainChunkData>(chunkGridSizeX * chunkGridSizeY);

            try
            {
                int totalChunkCount = chunkGridSizeX * chunkGridSizeY;
                int completedChunkCount = 0;
                for (int chunkY = 0; chunkY < chunkGridSizeY; chunkY++)
                {
                    for (int chunkX = 0; chunkX < chunkGridSizeX; chunkX++)
                    {
                        int sampleQuadStartX = chunkX * settings.ChunkQuadCount;
                        int sampleQuadStartY = chunkY * settings.ChunkQuadCount;
                        int quadCountX = Mathf.Min(settings.ChunkQuadCount, sampledQuadCount - sampleQuadStartX);
                        int quadCountY = Mathf.Min(settings.ChunkQuadCount, sampledQuadCount - sampleQuadStartY);
                        int heightmapStartX = ToHeightmapSample(sampleQuadStartX, sampleStride, heightmapResolution);
                        int heightmapStartY = ToHeightmapSample(sampleQuadStartY, sampleStride, heightmapResolution);
                        int heightmapEndX = ToHeightmapSample(sampleQuadStartX + quadCountX, sampleStride, heightmapResolution);
                        int heightmapEndY = ToHeightmapSample(sampleQuadStartY + quadCountY, sampleStride, heightmapResolution);
                        ulong chunkHash = VividTerrainContentHashUtility.ComputeChunkGeometryHash(
                            heights,
                            holes,
                            terrainSize,
                            heightmapResolution,
                            in settings,
                            new Vector2Int(chunkX, chunkY),
                            new Vector2Int(heightmapStartX, heightmapStartY),
                            new Vector2Int(heightmapEndX, heightmapEndY));

                        parameters.ProgressHandler?.Invoke(
                            completedChunkCount / (float) totalChunkCount,
                            $"Baking terrain chunk ({chunkX}, {chunkY})"
                        );

                        VividTerrainChunkData bakedChunk = BakeSingleChunk(
                            terrainData.name,
                            parameters.SourceTerrainDataGUID,
                            parameters.SourceTerrainDataLocalFileID,
                            heights,
                            holes,
                            terrainSize,
                            heightmapResolution,
                            in settings,
                            sampledQuadCount,
                            chunkX,
                            chunkY,
                            chunkHash,
                            parameters.LogErrorHandler);

                        chunks.Add(bakedChunk);
                        completedChunkCount++;
                    }
                }

                parameters.ProgressHandler?.Invoke(1.0f, "Terrain bake complete");

                VividTerrainChunkData[] chunkArray = chunks.ToArray();
                Bounds terrainBounds = CalculateTerrainBounds(chunkArray, terrainSize);
                string geometryHash = VividTerrainContentHashUtility.ComputeGeometryHash(
                    terrainData,
                    in settings,
                    heights,
                    holes);
                string surfaceHash = VividTerrainContentHashUtility.ComputeSurfaceHash(
                    terrainData,
                    parameters.SourceMaterial,
                    parameters.CompositeMaxResolution);

                destination.Initialize(
                    parameters.SourceTerrainDataGUID,
                    terrainData.name,
                    heightmapResolution,
                    terrainSize,
                    terrainBounds,
                    chunkGridSize,
                    settings,
                    parameters.SourceMaterial,
                    CaptureLayers(terrainData.terrainLayers),
                    chunkArray,
                    CaptureControlMaps(terrainData),
                    CreateNormalizedHeightTexture(terrainData.name, heights)
                );
                destination.SetContentHashes(geometryHash, surfaceHash);
            }
            catch
            {
                for (int chunkIndex = 0; chunkIndex < chunks.Count; chunkIndex++)
                {
                    VividMeshletCollectionAsset meshlets = chunks[chunkIndex].MeshletCollection;
                    if (meshlets != null)
                    {
                        Object.DestroyImmediate(meshlets);
                    }
                }

                throw;
            }
        }

        private static void BuildRawChunkArrays(
            float[,] heights,
            bool[,] holes,
            Vector3 terrainSize,
            int heightmapResolution,
            int sampleStride,
            int sampleQuadStartX,
            int sampleQuadStartY,
            int quadCountX,
            int quadCountY,
            out Vector3[] vertices,
            out Vector3[] normals,
            out Vector4[] tangents,
            out Vector2[] uvs,
            out uint[] indices,
            out Bounds bounds)
        {
            int vertexCountX = quadCountX + 1;
            int vertexCountY = quadCountY + 1;
            vertices = new Vector3[vertexCountX * vertexCountY];
            normals = new Vector3[vertices.Length];
            tangents = new Vector4[vertices.Length];
            uvs = new Vector2[vertices.Length];

            for (int localY = 0; localY < vertexCountY; localY++)
            {
                int heightmapY = ToHeightmapSample(sampleQuadStartY + localY, sampleStride, heightmapResolution);
                for (int localX = 0; localX < vertexCountX; localX++)
                {
                    int heightmapX = ToHeightmapSample(sampleQuadStartX + localX, sampleStride, heightmapResolution);
                    int vertexIndex = localY * vertexCountX + localX;
                    float normalizedX = heightmapX / (float) (heightmapResolution - 1);
                    float normalizedY = heightmapY / (float) (heightmapResolution - 1);
                    Vector3 normal = CalculateNormal(
                        heights,
                        terrainSize,
                        heightmapResolution,
                        heightmapX,
                        heightmapY,
                        out float heightSlopeX);
                    Vector3 tangent = new Vector3(1.0f, heightSlopeX, 0.0f).normalized;

                    vertices[vertexIndex] = new Vector3(
                        normalizedX * terrainSize.x,
                        heights[heightmapY, heightmapX] * terrainSize.y,
                        normalizedY * terrainSize.z);
                    normals[vertexIndex] = normal;
                    tangents[vertexIndex] = new Vector4(tangent.x, tangent.y, tangent.z, 1.0f);
                    uvs[vertexIndex] = new Vector2(normalizedX, normalizedY);
                }
            }

            var indexList = new List<uint>(quadCountX * quadCountY * 6);
            for (int localY = 0; localY < quadCountY; localY++)
            {
                int heightmapY0 = ToHeightmapSample(sampleQuadStartY + localY, sampleStride, heightmapResolution);
                int heightmapY1 = ToHeightmapSample(sampleQuadStartY + localY + 1, sampleStride, heightmapResolution);
                for (int localX = 0; localX < quadCountX; localX++)
                {
                    int heightmapX0 = ToHeightmapSample(sampleQuadStartX + localX, sampleStride, heightmapResolution);
                    int heightmapX1 = ToHeightmapSample(sampleQuadStartX + localX + 1, sampleStride, heightmapResolution);
                    if (!ShouldEmitQuad(
                            holes,
                            heightmapResolution,
                            heightmapX0,
                            heightmapY0,
                            heightmapX1,
                            heightmapY1))
                    {
                        continue;
                    }

                    uint bottomLeft = (uint) (localY * vertexCountX + localX);
                    uint bottomRight = bottomLeft + 1u;
                    uint topLeft = bottomLeft + (uint) vertexCountX;
                    uint topRight = topLeft + 1u;

                    indexList.Add(bottomLeft);
                    indexList.Add(topLeft);
                    indexList.Add(bottomRight);
                    indexList.Add(bottomRight);
                    indexList.Add(topLeft);
                    indexList.Add(topRight);
                }
            }

            indices = indexList.ToArray();
            bounds = CalculateBounds(vertices);
        }

        private static Mesh CreateChunkMesh(
            string terrainName,
            float[,] heights,
            bool[,] holes,
            Vector3 terrainSize,
            int heightmapResolution,
            int sampleStride,
            int sampleQuadStartX,
            int sampleQuadStartY,
            int quadCountX,
            int quadCountY,
            int chunkX,
            int chunkY)
        {
            int vertexCountX = quadCountX + 1;
            int vertexCountY = quadCountY + 1;
            var vertices = new Vector3[vertexCountX * vertexCountY];
            var normals = new Vector3[vertices.Length];
            var tangents = new Vector4[vertices.Length];
            var uv = new Vector2[vertices.Length];

            for (int localY = 0; localY < vertexCountY; localY++)
            {
                int heightmapY = ToHeightmapSample(sampleQuadStartY + localY, sampleStride, heightmapResolution);
                for (int localX = 0; localX < vertexCountX; localX++)
                {
                    int heightmapX = ToHeightmapSample(sampleQuadStartX + localX, sampleStride, heightmapResolution);
                    int vertexIndex = localY * vertexCountX + localX;
                    float normalizedX = heightmapX / (float) (heightmapResolution - 1);
                    float normalizedY = heightmapY / (float) (heightmapResolution - 1);
                    Vector3 normal = CalculateNormal(
                        heights,
                        terrainSize,
                        heightmapResolution,
                        heightmapX,
                        heightmapY,
                        out float heightSlopeX
                    );
                    Vector3 tangent = new Vector3(1.0f, heightSlopeX, 0.0f).normalized;

                    vertices[vertexIndex] = new Vector3(
                        normalizedX * terrainSize.x,
                        heights[heightmapY, heightmapX] * terrainSize.y,
                        normalizedY * terrainSize.z
                    );
                    normals[vertexIndex] = normal;
                    tangents[vertexIndex] = new Vector4(tangent.x, tangent.y, tangent.z, 1.0f);
                    uv[vertexIndex] = new Vector2(normalizedX, normalizedY);
                }
            }

            var indices = new List<int>(quadCountX * quadCountY * 6);
            for (int localY = 0; localY < quadCountY; localY++)
            {
                int heightmapY0 = ToHeightmapSample(sampleQuadStartY + localY, sampleStride, heightmapResolution);
                int heightmapY1 = ToHeightmapSample(sampleQuadStartY + localY + 1, sampleStride, heightmapResolution);
                for (int localX = 0; localX < quadCountX; localX++)
                {
                    int heightmapX0 = ToHeightmapSample(sampleQuadStartX + localX, sampleStride, heightmapResolution);
                    int heightmapX1 = ToHeightmapSample(sampleQuadStartX + localX + 1, sampleStride, heightmapResolution);
                    if (!ShouldEmitQuad(
                            holes,
                            heightmapResolution,
                            heightmapX0,
                            heightmapY0,
                            heightmapX1,
                            heightmapY1))
                    {
                        continue;
                    }

                    int bottomLeft = localY * vertexCountX + localX;
                    int bottomRight = bottomLeft + 1;
                    int topLeft = bottomLeft + vertexCountX;
                    int topRight = topLeft + 1;

                    indices.Add(bottomLeft);
                    indices.Add(topLeft);
                    indices.Add(bottomRight);
                    indices.Add(bottomRight);
                    indices.Add(topLeft);
                    indices.Add(topRight);
                }
            }

            var mesh = new Mesh
            {
                name = $"{terrainName}_Chunk_{chunkX}_{chunkY}",
                indexFormat = vertices.Length > ushort.MaxValue ? IndexFormat.UInt32 : IndexFormat.UInt16,
            };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetUVs(0, uv);
            mesh.SetTriangles(indices, 0, calculateBounds: true);
            mesh.bounds = CalculateBounds(vertices);
            return mesh;
        }

        private static Bounds CalculateBounds(Vector3[] vertices)
        {
            if (vertices == null || vertices.Length == 0)
            {
                return default;
            }

            var bounds = new Bounds(vertices[0], Vector3.zero);
            for (int vertexIndex = 1; vertexIndex < vertices.Length; vertexIndex++)
            {
                bounds.Encapsulate(vertices[vertexIndex]);
            }

            return bounds;
        }

        private static Vector3 CalculateNormal(
            float[,] heights,
            Vector3 terrainSize,
            int heightmapResolution,
            int sampleX,
            int sampleY,
            out float heightSlopeX)
        {
            int minX = Mathf.Max(0, sampleX - 1);
            int maxX = Mathf.Min(heightmapResolution - 1, sampleX + 1);
            int minY = Mathf.Max(0, sampleY - 1);
            int maxY = Mathf.Min(heightmapResolution - 1, sampleY + 1);
            float distanceX = (maxX - minX) * terrainSize.x / (heightmapResolution - 1);
            float distanceY = (maxY - minY) * terrainSize.z / (heightmapResolution - 1);
            heightSlopeX = distanceX > 0.0f
                ? (heights[sampleY, maxX] - heights[sampleY, minX]) * terrainSize.y / distanceX
                : 0.0f;
            float heightSlopeY = distanceY > 0.0f
                ? (heights[maxY, sampleX] - heights[minY, sampleX]) * terrainSize.y / distanceY
                : 0.0f;
            return new Vector3(-heightSlopeX, 1.0f, -heightSlopeY).normalized;
        }

        private static bool[,] ReadHoles(TerrainData terrainData)
        {
            int holesResolution = terrainData.holesResolution;
            return holesResolution > 0
                ? terrainData.GetHoles(0, 0, holesResolution, holesResolution)
                : null;
        }

        private static bool ShouldEmitQuad(
            bool[,] holes,
            int heightmapResolution,
            int heightmapX0,
            int heightmapY0,
            int heightmapX1,
            int heightmapY1)
        {
            if (holes == null)
            {
                return true;
            }

            int holesResolutionY = holes.GetLength(0);
            int holesResolutionX = holes.GetLength(1);
            int heightmapQuadCount = heightmapResolution - 1;
            int holeStartX = Mathf.Clamp(
                Mathf.FloorToInt(heightmapX0 / (float) heightmapQuadCount * holesResolutionX),
                0,
                holesResolutionX - 1
            );
            int holeStartY = Mathf.Clamp(
                Mathf.FloorToInt(heightmapY0 / (float) heightmapQuadCount * holesResolutionY),
                0,
                holesResolutionY - 1
            );
            int holeEndX = Mathf.Clamp(
                Mathf.CeilToInt(heightmapX1 / (float) heightmapQuadCount * holesResolutionX),
                holeStartX + 1,
                holesResolutionX
            );
            int holeEndY = Mathf.Clamp(
                Mathf.CeilToInt(heightmapY1 / (float) heightmapQuadCount * holesResolutionY),
                holeStartY + 1,
                holesResolutionY
            );

            for (int holeY = holeStartY; holeY < holeEndY; holeY++)
            {
                for (int holeX = holeStartX; holeX < holeEndX; holeX++)
                {
                    if (!holes[holeY, holeX])
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static int ToHeightmapSample(int sampledGridCoordinate, int sampleStride, int heightmapResolution)
        {
            return Mathf.Min(sampledGridCoordinate * sampleStride, heightmapResolution - 1);
        }

        private static Bounds CalculateTerrainBounds(IReadOnlyList<VividTerrainChunkData> chunks, Vector3 terrainSize)
        {
            if (chunks.Count == 0)
            {
                return new Bounds(terrainSize * 0.5f, terrainSize);
            }

            Bounds bounds = chunks[0].LocalBounds;
            for (int chunkIndex = 1; chunkIndex < chunks.Count; chunkIndex++)
            {
                bounds.Encapsulate(chunks[chunkIndex].LocalBounds);
            }

            return bounds;
        }

        private static VividTerrainChunkData BakeSingleChunk(
            string terrainName,
            string sourceTerrainDataGUID,
            long sourceTerrainDataLocalFileID,
            float[,] heights,
            bool[,] holes,
            Vector3 terrainSize,
            int heightmapResolution,
            in VividTerrainBakeSettings settings,
            int sampledQuadCount,
            int chunkX,
            int chunkY,
            ulong chunkHash,
            Action<string> logErrorHandler)
        {
            int sampleStride = settings.HeightSampleStride;
            int sampleQuadStartX = chunkX * settings.ChunkQuadCount;
            int sampleQuadStartY = chunkY * settings.ChunkQuadCount;
            int quadCountX = Mathf.Min(settings.ChunkQuadCount, sampledQuadCount - sampleQuadStartX);
            int quadCountY = Mathf.Min(settings.ChunkQuadCount, sampledQuadCount - sampleQuadStartY);
            int heightmapStartX = ToHeightmapSample(sampleQuadStartX, sampleStride, heightmapResolution);
            int heightmapStartY = ToHeightmapSample(sampleQuadStartY, sampleStride, heightmapResolution);
            int heightmapEndX = ToHeightmapSample(sampleQuadStartX + quadCountX, sampleStride, heightmapResolution);
            int heightmapEndY = ToHeightmapSample(sampleQuadStartY + quadCountY, sampleStride, heightmapResolution);

            Mesh mesh = CreateChunkMesh(
                terrainName,
                heights,
                holes,
                terrainSize,
                heightmapResolution,
                sampleStride,
                sampleQuadStartX,
                sampleQuadStartY,
                quadCountX,
                quadCountY,
                chunkX,
                chunkY
            );

            VividMeshletCollectionAsset meshletCollection = null;
            Bounds chunkBounds = VividMeshletVertexPacking.ExpandBoundsForQuantization(mesh.bounds);
            try
            {
                if (mesh.GetIndexCount(0) > 0)
                {
                    meshletCollection = ScriptableObject.CreateInstance<VividMeshletCollectionAsset>();
                    meshletCollection.name = $"Chunk_{chunkX}_{chunkY}_Meshlets";
                    VividMeshletCollectionBuilder.Generate(
                        meshletCollection,
                        new VividMeshletCollectionBuilder.Parameters
                        {
                            Mesh = mesh,
                            SourceMeshGUID = sourceTerrainDataGUID,
                            SourceMeshLocalFileID = sourceTerrainDataLocalFileID,
                            SubMeshIndex = 0,
                            OptimizeVertexCache = settings.OptimizeVertexCache,
                            MaxMeshLODLevelCount = settings.MaxMeshLODLevelCount,
                            TargetError = 0.01f,
                            TargetErrorSloppy = 0.001f,
                            NormalWeight = VividMeshOptimizer.DefaultNormalWeight,
                            UVWeight = VividMeshOptimizer.DefaultUVWeight,
                            MinTriangleReductionPerStep = 0.8f,
                            DisableSloppySimplification = true,
                            PreserveFinestLODLevels = true,
                            LogErrorHandler = logErrorHandler,
                        }
                    );
                }
            }
            catch
            {
                if (meshletCollection != null)
                {
                    Object.DestroyImmediate(meshletCollection);
                }

                throw;
            }
            finally
            {
                Object.DestroyImmediate(mesh);
            }

            return new VividTerrainChunkData(
                new Vector2Int(chunkX, chunkY),
                new Vector2Int(heightmapStartX, heightmapStartY),
                new Vector2Int(heightmapEndX, heightmapEndY),
                chunkBounds,
                meshletCollection,
                chunkHash
            );
        }

        private static bool CanReuseExistingChunkGrid(
            VividTerrainData existingData,
            TerrainData sourceTerrainData,
            in VividTerrainBakeSettings settings,
            Vector2Int expectedChunkGridSize,
            int expectedTotalChunkCount)
        {
            if (existingData == null || sourceTerrainData == null)
            {
                return false;
            }

            if (existingData.BakeVersion != VividTerrainData.CurrentBakeVersion
                || existingData.SourceHeightmapResolution != sourceTerrainData.heightmapResolution
                || existingData.Size != sourceTerrainData.size
                || existingData.ChunkGridSize != expectedChunkGridSize
                || existingData.Chunks.Count != expectedTotalChunkCount
                || !AreBakeSettingsEqual(existingData.BakeSettings, settings))
            {
                return false;
            }

            Texture2D heightTexture = existingData.NormalizedHeightTexture;
            return heightTexture != null
                && heightTexture.width == sourceTerrainData.heightmapResolution
                && heightTexture.height == sourceTerrainData.heightmapResolution
                && heightTexture.graphicsFormat == GraphicsFormat.R16_UNorm;
        }

        private static bool AreBakeSettingsEqual(in VividTerrainBakeSettings a, in VividTerrainBakeSettings b)
        {
            return a.HeightSampleStride == b.HeightSampleStride
                && a.ChunkQuadCount == b.ChunkQuadCount
                && a.OptimizeVertexCache == b.OptimizeVertexCache
                && a.MaxMeshLODLevelCount == b.MaxMeshLODLevelCount;
        }

        private static HashSet<int> ResolveDirtyChunkSet(
            VividTerrainData existingData,
            float[,] heights,
            bool[,] holes,
            Vector3 terrainSize,
            int heightmapResolution,
            in VividTerrainBakeSettings settings,
            int sampledQuadCount,
            Vector2Int chunkGridSize,
            bool canReuseChunkGrid,
            bool forceAllChunks,
            IReadOnlyCollection<int> explicitDirtyChunks,
            out ulong[] computedChunkHashes)
        {
            int totalChunkCount = chunkGridSize.x * chunkGridSize.y;
            computedChunkHashes = new ulong[totalChunkCount];
            var result = new HashSet<int>();
            bool useExplicitSet = canReuseChunkGrid
                && !forceAllChunks
                && explicitDirtyChunks != null
                && explicitDirtyChunks.Count > 0;

            HashSet<int> explicitLookup = null;
            if (useExplicitSet)
            {
                explicitLookup = new HashSet<int>(explicitDirtyChunks);
            }

            int sampleStride = settings.HeightSampleStride;
            for (int chunkY = 0; chunkY < chunkGridSize.y; chunkY++)
            {
                for (int chunkX = 0; chunkX < chunkGridSize.x; chunkX++)
                {
                    int chunkIndex = chunkY * chunkGridSize.x + chunkX;
                    int sampleQuadStartX = chunkX * settings.ChunkQuadCount;
                    int sampleQuadStartY = chunkY * settings.ChunkQuadCount;
                    int quadCountX = Mathf.Min(settings.ChunkQuadCount, sampledQuadCount - sampleQuadStartX);
                    int quadCountY = Mathf.Min(settings.ChunkQuadCount, sampledQuadCount - sampleQuadStartY);
                    int heightmapStartX = ToHeightmapSample(sampleQuadStartX, sampleStride, heightmapResolution);
                    int heightmapStartY = ToHeightmapSample(sampleQuadStartY, sampleStride, heightmapResolution);
                    int heightmapEndX = ToHeightmapSample(sampleQuadStartX + quadCountX, sampleStride, heightmapResolution);
                    int heightmapEndY = ToHeightmapSample(sampleQuadStartY + quadCountY, sampleStride, heightmapResolution);

                    ulong chunkHash = VividTerrainContentHashUtility.ComputeChunkGeometryHash(
                        heights,
                        holes,
                        terrainSize,
                        heightmapResolution,
                        in settings,
                        new Vector2Int(chunkX, chunkY),
                        new Vector2Int(heightmapStartX, heightmapStartY),
                        new Vector2Int(heightmapEndX, heightmapEndY));
                    computedChunkHashes[chunkIndex] = chunkHash;

                    if (!canReuseChunkGrid || forceAllChunks)
                    {
                        result.Add(chunkIndex);
                        continue;
                    }

                    VividTerrainChunkData existingChunk = existingData.Chunks[chunkIndex];
                    if (existingChunk.ContentHash == 0UL || existingChunk.ContentHash != chunkHash)
                    {
                        result.Add(chunkIndex);
                    }
                    else if (explicitLookup != null && explicitLookup.Contains(chunkIndex))
                    {
                        result.Add(chunkIndex);
                    }
                }
            }

            return result;
        }

        private static void UpdateNormalizedHeightTextureInPlace(
            Texture2D texture,
            float[,] heights,
            bool useDirtyRegion,
            RectInt dirtyRegion)
        {
            int height = heights.GetLength(0);
            int width = heights.GetLength(1);
            var pixelData = texture.GetPixelData<ushort>(0);
            int startX = 0;
            int endX = width;
            int startY = 0;
            int endY = height;
            if (useDirtyRegion && dirtyRegion.width > 0 && dirtyRegion.height > 0)
            {
                startX = Mathf.Clamp(dirtyRegion.xMin, 0, width - 1);
                startY = Mathf.Clamp(dirtyRegion.yMin, 0, height - 1);
                endX = Mathf.Clamp(dirtyRegion.xMax, startX + 1, width);
                endY = Mathf.Clamp(dirtyRegion.yMax, startY + 1, height);
            }

            for (int y = startY; y < endY; y++)
            {
                int rowStart = y * width;
                for (int x = startX; x < endX; x++)
                {
                    pixelData[rowStart + x] = (ushort) Mathf.RoundToInt(
                        Mathf.Clamp01(heights[y, x]) * ushort.MaxValue);
                }
            }

            texture.Apply(updateMipmaps: true, makeNoLongerReadable: false);
            EditorUtility.SetDirty(texture);
        }

        private static VividTerrainLayerData[] CaptureLayers(TerrainLayer[] terrainLayers)
        {
            if (terrainLayers == null || terrainLayers.Length == 0)
            {
                return Array.Empty<VividTerrainLayerData>();
            }

            var layers = new VividTerrainLayerData[terrainLayers.Length];
            for (int layerIndex = 0; layerIndex < terrainLayers.Length; layerIndex++)
            {
                TerrainLayer layer = terrainLayers[layerIndex];
                if (layer == null)
                {
                    continue;
                }

                layers[layerIndex] = new VividTerrainLayerData(
                    layer.diffuseTexture,
                    layer.normalMapTexture,
                    layer.maskMapTexture,
                    layer.tileSize,
                    layer.tileOffset,
                    layer.specular,
                    layer.metallic,
                    layer.smoothness,
                    layer.normalScale
                );
            }

            return layers;
        }

        private static Texture2D[] CaptureControlMaps(TerrainData terrainData)
        {
            Texture2D[] sourceControlMaps = terrainData != null
                ? terrainData.alphamapTextures
                : null;
            if (sourceControlMaps == null || sourceControlMaps.Length == 0)
            {
                return Array.Empty<Texture2D>();
            }

            int controlMapCount = Mathf.Min(
                sourceControlMaps.Length,
                VividTerrainData.MaximumControlMapCount
            );
            var controlMaps = new Texture2D[controlMapCount];
            Array.Copy(sourceControlMaps, controlMaps, controlMapCount);
            return controlMaps;
        }

        private static void CopyDataFromStaging(VividTerrainData source, VividTerrainData destination)
        {
            var layers = new VividTerrainLayerData[source.Layers.Count];
            for (int i = 0; i < layers.Length; i++)
            {
                layers[i] = source.Layers[i];
            }

            var chunks = new VividTerrainChunkData[source.Chunks.Count];
            for (int i = 0; i < chunks.Length; i++)
            {
                chunks[i] = source.Chunks[i];
            }

            var controlMaps = new Texture2D[source.ControlMaps.Count];
            for (int i = 0; i < controlMaps.Length; i++)
            {
                controlMaps[i] = source.ControlMaps[i];
            }

            var layerVirtualTextures = new VividVirtualTextureAsset[layers.Length];
            for (int i = 0; i < layers.Length; i++)
            {
                layerVirtualTextures[i] = layers[i].StreamedVirtualTexture;
            }

            var controlVirtualTextures = new VividVirtualTextureAsset[source.ControlVirtualTextures.Count];
            for (int i = 0; i < controlVirtualTextures.Length; i++)
            {
                controlVirtualTextures[i] = source.ControlVirtualTextures[i];
            }

            destination.Initialize(
                source.SourceTerrainDataGUID,
                source.SourceTerrainDataName,
                source.SourceHeightmapResolution,
                source.Size,
                source.LocalBounds,
                source.ChunkGridSize,
                source.BakeSettings,
                source.SourceMaterial,
                layers,
                chunks,
                controlMaps,
                source.NormalizedHeightTexture);
            destination.SetStreamedVirtualTextures(layerVirtualTextures, controlVirtualTextures);
            destination.SetCompositeVirtualTexture(source.CompositeVirtualTexture);
            destination.SetContentHashes(source.GeometryContentHash, source.SurfaceContentHash);
        }

        private static void BuildStreamedVirtualTextures(
            VividTerrainData terrainData,
            TerrainData sourceTerrainData,
            string sourceTerrainDataGUID,
            string terrainAssetPath,
            int compositeMaxResolution,
            Action<float, string> progressHandler,
            List<string> createdAssetPaths,
            bool reuseExistingAssets,
            VividTerrainData existingData)
        {
            var layerVirtualTextures = new VividVirtualTextureAsset[terrainData.Layers.Count];
            int supportedLayerCount = terrainData.SupportedSurfaceLayerCount;
            for (int layerIndex = 0; layerIndex < supportedLayerCount; layerIndex++)
            {
                progressHandler?.Invoke(
                    Mathf.Lerp(0.6f, 0.7f, layerIndex / (float)Mathf.Max(1, supportedLayerCount)),
                    $"Building terrain layer VT {layerIndex + 1}/{supportedLayerCount}");
                VividTerrainLayerData layer = terrainData.Layers[layerIndex];
                if (layer.DiffuseTexture == null
                    && layer.NormalMapTexture == null
                    && layer.MaskMapTexture == null)
                {
                    continue;
                }

                string virtualTexturePath = ResolveVirtualTextureAssetPath(
                    terrainAssetPath,
                    $"Layer{layerIndex}_Surface",
                    reuseExistingAssets,
                    existingData != null && layerIndex < existingData.Layers.Count
                        ? existingData.Layers[layerIndex].StreamedVirtualTexture
                        : null);
                bool success = GPUDrivenMaterialProxyEditorUtility.BuildOrRefreshStreamedVirtualTexture(
                    virtualTexturePath,
                    layer.DiffuseTexture,
                    layer.NormalMapTexture,
                    layer.MaskMapTexture,
                    GPUDrivenMaterialMaskMode.PackedMetallicOcclusionSmoothness,
                    VividVirtualTextureAddressMode.Repeat,
                    out VividVirtualTextureAsset streamedAsset,
                    out bool wasCreated,
                    out string errorMessage);
                if (wasCreated)
                    createdAssetPaths.Add(virtualTexturePath);
                if (!success)
                {
                    throw new InvalidOperationException(
                        $"Failed to build streamed VT for terrain layer {layerIndex}: {errorMessage}");
                }

                layerVirtualTextures[layerIndex] = streamedAsset;
            }

            int controlMapCount = Mathf.Min(
                terrainData.RequiredControlMapCount,
                VividTerrainData.MaximumControlMapCount);
            var persistentControlMaps = new Texture2D[controlMapCount];
            var controlVirtualTextures = new VividVirtualTextureAsset[controlMapCount];
            string sourceTerrainDataPath = sourceTerrainData != null
                ? AssetDatabase.GetAssetPath(sourceTerrainData)
                : string.Empty;
            for (int controlMapIndex = 0; controlMapIndex < controlMapCount; controlMapIndex++)
            {
                progressHandler?.Invoke(
                    Mathf.Lerp(0.7f, 0.8f, controlMapIndex / (float)Mathf.Max(1, controlMapCount)),
                    $"Building terrain control VT {controlMapIndex + 1}/{controlMapCount}");
                Texture2D existingControlMap = reuseExistingAssets
                    && existingData != null
                    && controlMapIndex < existingData.ControlMaps.Count
                        ? existingData.ControlMaps[controlMapIndex]
                        : null;
                string controlMapPath = ResolveControlMapAssetPath(
                    terrainAssetPath,
                    controlMapIndex,
                    reuseExistingAssets,
                    existingControlMap,
                    sourceTerrainDataPath);
                Texture2D controlMap = CreateOrUpdatePersistentControlMap(
                    sourceTerrainData,
                    controlMapIndex,
                    controlMapPath,
                    reuseExistingAssets,
                    out bool controlMapWasCreated);
                persistentControlMaps[controlMapIndex] = controlMap;
                if (controlMapWasCreated)
                    createdAssetPaths.Add(controlMapPath);

                string virtualTexturePath = ResolveVirtualTextureAssetPath(
                    terrainAssetPath,
                    $"Control{controlMapIndex}",
                    reuseExistingAssets,
                    existingData != null && controlMapIndex < existingData.ControlVirtualTextures.Count
                        ? existingData.ControlVirtualTextures[controlMapIndex]
                        : null);
                bool success = GPUDrivenMaterialProxyEditorUtility.BuildOrRefreshStreamedVirtualTexture(
                    virtualTexturePath,
                    null,
                    null,
                    controlMap,
                    GPUDrivenMaterialMaskMode.PackedMetallicOcclusionSmoothness,
                    VividVirtualTextureAddressMode.Clamp,
                    out VividVirtualTextureAsset streamedAsset,
                    out bool wasCreated,
                    out string errorMessage);
                if (wasCreated)
                    createdAssetPaths.Add(virtualTexturePath);
                if (!success)
                {
                    throw new InvalidOperationException(
                        $"Failed to build streamed VT for terrain control map {controlMapIndex}: {errorMessage}");
                }

                controlVirtualTextures[controlMapIndex] = streamedAsset;
            }

            terrainData.SetControlMaps(persistentControlMaps);
            terrainData.SetStreamedVirtualTextures(layerVirtualTextures, controlVirtualTextures);

            if (supportedLayerCount <= 1)
            {
                terrainData.SetCompositeVirtualTexture(null);
                progressHandler?.Invoke(1.0f, "Terrain streamed virtual textures complete");
                return;
            }

            var compositeLayers = new VividTerrainCompositeLayerSource[supportedLayerCount];
            for (int layerIndex = 0; layerIndex < supportedLayerCount; layerIndex++)
            {
                compositeLayers[layerIndex] = new VividTerrainCompositeLayerSource(
                    terrainData.Layers[layerIndex],
                    terrainData.Size);
            }

            string resolvedSourceGUID = sourceTerrainDataGUID;
            if (string.IsNullOrWhiteSpace(resolvedSourceGUID))
            {
                string sourcePath = AssetDatabase.GetAssetPath(sourceTerrainData);
                resolvedSourceGUID = AssetDatabase.AssetPathToGUID(sourcePath);
            }

            var compositeSource = new VividTerrainCompositeSource(
                resolvedSourceGUID,
                terrainData.Size,
                compositeMaxResolution,
                compositeLayers,
                persistentControlMaps);
            string compositeVirtualTexturePath = ResolveVirtualTextureAssetPath(
                terrainAssetPath,
                "CompositeSurface",
                reuseExistingAssets,
                existingData != null ? existingData.CompositeVirtualTexture : null);
            bool compositeSuccess = VividTerrainCompositeVirtualTextureAssetUtility.BuildOrRefresh(
                compositeVirtualTexturePath,
                compositeSource,
                (progress, message) => progressHandler?.Invoke(
                    Mathf.Lerp(0.8f, 1.0f, progress),
                    message),
                out VividVirtualTextureAsset compositeVirtualTexture,
                out bool compositeWasCreated,
                out string compositeErrorMessage);
            if (compositeWasCreated)
                createdAssetPaths.Add(compositeVirtualTexturePath);
            if (!compositeSuccess)
            {
                throw new InvalidOperationException(
                    $"Failed to build terrain composite streamed VT: {compositeErrorMessage}");
            }

            terrainData.SetCompositeVirtualTexture(compositeVirtualTexture);
        }

        private static Texture2D CreateNormalizedHeightTexture(string terrainName, float[,] heights)
        {
            int height = heights.GetLength(0);
            int width = heights.GetLength(1);
            var samples = new ushort[checked(width * height)];
            for (int y = 0; y < height; y++)
            {
                int rowStart = y * width;
                for (int x = 0; x < width; x++)
                {
                    samples[rowStart + x] = (ushort)Mathf.RoundToInt(
                        Mathf.Clamp01(heights[y, x]) * ushort.MaxValue);
                }
            }

            var texture = new Texture2D(
                width,
                height,
                GraphicsFormat.R16_UNorm,
                TextureCreationFlags.MipChain)
            {
                name = $"{terrainName}_NormalizedHeight",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            texture.SetPixelData(samples, 0);
            texture.Apply(updateMipmaps: true, makeNoLongerReadable: false);
            return texture;
        }

        private static string ResolveVirtualTextureAssetPath(
            string terrainAssetPath,
            string suffix,
            bool reuseExistingAssets,
            VividVirtualTextureAsset existingAsset)
        {
            if (reuseExistingAssets && existingAsset != null)
            {
                string existingPath = AssetDatabase.GetAssetPath(existingAsset);
                if (!string.IsNullOrWhiteSpace(existingPath))
                {
                    return existingPath.Replace('\\', '/');
                }
            }

            return CreateSiblingAssetPath(
                terrainAssetPath,
                suffix,
                VividVirtualTextureAssetImporter.Extension,
                makeUnique: !reuseExistingAssets);
        }

        private static string ResolveControlMapAssetPath(
            string terrainAssetPath,
            int controlMapIndex,
            bool reuseExistingAssets,
            Texture2D existingControlMap,
            string sourceTerrainDataPath)
        {
            if (reuseExistingAssets && existingControlMap != null && EditorUtility.IsPersistent(existingControlMap))
            {
                string existingPath = AssetDatabase.GetAssetPath(existingControlMap)?.Replace('\\', '/');
                if (!string.IsNullOrWhiteSpace(existingPath)
                    && !string.Equals(existingPath, sourceTerrainDataPath, StringComparison.OrdinalIgnoreCase))
                {
                    return existingPath;
                }
            }

            return CreateSiblingAssetPath(
                terrainAssetPath,
                $"Control{controlMapIndex}_Source",
                "asset",
                makeUnique: !reuseExistingAssets);
        }

        private static string CreateSiblingAssetPath(
            string terrainAssetPath,
            string suffix,
            string extension,
            bool makeUnique)
        {
            string directory = Path.GetDirectoryName(terrainAssetPath)?.Replace('\\', '/') ?? "Assets";
            string baseName = Path.GetFileNameWithoutExtension(terrainAssetPath);
            string candidate = Path.Combine(directory, $"{baseName}_{suffix}.{extension}")
                .Replace('\\', '/');
            return makeUnique ? AssetDatabase.GenerateUniqueAssetPath(candidate) : candidate;
        }

        private static Texture2D CreateOrUpdatePersistentControlMap(
            TerrainData sourceTerrainData,
            int controlMapIndex,
            string assetPath,
            bool reuseExistingAssets,
            out bool wasCreated)
        {
            if (sourceTerrainData == null)
                throw new ArgumentNullException(nameof(sourceTerrainData));

            int width = Mathf.Max(1, sourceTerrainData.alphamapWidth);
            int height = Mathf.Max(1, sourceTerrainData.alphamapHeight);
            int layerCount = Mathf.Max(0, sourceTerrainData.alphamapLayers);
            int firstLayer = checked(controlMapIndex * 4);
            var pixels = new Color32[checked(width * height)];
            const int rowBatchSize = 64;
            for (int firstRow = 0; firstRow < height; firstRow += rowBatchSize)
            {
                int rowCount = Mathf.Min(rowBatchSize, height - firstRow);
                float[,,] weights = sourceTerrainData.GetAlphamaps(0, firstRow, width, rowCount);
                for (int localY = 0; localY < rowCount; localY++)
                {
                    int destinationRow = (firstRow + localY) * width;
                    for (int x = 0; x < width; x++)
                    {
                        pixels[destinationRow + x] = new Color32(
                            EncodeControlWeight(weights, localY, x, firstLayer, layerCount),
                            EncodeControlWeight(weights, localY, x, firstLayer + 1, layerCount),
                            EncodeControlWeight(weights, localY, x, firstLayer + 2, layerCount),
                            EncodeControlWeight(weights, localY, x, firstLayer + 3, layerCount));
                    }
                }
            }

            if (reuseExistingAssets)
            {
                Texture2D existingTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
                if (existingTexture != null)
                {
                    if (existingTexture.width != width
                        || existingTexture.height != height
                        || existingTexture.format != TextureFormat.RGBA32)
                    {
                        existingTexture.Reinitialize(width, height, TextureFormat.RGBA32, hasMipMap: true);
                    }

                    existingTexture.name = $"TerrainControl{controlMapIndex}";
                    existingTexture.wrapMode = TextureWrapMode.Clamp;
                    existingTexture.filterMode = FilterMode.Bilinear;
                    existingTexture.SetPixels32(pixels);
                    existingTexture.Apply(updateMipmaps: true, makeNoLongerReadable: false);
                    EditorUtility.SetDirty(existingTexture);
                    AssetDatabase.SaveAssetIfDirty(existingTexture);
                    AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                    wasCreated = false;
                    return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath) ?? existingTexture;
                }
            }

            var texture = new Texture2D(width, height, TextureFormat.RGBA32, mipChain: true, linear: true)
            {
                name = $"TerrainControl{controlMapIndex}",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            texture.SetPixels32(pixels);
            texture.Apply(updateMipmaps: true, makeNoLongerReadable: false);
            AssetDatabase.CreateAsset(texture, assetPath);
            Texture2D persistentTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
            if (persistentTexture == null)
            {
                throw new InvalidOperationException(
                    $"Failed to reload persistent terrain control map '{assetPath}'.");
            }

            wasCreated = true;
            return persistentTexture;
        }

        private static byte EncodeControlWeight(
            float[,,] weights,
            int y,
            int x,
            int layerIndex,
            int layerCount)
        {
            if (layerIndex < 0 || layerIndex >= layerCount || layerIndex >= weights.GetLength(2))
                return 0;

            return (byte)Mathf.RoundToInt(Mathf.Clamp01(weights[y, x, layerIndex]) * byte.MaxValue);
        }

        private static void DeleteCreatedAssets(List<string> createdAssetPaths)
        {
            for (int assetIndex = 0; assetIndex < createdAssetPaths.Count; assetIndex++)
            {
                string assetPath = createdAssetPaths[assetIndex];
                AssetDatabase.DeleteAsset(assetPath);
                AssetDatabase.DeleteAsset(assetPath + ".stream");
            }
        }

        private static void DestroyGeneratedData(VividTerrainData data)
        {
            if (data == null)
            {
                return;
            }

            for (int chunkIndex = 0; chunkIndex < data.Chunks.Count; chunkIndex++)
            {
                VividMeshletCollectionAsset meshlets = data.Chunks[chunkIndex].MeshletCollection;
                if (meshlets != null)
                {
                    Object.DestroyImmediate(meshlets);
                }
            }

            if (data.NormalizedHeightTexture != null)
                Object.DestroyImmediate(data.NormalizedHeightTexture);

            Object.DestroyImmediate(data);
        }
    }
}
