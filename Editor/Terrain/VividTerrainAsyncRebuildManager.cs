using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor.TerrainTools
{
    /// <summary>
    /// Debounces terrain geometry edits and executes dirty chunk Meshlet generation on background
    /// worker threads, verifying GeometryEditRevision on main-thread commit to reject stale results.
    /// Mirrors UE5's LandscapeNaniteBuildLag + FAsyncBuildData race-safe completion pattern.
    /// </summary>
    [InitializeOnLoad]
    internal static class VividTerrainAsyncRebuildManager
    {
        private const string AutoAsyncRebuildPrefKey = "VividRP.Terrain.AutoAsyncRebuildEnabled";
        private const string DebounceSecondsPrefKey = "VividRP.Terrain.AsyncRebuildDebounceSeconds";
        private const float DefaultDebounceSeconds = 0.35f;

        private sealed class PendingRequest
        {
            public VividTerrain Terrain;
            public double DispatchAfterTime;
            public uint TargetGeometryRevision;
        }

        private sealed class InFlightJob
        {
            public VividTerrain Terrain;
            public VividTerrainData TargetData;
            public uint CapturedGeometryRevision;
            public CancellationTokenSource Cancellation;
            public Task<VividTerrainBaker.AsyncGeometryBuildOutput> Task;
        }

        private static readonly Dictionary<VividTerrain, PendingRequest> s_PendingByTerrain = new();
        private static readonly Dictionary<VividTerrain, InFlightJob> s_InFlightByTerrain = new();
        private static readonly List<VividTerrain> s_ScratchKeys = new();

        static VividTerrainAsyncRebuildManager()
        {
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
        }

        internal static bool AutoAsyncRebuildEnabled
        {
            get => EditorPrefs.GetBool(AutoAsyncRebuildPrefKey, false);
            set
            {
                if (AutoAsyncRebuildEnabled == value)
                {
                    return;
                }

                EditorPrefs.SetBool(AutoAsyncRebuildPrefKey, value);
                if (!value)
                {
                    CancelAllPendingAndInFlight();
                }
                else
                {
                    ScheduleAllOutdatedGeometryTerrains();
                }
            }
        }

        internal static float DebounceSeconds
        {
            get => Mathf.Clamp(EditorPrefs.GetFloat(DebounceSecondsPrefKey, DefaultDebounceSeconds), 0.05f, 5.0f);
            set => EditorPrefs.SetFloat(DebounceSecondsPrefKey, Mathf.Clamp(value, 0.05f, 5.0f));
        }

        internal static int ActiveAsyncJobCount => s_InFlightByTerrain.Count;

        internal static int PendingDebouncedCount => s_PendingByTerrain.Count;

        internal static bool HasPendingOrInFlightWork(VividTerrain terrain)
        {
            return terrain != null
                && (s_PendingByTerrain.ContainsKey(terrain) || s_InFlightByTerrain.ContainsKey(terrain));
        }

        internal static void NotifyGeometryEdited(VividTerrain terrain)
        {
            if (terrain == null || !terrain.IsGeometryOutdated)
            {
                return;
            }

            if (s_InFlightByTerrain.TryGetValue(terrain, out InFlightJob existingJob))
            {
                existingJob.Cancellation.Cancel();
            }

            if (!AutoAsyncRebuildEnabled)
            {
                return;
            }

            ScheduleDebouncedRebuild(terrain);
        }

        internal static void ScheduleDebouncedRebuild(VividTerrain terrain, float? overrideDebounceSeconds = null)
        {
            if (terrain == null || !terrain.IsGeometryOutdated)
            {
                return;
            }

            double delay = overrideDebounceSeconds.HasValue
                ? Mathf.Max(0.0f, overrideDebounceSeconds.Value)
                : DebounceSeconds;
            s_PendingByTerrain[terrain] = new PendingRequest
            {
                Terrain = terrain,
                DispatchAfterTime = EditorApplication.timeSinceStartup + delay,
                TargetGeometryRevision = terrain.GeometryEditRevision,
            };
        }

        internal static void CancelForTerrain(VividTerrain terrain)
        {
            if (terrain == null)
            {
                return;
            }

            s_PendingByTerrain.Remove(terrain);
            if (s_InFlightByTerrain.TryGetValue(terrain, out InFlightJob job))
            {
                job.Cancellation.Cancel();
            }
        }

        internal static void CancelAllPendingAndInFlight()
        {
            s_PendingByTerrain.Clear();
            foreach (InFlightJob job in s_InFlightByTerrain.Values)
            {
                job.Cancellation.Cancel();
            }
        }

        internal static bool TryDispatchAsyncGeometryRebuildNow(VividTerrain terrain)
        {
            if (terrain == null
                || !terrain.IsGeometryOutdated
                || terrain.Data == null
                || !EditorUtility.IsPersistent(terrain.Data)
                || s_InFlightByTerrain.ContainsKey(terrain))
            {
                return false;
            }

            UnityEngine.Terrain sourceTerrain = terrain.SourceTerrain;
            TerrainData sourceTerrainData = sourceTerrain != null ? sourceTerrain.terrainData : null;
            if (sourceTerrainData == null || sourceTerrainData.heightmapResolution < 2)
            {
                return false;
            }

            VividTerrainData targetData = terrain.Data;
            VividTerrainBakeSettings settings = targetData.BakeSettings;
            int heightmapResolution = sourceTerrainData.heightmapResolution;
            Vector3 terrainSize = sourceTerrainData.size;

            // Main-thread fast snapshot of source heightmap, holes, and existing chunk hashes.
            float[,] heightsSnapshot = sourceTerrainData.GetHeights(0, 0, heightmapResolution, heightmapResolution);
            bool[,] holesSnapshot = VividTerrainBaker.ReadHolesSnapshot(sourceTerrainData);
            bool canReuseChunkGrid = VividTerrainBaker.CanReuseChunkGridForAsync(targetData, sourceTerrainData, in settings);
            ulong[] existingChunkHashes = null;
            if (canReuseChunkGrid)
            {
                int chunkCount = targetData.Chunks.Count;
                existingChunkHashes = new ulong[chunkCount];
                for (int i = 0; i < chunkCount; i++)
                {
                    existingChunkHashes[i] = targetData.Chunks[i].ContentHash;
                }
            }

            int[] explicitDirtyChunks = null;
            if (canReuseChunkGrid && !terrain.AllGeometryChunksDirty && terrain.DirtyGeometryChunkIndices.Count > 0)
            {
                explicitDirtyChunks = new int[terrain.DirtyGeometryChunkIndices.Count];
                int writeIndex = 0;
                foreach (int chunkIndex in terrain.DirtyGeometryChunkIndices)
                {
                    explicitDirtyChunks[writeIndex++] = chunkIndex;
                }
            }

            string sourcePath = AssetDatabase.GetAssetPath(sourceTerrainData);
            string sourceGuid = !string.IsNullOrEmpty(sourcePath)
                ? AssetDatabase.AssetPathToGUID(sourcePath)
                : targetData.SourceTerrainDataGUID;
            long sourceLocalFileId = 0L;
            if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(sourceTerrainData, out string resolvedGuid, out long localId))
            {
                if (!string.IsNullOrEmpty(resolvedGuid))
                {
                    sourceGuid = resolvedGuid;
                }

                sourceLocalFileId = localId;
            }

            string terrainName = sourceTerrainData.name;
            bool forceAllChunks = terrain.AllGeometryChunksDirty;
            bool hasDirtyRegion = terrain.HasDirtyHeightmapTexelBounds;
            RectInt dirtyRegion = terrain.DirtyHeightmapTexelBounds;
            uint capturedRevision = terrain.GeometryEditRevision;

            var cts = new CancellationTokenSource();
            CancellationToken token = cts.Token;

            Task<VividTerrainBaker.AsyncGeometryBuildOutput> buildTask = Task.Run(
                () => VividTerrainBaker.BuildAsyncGeometryOnWorkerThread(
                    terrainName,
                    sourceGuid,
                    sourceLocalFileId,
                    heightsSnapshot,
                    holesSnapshot,
                    terrainSize,
                    heightmapResolution,
                    settings,
                    canReuseChunkGrid,
                    existingChunkHashes,
                    explicitDirtyChunks,
                    forceAllChunks,
                    hasDirtyRegion,
                    dirtyRegion,
                    token),
                token);

            s_PendingByTerrain.Remove(terrain);
            s_InFlightByTerrain[terrain] = new InFlightJob
            {
                Terrain = terrain,
                TargetData = targetData,
                CapturedGeometryRevision = capturedRevision,
                Cancellation = cts,
                Task = buildTask,
            };

            return true;
        }

        /// <summary>
        /// Processes completed background jobs on the main thread. Returns the number of committed jobs.
        /// </summary>
        internal static int ProcessCompletedJobsNow()
        {
            if (s_InFlightByTerrain.Count == 0)
            {
                return 0;
            }

            int committedCount = 0;
            s_ScratchKeys.Clear();
            foreach (KeyValuePair<VividTerrain, InFlightJob> pair in s_InFlightByTerrain)
            {
                if (pair.Value.Task.IsCompleted)
                {
                    s_ScratchKeys.Add(pair.Key);
                }
            }

            for (int i = 0; i < s_ScratchKeys.Count; i++)
            {
                VividTerrain key = s_ScratchKeys[i];
                if (!s_InFlightByTerrain.TryGetValue(key, out InFlightJob job))
                {
                    continue;
                }

                s_InFlightByTerrain.Remove(key);
                bool wasCancelled = job.Cancellation.IsCancellationRequested || job.Task.IsCanceled;
                job.Cancellation.Dispose();

                if (wasCancelled)
                {
                    continue;
                }

                if (job.Task.IsFaulted)
                {
                    Exception inner = job.Task.Exception?.GetBaseException();
                    Debug.LogError(
                        $"[VividRP] Async terrain geometry rebuild failed for '{job.Terrain?.name ?? "<destroyed>"}': {inner?.Message}",
                        job.Terrain);
                    continue;
                }

                // Race-condition guard: discard stale payload if terrain was edited again mid-flight.
                if (job.Terrain == null
                    || job.TargetData == null
                    || job.Terrain.Data != job.TargetData
                    || !job.Terrain.IsGeometryOutdated
                    || job.Terrain.GeometryEditRevision != job.CapturedGeometryRevision)
                {
                    continue;
                }

                VividTerrainBaker.AsyncGeometryBuildOutput output = job.Task.Result;
                VividTerrainBaker.IncrementalRebuildResult commitResult;
                VividTerrainEditorSyncManager.BeginSuppressSync();
                try
                {
                    commitResult = VividTerrainBaker.CommitAsyncGeometryBuildOutput(job.TargetData, output);
                }
                finally
                {
                    VividTerrainEditorSyncManager.EndSuppressSync();
                }

                job.Terrain.NotifyGeometryRebaked();
                EditorUtility.SetDirty(job.Terrain);

                var activeTerrains = VividTerrain.ActiveTerrains;
                for (int otherIndex = activeTerrains.Count - 1; otherIndex >= 0; otherIndex--)
                {
                    VividTerrain other = activeTerrains[otherIndex];
                    if (other != null && other != job.Terrain && other.Data == commitResult.Data)
                    {
                        other.NotifyGeometryRebaked();
                    }
                }

                committedCount++;
            }

            s_ScratchKeys.Clear();
            return committedCount;
        }

        internal static bool WaitForInFlightJobForTests(VividTerrain terrain, int timeoutMilliseconds = 15000)
        {
            if (terrain == null || !s_InFlightByTerrain.TryGetValue(terrain, out InFlightJob job))
            {
                return false;
            }

            try
            {
                return job.Task.Wait(timeoutMilliseconds);
            }
            catch (AggregateException)
            {
                return true;
            }
        }

        private static void Tick()
        {
            if (EditorApplication.isCompiling)
            {
                return;
            }

            ProcessCompletedJobsNow();

            if (!AutoAsyncRebuildEnabled
                || s_PendingByTerrain.Count == 0
                || VividTerrainSceneOverlay.IsPointerDraggingInSceneView)
            {
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            s_ScratchKeys.Clear();
            foreach (KeyValuePair<VividTerrain, PendingRequest> pair in s_PendingByTerrain)
            {
                VividTerrain terrain = pair.Key;
                PendingRequest request = pair.Value;
                if (terrain == null || !terrain.IsGeometryOutdated)
                {
                    s_ScratchKeys.Add(terrain);
                    continue;
                }

                if (now >= request.DispatchAfterTime && !s_InFlightByTerrain.ContainsKey(terrain))
                {
                    s_ScratchKeys.Add(terrain);
                }
            }

            for (int i = 0; i < s_ScratchKeys.Count; i++)
            {
                VividTerrain terrain = s_ScratchKeys[i];
                if (terrain == null || !terrain.IsGeometryOutdated)
                {
                    s_PendingByTerrain.Remove(terrain);
                    continue;
                }

                TryDispatchAsyncGeometryRebuildNow(terrain);
            }

            s_ScratchKeys.Clear();
        }

        private static void ScheduleAllOutdatedGeometryTerrains()
        {
            var activeTerrains = VividTerrain.ActiveTerrains;
            for (int i = 0; i < activeTerrains.Count; i++)
            {
                VividTerrain terrain = activeTerrains[i];
                if (terrain != null && terrain.IsGeometryOutdated)
                {
                    ScheduleDebouncedRebuild(terrain);
                }
            }
        }

        private static void OnBeforeAssemblyReload()
        {
            CancelAllPendingAndInFlight();
            s_InFlightByTerrain.Clear();
            EditorApplication.update -= Tick;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
        }
    }
}
