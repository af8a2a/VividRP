using System;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.Lighting
{
    /// <summary>
    /// Top-level VividSubsystem owning VividLightScene, SceneECS Light ingestion module, GPU-resident
    /// buffer set, and per-camera Burst culler. Schedules light culling at the beginCameraRendering
    /// boundary to overlap Unity's ScriptableRenderContext.Cull while keeping GPU light data
    /// persistently resident.
    /// </summary>
    public sealed class VividLightSystem : VividSubsystem<VividLightSystem>
    {
        private static readonly ProfilerMarker s_PrepareFrameMarker = new("VividRP.LightSystem.PrepareFrame");
        private static readonly ProfilerMarker s_ScheduleCullMarker = new("VividRP.LightSystem.ScheduleCull");

        private VividLightScene m_Scene;
        private VividLightEcsModule m_LightEcsModule;
        private VividLightSceneBufferSet m_BufferSet;
        private VividLightCameraCuller m_CameraCuller;
        private Action m_BeforeMutationBarrier;
        private int m_SyncedWorldId;
        private uint m_LastConsumedLightEpoch;
        private uint m_LastConsumedLightRevision;
        private int m_LastPreparedFrameIndex = -1;

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#else
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
#endif
        private static void AutoInitialize()
        {
            Initialize();
        }

        internal static void EnsureInitialized()
        {
            Initialize();
        }

        internal static void PrepareFrame(int frameIndex)
        {
            if (!IsInitialized)
                Initialize();

            Instance.PrepareFrameIfNeeded(frameIndex);
        }

        internal static VividLightScene Scene => IsInitialized ? Instance.m_Scene : null;
        internal static VividLightEcsModule LightEcsModule => IsInitialized ? Instance.m_LightEcsModule : null;
        internal static VividLightSceneBufferSet BufferSet => IsInitialized ? Instance.m_BufferSet : null;
        internal static VividLightCameraCuller CameraCuller => IsInitialized ? Instance.m_CameraCuller : null;

        public static VividLightSceneStats GetStats()
        {
            return IsInitialized && Instance.m_Scene != null
                ? Instance.m_Scene.GetStats()
                : default;
        }

        /// <summary>
        /// Zero-GC runtime transient local light emission into Zone B for the current frame
        /// (muzzle flashes, explosions, VFX sparks).
        /// </summary>
        public static void EmitTransientLight(in VividTransientLocalLightDesc desc)
        {
            if (!IsInitialized)
                Initialize();

            Instance.m_Scene?.EmitTransientLight(in desc);
        }

        internal static void RegisterDynamicProvider(IVividDynamicLightProvider provider)
        {
            if (!IsInitialized)
                Initialize();

            Instance.m_Scene?.RegisterDynamicProvider(provider);
        }

        internal static void UnregisterDynamicProvider(IVividDynamicLightProvider provider)
        {
            RawInstance?.m_Scene?.UnregisterDynamicProvider(provider);
        }

        internal static void NotifyAdditionalLightDataChanged(VividAdditionalLightData additionalData)
        {
            if (additionalData == null)
                return;

            RawInstance?.m_LightEcsModule?.EnqueueDirtyAdditionalData(additionalData);
        }

        /// <summary>
        /// Syncs dirty scene lights + Zone B dynamic lights, uploads dirty GPU slots once per frame,
        /// and schedules Burst per-camera frustum/ReGIR/shadow culling before ScriptableRenderContext.Cull.
        /// </summary>
        internal static bool ScheduleCullForCamera(Camera camera, int frameIndex)
        {
            if (camera == null || camera.cameraType == CameraType.Preview)
                return false;

            if (!IsInitialized)
                Initialize();

            VividLightSystem system = Instance;
            if (system.m_Scene == null || system.m_CameraCuller == null)
                return false;

            system.PrepareFrameIfNeeded(frameIndex);

            using (s_ScheduleCullMarker.Auto())
            {
                return system.m_CameraCuller.Schedule(camera, system.m_Scene, frameIndex) != null;
            }
        }

        internal static bool CompleteCullForCamera(
            Camera camera,
            int frameIndex,
            out VividLightCameraCullState state,
            bool uploadGpuIndexBuffers = true)
        {
            state = null;
            if (camera == null || !IsInitialized)
                return false;

            VividLightSystem system = Instance;
            if (system.m_Scene == null || system.m_CameraCuller == null)
                return false;

            system.PrepareFrameIfNeeded(frameIndex);
            state = system.m_CameraCuller.CompleteOrRebuild(camera, system.m_Scene, frameIndex, uploadGpuIndexBuffers);
            return state != null;
        }

        protected override void OnInitialize()
        {
            VividSceneEcsManager.EnsureInitialized();

            m_Scene = new VividLightScene();
            m_BufferSet = new VividLightSceneBufferSet();
            m_CameraCuller = new VividLightCameraCuller();
            m_BeforeMutationBarrier = m_CameraCuller.CompleteAndInvalidateAll;
            m_SyncedWorldId = 0;
            m_LastConsumedLightEpoch = 0u;
            m_LastConsumedLightRevision = 0u;

            m_LightEcsModule = new VividLightEcsModule();
            VividSceneEcsManager.Instance.RegisterModule(m_LightEcsModule);

            // Populate VividLightScene immediately from bootstrapped SceneWorld light entities.
            m_Scene.SyncFromSceneEcs(
                VividSceneEcsManager.World,
                m_LightEcsModule,
                ref m_SyncedWorldId,
                ref m_LastConsumedLightEpoch,
                ref m_LastConsumedLightRevision,
                m_BeforeMutationBarrier);

            m_LastPreparedFrameIndex = -1;
        }

        protected override void OnDeinitialize()
        {
            m_CameraCuller?.CompleteAndInvalidateAll();

            if (m_LightEcsModule != null)
            {
                if (VividSceneEcsManager.IsInitialized)
                    VividSceneEcsManager.Instance.UnregisterModule(m_LightEcsModule);
                m_LightEcsModule.Dispose();
                m_LightEcsModule = null;
            }

            m_BeforeMutationBarrier = null;
            m_CameraCuller?.Dispose();
            m_CameraCuller = null;
            m_BufferSet?.Dispose();
            m_BufferSet = null;
            m_Scene?.Dispose();
            m_Scene = null;
            m_SyncedWorldId = 0;
            m_LastConsumedLightEpoch = 0u;
            m_LastConsumedLightRevision = 0u;
            m_LastPreparedFrameIndex = -1;
        }

        protected override void OnUpdate(ContextContainer frameData, CommandBuffer cmd)
        {
            if (m_Scene == null || m_BufferSet == null || cmd == null)
                return;

            m_BufferSet.BindGlobals(cmd, m_Scene);
        }

        internal void PrepareFrameIfNeeded(int frameIndex)
        {
            using (s_PrepareFrameMarker.Auto())
            {
                bool isNewFrame = frameIndex != m_LastPreparedFrameIndex;
                uint revisionBeforeSync = m_Scene.LocalLightRevision;

                VividSceneEcsManager manager = VividSceneEcsManager.Instance;
                // Inside a synced VividRenderPipeline frame this returns immediately in O(1);
                // outside a pipeline frame (unit tests / editor tools) it drains Light channels
                // inside a SceneWorld ingestion scope.
                if (!manager.SyncDomainIfOutsidePipelineFrame(m_LightEcsModule))
                {
                    // O(1) zero-alloc fast check for late mid-frame VividAdditionalLightData pushes.
                    m_LightEcsModule.FlushLateDirtyAdditionalDataIfAny(manager);
                }

                m_Scene.SyncFromSceneEcs(
                    manager.OwnedWorld,
                    m_LightEcsModule,
                    ref m_SyncedWorldId,
                    ref m_LastConsumedLightEpoch,
                    ref m_LastConsumedLightRevision,
                    m_BeforeMutationBarrier);

                if (isNewFrame || m_Scene.LocalLightRevision != revisionBeforeSync)
                {
                    m_CameraCuller.CompleteAndInvalidateAll();
                    if (isNewFrame)
                    {
                        m_Scene.SyncDynamicLights();
                        m_LastPreparedFrameIndex = frameIndex;
                    }
                    else
                    {
                        m_Scene.EnsureDynamicTailAppended();
                    }
                }

                m_BufferSet.UploadIfNeeded(m_Scene);
            }
        }
    }
}
