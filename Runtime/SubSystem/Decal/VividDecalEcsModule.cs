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

namespace VividRP.Runtime.SubSystem.Decal
{
    /// <summary>
    /// Decal domain ingestion module for SceneWorld (Phase 3).
    /// - Lazily registers DecalProjector ObjectDispatcher channels (EntityId-only Type + GlobalTRS
    ///   Transform) when the first DecalProjector exists or when explicitly requested.
    /// - Bootstraps existing projectors via native EntityId snapshots (zero FindObjectsByType).
    /// - Drives moving DecalProjector transforms through Burst SceneTransformFastPath with 0 B GC.
    /// - Flushes explicit C# dirty notifications from DecalProjector setters / OnValidate into SceneWorld.
    /// </summary>
    internal sealed class VividDecalEcsModule : ISceneEcsDomainModule
    {
        private static readonly ProfilerMarker s_BootstrapMarker =
            new("VividRP.DecalECS.Bootstrap");
        private static readonly ProfilerMarker s_TransformFastPathMarker =
            new("VividRP.DecalECS.BurstTransformFastPath");

        private static VividDecalEcsModule s_Instance;

        private sealed class DecalProjectorEntityIdTracker : EntityIdObjectTracker<DecalProjector>
        {
            private readonly VividDecalEcsModule m_Owner;

            public DecalProjectorEntityIdTracker(VividDecalEcsModule owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects)
            {
                m_Owner = owner;
            }

            public override bool DiscardInitialSeedOnFirstActivation => true;

            protected override void ProcessIds(
                NativeArray<EntityId> changedId,
                NativeArray<EntityId> destroyedId)
            {
                m_Owner.ApplyProjectorObjectChanges(changedId, destroyedId);
            }
        }

        private sealed class DecalProjectorTransformTracker : TransformTracker<DecalProjector>
        {
            private readonly VividDecalEcsModule m_Owner;

            public DecalProjectorTransformTracker(VividDecalEcsModule owner)
            {
                m_Owner = owner;
            }

            public override void ProcessTransformData(NativeArray<EntityId> transformedIds)
            {
                m_Owner.ApplyProjectorTransformChanges(transformedIds, default);
            }

            public override void ProcessTransformData(
                NativeArray<EntityId> transformedIds,
                NativeArray<Matrix4x4> localToWorldMatrices)
            {
                m_Owner.ApplyProjectorTransformChanges(transformedIds, localToWorldMatrices);
            }
        }

        private readonly DecalProjectorEntityIdTracker m_ObjectTracker;
        private readonly DecalProjectorTransformTracker m_TransformTracker;
        private readonly Dictionary<EntityId, DecalProjector> m_ManagedProjectorsById = new(32);
        private readonly Dictionary<EntityId, VividDecalMaterial> m_MaterialAssetsById = new(32);
        private readonly List<DecalProjector> m_PendingDirtyProjectors = new(16);
        private readonly List<DecalProjector> m_PendingDirtyScratch = new(16);
        private readonly List<EntityId> m_SceneUnloadScratch = new(16);
        private readonly Action<SceneWorld> m_FlushDirtyAction;

        private SceneWorld m_World;
        private SceneArchetype m_ActiveArchetype = SceneArchetype.Invalid;
        private uint m_CurrentIngestionFrameNumber;
        private long m_TotalBurstTransformUpdates;
        private bool m_TrackersRegistered;
        private bool m_IsDisposed;

        private VividDecalEcsModule()
        {
            m_ObjectTracker = new DecalProjectorEntityIdTracker(this);
            m_TransformTracker = new DecalProjectorTransformTracker(this);
            m_FlushDirtyAction = FlushPendingDirtyProjectors;
        }

        public SceneDomainMask DomainMask => SceneDomainMask.Decal;

        internal static bool IsRegistered =>
            s_Instance != null && !s_Instance.m_IsDisposed && s_Instance.m_TrackersRegistered;

        internal static VividDecalEcsModule ActiveInstance =>
            s_Instance != null && !s_Instance.m_IsDisposed ? s_Instance : null;

