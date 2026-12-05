using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif
using Object = UnityEngine.Object;

namespace VividRP.Runtime.Lighting
{
    /// <summary>
    /// Bridges Unity's ObjectDispatcher (Light object + GlobalTRS transform + VividAdditionalLightData)
    /// and explicit C# dirty hooks into VividLightScene with zero steady-state allocations.
    /// </summary>
    internal sealed class VividLightSceneTracker : IDisposable
    {
        private static readonly ProfilerMarker s_SyncMarker = new("VividRP.LightScene.Tracker.Sync");
        private static readonly ProfilerMarker s_BootstrapMarker = new("VividRP.LightScene.Tracker.Bootstrap");

        private sealed class LightObjectTracker : ObjectTracker<Light>
        {
            private readonly VividLightSceneTracker m_Owner;

            public LightObjectTracker(VividLightSceneTracker owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects)
            {
                m_Owner = owner;
            }

            public override void ProcessData(
                List<Object> changed,
                NativeArray<EntityId> changedId,
                NativeArray<EntityId> destroyedId)
            {
                m_Owner.ApplyLightObjectChanges(changed, changedId, destroyedId);
            }
        }

        private sealed class LightTransformTracker : TransformTracker<Light>
        {
            private readonly VividLightSceneTracker m_Owner;

            public LightTransformTracker(VividLightSceneTracker owner)
            {
                m_Owner = owner;
            }

            public override void ProcessTransformData(NativeArray<EntityId> transformedIds)
            {
                m_Owner.ApplyLightTransformChanges(transformedIds, default);
            }

            public override void ProcessTransformData(
                NativeArray<EntityId> transformedIds,
                NativeArray<Matrix4x4> localToWorldMatrices)
            {
                m_Owner.ApplyLightTransformChanges(transformedIds, localToWorldMatrices);
            }
        }

        private sealed class AdditionalLightDataObjectTracker : ObjectTracker<VividAdditionalLightData>
        {
            private readonly VividLightSceneTracker m_Owner;

            public AdditionalLightDataObjectTracker(VividLightSceneTracker owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects)
            {
                m_Owner = owner;
            }

            public override void ProcessData(
                List<Object> changed,
                NativeArray<EntityId> changedId,
                NativeArray<EntityId> destroyedId)
            {
                m_Owner.ApplyAdditionalDataObjectChanges(changed);
            }
        }

        private readonly VividLightScene m_Scene;
        private readonly Action m_BeforeMutationBarrier;
        private readonly LightObjectTracker m_LightObjectTracker;
        private readonly LightTransformTracker m_LightTransformTracker;
        private readonly AdditionalLightDataObjectTracker m_AdditionalObjectTracker;

        private List<VividAdditionalLightData> m_PendingDirtyAdditionalData = new(32);
        private List<VividAdditionalLightData> m_PendingDirtyAdditionalDataScratch = new(32);
        private bool m_IsRegistered;
        private bool m_IsDisposed;

        public VividLightSceneTracker(VividLightScene scene, Action beforeMutationBarrier = null)
        {
            m_Scene = scene ?? throw new ArgumentNullException(nameof(scene));
            m_BeforeMutationBarrier = beforeMutationBarrier;
            m_LightObjectTracker = new LightObjectTracker(this);
            m_LightTransformTracker = new LightTransformTracker(this);
            m_AdditionalObjectTracker = new AdditionalLightDataObjectTracker(this);
        }

        public void RegisterAndBootstrap()
        {
            if (m_IsDisposed || m_IsRegistered)
                return;

            // Register before bootstrap so changes occurring during/after bootstrap are never missed.
            ObjectDispatcherService.RegisterObjectTracker(m_LightObjectTracker);
            ObjectDispatcherService.RegisterTransformTracker(m_LightTransformTracker);
            ObjectDispatcherService.RegisterObjectTracker(m_AdditionalObjectTracker);
            SceneManager.sceneUnloaded += OnSceneUnloaded;
#if UNITY_EDITOR
            EditorSceneManager.sceneClosed += OnEditorSceneClosed;
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
#endif
            m_IsRegistered = true;

            BootstrapExistingSceneLights();
        }

        public void BootstrapExistingSceneLights()
        {
            if (m_IsDisposed)
                return;

            using (s_BootstrapMarker.Auto())
            {
                m_BeforeMutationBarrier?.Invoke();

                Light[] lights = Object.FindObjectsByType<Light>(FindObjectsInactive.Include);
                for (int i = 0; i < lights.Length; i++)
                {
                    Light light = lights[i];
                    if (light != null)
                        m_Scene.UpsertLight(light);
                }
            }
        }

        public void EnqueueDirtyAdditionalData(VividAdditionalLightData additionalData)
        {
            if (m_IsDisposed || additionalData == null || additionalData.IsQueuedForLightSceneSync)
                return;

            additionalData.NotifyQueuedForLightSceneSync();
            m_PendingDirtyAdditionalData.Add(additionalData);
        }

