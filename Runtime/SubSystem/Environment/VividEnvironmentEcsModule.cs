using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime
{
    /// <summary>
    /// Environment LocalFogVolume domain ingestion module for SceneWorld (Phase 3).
    /// - Lazily registers VividLocalFogVolume ObjectDispatcher channels (EntityId-only Type +
    ///   GlobalTRS Transform) when the first VividLocalFogVolume activates (0 channel overhead
    ///   when a scene has no LocalFogVolumes).
    /// - Drives volume movement through Burst SceneTransformFastPath + in-place unmanaged
    ///   SceneLocalFogVolumeData transform/basis refresh with 0 managed reads and 0 B GC.
    /// - Allows VividFogSystem to collect &amp; pack GPU instances directly from SceneWorld chunks
    ///   without touching managed MonoBehaviour/Transform properties on steady frames.
    /// </summary>
    internal sealed class VividEnvironmentEcsModule : ISceneEcsDomainModule
    {
        private const float SafeFalloffThreshold = 1.0f;
        private const float FalloffScaleUI = 0.01f;

        private static readonly ProfilerMarker s_BootstrapMarker =
            new("VividRP.EnvironmentECS.Bootstrap");
        private static readonly ProfilerMarker s_TransformFastPathMarker =
            new("VividRP.EnvironmentECS.BurstTransformFastPath");

        private static VividEnvironmentEcsModule s_Instance;

        private sealed class LocalFogVolumeEntityIdTracker : EntityIdObjectTracker<VividLocalFogVolume>
        {
            private readonly VividEnvironmentEcsModule m_Owner;

            public LocalFogVolumeEntityIdTracker(VividEnvironmentEcsModule owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects)
            {
                m_Owner = owner;
            }

            public override bool DiscardInitialSeedOnFirstActivation => true;

            protected override void ProcessIds(
                NativeArray<EntityId> changedId,
                NativeArray<EntityId> destroyedId)
            {
                m_Owner.ApplyVolumeObjectChanges(changedId, destroyedId);
            }
        }

        private sealed class LocalFogVolumeTransformTracker : TransformTracker<VividLocalFogVolume>
        {
            private readonly VividEnvironmentEcsModule m_Owner;

            public LocalFogVolumeTransformTracker(VividEnvironmentEcsModule owner)
            {
                m_Owner = owner;
            }

            public override void ProcessTransformData(NativeArray<EntityId> transformedIds)
            {
                m_Owner.ApplyVolumeTransformChanges(transformedIds, default);
            }

            public override void ProcessTransformData(
                NativeArray<EntityId> transformedIds,
                NativeArray<Matrix4x4> localToWorldMatrices)
            {
                m_Owner.ApplyVolumeTransformChanges(transformedIds, localToWorldMatrices);
            }
        }

        private readonly LocalFogVolumeEntityIdTracker m_ObjectTracker;
        private readonly LocalFogVolumeTransformTracker m_TransformTracker;
        private readonly Dictionary<EntityId, VividLocalFogVolume> m_ManagedVolumesById = new(32);
        private readonly List<VividLocalFogVolume> m_PendingDirtyVolumes = new(16);
        private readonly List<VividLocalFogVolume> m_PendingDirtyScratch = new(16);
        private readonly List<EntityId> m_SceneUnloadScratch = new(16);
        private readonly Action<SceneWorld> m_FlushDirtyAction;

        private SceneWorld m_World;
        private SceneArchetype m_LocalFogArchetype = SceneArchetype.Invalid;
        private uint m_CurrentIngestionFrameNumber;
        private long m_TotalBurstTransformUpdates;
        private bool m_TrackersRegistered;
        private bool m_IsDisposed;

        private VividEnvironmentEcsModule()
        {
            m_ObjectTracker = new LocalFogVolumeEntityIdTracker(this);
            m_TransformTracker = new LocalFogVolumeTransformTracker(this);
            m_FlushDirtyAction = FlushPendingDirtyVolumes;
        }

        public SceneDomainMask DomainMask => SceneDomainMask.Environment;

        internal static bool IsRegistered =>
            s_Instance != null && !s_Instance.m_IsDisposed && s_Instance.m_TrackersRegistered;

        internal static VividEnvironmentEcsModule ActiveInstance =>
            s_Instance != null && !s_Instance.m_IsDisposed ? s_Instance : null;

        internal SceneWorld BoundWorld => m_World;
        internal SceneArchetype LocalFogArchetype => m_LocalFogArchetype;
        internal long TotalBurstTransformUpdates => m_TotalBurstTransformUpdates;
        internal int TrackedLocalFogVolumeCount => GetArchetypeEntityCount(m_LocalFogArchetype);

        internal static VividEnvironmentEcsModule EnsureRegistered()
        {
            VividSceneEcsManager.EnsureInitialized();
            SceneWorld currentWorld = VividSceneEcsManager.World;
            if (s_Instance != null && !s_Instance.m_IsDisposed && ReferenceEquals(s_Instance.m_World, currentWorld))
                return s_Instance;

            if (s_Instance != null)
            {
                VividSceneEcsManager.Instance.UnregisterModule(s_Instance);
                s_Instance.Dispose();
                s_Instance = null;
            }

            s_Instance = new VividEnvironmentEcsModule();
            VividSceneEcsManager.Instance.RegisterModule(s_Instance);
            return s_Instance;
        }

        internal static void ResetForDomainReload()
        {
            VividEnvironmentEcsModule instance = s_Instance;
            s_Instance = null;
            if (instance == null)
                return;

            if (VividSceneEcsManager.IsInitialized)
                VividSceneEcsManager.Instance.UnregisterModule(instance);
            instance.Dispose();
        }

        internal static void NotifyVolumeEnabledOrChanged(VividLocalFogVolume volume)
        {
            if (volume == null)
                return;

            VividEnvironmentEcsModule module = EnsureRegistered();
            module.EnqueueDirtyVolume(volume);
        }

        internal static void NotifyVolumeDisabled(VividLocalFogVolume volume)
        {
            if (volume == null)
                return;

            VividEnvironmentEcsModule module = ActiveInstance;
            if (module == null)
                return;

            EntityId id = volume.GetEntityId();
            if (id.Equals(EntityId.None))
                return;

            module.m_ManagedVolumesById.Remove(id);
            module.m_World?.DestroyEntityByUnityId(id, SceneDomainMask.Environment);
        }

        /// <summary>
        /// Zero-GC collection of active contributing SceneLocalFogVolumeData directly from SceneWorld
        /// chunks, filtered by camera scene &amp; preview scene rules matching VividEnvironmentSceneRegistry.
        /// Returns 0 immediately in O(1) when no LocalFogVolume module has been lazily activated.
        /// </summary>
        internal static int CollectLocalFogVolumeData(
            Camera camera,
            SceneLocalFogVolumeData[] destination,
            int maxCount)
        {
            if (destination == null || maxCount <= 0)
                return 0;

            VividEnvironmentEcsModule module = ActiveInstance;
            if (module == null || module.m_World == null)
                return 0;

            module.EnsureSyncedForFrame();
            SceneWorld world = module.m_World;
            if (!module.m_LocalFogArchetype.IsValid || module.m_LocalFogArchetype.WorldId != world.WorldId)
                return 0;

            SceneArchetypeStorage storage = world.GetStorage(module.m_LocalFogArchetype);
            if (storage.Chunks.Count == 0)
                return 0;

            bool hasCameraScene = camera != null && camera.scene.IsValid();
            int filterSceneHandle = hasCameraScene ? VividSceneEcsManager.GetSceneHandleKey(camera.scene) : 0;

            int metaTypeIndex = SceneComponentType.Of<SceneObjectMeta>().TypeIndex;
            int dataTypeIndex = SceneComponentType.Of<SceneLocalFogVolumeData>().TypeIndex;

            int count = 0;
            int cap = math.min(maxCount, destination.Length);
            for (int c = 0; c < storage.Chunks.Count && count < cap; c++)
            {
                SceneChunkStorage chunk = storage.Chunks[c];
                for (int row = 0; row < chunk.Count && count < cap; row++)
                {
                    SceneLocalFogVolumeData data = chunk.Get<SceneLocalFogVolumeData>(row, dataTypeIndex);
                    if (data.IsContributing == 0)
                        continue;

                    SceneObjectMeta meta = chunk.Get<SceneObjectMeta>(row, metaTypeIndex);
                    if (hasCameraScene)
                    {
                        if (meta.SceneHandle != filterSceneHandle)
                            continue;
                    }
                    else if ((meta.Flags & (uint)SceneObjectFlags.PreviewScene) != 0u)
                    {
                        continue;
                    }

                    destination[count++] = data;
                }
            }

            return count;
        }

        internal void EnsureSyncedForFrame()
        {
            if (m_IsDisposed || m_World == null)
                return;

            if (!VividSceneEcsManager.Instance.SyncDomainIfOutsidePipelineFrame(this))
            {
                if (m_PendingDirtyVolumes.Count > 0)
                    VividSceneEcsManager.Instance.RunAdditiveMutation(m_FlushDirtyAction);
            }
        }

        public void Register(SceneWorld world)
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividEnvironmentEcsModule));
            if (world == null)
                throw new ArgumentNullException(nameof(world));

            m_World = world;
            InitializeArchetypes(world);

            if (!m_TrackersRegistered)
            {
                ObjectDispatcherService.RegisterObjectTracker(m_ObjectTracker);
                ObjectDispatcherService.RegisterTransformTracker(m_TransformTracker);
                m_TrackersRegistered = true;
            }

            BootstrapExistingVolumes(world);
        }

        public void OnBeforeIngestion(SceneWorld world, uint frameNumber)
        {
            m_World = world;
            m_CurrentIngestionFrameNumber = frameNumber;
        }

        public void OnAfterIngestion(SceneWorld world, uint frameNumber)
        {
            m_World = world;
            m_CurrentIngestionFrameNumber = frameNumber;
            if (m_PendingDirtyVolumes.Count > 0)
                FlushPendingDirtyVolumes(world);
        }

        public void SyncTrackedChannelsOutsidePipelineFrame()
        {
            if (m_IsDisposed || !m_TrackersRegistered)
                return;

            ObjectDispatcherService.EnsureTypeAndTransformSyncedIfOutsidePipelineFrame(typeof(VividLocalFogVolume));
        }

        public void OnSceneUnloaded(SceneWorld world, int sceneHandle)
        {
            if (m_IsDisposed || world == null || sceneHandle == 0 || !m_LocalFogArchetype.IsValid)
                return;

            m_SceneUnloadScratch.Clear();
            SceneArchetypeStorage storage = world.GetStorage(m_LocalFogArchetype);
            int metaTypeIndex = SceneComponentType.Of<SceneObjectMeta>().TypeIndex;
            for (int c = 0; c < storage.Chunks.Count; c++)
            {
                SceneChunkStorage chunk = storage.Chunks[c];
                for (int row = 0; row < chunk.Count; row++)
                {
                    SceneObjectMeta meta = chunk.Get<SceneObjectMeta>(row, metaTypeIndex);
                    if (meta.SceneHandle == sceneHandle && !meta.UnityEntityId.Equals(EntityId.None))
                        m_SceneUnloadScratch.Add(meta.UnityEntityId);
                }
            }

            for (int i = 0; i < m_SceneUnloadScratch.Count; i++)
                m_ManagedVolumesById.Remove(m_SceneUnloadScratch[i]);
            m_SceneUnloadScratch.Clear();
        }

        private void EnqueueDirtyVolume(VividLocalFogVolume volume)
        {
            if (m_IsDisposed || volume == null)
                return;

            if (!m_PendingDirtyVolumes.Contains(volume))
                m_PendingDirtyVolumes.Add(volume);
        }

        private void InitializeArchetypes(SceneWorld world)
        {
            Span<SceneComponentType> types = stackalloc SceneComponentType[4];
            types[0] = SceneComponentType.Of<SceneObjectMeta>();
            types[1] = SceneComponentType.Of<SceneWorldTransform>();
            types[2] = SceneComponentType.Of<SceneLocalFogVolumeData>();
            types[3] = SceneComponentType.Of<SceneActiveTag>();
            m_LocalFogArchetype = world.GetOrCreateArchetype(types, SceneChunkAllocationPolicy.Adaptive);
        }

        private void BootstrapExistingVolumes(SceneWorld world)
        {
            using (s_BootstrapMarker.Auto())
            {
                var seedIds = new NativeList<EntityId>(32, Allocator.Temp);
                try
                {
                    ObjectDispatcherService.CollectExistingSceneEntityIds(typeof(VividLocalFogVolume), seedIds);
                    for (int i = 0; i < seedIds.Length; i++)
                    {
                        if (Resources.EntityIdToObject(seedIds[i]) is VividLocalFogVolume volume && volume.isActiveAndEnabled)
                            UpsertVolume(world, volume);
                    }
                }
                finally
                {
                    seedIds.Dispose();
                }
            }
        }

        private void ApplyVolumeObjectChanges(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (m_IsDisposed || m_World == null)
                return;

            for (int i = 0; i < destroyedIds.Length; i++)
            {
                EntityId id = destroyedIds[i];
                m_ManagedVolumesById.Remove(id);
                m_World.DestroyEntityByUnityId(id, SceneDomainMask.Environment);
            }

            for (int i = 0; i < changedIds.Length; i++)
            {
                EntityId id = changedIds[i];
                if (Resources.EntityIdToObject(id) is VividLocalFogVolume volume && volume.isActiveAndEnabled)
                {
                    UpsertVolume(m_World, volume);
                }
                else
                {
                    m_ManagedVolumesById.Remove(id);
                    m_World.DestroyEntityByUnityId(id, SceneDomainMask.Environment);
                }
            }
        }

        private void ApplyVolumeTransformChanges(
            NativeArray<EntityId> transformedIds,
            NativeArray<Matrix4x4> localToWorldMatrices)
        {
            if (m_IsDisposed || m_World == null || !transformedIds.IsCreated || transformedIds.Length == 0)
                return;

            using (s_TransformFastPathMarker.Auto())
            {
                if (localToWorldMatrices.IsCreated && localToWorldMatrices.Length >= transformedIds.Length)
                {
                    int updated = SceneTransformFastPath.ApplyTransforms(
                        m_World,
                        transformedIds,
                        localToWorldMatrices,
                        SceneDomainMask.Environment,
                        m_CurrentIngestionFrameNumber);

                    if (updated > 0)
                    {
                        m_TotalBurstTransformUpdates += updated;
                        RefreshMovedVolumeData(m_World, transformedIds);
                    }
                    return;
                }

                int count = transformedIds.Length;
                var ids = new NativeArray<EntityId>(count, Allocator.TempJob);
                var mats = new NativeArray<Matrix4x4>(count, Allocator.TempJob);
                int writeCount = 0;
                try
                {
                    for (int i = 0; i < count; i++)
                    {
                        EntityId id = transformedIds[i];
                        if (m_ManagedVolumesById.TryGetValue(id, out VividLocalFogVolume vol) && vol != null)
                        {
                            ids[writeCount] = id;
                            mats[writeCount] = vol.transform.localToWorldMatrix;
                            writeCount++;
                        }
                    }

                    if (writeCount > 0)
                    {
                        NativeArray<EntityId> idSlice = ids.GetSubArray(0, writeCount);
                        int updated = SceneTransformFastPath.ApplyTransforms(
                            m_World,
                            idSlice,
                            mats.GetSubArray(0, writeCount),
                            SceneDomainMask.Environment,
                            m_CurrentIngestionFrameNumber);

                        if (updated > 0)
                        {
                            m_TotalBurstTransformUpdates += updated;
                            RefreshMovedVolumeData(m_World, idSlice);
                        }
                    }
                }
                finally
                {
                    ids.Dispose();
                    mats.Dispose();
                }
            }
        }

        private static void RefreshMovedVolumeData(SceneWorld world, NativeArray<EntityId> transformedIds)
        {
            for (int i = 0; i < transformedIds.Length; i++)
            {
                if (!world.TryGetEntityByUnityId(transformedIds[i], out SceneEntity entity))
                    continue;
                if (!world.TryGetComponent(entity, out SceneWorldTransform wt)
                    || !world.TryGetComponent(entity, out SceneLocalFogVolumeData data))
                {
                    continue;
                }

                data.RefreshFromWorldTransform(in wt.LocalToWorld);
                world.SetComponent(entity, in data);
            }
        }

        private void FlushPendingDirtyVolumes(SceneWorld world)
        {
            if (m_PendingDirtyVolumes.Count == 0)
                return;

            m_PendingDirtyScratch.Clear();
            for (int i = 0; i < m_PendingDirtyVolumes.Count; i++)
                m_PendingDirtyScratch.Add(m_PendingDirtyVolumes[i]);
            m_PendingDirtyVolumes.Clear();

            for (int i = 0; i < m_PendingDirtyScratch.Count; i++)
            {
                VividLocalFogVolume vol = m_PendingDirtyScratch[i];
                if (vol == null)
                    continue;

                if (vol.isActiveAndEnabled)
                    UpsertVolume(world, vol);
                else
                    NotifyVolumeDisabled(vol);
            }
            m_PendingDirtyScratch.Clear();
        }

        private void UpsertVolume(SceneWorld world, VividLocalFogVolume volume)
        {
            if (volume == null || !volume.isActiveAndEnabled)
                return;

            EntityId entityId = volume.GetEntityId();
            if (entityId.Equals(EntityId.None))
                return;

            m_ManagedVolumesById[entityId] = volume;
            float4x4 ltw = ToFloat4x4(volume.transform.localToWorldMatrix);

            float radialExt = math.max(0.0f, volume.radialFogExtinction);
            float heightExt = math.max(0.0f, volume.heightFogExtinction);
            float safeFalloff = math.max(volume.heightFogFalloff, SafeFalloffThreshold) * FalloffScaleUI;
            Color albedoLin = volume.fogAlbedo.linear;
            Color emissiveLin = volume.fogEmissive.linear;

            var data = new SceneLocalFogVolumeData
            {
                LocalBoxSize = new float3(volume.boxSize.x, volume.boxSize.y, volume.boxSize.z),
                BoxEdgeFade = math.saturate(volume.boxEdgeFade),
                ShapeMode = (uint)volume.shape,
                PackedExtinctionData2X = SceneLocalFogVolumeData.PackR11G11B10F(radialExt, heightExt, safeFalloff),
                PackedEmissiveData2Y = SceneLocalFogVolumeData.PackR11G11B10F(
                    math.max(0.0f, emissiveLin.r),
                    math.max(0.0f, emissiveLin.g),
                    math.max(0.0f, emissiveLin.b)),
                PackedAlbedoPhaseData2Z = SceneLocalFogVolumeData.PackUNorm8888(
                    albedoLin.r,
                    albedoLin.g,
                    albedoLin.b,
                    math.clamp(volume.fogPhaseG, 0.0f, 0.999f)),
                HeightFogOffsetBits = math.asuint(volume.heightFogOffset),
                SortPriority = volume.fogSortPriority,
                HasPositiveExtinction = (radialExt > 0.0f || heightExt > 0.0f) ? (byte)1 : (byte)0,
            };
            data.RefreshFromWorldTransform(in ltw);

            Scene scene = volume.gameObject.scene;
            uint flags = (uint)SceneObjectFlags.Active;
            if (VividSceneEcsManager.IsScenePreview(scene))
                flags |= (uint)SceneObjectFlags.PreviewScene;

            int layer = volume.gameObject.layer;
            var meta = new SceneObjectMeta
            {
                UnityEntityId = entityId,
                SceneHandle = VividSceneEcsManager.GetSceneHandleKey(scene),
                LayerBit = (uint)layer < 32u ? (1u << layer) : 0u,
                RenderingLayerMask = 1u,
                Flags = flags,
            };
            var wt = new SceneWorldTransform { LocalToWorld = ltw };

            if (!world.TryGetEntityByUnityId(entityId, out SceneEntity entity))
            {
                entity = world.CreateEntity(m_LocalFogArchetype, entityId, SceneDomainMask.Environment);
                world.SetComponent(entity, in meta);
                world.SetComponent(entity, in wt);
                world.SetComponent(entity, in data);
                return;
            }

            world.SetComponent(entity, in meta);
            world.SetComponent(entity, in wt);
            world.SetComponent(entity, in data, SceneEntityChangeFlags.PropertyChanged, SceneDomainMask.Environment);
        }

        private int GetArchetypeEntityCount(SceneArchetype archetype)
        {
            if (m_IsDisposed || m_World == null || !archetype.IsValid || archetype.WorldId != m_World.WorldId)
                return 0;

            SceneArchetypeStorage storage = m_World.GetStorage(archetype);
            int total = 0;
            for (int c = 0; c < storage.Chunks.Count; c++)
                total += storage.Chunks[c].Count;
            return total;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float4x4 ToFloat4x4(in Matrix4x4 m)
        {
            return new float4x4(
                m.m00, m.m01, m.m02, m.m03,
                m.m10, m.m11, m.m12, m.m13,
                m.m20, m.m21, m.m22, m.m23,
                m.m30, m.m31, m.m32, m.m33);
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            m_IsDisposed = true;
            if (m_TrackersRegistered)
            {
                ObjectDispatcherService.UnregisterObjectTracker(m_ObjectTracker);
                ObjectDispatcherService.UnregisterTransformTracker(m_TransformTracker);
                m_TrackersRegistered = false;
            }

            m_ManagedVolumesById.Clear();
            m_PendingDirtyVolumes.Clear();
            m_PendingDirtyScratch.Clear();
            m_SceneUnloadScratch.Clear();
            m_World = null;
            m_LocalFogArchetype = SceneArchetype.Invalid;

            if (ReferenceEquals(s_Instance, this))
                s_Instance = null;
        }
    }
}
