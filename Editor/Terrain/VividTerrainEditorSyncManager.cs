using System;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using VividRP.Runtime;

namespace VividRP.Editor.TerrainTools
{
    /// <summary>
    /// Tracks Unity built-in Terrain edits with granular geometry/surface separation,
    /// reconciles content hashes on undo/scene load, and enforces automatic incremental
    /// rebuilds before scene save.
    /// </summary>
    [InitializeOnLoad]
    internal static class VividTerrainEditorSyncManager
    {
        private const string AutoBuildOnSceneSavePrefKey = "VividRP.Terrain.AutoBuildOnSceneSave";
        private const string LiveAlphamapPreviewPrefKey = "VividRP.Terrain.LiveAlphamapPreviewEnabled";
        private static int s_SuppressSyncDepth;
        private static bool s_InitialReconcileScheduled;

        static VividTerrainEditorSyncManager()
        {
            VividTerrain.LiveAlphamapPreviewEnabled = EditorPrefs.GetBool(LiveAlphamapPreviewPrefKey, true);
            TerrainCallbacks.heightmapChanged += OnTerrainHeightmapChanged;
            TerrainCallbacks.textureChanged += OnTerrainTextureChanged;
            ObjectChangeEvents.changesPublished += OnObjectChangesPublished;
            Undo.undoRedoPerformed += OnUndoRedoPerformed;
            EditorSceneManager.sceneOpened += OnSceneOpened;
            EditorSceneManager.sceneSaving += OnSceneSaving;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;

            ScheduleInitialReconcile();
        }

        internal static bool AutoBuildOnSceneSave
        {
            get => EditorPrefs.GetBool(AutoBuildOnSceneSavePrefKey, true);
            set => EditorPrefs.SetBool(AutoBuildOnSceneSavePrefKey, value);
        }

        internal static bool LiveAlphamapPreviewEnabled
        {
            get => VividTerrain.LiveAlphamapPreviewEnabled;
            set
            {
                EditorPrefs.SetBool(LiveAlphamapPreviewPrefKey, value);
                VividTerrain.LiveAlphamapPreviewEnabled = value;
            }
        }

        internal static void BeginSuppressSync()
        {
            s_SuppressSyncDepth++;
        }

        internal static void EndSuppressSync()
        {
            if (s_SuppressSyncDepth > 0)
            {
                s_SuppressSyncDepth--;
            }
        }

        internal static void ReconcileAllActiveTerrains()
        {
            if (s_SuppressSyncDepth > 0)
            {
                return;
            }

            var activeTerrains = VividTerrain.ActiveTerrains;
            for (int i = activeTerrains.Count - 1; i >= 0; i--)
            {
                VividTerrain vividTerrain = activeTerrains[i];
                if (vividTerrain != null && vividTerrain.HasSourceTerrain)
                {
                    ReconcileTerrainAgainstSource(vividTerrain);
                }
            }
        }

        internal static void ReconcileTerrainAgainstSource(VividTerrain vividTerrain)
        {
            if (vividTerrain == null || !vividTerrain.HasSourceTerrain)
            {
                return;
            }

            UnityEngine.Terrain sourceTerrain = vividTerrain.SourceTerrain;
            TerrainData sourceTerrainData = sourceTerrain != null ? sourceTerrain.terrainData : null;
            VividTerrainData bakedData = vividTerrain.Data;

            if (bakedData == null || sourceTerrainData == null)
            {
                vividTerrain.UpdateRenderingMethod();
                return;
            }

            if (!bakedData.HasContentHashes)
            {
                vividTerrain.UpdateRenderingMethod();
                return;
            }

            VividTerrainOutdatedFlags flags = VividTerrainContentHashUtility.EvaluateOutdatedFlags(
                bakedData,
                sourceTerrainData,
                sourceTerrain.materialTemplate);

            if (flags == VividTerrainOutdatedFlags.None)
            {
                vividTerrain.ClearBakedDataOutdated();
                return;
            }

            if (flags == VividTerrainOutdatedFlags.Geometry)
            {
                if (!vividTerrain.IsGeometryOutdated)
                {
                    vividTerrain.MarkGeometryOutdated("Source TerrainData geometry differs from baked data.");
                }
                else
                {
                    vividTerrain.UpdateRenderingMethod();
                }
            }
            else if (flags == VividTerrainOutdatedFlags.Surface)
            {
                if (!vividTerrain.IsSurfaceOutdated)
                {
                    vividTerrain.MarkSurfaceOutdated("Source TerrainData surface differs from baked data.");
                }
                else
                {
                    vividTerrain.UpdateRenderingMethod();
                }
            }
            else
            {
                vividTerrain.MarkBakedDataOutdated("Source TerrainData geometry and surface differ from baked data.");
            }
        }