        /// <summary>
        /// Drains targeted ObjectDispatcher Light/Transform/VividAdditionalLightData queues and
        /// explicit C# dirty notifications. Safe to call in both Play Mode and Edit Mode.
        /// </summary>
        public void SyncPendingChanges()
        {
            if (m_IsDisposed)
                return;

            using (s_SyncMarker.Auto())
            {
                if (m_IsRegistered)
                {
                    ObjectDispatcherService.ProcessTypeAndTransformUpdates(typeof(Light));
                    ObjectDispatcherService.ProcessTypeUpdates(typeof(VividAdditionalLightData));
                }

                ProcessPendingDirtyAdditionalData();
            }
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            Unregister();
            ClearPendingAdditionalData(m_PendingDirtyAdditionalData);
            ClearPendingAdditionalData(m_PendingDirtyAdditionalDataScratch);
            m_IsDisposed = true;
        }

        private void Unregister()
        {
            if (!m_IsRegistered)
                return;

            ObjectDispatcherService.UnregisterObjectTracker(m_LightObjectTracker);
            ObjectDispatcherService.UnregisterTransformTracker(m_LightTransformTracker);
            ObjectDispatcherService.UnregisterObjectTracker(m_AdditionalObjectTracker);
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
#if UNITY_EDITOR
            EditorSceneManager.sceneClosed -= OnEditorSceneClosed;
            AssemblyReloadEvents.beforeAssemblyReload -= OnBeforeAssemblyReload;
#endif
            m_IsRegistered = false;
        }

        private void ApplyLightObjectChanges(
            List<Object> changed,
            NativeArray<EntityId> changedId,
            NativeArray<EntityId> destroyedId)
        {
            if (m_IsDisposed)
                return;

            if (destroyedId.Length == 0 && changed.Count == 0 && changedId.Length == 0)
                return;

            m_BeforeMutationBarrier?.Invoke();

            for (int i = 0; i < destroyedId.Length; i++)
                m_Scene.RemoveLightByEntityId(destroyedId[i]);

            for (int i = 0; i < changed.Count; i++)
            {
                if (changed[i] is Light light && light != null)
                {
                    m_Scene.UpsertLight(light);
                }
                else if (i < changedId.Length)
                {
                    m_Scene.RemoveLightByEntityId(changedId[i]);
                }
            }
        }

        private void ApplyLightTransformChanges(
            NativeArray<EntityId> transformedIds,
            NativeArray<Matrix4x4> localToWorldMatrices)
        {
            if (m_IsDisposed || transformedIds.Length == 0)
                return;

            m_BeforeMutationBarrier?.Invoke();

            bool hasMatrices = localToWorldMatrices.IsCreated && localToWorldMatrices.Length == transformedIds.Length;
            for (int i = 0; i < transformedIds.Length; i++)
            {
                EntityId entityId = transformedIds[i];
                if (hasMatrices)
                {
                    m_Scene.ApplyTransformMatrix(entityId, localToWorldMatrices[i]);
                }
                else if (m_Scene.TryGetLightByEntityId(EntityId.ToULong(entityId), out Light light) && light != null)
                {
                    m_Scene.ApplyTransformMatrix(entityId, light.transform.localToWorldMatrix);
                }
            }
        }

        private void ApplyAdditionalDataObjectChanges(List<Object> changed)
        {
            if (m_IsDisposed || changed.Count == 0)
                return;

            m_BeforeMutationBarrier?.Invoke();

            for (int i = 0; i < changed.Count; i++)
            {
                if (changed[i] is VividAdditionalLightData additionalData && additionalData != null)
                {
                    Light hostLight = additionalData.light;
                    if (hostLight != null)
                        m_Scene.UpsertLight(hostLight, additionalData);
                }
            }
        }

        private void ProcessPendingDirtyAdditionalData()
        {
            if (m_PendingDirtyAdditionalData.Count == 0)
                return;

            m_BeforeMutationBarrier?.Invoke();

            List<VividAdditionalLightData> pending = m_PendingDirtyAdditionalData;
            m_PendingDirtyAdditionalData = m_PendingDirtyAdditionalDataScratch;
            m_PendingDirtyAdditionalDataScratch = pending;

            try
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    VividAdditionalLightData additionalData = pending[i];
                    if (additionalData == null)
                        continue;

                    additionalData.NotifyDequeuedFromLightSceneSync();
                    Light hostLight = additionalData.light;
                    if (hostLight != null)
                        m_Scene.UpsertLight(hostLight, additionalData);
                }
            }
            finally
            {
                for (int i = 0; i < pending.Count; i++)
                {
                    VividAdditionalLightData additionalData = pending[i];
                    if (additionalData != null && additionalData.IsQueuedForLightSceneSync)
                        additionalData.NotifyDequeuedFromLightSceneSync();
                }

                pending.Clear();
            }
        }

        private void OnSceneUnloaded(Scene scene)
        {
            if (m_IsDisposed || !scene.IsValid())
                return;

            m_BeforeMutationBarrier?.Invoke();
            m_Scene.RemoveLightsInScene(VividLightScene.GetSceneHandleKey(scene));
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
#endif

        private static void ClearPendingAdditionalData(List<VividAdditionalLightData> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                VividAdditionalLightData data = list[i];
                if (data != null && data.IsQueuedForLightSceneSync)
                    data.NotifyDequeuedFromLightSceneSync();
            }

            list.Clear();
        }
    }
}
