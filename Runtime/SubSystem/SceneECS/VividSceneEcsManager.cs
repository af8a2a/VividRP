using System;
using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

namespace VividRP.Runtime.SceneECS
{
    /// <summary>
    /// Contract implemented by each domain ingestion module (Light, Meshlet, VSM UnityCaster,
    /// Decal, Particle, Environment) that writes Unity scene authoring changes into SceneWorld.
    /// </summary>
    internal interface ISceneEcsDomainModule : IDisposable
    {
        SceneDomainMask DomainMask { get; }

        void Register(SceneWorld world);

        void OnBeforeIngestion(SceneWorld world, uint frameNumber);

        void OnAfterIngestion(SceneWorld world, uint frameNumber);

        void SyncTrackedChannelsOutsidePipelineFrame();

        void OnSceneUnloaded(SceneWorld world, int sceneHandle);
    }

    internal readonly struct VividSceneEcsStats
    {
        public readonly bool IsInitialized;
        public readonly int EntityCount;
        public readonly int ArchetypeCount;
        public readonly int RegisteredModuleCount;
        public readonly long TotalIngestionPasses;
        public readonly uint LastDrainSyncEpoch;
        public readonly int LastDrainFrameIndex;
        public readonly int CurrentJournalCount;
        public readonly uint CurrentJournalRevision;

        internal VividSceneEcsStats(
            bool isInitialized,
            int entityCount,
            int archetypeCount,
            int registeredModuleCount,
            long totalIngestionPasses,
            uint lastDrainSyncEpoch,
            int lastDrainFrameIndex,
            int currentJournalCount,
            uint currentJournalRevision)
        {
            IsInitialized = isInitialized;
            EntityCount = entityCount;
            ArchetypeCount = archetypeCount;
            RegisteredModuleCount = registeredModuleCount;
            TotalIngestionPasses = totalIngestionPasses;
            LastDrainSyncEpoch = lastDrainSyncEpoch;
            LastDrainFrameIndex = lastDrainFrameIndex;
            CurrentJournalCount = currentJournalCount;
            CurrentJournalRevision = currentJournalRevision;
        }
    }

    /// <summary>
    /// Global lifecycle owner for VividRP's shared SceneWorld. Hooks into ObjectDispatcherService's
    /// single-frame ingestion gate (IObjectDispatcherFrameHook) to open/close SceneWorld's ingestion
    /// scope once per frame, orchestrate registered domain modules, and perform centralized
    /// scene-unload cleanup across all domains with 0 B steady-state managed allocation.
    /// </summary>
    internal sealed class VividSceneEcsManager : IObjectDispatcherFrameHook, IDisposable
    {
        private static readonly ProfilerMarker s_BeforeDrainMarker =
            new("VividRP.SceneECS.Manager.BeforeFrameDrain");
        private static readonly ProfilerMarker s_AfterDrainMarker =
            new("VividRP.SceneECS.Manager.AfterFrameDrain");
        private static readonly ProfilerMarker s_StandaloneDomainSyncMarker =
            new("VividRP.SceneECS.Manager.StandaloneDomainSync");
        private static readonly ProfilerMarker s_SceneUnloadMarker =
            new("VividRP.SceneECS.Manager.OnSceneUnloaded");

        private static VividSceneEcsManager s_Instance;

        private readonly SceneWorld m_World;
        private readonly List<ISceneEcsDomainModule> m_Modules = new(8);
        private SceneDomainMask m_RegisteredDomainMask;
        private uint m_IngestionFrameNumber;
        private uint m_LastDrainSyncEpoch;
        private int m_LastDrainFrameIndex = int.MinValue;
        private long m_TotalIngestionPasses;
        private bool m_IsHookRegistered;
        private bool m_IsDisposed;

        private VividSceneEcsManager()
        {
            m_World = new SceneWorld(initialEntityCapacity: 512);
            ObjectDispatcherService.RegisterFrameHook(this);
            m_IsHookRegistered = true;

            SceneManager.sceneUnloaded += OnSceneUnloaded;
#if UNITY_EDITOR
            EditorSceneManager.sceneClosed += OnEditorSceneClosed;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
#else
            Application.quitting += OnApplicationQuitting;
#endif
        }

        public static bool IsInitialized => s_Instance != null && !s_Instance.m_IsDisposed;

