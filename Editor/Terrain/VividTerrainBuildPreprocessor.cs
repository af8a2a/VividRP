using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor.TerrainTools
{
    /// <summary>
    /// Ensures all VividTerrainData assets match their source Unity TerrainData before Player builds.
    /// Automatically performs incremental in-place rebuilds when enabled, or fails the build with
    /// actionable diagnostics when strict validation mode is configured.
    /// </summary>
    internal sealed class VividTerrainBuildPreprocessor : IPreprocessBuildWithReport
    {
        private const string AutoBuildOnPlayerBuildPrefKey = "VividRP.Terrain.AutoBuildOnPlayerBuild";

        public int callbackOrder => 0;

        internal static bool AutoBuildOnPlayerBuild
        {
            get => EditorPrefs.GetBool(AutoBuildOnPlayerBuildPrefKey, true);
            set => EditorPrefs.SetBool(AutoBuildOnPlayerBuildPrefKey, value);
        }

        public void OnPreprocessBuild(BuildReport report)
        {
            ValidateAndSyncTerrainsForBuild(AutoBuildOnPlayerBuild);
        }

        internal static int ValidateAndSyncTerrainsForBuild(
            bool autoRebuild,
            string searchFolder = null)
        {
            int rebuiltCount = 0;
            var outdatedAssetPaths = new List<string>();
            var processedDataAssets = new HashSet<VividTerrainData>();

            // 1. Validate / rebuild active scene VividTerrains first (respecting paired Terrain components).
            var activeTerrains = VividTerrain.ActiveTerrains;
            var activeSnapshot = new List<VividTerrain>(activeTerrains.Count);
            for (int i = 0; i < activeTerrains.Count; i++)
            {
                if (activeTerrains[i] != null)
                {
                    activeSnapshot.Add(activeTerrains[i]);
                }
            }

            for (int i = 0; i < activeSnapshot.Count; i++)
            {
                VividTerrain terrain = activeSnapshot[i];
                if (terrain == null || terrain.Data == null)
                {
                    continue;
                }

                string dataPath = AssetDatabase.GetAssetPath(terrain.Data)?.Replace('\\', '/') ?? string.Empty;
                if (!string.IsNullOrEmpty(searchFolder)
                    && !dataPath.StartsWith(searchFolder.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                VividTerrainEditorSyncManager.ReconcileTerrainAgainstSource(terrain);
                if (!terrain.IsBakedDataOutdated)
                {
                    processedDataAssets.Add(terrain.Data);
                    continue;
                }

                if (!autoRebuild)
                {
                    outdatedAssetPaths.Add(string.IsNullOrEmpty(dataPath) ? terrain.name : dataPath);
                    processedDataAssets.Add(terrain.Data);
                    continue;
                }

                if (VividTerrainConversionUtility.CanRebuildTerrain(terrain, out _))
                {
                    VividTerrainConversionUtility.RebuildTerrainIncremental(terrain, forceFullRebuild: false);
                    rebuiltCount++;
                    processedDataAssets.Add(terrain.Data);
                }
            }

            // 2. Validate persistent VividTerrainData assets across the project (or scoped folder).
            string[] searchFolders = string.IsNullOrWhiteSpace(searchFolder)
                ? null
                : new[] { searchFolder.Replace('\\', '/') };
            string[] guids = searchFolders != null
                ? AssetDatabase.FindAssets("t:VividTerrainData", searchFolders)
                : AssetDatabase.FindAssets("t:VividTerrainData");

            for (int i = 0; i < guids.Length; i++)
            {
                string assetPath = AssetDatabase.GUIDToAssetPath(guids[i]);
                if (string.IsNullOrEmpty(assetPath))
                {
                    continue;
                }

                VividTerrainData terrainDataAsset = AssetDatabase.LoadAssetAtPath<VividTerrainData>(assetPath);
                if (terrainDataAsset == null
                    || processedDataAssets.Contains(terrainDataAsset)
                    || !terrainDataAsset.HasContentHashes
                    || string.IsNullOrWhiteSpace(terrainDataAsset.SourceTerrainDataGUID))
                {
                    continue;
                }

                string sourcePath = AssetDatabase.GUIDToAssetPath(terrainDataAsset.SourceTerrainDataGUID);
                if (string.IsNullOrWhiteSpace(sourcePath))
                {
                    continue;
                }

                TerrainData sourceTerrainData = AssetDatabase.LoadAssetAtPath<TerrainData>(sourcePath);
                if (sourceTerrainData == null)
                {
                    continue;
                }

                VividTerrainOutdatedFlags flags = VividTerrainContentHashUtility.EvaluateOutdatedFlags(
                    terrainDataAsset,
                    sourceTerrainData,
                    terrainDataAsset.SourceMaterial);
                if (flags == VividTerrainOutdatedFlags.None)
                {
                    continue;
                }

                if (!autoRebuild)
                {
                    outdatedAssetPaths.Add(assetPath);
                    continue;
                }

                VividTerrainEditorSyncManager.BeginSuppressSync();
                try
                {
                    VividTerrainBaker.RebuildIncrementalInPlace(
                        terrainDataAsset,
                        new VividTerrainBaker.Parameters
                        {
                            SourceTerrainData = sourceTerrainData,
                            SourceMaterial = terrainDataAsset.SourceMaterial,
                            SourceTerrainDataGUID = terrainDataAsset.SourceTerrainDataGUID,
                            Settings = terrainDataAsset.BakeSettings,
                            LogErrorHandler = message => Debug.LogError($"[VividRP] {message}", terrainDataAsset),
                        },
                        flags);
                    rebuiltCount++;
                }
                finally
                {
                    VividTerrainEditorSyncManager.EndSuppressSync();
                }
            }

            if (outdatedAssetPaths.Count > 0)
            {
                throw new BuildFailedException(
                    $"[VividRP] Build aborted: {outdatedAssetPaths.Count} VividTerrainData asset(s) are out of date with their source TerrainData: "
                    + string.Join(", ", outdatedAssetPaths)
                    + ". Rebuild them or enable Auto-Build on Player Build."
                );
            }

            if (rebuiltCount > 0)
            {
                Debug.Log($"[VividRP] Pre-build sync incrementally rebuilt {rebuiltCount} outdated VividTerrainData asset(s).");
            }

            return rebuiltCount;
        }
    }
}