        internal static int HandleSceneSaving(Scene scene, string scenePath)
        {
            if (s_SuppressSyncDepth > 0 || !AutoBuildOnSceneSave || !scene.IsValid())
            {
                return 0;
            }

            if (IsAutoSaveOrTempScenePath(scenePath))
            {
                return 0;
            }

            int rebuiltCount = VividTerrainConversionUtility.RebuildAllOutdatedTerrains(
                forceFullRebuild: false,
                sceneFilter: scene);
            if (rebuiltCount > 0)
            {
                Debug.Log(
                    $"[VividRP] Auto-rebuilt {rebuiltCount} outdated VividTerrain(s) before saving scene '{scene.name}'."
                );
            }

            return rebuiltCount;
        }

        private static void ScheduleInitialReconcile()
        {
            if (s_InitialReconcileScheduled)
            {
                return;
            }

            s_InitialReconcileScheduled = true;
            EditorApplication.delayCall += () =>
            {
                s_InitialReconcileScheduled = false;
                ReconcileAllActiveTerrains();
            };
        }

        private static void OnBeforeAssemblyReload()
        {
            TerrainCallbacks.heightmapChanged -= OnTerrainHeightmapChanged;
            TerrainCallbacks.textureChanged -= OnTerrainTextureChanged;
            ObjectChangeEvents.changesPublished -= OnObjectChangesPublished;
            Undo.undoRedoPerformed -= OnUndoRedoPerformed;
            EditorSceneManager.sceneOpened -= OnSceneOpened;
            EditorSceneManager.sceneSaving -= OnSceneSaving;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
        }

        private static void OnSceneOpened(Scene scene, OpenSceneMode mode)
        {
            ReconcileAllActiveTerrains();
        }

        private static void OnSceneSaving(Scene scene, string path)
        {
            HandleSceneSaving(scene, path);
        }

        private static void OnTerrainHeightmapChanged(
            UnityEngine.Terrain terrain,
            RectInt heightRegion,
            bool synched)
        {
            if (s_SuppressSyncDepth > 0 || terrain == null)
            {
                return;
            }

            MarkTerrainsGeometryRegionOutdated(
                terrain,
                terrain.terrainData,
                heightRegion,
                "Heightmap modified.",
                expandNormalNeighborhood: true);
        }

        private static void OnTerrainTextureChanged(
            UnityEngine.Terrain terrain,
            string textureName,
            RectInt texelRegion,
            bool synched)
        {
            if (s_SuppressSyncDepth > 0 || terrain == null)
            {
                return;
            }

            if (string.Equals(textureName, "holes", StringComparison.OrdinalIgnoreCase))
            {
                TerrainData td = terrain.terrainData;
                RectInt heightmapRegion = MapHolesRegionToHeightmapRegion(td, texelRegion);
                MarkTerrainsGeometryRegionOutdated(
                    terrain,
                    td,
                    heightmapRegion,
                    "Terrain holes modified.",
                    expandNormalNeighborhood: false);
                return;
            }

            if (string.Equals(textureName, "alphamap", StringComparison.OrdinalIgnoreCase))
            {
                MarkTerrainsSurfaceOutdated(
                    terrain,
                    terrain.terrainData,
                    "Terrain alphamap modified.",
                    isAlphamapOnlyEdit: true);
                return;
            }

            MarkTerrainsAllOutdated(terrain, terrain.terrainData, $"Terrain texture '{textureName}' modified.");
        }

