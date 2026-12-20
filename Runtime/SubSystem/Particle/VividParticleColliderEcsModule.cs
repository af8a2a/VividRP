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
    /// Lazy-activated Particle Collider ingestion module for SceneWorld (Phase 3).
    /// - Registers EntityId-only (noScriptingArray: true) channels strictly for supported concrete
    ///   collider types (SphereCollider, BoxCollider, CapsuleCollider) plus TransformTracker&lt;Collider&gt;,
    ///   eliminating legacy ObjectTracker&lt;Collider&gt; scripting arrays, Object.FindObjectsByType&lt;Collider&gt;,
    ///   and per-frame DetectRuntimeChanges managed polling.
    /// - Remains completely dormant (0 ObjectDispatcher channels) until a particle system with
    ///   collision/trigger enabled actually requests it.
    /// </summary>
    internal sealed class VividParticleColliderEcsModule : ISceneEcsDomainModule
    {
        private static readonly ProfilerMarker s_BootstrapMarker =
            new("VividRP.ParticleColliderECS.Bootstrap");
        private static readonly ProfilerMarker s_TransformFastPathMarker =
            new("VividRP.ParticleColliderECS.BurstTransformFastPath");

        private static VividParticleColliderEcsModule s_Instance;

        private sealed class SphereColliderTracker : EntityIdObjectTracker<SphereCollider>
        {
            private readonly VividParticleColliderEcsModule m_Owner;
            public SphereColliderTracker(VividParticleColliderEcsModule owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects) => m_Owner = owner;
            public override bool DiscardInitialSeedOnFirstActivation => true;
            protected override void ProcessIds(NativeArray<EntityId> changedId, NativeArray<EntityId> destroyedId)
                => m_Owner.ApplyColliderObjectChanges(changedId, destroyedId);
        }

        private sealed class BoxColliderTracker : EntityIdObjectTracker<BoxCollider>
        {
            private readonly VividParticleColliderEcsModule m_Owner;
            public BoxColliderTracker(VividParticleColliderEcsModule owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects) => m_Owner = owner;
            public override bool DiscardInitialSeedOnFirstActivation => true;
            protected override void ProcessIds(NativeArray<EntityId> changedId, NativeArray<EntityId> destroyedId)
                => m_Owner.ApplyColliderObjectChanges(changedId, destroyedId);
        }

        private sealed class CapsuleColliderTracker : EntityIdObjectTracker<CapsuleCollider>
        {
            private readonly VividParticleColliderEcsModule m_Owner;
            public CapsuleColliderTracker(VividParticleColliderEcsModule owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects) => m_Owner = owner;
            public override bool DiscardInitialSeedOnFirstActivation => true;
            protected override void ProcessIds(NativeArray<EntityId> changedId, NativeArray<EntityId> destroyedId)
                => m_Owner.ApplyColliderObjectChanges(changedId, destroyedId);
        }

        private sealed class ColliderTransformTracker : TransformTracker<Collider>
        {
            private readonly VividParticleColliderEcsModule m_Owner;
            public ColliderTransformTracker(VividParticleColliderEcsModule owner) => m_Owner = owner;
            public override void ProcessTransformData(NativeArray<EntityId> transformedIds)
                => m_Owner.ApplyColliderTransformChanges(transformedIds, default);
            public override void ProcessTransformData(
                NativeArray<EntityId> transformedIds,
                NativeArray<Matrix4x4> localToWorldMatrices)
                => m_Owner.ApplyColliderTransformChanges(transformedIds, localToWorldMatrices);
        }

        private readonly SphereColliderTracker m_SphereTracker;
        private readonly BoxColliderTracker m_BoxTracker;
        private readonly CapsuleColliderTracker m_CapsuleTracker;
        private readonly ColliderTransformTracker m_TransformTracker;
        private readonly Dictionary<EntityId, Collider> m_ManagedCollidersById = new(64);
        private readonly List<EntityId> m_SceneUnloadScratch = new(32);

        private SceneWorld m_World;
        private SceneArchetype m_ColliderArchetype = SceneArchetype.Invalid;
        private uint m_CurrentIngestionFrameNumber;
        private int m_DiscoveryCount;
        private long m_TotalBurstTransformUpdates;
        private bool m_TrackersRegistered;
        private bool m_IsDisposed;

        private VividParticleColliderEcsModule()
        {
            m_SphereTracker = new SphereColliderTracker(this);
            m_BoxTracker = new BoxColliderTracker(this);
            m_CapsuleTracker = new CapsuleColliderTracker(this);
            m_TransformTracker = new ColliderTransformTracker(this);
        }

        public SceneDomainMask DomainMask => SceneDomainMask.ParticleCollider;

        internal static bool IsRegistered =>
            s_Instance != null && !s_Instance.m_IsDisposed && s_Instance.m_TrackersRegistered;

        internal static VividParticleColliderEcsModule ActiveInstance =>
            s_Instance != null && !s_Instance.m_IsDisposed ? s_Instance : null;

        internal SceneWorld BoundWorld => m_World;
        internal SceneArchetype ColliderArchetype => m_ColliderArchetype;
        internal int DiscoveryCount => m_DiscoveryCount;
        internal long TotalBurstTransformUpdates => m_TotalBurstTransformUpdates;

        internal static VividParticleColliderEcsModule EnsureRegistered()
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

            s_Instance = new VividParticleColliderEcsModule();
            VividSceneEcsManager.Instance.RegisterModule(s_Instance);
            return s_Instance;
        }

        internal static void ResetAndUnregister()
        {
            VividParticleColliderEcsModule instance = s_Instance;
            s_Instance = null;
            if (instance == null)
                return;

            if (VividSceneEcsManager.IsInitialized)
                VividSceneEcsManager.Instance.UnregisterModule(instance);
            instance.Dispose();
        }

        internal bool TryGetManagedCollider(EntityId entityId, out Collider collider)
        {
            return m_ManagedCollidersById.TryGetValue(entityId, out collider) && collider != null;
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
                throw new ObjectDisposedException(nameof(VividParticleColliderEcsModule));
            if (world == null)
                throw new ArgumentNullException(nameof(world));

            m_World = world;
            InitializeArchetypes(world);

            if (!m_TrackersRegistered)
            {
                ObjectDispatcherService.RegisterObjectTracker(m_SphereTracker);
                ObjectDispatcherService.RegisterObjectTracker(m_BoxTracker);
                ObjectDispatcherService.RegisterObjectTracker(m_CapsuleTracker);
                ObjectDispatcherService.RegisterTransformTracker(m_TransformTracker);
                m_TrackersRegistered = true;
            }

            BootstrapExistingColliders(world);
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

            ObjectDispatcherService.EnsureTypeSyncedIfOutsidePipelineFrame(typeof(SphereCollider));
            ObjectDispatcherService.EnsureTypeSyncedIfOutsidePipelineFrame(typeof(BoxCollider));
            ObjectDispatcherService.EnsureTypeSyncedIfOutsidePipelineFrame(typeof(CapsuleCollider));
            ObjectDispatcherService.EnsureTransformSyncedIfOutsidePipelineFrame(typeof(Collider));
        }

        public void OnSceneUnloaded(SceneWorld world, int sceneHandle)
        {
            if (m_IsDisposed || world == null || sceneHandle == 0 || !m_ColliderArchetype.IsValid)
                return;

            m_SceneUnloadScratch.Clear();
            SceneArchetypeStorage storage = world.GetStorage(m_ColliderArchetype);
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
                m_ManagedCollidersById.Remove(m_SceneUnloadScratch[i]);
            m_SceneUnloadScratch.Clear();
        }

        private void InitializeArchetypes(SceneWorld world)
        {
            Span<SceneComponentType> types = stackalloc SceneComponentType[4];
            types[0] = SceneComponentType.Of<SceneObjectMeta>();
            types[1] = SceneComponentType.Of<SceneWorldTransform>();
            types[2] = SceneComponentType.Of<SceneParticleColliderData>();
            types[3] = SceneComponentType.Of<SceneActiveTag>();
            m_ColliderArchetype = world.GetOrCreateArchetype(types, SceneChunkAllocationPolicy.Adaptive);
        }

        private void BootstrapExistingColliders(SceneWorld world)
        {
            using (s_BootstrapMarker.Auto())
            {
                m_DiscoveryCount++;
                var seedIds = new NativeList<EntityId>(64, Allocator.Temp);
                try
                {
                    ObjectDispatcherService.CollectExistingSceneEntityIds(typeof(SphereCollider), seedIds);
                    ObjectDispatcherService.CollectExistingSceneEntityIds(typeof(BoxCollider), seedIds);
                    ObjectDispatcherService.CollectExistingSceneEntityIds(typeof(CapsuleCollider), seedIds);
                    for (int i = 0; i < seedIds.Length; i++)
                    {
                        if (Resources.EntityIdToObject(seedIds[i]) is Collider collider)
                            UpsertCollider(world, collider);
                    }
                }
                finally
                {
                    seedIds.Dispose();
                }
            }
        }

        private void ApplyColliderObjectChanges(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (m_IsDisposed || m_World == null)
                return;

            for (int i = 0; i < destroyedIds.Length; i++)
            {
                EntityId id = destroyedIds[i];
                m_ManagedCollidersById.Remove(id);
                m_World.DestroyEntityByUnityId(id, SceneDomainMask.ParticleCollider);
            }

            for (int i = 0; i < changedIds.Length; i++)
            {
                EntityId id = changedIds[i];
                if (Resources.EntityIdToObject(id) is Collider collider)
                {
                    UpsertCollider(m_World, collider);
                }
                else
                {
                    m_ManagedCollidersById.Remove(id);
                    m_World.DestroyEntityByUnityId(id, SceneDomainMask.ParticleCollider);
                }
            }
        }

        private void ApplyColliderTransformChanges(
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
                        SceneDomainMask.ParticleCollider,
                        m_CurrentIngestionFrameNumber);

                    if (updated > 0)
                    {
                        m_TotalBurstTransformUpdates += updated;
                        RefreshMovedColliderData(m_World, transformedIds);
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
                        if (m_ManagedCollidersById.TryGetValue(id, out Collider c) && c != null)
                        {
                            ids[writeCount] = id;
                            mats[writeCount] = c.transform.localToWorldMatrix;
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
                            SceneDomainMask.ParticleCollider,
                            m_CurrentIngestionFrameNumber);

                        if (updated > 0)
                        {
                            m_TotalBurstTransformUpdates += updated;
                            RefreshMovedColliderData(m_World, idSlice);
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

        private static void RefreshMovedColliderData(SceneWorld world, NativeArray<EntityId> transformedIds)
        {
            for (int i = 0; i < transformedIds.Length; i++)
            {
                EntityId id = transformedIds[i];
                if (!world.TryGetEntityByUnityId(id, out SceneEntity entity))
                    continue;
                if (!world.TryGetComponent(entity, out SceneWorldTransform wt)
                    || !world.TryGetComponent(entity, out SceneParticleColliderData data))
                {
                    continue;
                }

                data.RecomputeWorldCollider(id, in wt.LocalToWorld);
                world.SetComponent(entity, in data);
            }
        }

        private void UpsertCollider(SceneWorld world, Collider collider)
        {
            if (collider == null || collider.transform == null)
                return;

            EntityId entityId = collider.GetEntityId();
            if (entityId.Equals(EntityId.None))
                return;

            int shape;
            Vector3 localCenter;
            Vector3 localSize = Vector3.zero;
            float localRadius = 0.0f;
            float localHeight = 0.0f;
            int direction = 1;

            switch (collider)
            {
                case SphereCollider sphere:
                    shape = (int)VividParticleNativeColliderShape.Sphere;
                    localCenter = sphere.center;
                    localRadius = sphere.radius;
                    break;
                case BoxCollider box:
                    shape = (int)VividParticleNativeColliderShape.Box;
                    localCenter = box.center;
                    localSize = box.size;
                    break;
                case CapsuleCollider capsule:
                    shape = (int)VividParticleNativeColliderShape.Capsule;
                    localCenter = capsule.center;
                    localRadius = capsule.radius;
                    localHeight = capsule.height;
                    direction = capsule.direction;
                    break;
                default:
                    return;
            }

            m_ManagedCollidersById[entityId] = collider;
            float4x4 ltw = ToFloat4x4(collider.transform.localToWorldMatrix);
            int layer = collider.gameObject.layer;

            var data = new SceneParticleColliderData
            {
                LocalCenter = new float3(localCenter.x, localCenter.y, localCenter.z),
                LocalRadius = localRadius,
                LocalSize = new float3(localSize.x, localSize.y, localSize.z),
                LocalHeight = localHeight,
                Direction = direction,
                Shape = shape,
                Layer = layer,
                IsTrigger = collider.isTrigger ? (byte)1 : (byte)0,
                IsDynamic = (collider.attachedRigidbody != null && !collider.attachedRigidbody.isKinematic) ? (byte)1 : (byte)0,
                Active = (collider.enabled && collider.gameObject.activeInHierarchy) ? (byte)1 : (byte)0,
            };
            data.RecomputeWorldCollider(entityId, in ltw);

            Scene scene = collider.gameObject.scene;
            uint flags = (uint)SceneObjectFlags.Active;
            if (VividSceneEcsManager.IsScenePreview(scene))
                flags |= (uint)SceneObjectFlags.PreviewScene;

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
                entity = world.CreateEntity(m_ColliderArchetype, entityId, SceneDomainMask.ParticleCollider);
                world.SetComponent(entity, in meta);
                world.SetComponent(entity, in wt);
                world.SetComponent(entity, in data);
                return;
            }

            SceneWorldTransform oldWt = world.GetComponent<SceneWorldTransform>(entity);
            SceneParticleColliderData oldData = world.GetComponent<SceneParticleColliderData>(entity);
            bool transformChanged = !SceneTransformFastPath.AreMatricesBitEqual(in oldWt.LocalToWorld, in ltw);
            bool dataChanged = !AreColliderDataEqual(in oldData, in data);

            if (!transformChanged && !dataChanged)
                return;

            SceneEntityChangeFlags changeFlags = SceneEntityChangeFlags.None;
            if (transformChanged)
                changeFlags |= SceneEntityChangeFlags.TransformChanged;
            if (dataChanged)
                changeFlags |= SceneEntityChangeFlags.PropertyChanged;

            world.SetComponent(entity, in meta);
            world.SetComponent(entity, in wt);
            world.SetComponent(entity, in data, changeFlags, SceneDomainMask.ParticleCollider);
        }

        private static unsafe bool AreColliderDataEqual(
            in SceneParticleColliderData a,
            in SceneParticleColliderData b)
        {
            fixed (SceneParticleColliderData* pa = &a)
            fixed (SceneParticleColliderData* pb = &b)
            {
                return UnsafeUtility.MemCmp(pa, pb, sizeof(SceneParticleColliderData)) == 0;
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
                ObjectDispatcherService.UnregisterObjectTracker(m_SphereTracker);
                ObjectDispatcherService.UnregisterObjectTracker(m_BoxTracker);
                ObjectDispatcherService.UnregisterObjectTracker(m_CapsuleTracker);
                ObjectDispatcherService.UnregisterTransformTracker(m_TransformTracker);
                m_TrackersRegistered = false;
            }

            if (m_World != null && !m_World.IsDisposed && m_ColliderArchetype.IsValid && m_ColliderArchetype.WorldId == m_World.WorldId)
            {
                SceneArchetypeStorage storage = m_World.GetStorage(m_ColliderArchetype);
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
                    m_World.DestroyEntityByUnityId(m_SceneUnloadScratch[i], SceneDomainMask.ParticleCollider);
                m_SceneUnloadScratch.Clear();
            }

            m_ManagedCollidersById.Clear();
            m_World = null;
            m_ColliderArchetype = SceneArchetype.Invalid;

            if (ReferenceEquals(s_Instance, this))
                s_Instance = null;
        }
    }
}