        public static VividSceneEcsManager Instance
        {
            get
            {
                EnsureInitialized();
                return s_Instance;
            }
        }

        public static SceneWorld World
        {
            get
            {
                EnsureInitialized();
                return s_Instance.m_World;
            }
        }

        public SceneWorld OwnedWorld => m_World;

        public uint IngestionFrameNumber => m_IngestionFrameNumber;

        public long TotalIngestionPasses => m_TotalIngestionPasses;

        public uint LastDrainSyncEpoch => m_LastDrainSyncEpoch;

        public static void EnsureInitialized()
        {
            if (s_Instance != null && !s_Instance.m_IsDisposed)
                return;

            s_Instance = new VividSceneEcsManager();
        }

        public static VividSceneEcsStats GetStats()
        {
            VividSceneEcsManager instance = s_Instance;
            if (instance == null || instance.m_IsDisposed)
                return default;

            return new VividSceneEcsStats(
                isInitialized: true,
                entityCount: instance.m_World.EntityCount,
                archetypeCount: instance.m_World.ArchetypeCount,
                registeredModuleCount: instance.m_Modules.Count,
                totalIngestionPasses: instance.m_TotalIngestionPasses,
                lastDrainSyncEpoch: instance.m_LastDrainSyncEpoch,
                lastDrainFrameIndex: instance.m_LastDrainFrameIndex,
                currentJournalCount: instance.m_World.ChangeJournal.Count,
                currentJournalRevision: instance.m_World.ChangeJournal.Revision);
        }

        public static int GetSceneHandleKey(Scene scene)
        {
            if (!scene.IsValid())
                return 0;

            ulong raw = scene.handle.GetRawData();
            int folded = unchecked((int)(raw ^ (raw >> 32)));
            return folded != 0 ? folded : 1;
        }

        public static bool IsScenePreview(Scene scene)
        {
#if UNITY_EDITOR
            return scene.IsValid() && EditorSceneManager.IsPreviewScene(scene);
#else
            return false;
#endif
        }

        public void RegisterModule(ISceneEcsDomainModule module)
        {
            ThrowIfDisposed();
            if (module == null)
                throw new ArgumentNullException(nameof(module));

            if (m_Modules.Contains(module))
                return;

            m_Modules.Add(module);
            m_RegisteredDomainMask |= module.DomainMask;

            bool openedScope = false;
            if (!m_World.IsInIngestionScope)
            {
                m_World.BeginAdditiveIngestionScope();
                openedScope = true;
            }

            try
            {
                module.Register(m_World);
            }
            finally
            {
                if (openedScope)
                    m_World.EndIngestionScope();
            }
        }

        public void UnregisterModule(ISceneEcsDomainModule module)
        {
            if (m_IsDisposed || module == null)
                return;

            if (!m_Modules.Remove(module))
                return;

            RecomputeRegisteredDomainMask();
        }

        /// <summary>
        /// Inside an active synced VividRenderPipeline frame, returns immediately in O(1) without
        /// re-draining ObjectDispatcher. Outside a pipeline frame (standalone tests / editor tools),
        /// opens a SceneWorld ingestion scope and drains only the requesting module's channels.
        /// </summary>
        public bool SyncDomainIfOutsidePipelineFrame(ISceneEcsDomainModule module)
        {
            if (m_IsDisposed || module == null)
                return false;

            if (ObjectDispatcherService.IsInsideSyncedPipelineFrame || ObjectDispatcherService.IsDraining)
                return false;

            if (m_World.IsInIngestionScope)
                return false;

            using (s_StandaloneDomainSyncMarker.Auto())
            {
                m_IngestionFrameNumber = SceneVersionUtility.Next(m_IngestionFrameNumber);
                m_TotalIngestionPasses++;
                m_World.BeginIngestionScope(m_IngestionFrameNumber);
                try
                {
                    module.OnBeforeIngestion(m_World, m_IngestionFrameNumber);
                    module.SyncTrackedChannelsOutsidePipelineFrame();
                    module.OnAfterIngestion(m_World, m_IngestionFrameNumber);
                }
                finally
                {
                    m_World.EndIngestionScope();
                }

                return true;
            }
        }

