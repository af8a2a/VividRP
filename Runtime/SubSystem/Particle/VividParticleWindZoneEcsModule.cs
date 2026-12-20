using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.Particle
{
    /// <summary>
    /// Lazy-activated Particle WindZone ingestion module for SceneWorld (Phase 3).
    /// - Registers EntityId-only (noScriptingArray: true) WindZone Type + GlobalTRS Transform channels
    ///   strictly on demand when a particle system with ExternalForces enabled requests it.
    /// - Eliminates legacy ObjectTracker&lt;WindZone&gt; scripting arrays, Object.FindObjectsByType&lt;WindZone&gt;,
    ///   and per-frame DetectRuntimeChanges managed polling.
    /// </summary>
    internal sealed class VividParticleWindZoneEcsModule : ISceneEcsDomainModule
    {
        private static readonly ProfilerMarker s_BootstrapMarker =
            new("VividRP.ParticleWindZoneECS.Bootstrap");
        private static readonly ProfilerMarker s_TransformFastPathMarker =
            new("VividRP.ParticleWindZoneECS.BurstTransformFastPath");

        private static VividParticleWindZoneEcsModule s_Instance;

        private sealed class WindZoneEntityIdTracker : EntityIdObjectTracker<WindZone>
        {
            private readonly VividParticleWindZoneEcsModule m_Owner;
            public WindZoneEntityIdTracker(VividParticleWindZoneEcsModule owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects) => m_Owner = owner;
            public override bool DiscardInitialSeedOnFirstActivation => true;
            protected override void ProcessIds(NativeArray<EntityId> changedId, NativeArray<EntityId> destroyedId)
                => m_Owner.ApplyWindZoneObjectChanges(changedId, destroyedId);
        }

        private sealed class WindZoneTransformTracker : TransformTracker<WindZone>
        {
            private readonly VividParticleWindZoneEcsModule m_Owner;
            public WindZoneTransformTracker(VividParticleWindZoneEcsModule owner) => m_Owner = owner;
            public override void ProcessTransformData(NativeArray<EntityId> transformedIds)
                => m_Owner.ApplyWindZoneTransformChanges(transformedIds, default);
            public override void ProcessTransformData(
                NativeArray<EntityId> transformedIds,
                NativeArray<Matrix4x4> localToWorldMatrices)
                => m_Owner.ApplyWindZoneTransformChanges(transformedIds, localToWorldMatrices);
        }

        private readonly WindZoneEntityIdTracker m_ObjectTracker;
        private readonly WindZoneTransformTracker m_TransformTracker;
        private readonly Dictionary<EntityId, WindZone> m_ManagedZonesById = new(16);
        private readonly List<EntityId> m_SceneUnloadScratch = new(16);

        private SceneWorld m_World;
        private SceneArchetype m_WindZoneArchetype = SceneArchetype.Invalid;
        private uint m_CurrentIngestionFrameNumber;
        private int m_DiscoveryCount;
        private long m_TotalBurstTransformUpdates;
        private bool m_TrackersRegistered;
        private bool m_IsDisposed;

        private VividParticleWindZoneEcsModule()
        {
            m_ObjectTracker = new WindZoneEntityIdTracker(this);
            m_TransformTracker = new WindZoneTransformTracker(this);
        }

        public SceneDomainMask DomainMask => SceneDomainMask.ParticleWindZone;

        internal static bool IsRegistered =>
            s_Instance != null && !s_Instance.m_IsDisposed && s_Instance.m_TrackersRegistered;

        internal static VividParticleWindZoneEcsModule ActiveInstance =>
            s_Instance != null && !s_Instance.m_IsDisposed ? s_Instance : null;

        internal SceneWorld BoundWorld => m_World;
        internal SceneArchetype WindZoneArchetype => m_WindZoneArchetype;
        internal int DiscoveryCount => m_DiscoveryCount;
        internal long TotalBurstTransformUpdates => m_TotalBurstTransformUpdates;

        internal static VividParticleWindZoneEcsModule EnsureRegistered()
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

            s_Instance = new VividParticleWindZoneEcsModule();
            VividSceneEcsManager.Instance.RegisterModule(s_Instance);
            return s_Instance;
        }

        internal static void ResetAndUnregister()
        {
            VividParticleWindZoneEcsModule instance = s_Instance;
            s_Instance = null;
            if (instance == null)
                return;

            if (VividSceneEcsManager.IsInitialized)
                VividSceneEcsManager.Instance.UnregisterModule(instance);
            instance.Dispose();
        }

        internal void EnsureSyncedForFrame()
        {
            if (m_IsDisposed || m_World == null)
                return;

            VividSceneEcsManager.Instance.SyncDomainIfOutsidePipelineFrame(this);
        }

        public void Register(SceneWorld world)
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividParticleWindZoneEcsModule));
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

            BootstrapExistingWindZones(world);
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
        }

        public void SyncTrackedChannelsOutsidePipelineFrame()
        {
            if (m_IsDisposed || !m_TrackersRegistered)
                return;

            ObjectDispatcherService.EnsureTypeAndTransformSyncedIfOutsidePipelineFrame(typeof(WindZone));
        }

        public void OnSceneUnloaded(SceneWorld world, int sceneHandle)
        {
            if (m_IsDisposed || world == null || sceneHandle == 0 || !m_WindZoneArchetype.IsValid)
                return;

            m_SceneUnloadScratch.Clear();
            SceneArchetypeStorage storage = world.GetStorage(m_WindZoneArchetype);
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
                m_ManagedZonesById.Remove(m_SceneUnloadScratch[i]);
            m_SceneUnloadScratch.Clear();
        }

        private void InitializeArchetypes(SceneWorld world)
        {
            Span<SceneComponentType> types = stackalloc SceneComponentType[4];
            types[0] = SceneComponentType.Of<SceneObjectMeta>();
            types[1] = SceneComponentType.Of<SceneWorldTransform>();
            types[2] = SceneComponentType.Of<SceneParticleWindZoneData>();
            types[3] = SceneComponentType.Of<SceneActiveTag>();
            m_WindZoneArchetype = world.GetOrCreateArchetype(types, SceneChunkAllocationPolicy.Adaptive);
        }

        private void BootstrapExistingWindZones(SceneWorld world)
        {
            using (s_BootstrapMarker.Auto())
            {
                m_DiscoveryCount++;
                var seedIds = new NativeList<EntityId>(16, Allocator.Temp);
                try
                {
                    ObjectDispatcherService.CollectExistingSceneEntityIds(typeof(WindZone), seedIds);
                    for (int i = 0; i < seedIds.Length; i++)
                    {
                        if (Resources.EntityIdToObject(seedIds[i]) is WindZone zone)
                            UpsertWindZone(world, zone);
                    }
                }
                finally
                {
                    seedIds.Dispose();
                }
            }
        }

        private void ApplyWindZoneObjectChanges(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (m_IsDisposed || m_World == null)
                return;

            for (int i = 0; i < destroyedIds.Length; i++)
            {
                EntityId id = destroyedIds[i];
                m_ManagedZonesById.Remove(id);
                m_World.DestroyEntityByUnityId(id, SceneDomainMask.ParticleWindZone);
            }

            for (int i = 0; i < changedIds.Length; i++)
            {
                EntityId id = changedIds[i];
                if (Resources.EntityIdToObject(id) is WindZone zone)
                {
                    UpsertWindZone(m_World, zone);
                }
                else
                {
                    m_ManagedZonesById.Remove(id);
                    m_World.DestroyEntityByUnityId(id, SceneDomainMask.ParticleWindZone);
                }
            }
        }

        private void ApplyWindZoneTransformChanges(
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
                        SceneDomainMask.ParticleWindZone,
                        m_CurrentIngestionFrameNumber);

                    if (updated > 0)
                    {
                        m_TotalBurstTransformUpdates += updated;
                        RefreshMovedWindZoneData(m_World, transformedIds);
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
                        if (m_ManagedZonesById.TryGetValue(id, out WindZone z) && z != null)
                        {
                            ids[writeCount] = id;
                            mats[writeCount] = z.transform.localToWorldMatrix;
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
                            SceneDomainMask.ParticleWindZone,
                            m_CurrentIngestionFrameNumber);

                        if (updated > 0)
                        {
                            m_TotalBurstTransformUpdates += updated;
                            RefreshMovedWindZoneData(m_World, idSlice);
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

        private static void RefreshMovedWindZoneData(SceneWorld world, NativeArray<EntityId> transformedIds)
        {
            for (int i = 0; i < transformedIds.Length; i++)
            {
                if (!world.TryGetEntityByUnityId(transformedIds[i], out SceneEntity entity))
                    continue;
                if (!world.TryGetComponent(entity, out SceneWorldTransform wt)
                    || !world.TryGetComponent(entity, out SceneParticleWindZoneData data))
                {
                    continue;
                }

                data.RefreshFromWorldTransform(in wt.LocalToWorld);
                world.SetComponent(entity, in data);
            }
        }

        private void UpsertWindZone(SceneWorld world, WindZone zone)
        {
            if (zone == null || zone.transform == null)
                return;

            EntityId entityId = zone.GetEntityId();
            if (entityId.Equals(EntityId.None))
                return;

            m_ManagedZonesById[entityId] = zone;
            float4x4 ltw = ToFloat4x4(zone.transform.localToWorldMatrix);
            Vector3 position = zone.transform.position;
            Vector3 forward = zone.transform.forward;

            var data = new SceneParticleWindZoneData
            {
                WindZone = new VividParticleNativeWindZone
                {
                    Position = new float3(position.x, position.y, position.z),
                    Forward = math.normalizesafe(new float3(forward.x, forward.y, forward.z), new float3(0.0f, 0.0f, 1.0f)),
                    Radius = math.max(0.0f, zone.radius),
                    WindMain = zone.windMain,
                    PulseMagnitude = math.max(0.0f, zone.windPulseMagnitude),
                    PulseFrequency = math.max(0.0f, zone.windPulseFrequency),
                    Mode = (int)zone.mode,
                    Active = zone.gameObject.activeInHierarchy ? 1 : 0,
                },
            };

            Scene scene = zone.gameObject.scene;
            uint flags = (uint)SceneObjectFlags.Active;
            if (VividSceneEcsManager.IsScenePreview(scene))
                flags |= (uint)SceneObjectFlags.PreviewScene;

            int layer = zone.gameObject.layer;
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
                entity = world.CreateEntity(m_WindZoneArchetype, entityId, SceneDomainMask.ParticleWindZone);
                world.SetComponent(entity, in meta);
                world.SetComponent(entity, in wt);
                world.SetComponent(entity, in data);
                return;
            }

            SceneWorldTransform oldWt = world.GetComponent<SceneWorldTransform>(entity);
            SceneParticleWindZoneData oldData = world.GetComponent<SceneParticleWindZoneData>(entity);
            bool transformChanged = !SceneTransformFastPath.AreMatricesBitEqual(in oldWt.LocalToWorld, in ltw);
            bool dataChanged = !AreWindZoneDataEqual(in oldData, in data);

            if (!transformChanged && !dataChanged)
                return;

            SceneEntityChangeFlags changeFlags = SceneEntityChangeFlags.None;
            if (transformChanged)
                changeFlags |= SceneEntityChangeFlags.TransformChanged;
            if (dataChanged)
                changeFlags |= SceneEntityChangeFlags.PropertyChanged;

            world.SetComponent(entity, in meta);
            world.SetComponent(entity, in wt);
            world.SetComponent(entity, in data, changeFlags, SceneDomainMask.ParticleWindZone);
        }

        private static unsafe bool AreWindZoneDataEqual(
            in SceneParticleWindZoneData a,
            in SceneParticleWindZoneData b)
        {
            fixed (SceneParticleWindZoneData* pa = &a)
            fixed (SceneParticleWindZoneData* pb = &b)
            {
                return UnsafeUtility.MemCmp(pa, pb, sizeof(SceneParticleWindZoneData)) == 0;
            }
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

            if (m_World != null && !m_World.IsDisposed && m_WindZoneArchetype.IsValid && m_WindZoneArchetype.WorldId == m_World.WorldId)
            {
                SceneArchetypeStorage storage = m_World.GetStorage(m_WindZoneArchetype);
                m_SceneUnloadScratch.Clear();
                int metaTypeIndex = SceneComponentType.Of<SceneObjectMeta>().TypeIndex;
                for (int c = 0; c < storage.Chunks.Count; c++)
                {
                    SceneChunkStorage chunk = storage.Chunks[c];
                    for (int row = 0; row < chunk.Count; row++)
                    {
                        EntityId id = chunk.Get<SceneObjectMeta>(row, metaTypeIndex).UnityEntityId;
                        if (!id.Equals(EntityId.None))
                            m_SceneUnloadScratch.Add(id);
                    }
                }
                for (int i = 0; i < m_SceneUnloadScratch.Count; i++)
                    m_World.DestroyEntityByUnityId(m_SceneUnloadScratch[i], SceneDomainMask.ParticleWindZone);
                m_SceneUnloadScratch.Clear();
            }

            m_ManagedZonesById.Clear();
            m_World = null;
            m_WindZoneArchetype = SceneArchetype.Invalid;

            if (ReferenceEquals(s_Instance, this))
                s_Instance = null;
        }
    }
}