        private static void OnObjectChangesPublished(ref ObjectChangeEventStream stream)
        {
            if (s_SuppressSyncDepth > 0 || VividTerrain.ActiveTerrains.Count == 0)
            {
                return;
            }

            for (int i = 0; i < stream.length; i++)
            {
                ObjectChangeKind kind = stream.GetEventType(i);
                if (kind == ObjectChangeKind.ChangeAssetObjectProperties)
                {
                    stream.GetChangeAssetObjectPropertiesEvent(i, out ChangeAssetObjectPropertiesEventArgs args);
                    UnityEngine.Object changedObject = EditorUtility.EntityIdToObject(args.entityId);
                    if (changedObject is TerrainData terrainData)
                    {
                        ReconcileTerrainsForSourceData(terrainData, "Source TerrainData modified.");
                    }
                    else if (changedObject is TerrainLayer terrainLayer)
                    {
                        MarkTerrainsUsingLayerSurfaceOutdated(
                            terrainLayer,
                            $"TerrainLayer '{terrainLayer.name}' modified.");
                    }
                }
                else if (kind == ObjectChangeKind.ChangeGameObjectOrComponentProperties)
                {
                    stream.GetChangeGameObjectOrComponentPropertiesEvent(
                        i,
                        out ChangeGameObjectOrComponentPropertiesEventArgs args);
                    UnityEngine.Object changedObject = EditorUtility.EntityIdToObject(args.entityId);
                    if (changedObject is UnityEngine.Terrain terrain
                        && terrain.TryGetComponent(out VividTerrain vividTerrain))
                    {
                        ReconcileTerrainAgainstSource(vividTerrain);
                    }
                }
            }
        }

        private static void OnUndoRedoPerformed()
        {
            if (s_SuppressSyncDepth > 0)
            {
                return;
            }

            ReconcileAllActiveTerrains();
        }

        private static void MarkTerrainsGeometryRegionOutdated(
            UnityEngine.Terrain directTerrain,
            TerrainData terrainData,
            RectInt heightmapRegion,
            string reason,
            bool expandNormalNeighborhood)
        {
            if (directTerrain != null && directTerrain.TryGetComponent(out VividTerrain directVividTerrain))
            {
                directVividTerrain.MarkGeometryRegionOutdated(heightmapRegion, reason, expandNormalNeighborhood);
                VividTerrainAsyncRebuildManager.NotifyGeometryEdited(directVividTerrain);
            }

            if (terrainData == null)
            {
                return;
            }

            var activeTerrains = VividTerrain.ActiveTerrains;
            for (int i = activeTerrains.Count - 1; i >= 0; i--)
            {
                VividTerrain vividTerrain = activeTerrains[i];
                if (vividTerrain == null)
                {
                    continue;
                }

                UnityEngine.Terrain pairedTerrain = vividTerrain.SourceTerrain;
                if (pairedTerrain != null && pairedTerrain != directTerrain && pairedTerrain.terrainData == terrainData)
                {
                    vividTerrain.MarkGeometryRegionOutdated(heightmapRegion, reason, expandNormalNeighborhood);
                    VividTerrainAsyncRebuildManager.NotifyGeometryEdited(vividTerrain);
                }
            }
        }

        private static void MarkTerrainsSurfaceOutdated(
            UnityEngine.Terrain directTerrain,
            TerrainData terrainData,
            string reason,
            bool isAlphamapOnlyEdit = false)
        {
            if (directTerrain != null && directTerrain.TryGetComponent(out VividTerrain directVividTerrain))
            {
                directVividTerrain.MarkSurfaceOutdated(reason, isAlphamapOnlyEdit);
            }

            if (terrainData == null)
            {
                return;
            }

            var activeTerrains = VividTerrain.ActiveTerrains;
            for (int i = activeTerrains.Count - 1; i >= 0; i--)
            {
                VividTerrain vividTerrain = activeTerrains[i];
                if (vividTerrain == null)
                {
                    continue;
                }

                UnityEngine.Terrain pairedTerrain = vividTerrain.SourceTerrain;
                if (pairedTerrain != null && pairedTerrain != directTerrain && pairedTerrain.terrainData == terrainData)
                {
                    vividTerrain.MarkSurfaceOutdated(reason, isAlphamapOnlyEdit);
                }
            }
        }

        private static void MarkTerrainsAllOutdated(
            UnityEngine.Terrain directTerrain,
            TerrainData terrainData,
            string reason)
        {
            if (directTerrain != null && directTerrain.TryGetComponent(out VividTerrain directVividTerrain))
            {
                directVividTerrain.MarkBakedDataOutdated(reason);
            }

            if (terrainData == null)
            {
                return;
            }

            var activeTerrains = VividTerrain.ActiveTerrains;
            for (int i = activeTerrains.Count - 1; i >= 0; i--)
            {
                VividTerrain vividTerrain = activeTerrains[i];
                if (vividTerrain == null)
                {
                    continue;
                }

                UnityEngine.Terrain pairedTerrain = vividTerrain.SourceTerrain;
                if (pairedTerrain != null && pairedTerrain != directTerrain && pairedTerrain.terrainData == terrainData)
                {
                    vividTerrain.MarkBakedDataOutdated(reason);
                }
            }
        }

