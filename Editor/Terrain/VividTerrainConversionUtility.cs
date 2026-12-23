using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor.TerrainTools
{
    internal static class VividTerrainConversionUtility
    {
        internal readonly struct Result
        {
            public Result(VividTerrain component, VividTerrainData data, string assetPath)
            {
                Component = component;
                Data = data;
                AssetPath = assetPath;
            }

            public VividTerrain Component { get; }

            public VividTerrainData Data { get; }

            public string AssetPath { get; }
        }

        internal readonly struct IncrementalResult
        {
            public IncrementalResult(
                VividTerrain component,
                VividTerrainData data,
                string assetPath,
                int rebuiltChunkCount,
                int reusedChunkCount,
                bool rebuiltSurface,
                bool wasFullRebuild)
            {
                Component = component;
                Data = data;
                AssetPath = assetPath;
                RebuiltChunkCount = rebuiltChunkCount;
                ReusedChunkCount = reusedChunkCount;
                RebuiltSurface = rebuiltSurface;
                WasFullRebuild = wasFullRebuild;
            }

            public VividTerrain Component { get; }

            public VividTerrainData Data { get; }

            public string AssetPath { get; }

            public int RebuiltChunkCount { get; }

            public int ReusedChunkCount { get; }

            public bool RebuiltSurface { get; }

            public bool WasFullRebuild { get; }
        }

        internal static Result EnableOnTerrain(
            UnityEngine.Terrain sourceTerrain,
            string assetPath,
            VividTerrainBakeSettings settings)
        {
            if (sourceTerrain == null)
            {
                throw new ArgumentNullException(nameof(sourceTerrain));
            }

            TerrainData terrainData = sourceTerrain.terrainData;
            if (terrainData == null)
            {
                throw new InvalidOperationException($"Terrain '{sourceTerrain.name}' has no TerrainData assigned.");
            }

            VividTerrain component = sourceTerrain.GetComponent<VividTerrain>();
            bool canRebuildExisting = component != null
                && component.Data != null
                && EditorUtility.IsPersistent(component.Data)
                && (string.IsNullOrWhiteSpace(assetPath)
                    || string.Equals(
                        AssetDatabase.GetAssetPath(component.Data).Replace('\\', '/'),
                        assetPath.Replace('\\', '/'),
                        StringComparison.OrdinalIgnoreCase));

            string resolvedAssetPath = canRebuildExisting
                ? AssetDatabase.GetAssetPath(component.Data).Replace('\\', '/')
                : string.IsNullOrWhiteSpace(assetPath)
                    ? GetDefaultAssetPath(sourceTerrain)
                    : assetPath.Replace('\\', '/');

            ResolveSourceAssetIdentity(terrainData, out string sourceGuid, out long sourceLocalFileId);
            VividTerrainAsyncRebuildManager.CancelForTerrain(component);
            VividTerrainData bakedData;
            VividTerrainEditorSyncManager.BeginSuppressSync();
            try
            {
                var bakeParameters = new VividTerrainBaker.Parameters
                {
                    SourceTerrainData = terrainData,
                    SourceMaterial = sourceTerrain.materialTemplate,
                    SourceTerrainDataGUID = sourceGuid,
                    SourceTerrainDataLocalFileID = sourceLocalFileId,
                    Settings = settings,
                    ProgressHandler = (progress, message) =>
                        EditorUtility.DisplayProgressBar("Build VividTerrain", message, progress),
                    LogErrorHandler = message => Debug.LogError($"[VividRP] {message}", sourceTerrain),
                };

                bakedData = canRebuildExisting
                    ? VividTerrainBaker.RebuildAssetInPlace(component.Data, bakeParameters)
                    : VividTerrainBaker.BakeToAsset(resolvedAssetPath, bakeParameters);
            }
            finally
            {
                VividTerrainEditorSyncManager.EndSuppressSync();
                EditorUtility.ClearProgressBar();
            }

            if (component == null)
            {
                component = Undo.AddComponent<VividTerrain>(sourceTerrain.gameObject);
            }

            Undo.RecordObject(component, "Enable VividTerrain");
            component.SetData(bakedData);
            component.UseGPUDrivenRendering = true;
            component.NotifyDataRebaked();
            EditorUtility.SetDirty(component);
            NotifyActiveTerrainsSharingData(bakedData, exclude: component);

            Selection.activeObject = component;
            return new Result(component, bakedData, resolvedAssetPath);
        }

        internal static IncrementalResult RebuildTerrainIncremental(
            VividTerrain terrain,
            bool forceFullRebuild = false,
            VividTerrainBakeSettings? overrideSettings = null)
        {
            if (terrain == null)
            {
                throw new ArgumentNullException(nameof(terrain));
            }

            if (forceFullRebuild
                || terrain.Data == null
                || !EditorUtility.IsPersistent(terrain.Data)
                || overrideSettings.HasValue)
            {
                Result fullResult = RebuildTerrain(terrain, overrideSettings);
                return new IncrementalResult(
                    fullResult.Component,
                    fullResult.Data,
                    fullResult.AssetPath,
                    rebuiltChunkCount: fullResult.Data != null ? fullResult.Data.Chunks.Count : 0,
                    reusedChunkCount: 0,
                    rebuiltSurface: true,
                    wasFullRebuild: true);
            }

            UnityEngine.Terrain sourceTerrain = terrain.SourceTerrain;
            TerrainData sourceTerrainData = ResolveSourceTerrainData(terrain, sourceTerrain);
            if (sourceTerrainData == null)
            {
                throw new InvalidOperationException(
                    $"Cannot rebuild VividTerrain '{terrain.name}': no source TerrainData was found."
                );
            }

            Material sourceMaterial = sourceTerrain != null
                ? sourceTerrain.materialTemplate
                : terrain.Data.SourceMaterial;
            VividTerrainBakeSettings settings = terrain.Data.BakeSettings;
            ResolveSourceAssetIdentity(sourceTerrainData, out string sourceGuid, out long sourceLocalFileId);

            VividTerrainOutdatedFlags flags = terrain.IsBakedDataOutdated
                ? terrain.OutdatedFlags
                : VividTerrainContentHashUtility.EvaluateOutdatedFlags(
                    terrain.Data,
                    sourceTerrainData,
                    sourceMaterial);

            string targetAssetPath = AssetDatabase.GetAssetPath(terrain.Data).Replace('\\', '/');
            if (flags == VividTerrainOutdatedFlags.None)
            {
                terrain.ClearBakedDataOutdated();
                return new IncrementalResult(
                    terrain,
                    terrain.Data,
                    targetAssetPath,
                    rebuiltChunkCount: 0,
                    reusedChunkCount: terrain.Data.Chunks.Count,
                    rebuiltSurface: false,
                    wasFullRebuild: false);
            }

            VividTerrainAsyncRebuildManager.CancelForTerrain(terrain);
            VividTerrainBaker.IncrementalRebuildResult bakeResult;
            VividTerrainEditorSyncManager.BeginSuppressSync();
            try
            {
                var bakeParameters = new VividTerrainBaker.Parameters
                {
                    SourceTerrainData = sourceTerrainData,
                    SourceMaterial = sourceMaterial,
                    SourceTerrainDataGUID = sourceGuid,
                    SourceTerrainDataLocalFileID = sourceLocalFileId,
                    Settings = settings,
                    ProgressHandler = (progress, message) =>
                        EditorUtility.DisplayProgressBar("Build VividTerrain Dirty Data", message, progress),
                    LogErrorHandler = message => Debug.LogError($"[VividRP] {message}", terrain),
                };

                bakeResult = VividTerrainBaker.RebuildIncrementalInPlace(
                    terrain.Data,
                    bakeParameters,
                    flags,
                    dirtyChunkIndices: terrain.AllGeometryChunksDirty ? null : terrain.DirtyGeometryChunkIndices,
                    forceAllChunks: terrain.AllGeometryChunksDirty,
                    hasDirtyHeightmapRegion: terrain.HasDirtyHeightmapTexelBounds,
                    dirtyHeightmapRegion: terrain.DirtyHeightmapTexelBounds);
            }
            finally
            {
                VividTerrainEditorSyncManager.EndSuppressSync();
                EditorUtility.ClearProgressBar();
            }

            if (terrain.Data != bakeResult.Data)
            {
                Undo.RecordObject(terrain, "Assign Rebuilt VividTerrain Data");
                terrain.SetData(bakeResult.Data);
            }

            terrain.NotifyDataRebaked();
            EditorUtility.SetDirty(terrain);
            NotifyActiveTerrainsSharingData(bakeResult.Data, exclude: terrain);

            return new IncrementalResult(
                terrain,
                bakeResult.Data,
                targetAssetPath,
                bakeResult.RebuiltChunkCount,
                bakeResult.ReusedChunkCount,
                bakeResult.RebuiltSurface,
                bakeResult.WasFullGeometryRebuild && bakeResult.RebuiltSurface);
        }

        internal static int RebuildAllOutdatedTerrains(
            bool forceFullRebuild = false,
            UnityEngine.SceneManagement.Scene? sceneFilter = null)
        {
            var candidates = new System.Collections.Generic.List<VividTerrain>();
            var activeTerrains = VividTerrain.ActiveTerrains;
            for (int i = 0; i < activeTerrains.Count; i++)
            {
                VividTerrain candidate = activeTerrains[i];
                if (candidate == null || !candidate.IsBakedDataOutdated)
                {
                    continue;
                }

                if (sceneFilter.HasValue && candidate.gameObject.scene != sceneFilter.Value)
                {
                    continue;
                }

                if (CanRebuildTerrain(candidate, out _))
                {
                    candidates.Add(candidate);
                }
            }

            int rebuiltCount = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                VividTerrain candidate = candidates[i];
                if (candidate == null || (!forceFullRebuild && !candidate.IsBakedDataOutdated))
                {
                    continue;
                }

                RebuildTerrainIncremental(candidate, forceFullRebuild);
                rebuiltCount++;
            }

            return rebuiltCount;
        }

        internal static Result RebuildTerrain(
            VividTerrain terrain,
            VividTerrainBakeSettings? overrideSettings = null)
        {
            if (terrain == null)
            {
                throw new ArgumentNullException(nameof(terrain));
            }

            UnityEngine.Terrain sourceTerrain = terrain.SourceTerrain;
            TerrainData sourceTerrainData = ResolveSourceTerrainData(terrain, sourceTerrain);
            if (sourceTerrainData == null)
            {
                throw new InvalidOperationException(
                    $"Cannot rebuild VividTerrain '{terrain.name}': no source TerrainData was found."
                );
            }

            Material sourceMaterial = sourceTerrain != null
                ? sourceTerrain.materialTemplate
                : terrain.Data != null
                    ? terrain.Data.SourceMaterial
                    : null;
            VividTerrainBakeSettings settings = overrideSettings
                ?? (terrain.Data != null ? terrain.Data.BakeSettings : VividTerrainBakeSettings.Default);
            ResolveSourceAssetIdentity(sourceTerrainData, out string sourceGuid, out long sourceLocalFileId);

            bool hasPersistentTarget = terrain.Data != null && EditorUtility.IsPersistent(terrain.Data);
            string targetAssetPath = hasPersistentTarget
                ? AssetDatabase.GetAssetPath(terrain.Data).Replace('\\', '/')
                : sourceTerrain != null
                    ? GetDefaultAssetPath(sourceTerrain)
                    : GetDefaultAssetPath(sourceTerrainData, terrain.name);

            VividTerrainAsyncRebuildManager.CancelForTerrain(terrain);
            VividTerrainData bakedData;
            VividTerrainEditorSyncManager.BeginSuppressSync();
            try
            {
                var bakeParameters = new VividTerrainBaker.Parameters
                {
                    SourceTerrainData = sourceTerrainData,
                    SourceMaterial = sourceMaterial,
                    SourceTerrainDataGUID = sourceGuid,
                    SourceTerrainDataLocalFileID = sourceLocalFileId,
                    Settings = settings,
                    ProgressHandler = (progress, message) =>
                        EditorUtility.DisplayProgressBar("Rebuild VividTerrain", message, progress),
                    LogErrorHandler = message => Debug.LogError($"[VividRP] {message}", terrain),
                };

                bakedData = hasPersistentTarget
                    ? VividTerrainBaker.RebuildAssetInPlace(terrain.Data, bakeParameters)
                    : VividTerrainBaker.BakeToAsset(targetAssetPath, bakeParameters);
            }
            finally
            {
                VividTerrainEditorSyncManager.EndSuppressSync();
                EditorUtility.ClearProgressBar();
            }

            if (terrain.Data != bakedData)
            {
                Undo.RecordObject(terrain, "Assign Rebuilt VividTerrain Data");
                terrain.SetData(bakedData);
            }

            terrain.NotifyDataRebaked();
            EditorUtility.SetDirty(terrain);
            NotifyActiveTerrainsSharingData(bakedData, exclude: terrain);
            return new Result(terrain, bakedData, targetAssetPath);
        }

        internal static bool CanRebuildTerrain(VividTerrain terrain, out string reason)
        {
            if (terrain == null)
            {
                reason = "No VividTerrain component selected.";
                return false;
            }

            if (ResolveSourceTerrainData(terrain, terrain.SourceTerrain) == null)
            {
                reason = terrain.HasSourceTerrain
                    ? "The paired Unity Terrain has no TerrainData assigned."
                    : "The source TerrainData asset could not be resolved from this VividTerrainData.";
                return false;
            }

            reason = string.Empty;
            return true;
        }

        internal static Result CreateCopy(
            UnityEngine.Terrain sourceTerrain,
            string assetPath,
            VividTerrainBakeSettings settings)
        {
            if (sourceTerrain == null)
            {
                throw new ArgumentNullException(nameof(sourceTerrain));
            }

            TerrainData terrainData = sourceTerrain.terrainData;
            if (terrainData == null)
            {
                throw new InvalidOperationException($"Terrain '{sourceTerrain.name}' has no TerrainData assigned.");
            }

            ResolveSourceAssetIdentity(terrainData, out string sourceGuid, out long sourceLocalFileId);
            VividTerrainData bakedData;
            try
            {
                bakedData = VividTerrainBaker.BakeToAsset(
                    assetPath,
                    new VividTerrainBaker.Parameters
                    {
                        SourceTerrainData = terrainData,
                        SourceMaterial = sourceTerrain.materialTemplate,
                        SourceTerrainDataGUID = sourceGuid,
                        SourceTerrainDataLocalFileID = sourceLocalFileId,
                        Settings = settings,
                        ProgressHandler = (progress, message) =>
                            EditorUtility.DisplayProgressBar("Bake VividTerrain", message, progress),
                        LogErrorHandler = message => Debug.LogError($"[VividRP] {message}", sourceTerrain),
                    }
                );
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            GameObject convertedObject = CreateTerrainCopy(sourceTerrain);
            UnityEngine.Terrain copiedTerrain = convertedObject.GetComponent<UnityEngine.Terrain>();
            VividTerrain component = convertedObject.GetComponent<VividTerrain>();
            if (component == null)
            {
                component = Undo.AddComponent<VividTerrain>(convertedObject);
            }

            Undo.RecordObject(component, "Assign VividTerrain Data");
            component.SetData(bakedData);
            EditorUtility.SetDirty(component);

            if (copiedTerrain != null)
            {
                Undo.DestroyObjectImmediate(copiedTerrain);
            }

            Selection.activeObject = component;
            return new Result(component, bakedData, assetPath);
        }

        private static GameObject CreateTerrainCopy(UnityEngine.Terrain sourceTerrain)
        {
            GameObject sourceObject = sourceTerrain.gameObject;
            Transform sourceTransform = sourceObject.transform;
            GameObject copy = UnityEngine.Object.Instantiate(sourceObject);
            copy.name = sourceObject.name + " VividTerrain";

            Transform copyTransform = copy.transform;
            copyTransform.SetParent(sourceTransform.parent, worldPositionStays: false);
            copyTransform.SetLocalPositionAndRotation(sourceTransform.localPosition, sourceTransform.localRotation);
            copyTransform.localScale = sourceTransform.localScale;
            copyTransform.SetSiblingIndex(sourceTransform.GetSiblingIndex() + 1);

            Undo.RegisterCreatedObjectUndo(copy, "Create VividTerrain Copy");
            return copy;
        }

        internal static string GetDefaultAssetPath(UnityEngine.Terrain sourceTerrain)
        {
            if (sourceTerrain == null)
            {
                return string.Empty;
            }

            return GetDefaultAssetPath(sourceTerrain.terrainData, sourceTerrain.name);
        }

        private static string GetDefaultAssetPath(TerrainData terrainData, string terrainName)
        {
            string sourcePath = terrainData != null
                ? AssetDatabase.GetAssetPath(terrainData)
                : string.Empty;
            string targetFolder = "Assets";
            if (!string.IsNullOrEmpty(sourcePath) && sourcePath.StartsWith("Assets/", StringComparison.Ordinal))
            {
                targetFolder = Path.GetDirectoryName(sourcePath)?.Replace('\\', '/') ?? "Assets";
            }

            string fileName = SanitizeFileName(terrainName) + "_VividTerrain.asset";
            return AssetDatabase.GenerateUniqueAssetPath($"{targetFolder}/{fileName}");
        }

        private static TerrainData ResolveSourceTerrainData(
            VividTerrain terrain,
            UnityEngine.Terrain sourceTerrain)
        {
            if (sourceTerrain != null && sourceTerrain.terrainData != null)
            {
                return sourceTerrain.terrainData;
            }

            VividTerrainData bakedData = terrain != null ? terrain.Data : null;
            if (bakedData == null || string.IsNullOrWhiteSpace(bakedData.SourceTerrainDataGUID))
            {
                return null;
            }

            string sourcePath = AssetDatabase.GUIDToAssetPath(bakedData.SourceTerrainDataGUID);
            return !string.IsNullOrWhiteSpace(sourcePath)
                ? AssetDatabase.LoadAssetAtPath<TerrainData>(sourcePath)
                : null;
        }

        private static void NotifyActiveTerrainsSharingData(
            VividTerrainData data,
            VividTerrain exclude)
        {
            if (data == null)
            {
                return;
            }

            var activeTerrains = VividTerrain.ActiveTerrains;
            for (int i = activeTerrains.Count - 1; i >= 0; i--)
            {
                VividTerrain other = activeTerrains[i];
                if (other != null && other != exclude && other.Data == data)
                {
                    other.NotifyDataRebaked();
                }
            }
        }

        private static void ResolveSourceAssetIdentity(
            TerrainData terrainData,
            out string sourceGuid,
            out long sourceLocalFileId)
        {
            sourceGuid = string.Empty;
            sourceLocalFileId = 0L;
            if (terrainData == null)
            {
                return;
            }

            string sourcePath = AssetDatabase.GetAssetPath(terrainData);
            if (!string.IsNullOrEmpty(sourcePath))
            {
                sourceGuid = AssetDatabase.AssetPathToGUID(sourcePath);
            }

            if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(
                    terrainData,
                    out string resolvedGuid,
                    out long resolvedLocalFileId))
            {
                if (!string.IsNullOrEmpty(resolvedGuid))
                {
                    sourceGuid = resolvedGuid;
                }

                sourceLocalFileId = resolvedLocalFileId;
            }
        }

        private static string SanitizeFileName(string value)
        {
            string fileName = string.IsNullOrWhiteSpace(value) ? "Terrain" : value;
            char[] invalidCharacters = Path.GetInvalidFileNameChars();
            for (int index = 0; index < invalidCharacters.Length; index++)
            {
                fileName = fileName.Replace(invalidCharacters[index], '_');
            }

            return fileName;
        }
    }
}