        /// <summary>
        /// Executes an additive batch mutation against SceneWorld without clearing the current
        /// frame's ChangeJournal (for late mid-frame self-pushed dirty queues).
        /// </summary>
        public void RunAdditiveMutation(Action<SceneWorld> action)
        {
            if (m_IsDisposed || action == null)
                return;

            bool openedScope = false;
            if (!m_World.IsInIngestionScope)
            {
                m_World.BeginAdditiveIngestionScope();
                openedScope = true;
            }

            try
            {
                action(m_World);
            }
            finally
            {
                if (openedScope)
                    m_World.EndIngestionScope();
            }
        }

        void IObjectDispatcherFrameHook.OnBeforeFrameDrain(uint syncEpoch, int frameIndex)
        {
            if (m_IsDisposed)
                return;

            using (s_BeforeDrainMarker.Auto())
            {
                m_IngestionFrameNumber = SceneVersionUtility.Next(m_IngestionFrameNumber);
                m_LastDrainSyncEpoch = syncEpoch;
                m_LastDrainFrameIndex = frameIndex;
                m_TotalIngestionPasses++;

                m_World.BeginIngestionScope(m_IngestionFrameNumber);
                for (int i = 0; i < m_Modules.Count; i++)
                    m_Modules[i].OnBeforeIngestion(m_World, m_IngestionFrameNumber);
            }
        }

        void IObjectDispatcherFrameHook.OnAfterFrameDrain(uint syncEpoch, int frameIndex)
        {
            if (m_IsDisposed)
                return;

            using (s_AfterDrainMarker.Auto())
            {
                try
                {
                    for (int i = 0; i < m_Modules.Count; i++)
                        m_Modules[i].OnAfterIngestion(m_World, m_IngestionFrameNumber);
                }
                finally
                {
                    if (m_World.IsInIngestionScope)
                        m_World.EndIngestionScope();
                }
            }
        }

        internal int NotifySceneHandleUnloaded(int sceneHandle)
        {
            if (m_IsDisposed || sceneHandle == 0)
                return 0;

            using (s_SceneUnloadMarker.Auto())
            {
                bool openedScope = false;
                if (!m_World.IsInIngestionScope)
                {
                    m_World.BeginAdditiveIngestionScope();
                    openedScope = true;
                }

                try
                {
                    for (int i = 0; i < m_Modules.Count; i++)
                        m_Modules[i].OnSceneUnloaded(m_World, sceneHandle);

                    SceneDomainMask mask = m_RegisteredDomainMask != SceneDomainMask.None
                        ? m_RegisteredDomainMask
                        : SceneDomainMask.All;
                    return m_World.DestroyEntitiesInScene(sceneHandle, mask);
                }
                finally
                {
                    if (openedScope)
                        m_World.EndIngestionScope();
                }
            }
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            m_IsDisposed = true;

            if (m_IsHookRegistered)
            {
                ObjectDispatcherService.UnregisterFrameHook(this);
                m_IsHookRegistered = false;
            }

            SceneManager.sceneUnloaded -= OnSceneUnloaded;
#if UNITY_EDITOR
            EditorSceneManager.sceneClosed -= OnEditorSceneClosed;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
#else
            Application.quitting -= OnApplicationQuitting;
#endif

            for (int i = m_Modules.Count - 1; i >= 0; i--)
                m_Modules[i].Dispose();
            m_Modules.Clear();
            m_RegisteredDomainMask = SceneDomainMask.None;

            m_World.Dispose();

            if (ReferenceEquals(s_Instance, this))
                s_Instance = null;
        }

        private void OnSceneUnloaded(Scene scene)
        {
            if (m_IsDisposed || !scene.IsValid())
                return;

            NotifySceneHandleUnloaded(GetSceneHandleKey(scene));
        }

#if UNITY_EDITOR
        private void OnEditorSceneClosed(Scene scene)
        {
            OnSceneUnloaded(scene);
        }

        private void OnBeforeAssemblyReload()
        {
            Dispose();
        }
#else
        private void OnApplicationQuitting()
        {
            Dispose();
        }
#endif

        private void RecomputeRegisteredDomainMask()
        {
            SceneDomainMask mask = SceneDomainMask.None;
            for (int i = 0; i < m_Modules.Count; i++)
                mask |= m_Modules[i].DomainMask;
            m_RegisteredDomainMask = mask;
        }

        private void ThrowIfDisposed()
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividSceneEcsManager));
        }
    }
}