        internal SceneWorld BoundWorld => m_World;
        internal SceneArchetype ActiveArchetype => m_ActiveArchetype;
        internal long TotalBurstTransformUpdates => m_TotalBurstTransformUpdates;
        internal int TrackedEntityCount => GetArchetypeEntityCount(m_ActiveArchetype);

        internal static VividDecalEcsModule EnsureRegistered()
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

            s_Instance = new VividDecalEcsModule();
            VividSceneEcsManager.Instance.RegisterModule(s_Instance);
            return s_Instance;
        }

        internal static void ResetForDomainReload()
        {
            VividDecalEcsModule instance = s_Instance;
            s_Instance = null;
            if (instance == null)
                return;

            if (VividSceneEcsManager.IsInitialized)
                VividSceneEcsManager.Instance.UnregisterModule(instance);
            instance.Dispose();
        }

        internal void NotifyProjectorEnabledOrChanged(DecalProjector projector)
        {
            if (m_IsDisposed || projector == null)
                return;

            if (!m_PendingDirtyProjectors.Contains(projector))
                m_PendingDirtyProjectors.Add(projector);
        }

        internal void NotifyProjectorDisabled(DecalProjector projector)
        {
            if (m_IsDisposed || projector == null)
                return;

            EntityId entityId = projector.GetEntityId();
            if (entityId.Equals(EntityId.None))
                return;

            m_ManagedProjectorsById.Remove(entityId);
            m_World?.DestroyEntityByUnityId(entityId, SceneDomainMask.Decal);
        }

        internal bool TryGetManagedProjector(EntityId entityId, out DecalProjector projector)
        {
            return m_ManagedProjectorsById.TryGetValue(entityId, out projector);
        }

        internal bool TryGetMaterialAsset(EntityId materialId, out VividDecalMaterial material)
        {
            if (materialId.Equals(EntityId.None))
            {
                material = null;
                return false;
            }

            if (m_MaterialAssetsById.TryGetValue(materialId, out material) && material != null)
                return true;

            material = Resources.EntityIdToObject(materialId) as VividDecalMaterial;
            if (material != null)
            {
                m_MaterialAssetsById[materialId] = material;
                return true;
            }

            return false;
        }

        internal void EnsureSyncedForFrame()
        {
            if (m_IsDisposed || m_World == null)
                return;

            if (!VividSceneEcsManager.Instance.SyncDomainIfOutsidePipelineFrame(this))
            {
                if (m_PendingDirtyProjectors.Count > 0)
                    VividSceneEcsManager.Instance.RunAdditiveMutation(m_FlushDirtyAction);
            }
        }