        private static void ReconcileTerrainsForSourceData(TerrainData terrainData, string fallbackReason)
        {
            if (terrainData == null)
            {
                return;
            }

            var activeTerrains = VividTerrain.ActiveTerrains;
            for (int i = activeTerrains.Count - 1; i >= 0; i--)
            {
                VividTerrain vividTerrain = activeTerrains[i];
                if (vividTerrain == null)
                {
                    continue;
                }

                UnityEngine.Terrain pairedTerrain = vividTerrain.SourceTerrain;
                if (pairedTerrain == null || pairedTerrain.terrainData != terrainData)
                {
                    continue;
                }

                if (vividTerrain.Data != null && vividTerrain.Data.HasContentHashes)
                {
                    ReconcileTerrainAgainstSource(vividTerrain);
                }
                else
                {
                    vividTerrain.MarkBakedDataOutdated(fallbackReason);
                }
            }
        }

        private static void MarkTerrainsUsingLayerSurfaceOutdated(TerrainLayer layer, string reason)
        {
            if (layer == null)
            {
                return;
            }

            var activeTerrains = VividTerrain.ActiveTerrains;
            for (int i = activeTerrains.Count - 1; i >= 0; i--)
            {
                VividTerrain vividTerrain = activeTerrains[i];
                if (vividTerrain == null)
                {
                    continue;
                }

                UnityEngine.Terrain pairedTerrain = vividTerrain.SourceTerrain;
                TerrainData terrainData = pairedTerrain != null ? pairedTerrain.terrainData : null;
                if (terrainData == null)
                {
                    continue;
                }

                TerrainLayer[] layers = terrainData.terrainLayers;
                if (layers == null)
                {
                    continue;
                }

                for (int layerIndex = 0; layerIndex < layers.Length; layerIndex++)
                {
                    if (layers[layerIndex] == layer)
                    {
                        vividTerrain.MarkSurfaceOutdated(reason);
                        break;
                    }
                }
            }
        }

        internal static RectInt MapHolesRegionToHeightmapRegion(TerrainData terrainData, RectInt holesRegion)
        {
            if (terrainData == null || terrainData.heightmapResolution < 2)
            {
                return holesRegion;
            }

            int heightmapResolution = terrainData.heightmapResolution;
            int holesResolution = terrainData.holesResolution;
            if (holesResolution <= 0 || holesRegion.width <= 0 || holesRegion.height <= 0)
            {
                return new RectInt(0, 0, heightmapResolution, heightmapResolution);
            }

            int heightmapQuadCount = heightmapResolution - 1;
            int xMin = Mathf.Clamp(
                Mathf.FloorToInt(holesRegion.xMin / (float) holesResolution * heightmapQuadCount),
                0,
                heightmapResolution - 1);
            int yMin = Mathf.Clamp(
                Mathf.FloorToInt(holesRegion.yMin / (float) holesResolution * heightmapQuadCount),
                0,
                heightmapResolution - 1);
            int xMax = Mathf.Clamp(
                Mathf.CeilToInt(holesRegion.xMax / (float) holesResolution * heightmapQuadCount) + 1,
                xMin + 1,
                heightmapResolution);
            int yMax = Mathf.Clamp(
                Mathf.CeilToInt(holesRegion.yMax / (float) holesResolution * heightmapQuadCount) + 1,
                yMin + 1,
                heightmapResolution);
            return new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);
        }

        private static bool IsAutoSaveOrTempScenePath(string scenePath)
        {
            if (string.IsNullOrWhiteSpace(scenePath))
            {
                return false;
            }

            string normalized = scenePath.Replace('\\', '/');
            return normalized.StartsWith("Temp/", StringComparison.OrdinalIgnoreCase)
                || normalized.Contains("/Temp/", StringComparison.OrdinalIgnoreCase)
                || normalized.Contains("__backup", StringComparison.OrdinalIgnoreCase)
                || normalized.Contains("AutoSave", StringComparison.OrdinalIgnoreCase);
        }
    }
}