        public void Register(SceneWorld world)
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividDecalEcsModule));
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

            BootstrapExistingProjectors(world);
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
            if (m_PendingDirtyProjectors.Count > 0)
                FlushPendingDirtyProjectors(world);
        }

        public void SyncTrackedChannelsOutsidePipelineFrame()
        {
            if (m_IsDisposed || !m_TrackersRegistered)
                return;

            ObjectDispatcherService.EnsureTypeAndTransformSyncedIfOutsidePipelineFrame(typeof(DecalProjector));
        }

        public void OnSceneUnloaded(SceneWorld world, int sceneHandle)
        {
            if (m_IsDisposed || world == null || sceneHandle == 0 || !m_ActiveArchetype.IsValid)
                return;

            m_SceneUnloadScratch.Clear();
            SceneArchetypeStorage storage = world.GetStorage(m_ActiveArchetype);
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
                m_ManagedProjectorsById.Remove(m_SceneUnloadScratch[i]);
            m_SceneUnloadScratch.Clear();
        }

        private void InitializeArchetypes(SceneWorld world)
        {
            Span<SceneComponentType> types = stackalloc SceneComponentType[6];
            types[0] = SceneComponentType.Of<SceneObjectMeta>();
            types[1] = SceneComponentType.Of<SceneWorldTransform>();
            types[2] = SceneComponentType.Of<SceneLocalBounds>();
            types[3] = SceneComponentType.Of<SceneWorldBounds>();
            types[4] = SceneComponentType.Of<SceneDecalData>();
            types[5] = SceneComponentType.Of<SceneActiveTag>();
            m_ActiveArchetype = world.GetOrCreateArchetype(types, SceneChunkAllocationPolicy.Adaptive);
        }

        private void BootstrapExistingProjectors(SceneWorld world)
        {
            using (s_BootstrapMarker.Auto())
            {
                var seedIds = new NativeList<EntityId>(32, Allocator.Temp);
                try
                {
                    ObjectDispatcherService.CollectExistingSceneEntityIds(typeof(DecalProjector), seedIds);
                    for (int i = 0; i < seedIds.Length; i++)
                    {
                        if (Resources.EntityIdToObject(seedIds[i]) is DecalProjector projector)
                            UpsertProjector(world, projector);
                    }
                }
                finally
                {
                    seedIds.Dispose();
                }
            }
        }

        private void ApplyProjectorObjectChanges(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (m_IsDisposed || m_World == null)
                return;

            for (int i = 0; i < destroyedIds.Length; i++)
            {
                EntityId id = destroyedIds[i];
                m_ManagedProjectorsById.Remove(id);
                m_World.DestroyEntityByUnityId(id, SceneDomainMask.Decal);
            }

            for (int i = 0; i < changedIds.Length; i++)
            {
                EntityId id = changedIds[i];
                if (Resources.EntityIdToObject(id) is DecalProjector projector && projector.isActiveAndEnabled)
                {
                    UpsertProjector(m_World, projector);
                }
                else
                {
                    m_ManagedProjectorsById.Remove(id);
                    m_World.DestroyEntityByUnityId(id, SceneDomainMask.Decal);
                }
            }
        }

        private void ApplyProjectorTransformChanges(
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
                        SceneDomainMask.Decal,
                        m_CurrentIngestionFrameNumber);
                    m_TotalBurstTransformUpdates += updated;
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
                        if (m_ManagedProjectorsById.TryGetValue(id, out DecalProjector p) && p != null)
                        {
                            ids[writeCount] = id;
                            mats[writeCount] = p.transform.localToWorldMatrix;
                            writeCount++;
                        }
                    }

                    if (writeCount > 0)
                    {
                        int updated = SceneTransformFastPath.ApplyTransforms(
                            m_World,
                            ids.GetSubArray(0, writeCount),
                            mats.GetSubArray(0, writeCount),
                            SceneDomainMask.Decal,
                            m_CurrentIngestionFrameNumber);
                        m_TotalBurstTransformUpdates += updated;
                    }
                }
                finally
                {
                    ids.Dispose();
                    mats.Dispose();
                }
            }
        }

        private void FlushPendingDirtyProjectors(SceneWorld world)
        {
            if (m_PendingDirtyProjectors.Count == 0)
                return;

            m_PendingDirtyScratch.Clear();
            for (int i = 0; i < m_PendingDirtyProjectors.Count; i++)
                m_PendingDirtyScratch.Add(m_PendingDirtyProjectors[i]);
            m_PendingDirtyProjectors.Clear();

            for (int i = 0; i < m_PendingDirtyScratch.Count; i++)
            {
                DecalProjector projector = m_PendingDirtyScratch[i];
                if (projector == null)
                    continue;

                if (projector.isActiveAndEnabled)
                    UpsertProjector(world, projector);
                else
                    NotifyProjectorDisabled(projector);
            }
            m_PendingDirtyScratch.Clear();
        }

        private void UpsertProjector(SceneWorld world, DecalProjector projector)
        {
            if (projector == null || !projector.isActiveAndEnabled)
                return;

            EntityId entityId = projector.GetEntityId();
            if (entityId.Equals(EntityId.None))
                return;

            m_ManagedProjectorsById[entityId] = projector;
            VividDecalMaterial mat = projector.Material;
            EntityId matId = mat != null ? mat.GetEntityId() : EntityId.None;
            if (mat != null && !matId.Equals(EntityId.None))
                m_MaterialAssetsById[matId] = mat;

            Vector3 boxSize = projector.BoundProxyShape.GetSanitizedSize();
            float3 boxSizeF3 = new(boxSize.x, boxSize.y, boxSize.z);
            float4x4 ltw = ToFloat4x4(projector.transform.localToWorldMatrix);

            var localBounds = new SceneLocalBounds
            {
                Center = float3.zero,
                WpoPadding = 0.0f,
                Extents = boxSizeF3 * 0.5f,
                BoundsFlags = 0u,
            };

            SceneTransformFastPath.TransformConservativeBounds(
                in localBounds,
                in ltw,
                out float3 wbMin,
                out float3 wbMax);

            var worldBounds = new SceneWorldBounds
            {
                Min = wbMin,
                Padding0 = 0.0f,
                Max = wbMax,
                BoundsFlags = 0u,
            };

            Scene scene = projector.gameObject.scene;
            uint flags = (uint)SceneObjectFlags.Active;
            if (VividSceneEcsManager.IsScenePreview(scene))
                flags |= (uint)SceneObjectFlags.PreviewScene;

            int layer = projector.gameObject.layer;
            var meta = new SceneObjectMeta
            {
                UnityEntityId = entityId,
                SceneHandle = VividSceneEcsManager.GetSceneHandleKey(scene),
                LayerBit = (uint)layer < 32u ? (1u << layer) : 0u,
                RenderingLayerMask = 1u,
                Flags = flags,
            };

            var wt = new SceneWorldTransform { LocalToWorld = ltw };
            Color tint = projector.TintColor;
            var data = new SceneDecalData
            {
                BoxSize = boxSizeF3,
                Opacity = projector.Opacity,
                TintColor = new float4(tint.r, tint.g, tint.b, tint.a),
                MaterialAssetId = matId,
                DrawOrder = projector.DrawOrder,
                DecalLayerMask = projector.DecalLayerMask,
                OverrideLayerMask = projector.OverrideLayerMask ? (byte)1 : (byte)0,
                IsActive = 1,
            };

            if (!world.TryGetEntityByUnityId(entityId, out SceneEntity entity))
            {
                entity = world.CreateEntity(m_ActiveArchetype, entityId, SceneDomainMask.Decal);
                world.SetComponent(entity, in meta);
                world.SetComponent(entity, in wt);
                world.SetComponent(entity, in localBounds);
                world.SetComponent(entity, in worldBounds);
                world.SetComponent(entity, in data);
                return;
            }

            SceneWorldTransform oldWt = world.GetComponent<SceneWorldTransform>(entity);
            SceneDecalData oldData = world.GetComponent<SceneDecalData>(entity);
            bool transformChanged = !SceneTransformFastPath.AreMatricesBitEqual(in oldWt.LocalToWorld, in ltw);
            bool dataChanged = HasDecalDataChanged(in oldData, in data);

            if (!transformChanged && !dataChanged)
                return;

            SceneEntityChangeFlags changeFlags = SceneEntityChangeFlags.None;
            if (transformChanged)
                changeFlags |= SceneEntityChangeFlags.TransformChanged | SceneEntityChangeFlags.BoundsChanged;
            if (dataChanged)
                changeFlags |= SceneEntityChangeFlags.PropertyChanged;

            world.SetComponent(entity, in meta);
            world.SetComponent(entity, in wt);
            world.SetComponent(entity, in localBounds);
            world.SetComponent(entity, in worldBounds);
            world.SetComponent(entity, in data, changeFlags, SceneDomainMask.Decal);
        }

        private static bool HasDecalDataChanged(in SceneDecalData a, in SceneDecalData b)
        {
            return !math.all(math.asuint(a.BoxSize) == math.asuint(b.BoxSize))
                || math.asuint(a.Opacity) != math.asuint(b.Opacity)
                || !math.all(math.asuint(a.TintColor) == math.asuint(b.TintColor))
                || !a.MaterialAssetId.Equals(b.MaterialAssetId)
                || a.DrawOrder != b.DrawOrder
                || a.DecalLayerMask != b.DecalLayerMask
                || a.OverrideLayerMask != b.OverrideLayerMask
                || a.IsActive != b.IsActive;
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

            m_ManagedProjectorsById.Clear();
            m_MaterialAssetsById.Clear();
            m_PendingDirtyProjectors.Clear();
            m_PendingDirtyScratch.Clear();
            m_SceneUnloadScratch.Clear();
            m_World = null;
            m_ActiveArchetype = SceneArchetype.Invalid;

            if (ReferenceEquals(s_Instance, this))
                s_Instance = null;
        }
    }
}
