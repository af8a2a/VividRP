using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.PrimitiveScene;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.GPUDriven
{
    /// <summary>
    /// GPUDriven Meshlet / Terrain domain ingestion module for SceneWorld.
    /// - Owns MeshletRenderer ObjectDispatcher channels (EntityId-only Type + GlobalTRS Transform)
    ///   and executes inside VividSceneEcsManager's single-frame ingestion gate.
    /// - Subscribes to AssetRevisionBus (Mesh &amp; Material) via reverse asset-to-primitive indices
    ///   to propagate targeted ResourcesChanged events and WPO/bounds refreshes into SceneWorld.
    /// - Drives moving MeshletRenderer transforms through a Burst Transform Fast Path computing
    ///   SceneWorldTransform, ScenePreviousWorldTransform, SceneMeshletInverseTransform,
    ///   SceneWorldBounds (with WPO padding), and ScenePreviousWorldBounds with 0 B GC.
    /// - Maintains O(K_moved) StationaryFrames &amp; PrevLocalToWorld catch-up (O(1) when steady).
    /// </summary>
    internal unsafe sealed class VividMeshletEcsModule : ISceneEcsDomainModule, IAssetRevisionListener
    {
        internal const int ParallelTransformBatchThreshold = SceneTransformFastPath.ParallelBatchThreshold;
        private const uint StationarySettleTrackingLimit = 128u;

        private static readonly ProfilerMarker s_TransformFastPathMarker =
            new("VividRP.MeshletECS.BurstTransformFastPath");
        private static readonly ProfilerMarker s_AssetChangesMarker =
            new("VividRP.MeshletECS.AssetRevisionChanges");
        private static readonly ProfilerMarker s_AdvanceStationaryMarker =
            new("VividRP.MeshletECS.AdvanceStationary");

        private sealed class MeshletRendererEntityIdTracker : EntityIdObjectTracker<MeshletRenderer>
        {
            private readonly VividMeshletEcsModule m_Owner;

            public MeshletRendererEntityIdTracker(VividMeshletEcsModule owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects)
            {
                m_Owner = owner;
            }

            public override bool DiscardInitialSeedOnFirstActivation => true;

            protected override void ProcessIds(
                NativeArray<EntityId> changedId,
                NativeArray<EntityId> destroyedId)
            {
                m_Owner.ApplyMeshletObjectChanges(changedId, destroyedId);
            }
        }

        private sealed class MeshletRendererTransformTracker : TransformTracker<MeshletRenderer>
        {
            private readonly VividMeshletEcsModule m_Owner;

            public MeshletRendererTransformTracker(VividMeshletEcsModule owner)
            {
                m_Owner = owner;
            }

            public override void ProcessTransformData(NativeArray<EntityId> transformedIds)
            {
                m_Owner.ApplyMeshletTransformChanges(transformedIds, default);
            }

            public override void ProcessTransformData(
                NativeArray<EntityId> transformedIds,
                NativeArray<Matrix4x4> localToWorldMatrices)
            {
                m_Owner.ApplyMeshletTransformChanges(transformedIds, localToWorldMatrices);
            }
        }

        private sealed class PrimitiveAssetBindings
        {
            public EntityId MeshId = EntityId.None;
            public readonly List<EntityId> MaterialIds = new(4);
        }

        private readonly VividMeshletRendererDatabase m_Database;
        private readonly MeshletRendererEntityIdTracker m_ObjectTracker;
        private readonly MeshletRendererTransformTracker m_TransformTracker;

        // Pooled zero-GC reverse indices: Asset EntityId -> referencing MeshletPrimitive EntityIds.
        private readonly Dictionary<EntityId, List<EntityId>> m_MeshToPrimitives = new(64);
        private readonly Dictionary<EntityId, List<EntityId>> m_MaterialToPrimitives = new(64);
        private readonly Dictionary<EntityId, PrimitiveAssetBindings> m_PrimitiveAssetBindings = new(128);
        private readonly Stack<List<EntityId>> m_IdListPool = new(32);
        private readonly Stack<PrimitiveAssetBindings> m_BindingPool = new(32);
        private readonly List<EntityId> m_AffectedPrimitivesScratch = new(32);
        private readonly HashSet<EntityId> m_AffectedPrimitivesDedup = new();
        private readonly List<EntityId> m_SceneUnloadScratch = new(32);
        private readonly List<SceneEntity> m_ClearScratch = new(64);

        // O(K_moved) tracker for PrevLocalToWorld catch-up & StationaryFrames progression.
        private NativeList<SceneEntity> m_RecentlyMovedEntities;
        private NativeHashSet<SceneEntity> m_RecentlyMovedSet;

        private SceneWorld m_World;
        private SceneArchetype m_ActiveStaticArchetype = SceneArchetype.Invalid;
        private SceneArchetype m_ActiveDynamicArchetype = SceneArchetype.Invalid;
        private SceneArchetype m_ActiveDeformableArchetype = SceneArchetype.Invalid;

        private int m_StaticArchetypeId = -1;
        private int m_StaticInvCol = -1;
        private int m_DynamicArchetypeId = -1;
        private int m_DynamicInvCol = -1;
        private int m_DeformableArchetypeId = -1;
        private int m_DeformableInvCol = -1;

        private uint m_CurrentIngestionFrameNumber;
        private uint m_MeshAssetEventRevision = 1u;
        private uint m_MaterialAssetEventRevision = 1u;
        private bool m_TrackersRegistered;
        private bool m_AssetBusSubscribed;
        private bool m_IsDisposed;

        public VividMeshletEcsModule(VividMeshletRendererDatabase database = null)
        {
            m_Database = database;
            m_ObjectTracker = new MeshletRendererEntityIdTracker(this);
            m_TransformTracker = new MeshletRendererTransformTracker(this);
            m_RecentlyMovedEntities = new NativeList<SceneEntity>(32, Allocator.Persistent);
            m_RecentlyMovedSet = new NativeHashSet<SceneEntity>(32, Allocator.Persistent);
        }

        public SceneDomainMask DomainMask => SceneDomainMask.MeshletPrimitive;

        internal SceneWorld BoundWorld => m_World;
        internal SceneArchetype ActiveStaticArchetype => m_ActiveStaticArchetype;
        internal SceneArchetype ActiveDynamicArchetype => m_ActiveDynamicArchetype;
        internal SceneArchetype ActiveDeformableArchetype => m_ActiveDeformableArchetype;
        internal uint MeshAssetEventRevision => m_MeshAssetEventRevision;
        internal uint MaterialAssetEventRevision => m_MaterialAssetEventRevision;
        internal int RecentlyMovedCount => m_RecentlyMovedEntities.IsCreated ? m_RecentlyMovedEntities.Length : 0;

        public void Register(SceneWorld world)
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividMeshletEcsModule));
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

            if (!m_AssetBusSubscribed)
            {
                AssetRevisionBus.Subscribe(VividTrackedAssetKind.Mesh, this);
                AssetRevisionBus.Subscribe(VividTrackedAssetKind.Material, this);
                m_AssetBusSubscribed = true;
            }

            // Mirror any primitives that registered into the database prior to ECS module binding.
            if (m_Database != null && m_Database.rendererCount > 0)
            {
                IReadOnlyList<VividMeshletRendererRenderData> dataList = m_Database.rendererData;
                IReadOnlyList<VividMeshletRendererResources> resList = m_Database.rendererResources;
                int count = math.min(dataList.Count, resList.Count);
                for (int i = 0; i < count; i++)
                {
                    VividMeshletRendererRenderData data = dataList[i];
                    VividMeshletRendererResources res = resList[i];
                    UpsertPrimitive(
                        world,
                        in data,
                        in res,
                        SceneEntityChangeFlags.Added | SceneEntityChangeFlags.ResourcesChanged);
                }
            }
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
            m_Database?.ProcessDirtyRenderersFromEcs();
            AdvanceRecentlyMovedStationaryFrames(world, frameNumber);
        }

        public void SyncTrackedChannelsOutsidePipelineFrame()
        {
            if (m_IsDisposed || !m_TrackersRegistered)
                return;

            ObjectDispatcherService.EnsureTypeAndTransformSyncedIfOutsidePipelineFrame(typeof(MeshletRenderer));
            AssetRevisionBus.EnsureSyncedIfOutsidePipelineFrame(VividTrackedAssetKind.Mesh);
            AssetRevisionBus.EnsureSyncedIfOutsidePipelineFrame(VividTrackedAssetKind.Material);
        }

        public void OnSceneUnloaded(SceneWorld world, int sceneHandle)
        {
            if (m_IsDisposed || world == null || sceneHandle == 0)
                return;

            EnsureArchetypesBound(world);
            m_SceneUnloadScratch.Clear();
            CollectEntitiesInSceneForArchetype(world, m_ActiveStaticArchetype, sceneHandle, m_SceneUnloadScratch);
            CollectEntitiesInSceneForArchetype(world, m_ActiveDynamicArchetype, sceneHandle, m_SceneUnloadScratch);
            CollectEntitiesInSceneForArchetype(world, m_ActiveDeformableArchetype, sceneHandle, m_SceneUnloadScratch);

            for (int i = 0; i < m_SceneUnloadScratch.Count; i++)
            {
                EntityId entityId = m_SceneUnloadScratch[i];
                RemoveAssetBindingsForPrimitive(entityId);
                m_Database?.RemovePrimitiveFromSceneUnload(entityId);
            }

            m_SceneUnloadScratch.Clear();
        }

        void IAssetRevisionListener.OnAssetChanges(
            VividTrackedAssetKind kind,
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (m_IsDisposed || m_World == null)
                return;

            if (changedIds.Length == 0 && destroyedIds.Length == 0)
                return;

            using (s_AssetChangesMarker.Auto())
            {
                if (kind == VividTrackedAssetKind.Mesh)
                    m_MeshAssetEventRevision = SceneVersionUtility.Next(m_MeshAssetEventRevision);
                else if (kind == VividTrackedAssetKind.Material)
                    m_MaterialAssetEventRevision = SceneVersionUtility.Next(m_MaterialAssetEventRevision);
                else
                    return;

                Dictionary<EntityId, List<EntityId>> reverseMap = kind == VividTrackedAssetKind.Mesh
                    ? m_MeshToPrimitives
                    : m_MaterialToPrimitives;

                if (reverseMap.Count == 0)
                    return;

                ProcessAssetIdList(kind, reverseMap, destroyedIds, isDestroyed: true);
                ProcessAssetIdList(kind, reverseMap, changedIds, isDestroyed: false);
            }
        }

        internal bool FlushLateDirtyRenderersIfAny(VividSceneEcsManager manager)
        {
            if (m_IsDisposed || m_Database == null || !m_Database.HasPendingDirtyRenderers || manager == null)
                return false;

            SceneWorld world = manager.OwnedWorld;
            bool openedScope = false;
            if (!world.IsInIngestionScope)
            {
                world.BeginAdditiveIngestionScope();
                openedScope = true;
            }

            try
            {
                return m_Database.ProcessDirtyRenderersFromEcs();
            }
            finally
            {
                if (openedScope)
                    world.EndIngestionScope();
            }
        }

        internal SceneEntity UpsertPrimitive(
            SceneWorld world,
            in VividMeshletRendererRenderData trackedData,
            in VividMeshletRendererResources trackedResources,
            SceneEntityChangeFlags changeFlags)
        {
            if (m_IsDisposed || world == null || trackedData.meshletRendererEntityId.Equals(EntityId.None))
                return SceneEntity.Invalid;

            EnsureArchetypesBound(world);
            EntityId entityId = trackedData.meshletRendererEntityId;

            bool isDeformable = (trackedData.flags & VividMeshletRendererFlags.Skinned) != 0
                || trackedData.worldPositionOffsetPadding > 0.0f;
            bool isStatic = !isDeformable && (trackedData.flags & VividMeshletRendererFlags.Static) != 0;
            SceneArchetype targetArchetype = isDeformable
                ? m_ActiveDeformableArchetype
                : (isStatic ? m_ActiveStaticArchetype : m_ActiveDynamicArchetype);

            bool created = false;
            float4x4 previousLtw = ToFloat4x4(trackedData.objectToWorldMatrix);
            float3 previousWorldMin = trackedData.worldBounds.min;
            float3 previousWorldMax = trackedData.worldBounds.max;
            uint prevAssetDepRev = 1u;
            ScenePrimitiveSlotBinding existingBinding = ScenePrimitiveSlotBinding.FromHandle(ResolvePrimitiveHandle(in trackedResources));

            if (!world.TryGetEntityByUnityId(entityId, out SceneEntity entity))
            {
                entity = world.CreateEntity(targetArchetype, entityId, SceneDomainMask.MeshletPrimitive);
                created = true;
            }
            else
            {
                if (world.TryGetComponent(entity, out SceneWorldTransform existingWt))
                    previousLtw = existingWt.LocalToWorld;
                if (world.TryGetComponent(entity, out SceneWorldBounds existingWb))
                {
                    previousWorldMin = existingWb.Min;
                    previousWorldMax = existingWb.Max;
                }
                if (world.TryGetComponent(entity, out SceneMeshletRenderHeader existingHeader))
                    prevAssetDepRev = existingHeader.AssetDependencyRevision;
                if (world.TryGetComponent(entity, out ScenePrimitiveSlotBinding storedBinding) && storedBinding.SlotIndex >= 0)
                    existingBinding = storedBinding;

                world.SetEntityArchetype(entity, targetArchetype, SceneDomainMask.MeshletPrimitive);
            }

            float4x4 newLtw = ToFloat4x4(trackedData.objectToWorldMatrix);
            float4x4 newWto = ToFloat4x4(trackedData.worldToObjectMatrix);
            bool transformChanged = !created && !SceneTransformFastPath.AreMatricesBitEqual(in previousLtw, in newLtw);

            int sceneHandle = ResolveSceneHandle(in trackedResources, out bool isPreviewScene);
            uint objectFlags = (uint)SceneObjectFlags.Active;
            if (isPreviewScene)
                objectFlags |= (uint)SceneObjectFlags.PreviewScene;
            if (isStatic)
                objectFlags |= (uint)SceneObjectFlags.StaticAuthoring;
            if (isDeformable)
                objectFlags |= (uint)SceneObjectFlags.Deformable;

            var meta = new SceneObjectMeta
            {
                UnityEntityId = entityId,
                SceneHandle = sceneHandle,
                LayerBit = trackedData.cameraLayerMask,
                RenderingLayerMask = trackedData.renderingLayerMask,
                Flags = objectFlags,
            };

            var wt = new SceneWorldTransform { LocalToWorld = newLtw };
            var invWt = new SceneMeshletInverseTransform { WorldToObject = newWto };

            ScenePreviousWorldTransform prevWt;
            if (created)
            {
                prevWt = new ScenePreviousWorldTransform
                {
                    PrevLocalToWorld = newLtw,
                    LastMovedFrame = 0u,
                    StationaryFrames = uint.MaxValue,
                };
            }
            else if (transformChanged)
            {
                ScenePreviousWorldTransform curPrev = world.GetComponent<ScenePreviousWorldTransform>(entity);
                bool firstMoveThisFrame = curPrev.LastMovedFrame != m_CurrentIngestionFrameNumber;
                prevWt = new ScenePreviousWorldTransform
                {
                    PrevLocalToWorld = firstMoveThisFrame ? previousLtw : curPrev.PrevLocalToWorld,
                    LastMovedFrame = m_CurrentIngestionFrameNumber,
                    StationaryFrames = 0u,
                };
                TrackRecentlyMoved(entity);
            }
            else
            {
                prevWt = world.GetComponent<ScenePreviousWorldTransform>(entity);
            }

            var localBounds = new SceneLocalBounds
            {
                Center = trackedData.localBounds.center,
                WpoPadding = math.max(trackedData.worldPositionOffsetPadding, 0.0f),
                Extents = trackedData.localBounds.extents,
                BoundsFlags = isDeformable ? 1u : 0u,
            };

            SceneTransformFastPath.TransformConservativeBounds(
                in localBounds,
                in newLtw,
                out float3 worldMin,
                out float3 worldMax);

            var worldBounds = new SceneWorldBounds
            {
                Min = worldMin,
                Padding0 = 0.0f,
                Max = worldMax,
                BoundsFlags = localBounds.BoundsFlags,
            };

            var prevWorldBounds = new ScenePreviousWorldBounds
            {
                Min = created ? worldMin : previousWorldMin,
                Padding0 = 0.0f,
                Max = created ? worldMax : previousWorldMax,
                BoundsFlags = localBounds.BoundsFlags,
            };

            var header = new SceneMeshletRenderHeader
            {
                SourceRendererEntityId = trackedData.sourceRendererEntityId,
                SourceMeshEntityId = trackedData.sourceMeshEntityId,
                ShaderUserValue = trackedData.shaderUserValue,
                WorldPositionOffsetDisableDistance = trackedData.worldPositionOffsetDisableDistance,
                Flags = trackedData.flags,
                SubMeshCount = trackedData.subMeshCount,
                MaterialCount = trackedData.materialCount,
                AssetDependencyRevision = (changeFlags & SceneEntityChangeFlags.ResourcesChanged) != 0
                    ? SceneVersionUtility.Next(prevAssetDepRev)
                    : prevAssetDepRev,
                ShadowCastingMode = (byte)trackedData.shadowCastingMode,
                MotionVectorGenerationMode = (byte)trackedData.motionVectorGenerationMode,
                IsTerrain = trackedResources.IsTerrain ? (byte)1 : (byte)0,
                Reserved0 = 0u,
            };

            world.SetComponent(entity, in meta);
            world.SetComponent(entity, in wt);
            world.SetComponent(entity, in prevWt);
            world.SetComponent(entity, in invWt);
            world.SetComponent(entity, in localBounds);
            world.SetComponent(entity, in worldBounds);
            world.SetComponent(entity, in prevWorldBounds);
            world.SetComponent(entity, in existingBinding);

            SceneEntityChangeFlags finalFlags = changeFlags;
            if (created)
                finalFlags |= SceneEntityChangeFlags.Added;
            if (transformChanged)
                finalFlags |= SceneEntityChangeFlags.TransformChanged | SceneEntityChangeFlags.BoundsChanged;
            if (finalFlags == SceneEntityChangeFlags.None)
                finalFlags = SceneEntityChangeFlags.PropertyChanged;

            world.SetComponent(entity, in header, finalFlags, SceneDomainMask.MeshletPrimitive);

            if (created || (changeFlags & SceneEntityChangeFlags.ResourcesChanged) != 0)
                UpdateAssetBindingsForPrimitive(entityId, trackedData.sourceMeshEntityId, in trackedResources);

            return entity;
        }

        internal bool UpdatePrimitiveTransformOnly(
            SceneWorld world,
            EntityId entityId,
            in Matrix4x4 objectToWorldMatrix,
            in Matrix4x4 worldToObjectMatrix)
        {
            if (m_IsDisposed || world == null || entityId.Equals(EntityId.None))
                return false;

            EnsureArchetypesBound(world);
            if (!world.TryGetEntityByUnityId(entityId, out SceneEntity entity))
                return false;

            float4x4 newLtw = ToFloat4x4(objectToWorldMatrix);
            SceneWorldTransform oldWt = world.GetComponent<SceneWorldTransform>(entity);
            if (SceneTransformFastPath.AreMatricesBitEqual(in oldWt.LocalToWorld, in newLtw))
                return false;

            float4x4 newWto = ToFloat4x4(worldToObjectMatrix);
            ScenePreviousWorldTransform prevWt = world.GetComponent<ScenePreviousWorldTransform>(entity);
            bool firstMoveThisFrame = prevWt.LastMovedFrame != m_CurrentIngestionFrameNumber;
            if (firstMoveThisFrame)
                prevWt.PrevLocalToWorld = oldWt.LocalToWorld;
            prevWt.LastMovedFrame = m_CurrentIngestionFrameNumber;
            prevWt.StationaryFrames = 0u;

            SceneLocalBounds localBounds = world.GetComponent<SceneLocalBounds>(entity);
            SceneWorldBounds oldWorldBounds = world.GetComponent<SceneWorldBounds>(entity);
            SceneTransformFastPath.TransformConservativeBounds(
                in localBounds,
                in newLtw,
                out float3 worldMin,
                out float3 worldMax);

            if (firstMoveThisFrame)
            {
                var prevBounds = new ScenePreviousWorldBounds
                {
                    Min = oldWorldBounds.Min,
                    Padding0 = 0.0f,
                    Max = oldWorldBounds.Max,
                    BoundsFlags = oldWorldBounds.BoundsFlags,
                };
                world.SetComponent(entity, in prevBounds);
            }

            var newWt = new SceneWorldTransform { LocalToWorld = newLtw };
            var newInv = new SceneMeshletInverseTransform { WorldToObject = newWto };
            var newBounds = new SceneWorldBounds
            {
                Min = worldMin,
                Padding0 = 0.0f,
                Max = worldMax,
                BoundsFlags = localBounds.BoundsFlags,
            };

            world.SetComponent(entity, in newWt);
            world.SetComponent(entity, in prevWt);
            world.SetComponent(entity, in newInv);
            world.SetComponent(
                entity,
                in newBounds,
                SceneEntityChangeFlags.TransformChanged | SceneEntityChangeFlags.BoundsChanged,
                SceneDomainMask.MeshletPrimitive);

            TrackRecentlyMoved(entity);
            return true;
        }

        internal bool RemovePrimitive(SceneWorld world, EntityId entityId)
        {
            if (m_IsDisposed || world == null || entityId.Equals(EntityId.None))
                return false;

            RemoveAssetBindingsForPrimitive(entityId);
            return world.DestroyEntityByUnityId(entityId, SceneDomainMask.MeshletPrimitive);
        }

        internal void SetPrimitiveSlotBinding(SceneWorld world, EntityId entityId, VividPrimitiveHandle handle)
        {
            if (m_IsDisposed || world == null || entityId.Equals(EntityId.None))
                return;

            if (!world.TryGetEntityByUnityId(entityId, out SceneEntity entity))
                return;

            var binding = ScenePrimitiveSlotBinding.FromHandle(handle);
            world.SetComponent(entity, in binding);
        }

        /// <summary>
        /// Clears only MeshletPrimitive entities from SceneWorld (leaving Light and other domains untouched).
        /// Used by VividMeshletRendererDatabase.Clear().
        /// </summary>
        internal void ClearAllMeshletEntities(SceneWorld world)
        {
            if (m_IsDisposed || world == null)
                return;

            EnsureArchetypesBound(world);
            m_ClearScratch.Clear();
            CollectAllEntitiesInArchetype(world, m_ActiveStaticArchetype, m_ClearScratch);
            CollectAllEntitiesInArchetype(world, m_ActiveDynamicArchetype, m_ClearScratch);
            CollectAllEntitiesInArchetype(world, m_ActiveDeformableArchetype, m_ClearScratch);

            bool openedScope = false;
            if (!world.IsInIngestionScope)
            {
                world.BeginAdditiveIngestionScope();
                openedScope = true;
            }

            try
            {
                for (int i = 0; i < m_ClearScratch.Count; i++)
                    world.DestroyEntity(m_ClearScratch[i], SceneDomainMask.MeshletPrimitive);
            }
            finally
            {
                if (openedScope)
                    world.EndIngestionScope();
            }

            m_ClearScratch.Clear();
            ClearAllAssetBindings();
            if (m_RecentlyMovedEntities.IsCreated)
                m_RecentlyMovedEntities.Clear();
            if (m_RecentlyMovedSet.IsCreated)
                m_RecentlyMovedSet.Clear();
        }

        /// <summary>
        /// Pure Burst Meshlet Transform Fast Path directly consuming ObjectDispatcher TransformDispatchData.
        /// Updates SceneWorldTransform, ScenePreviousWorldTransform, SceneMeshletInverseTransform (math.inverse),
        /// SceneWorldBounds (with WPO padding), ScenePreviousWorldBounds, and SceneFrameChangeJournal with 0 B GC.
        /// </summary>
        internal int ApplyMeshletTransformsDirect(
            SceneWorld world,
            NativeArray<EntityId> transformedIds,
            NativeArray<Matrix4x4> localToWorldMatrices,
            uint currentFrameNumber,
            bool syncDatabaseMirror = true)
        {
            if (m_IsDisposed || world == null || !transformedIds.IsCreated || !localToWorldMatrices.IsCreated)
                return 0;

            int count = math.min(transformedIds.Length, localToWorldMatrices.Length);
            if (count <= 0)
                return 0;

            EnsureArchetypesBound(world);

            using (s_TransformFastPathMarker.Auto())
            {
                if (!world.IsInIngestionScope)
                    world.CompleteAllTrackedJobs();

                uint writeVersion = world.ReserveWriteVersion();
                SceneFrameChangeJournal journal = world.ChangeJournal;
                int countBefore = journal.Count;
                NativeList<SceneEntityChange>.ParallelWriter journalWriter =
                    journal.ReserveParallelAppendWriter(count);

                if (count <= ParallelTransformBatchThreshold)
                {
                    var serialJob = new ApplyMeshletTransformsSerialJob
                    {
                        TransformedIds = transformedIds,
                        LocalToWorldMatrices = localToWorldMatrices,
                        Count = count,
                        UnityIdToEntity = world.UnityIdToEntityReadOnly,
                        EntityLocations = world.EntityLocationsReadOnly,
                        ArchetypeHeaders = world.ArchetypeNativeHeadersReadOnly,
                        JournalWriter = journalWriter,
                        StaticArchetypeId = m_StaticArchetypeId,
                        StaticInvCol = m_StaticInvCol,
                        DynamicArchetypeId = m_DynamicArchetypeId,
                        DynamicInvCol = m_DynamicInvCol,
                        DeformableArchetypeId = m_DeformableArchetypeId,
                        DeformableInvCol = m_DeformableInvCol,
                        CurrentFrameNumber = currentFrameNumber,
                        WriteVersion = writeVersion,
                    };
                    serialJob.Run();
                }
                else
                {
                    var parallelJob = new ApplyMeshletTransformsParallelJob
                    {
                        TransformedIds = transformedIds,
                        LocalToWorldMatrices = localToWorldMatrices,
                        UnityIdToEntity = world.UnityIdToEntityReadOnly,
                        EntityLocations = world.EntityLocationsReadOnly,
                        ArchetypeHeaders = world.ArchetypeNativeHeadersReadOnly,
                        JournalWriter = journalWriter,
                        StaticArchetypeId = m_StaticArchetypeId,
                        StaticInvCol = m_StaticInvCol,
                        DynamicArchetypeId = m_DynamicArchetypeId,
                        DynamicInvCol = m_DynamicInvCol,
                        DeformableArchetypeId = m_DeformableArchetypeId,
                        DeformableInvCol = m_DeformableInvCol,
                        CurrentFrameNumber = currentFrameNumber,
                        WriteVersion = writeVersion,
                    };
                    parallelJob.Schedule(count, 32).Complete();
                }

                int appendedCount = journal.Count - countBefore;
                if (appendedCount > 0)
                {
                    NativeArray<SceneEntityChange> rawChanges = journal.Changes;
                    bool anyDbUpdated = false;
                    for (int i = countBefore; i < countBefore + appendedCount; i++)
                    {
                        SceneEntityChange change = rawChanges[i];
                        TrackRecentlyMoved(change.Entity);

                        if (syncDatabaseMirror && m_Database != null)
                        {
                            SceneWorldTransform wt = world.GetComponent<SceneWorldTransform>(change.Entity);
                            SceneMeshletInverseTransform invWt = world.GetComponent<SceneMeshletInverseTransform>(change.Entity);
                            SceneWorldBounds wb = world.GetComponent<SceneWorldBounds>(change.Entity);
                            if (m_Database.ApplyBurstTransformSnapshotFromEcs(
                                change.UnityEntityId,
                                in wt.LocalToWorld,
                                in invWt.WorldToObject,
                                in wb.Min,
                                in wb.Max))
                            {
                                anyDbUpdated = true;
                            }
                        }
                    }

                    if (anyDbUpdated)
                        m_Database.MarkInstancesChangedFromEcs();
                }

                journal.CommitParallelAppends(countBefore);
                return appendedCount;
            }
        }

        internal void AdvanceRecentlyMovedStationaryFrames(SceneWorld world, uint currentFrameNumber)
        {
            if (m_IsDisposed || world == null || !m_RecentlyMovedEntities.IsCreated || m_RecentlyMovedEntities.Length == 0)
                return;

            using (s_AdvanceStationaryMarker.Auto())
            {
                for (int i = m_RecentlyMovedEntities.Length - 1; i >= 0; i--)
                {
                    SceneEntity entity = m_RecentlyMovedEntities[i];
                    if (!world.Exists(entity)
                        || !world.TryGetComponent(entity, out ScenePreviousWorldTransform prev))
                    {
                        RemoveRecentlyMovedAtSwapBack(i, entity);
                        continue;
                    }

                    if (prev.LastMovedFrame == currentFrameNumber)
                        continue;

                    if (prev.StationaryFrames < uint.MaxValue)
                        prev.StationaryFrames++;

                    if (prev.StationaryFrames == 1u)
                    {
                        if (world.TryGetComponent(entity, out SceneWorldTransform wt))
                            prev.PrevLocalToWorld = wt.LocalToWorld;
                        if (world.TryGetComponent(entity, out SceneWorldBounds wb))
                        {
                            var prevWb = new ScenePreviousWorldBounds
                            {
                                Min = wb.Min,
                                Padding0 = 0.0f,
                                Max = wb.Max,
                                BoundsFlags = wb.BoundsFlags,
                            };
                            world.SetComponent(entity, in prevWb);
                        }
                    }

                    world.SetComponent(entity, in prev);

                    if (prev.StationaryFrames > StationarySettleTrackingLimit)
                        RemoveRecentlyMovedAtSwapBack(i, entity);
                }
            }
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

            if (m_AssetBusSubscribed)
            {
                AssetRevisionBus.Unsubscribe(VividTrackedAssetKind.Mesh, this);
                AssetRevisionBus.Unsubscribe(VividTrackedAssetKind.Material, this);
                m_AssetBusSubscribed = false;
            }

            ClearAllAssetBindings();
            m_AffectedPrimitivesScratch.Clear();
            m_AffectedPrimitivesDedup.Clear();
            m_SceneUnloadScratch.Clear();
            m_ClearScratch.Clear();

            if (m_RecentlyMovedEntities.IsCreated)
            {
                m_RecentlyMovedEntities.Dispose();
                m_RecentlyMovedEntities = default;
            }

            if (m_RecentlyMovedSet.IsCreated)
            {
                m_RecentlyMovedSet.Dispose();
                m_RecentlyMovedSet = default;
            }

            m_World = null;
        }

        private void EnsureArchetypesBound(SceneWorld world)
        {
            if (m_ActiveStaticArchetype.IsValid && m_ActiveStaticArchetype.WorldId == world.WorldId)
                return;

            InitializeArchetypes(world);
        }

        private void InitializeArchetypes(SceneWorld world)
        {
            Span<SceneComponentType> staticTypes = stackalloc SceneComponentType[11];
            staticTypes[0] = SceneComponentType.Of<SceneObjectMeta>();
            staticTypes[1] = SceneComponentType.Of<SceneWorldTransform>();
            staticTypes[2] = SceneComponentType.Of<ScenePreviousWorldTransform>();
            staticTypes[3] = SceneComponentType.Of<SceneMeshletInverseTransform>();
            staticTypes[4] = SceneComponentType.Of<SceneLocalBounds>();
            staticTypes[5] = SceneComponentType.Of<SceneWorldBounds>();
            staticTypes[6] = SceneComponentType.Of<ScenePreviousWorldBounds>();
            staticTypes[7] = SceneComponentType.Of<SceneMeshletRenderHeader>();
            staticTypes[8] = SceneComponentType.Of<ScenePrimitiveSlotBinding>();
            staticTypes[9] = SceneComponentType.Of<SceneActiveTag>();
            staticTypes[10] = SceneComponentType.Of<SceneStaticTag>();
            m_ActiveStaticArchetype = world.GetOrCreateArchetype(staticTypes, SceneChunkAllocationPolicy.Adaptive);

            Span<SceneComponentType> dynamicTypes = stackalloc SceneComponentType[11];
            for (int i = 0; i < 10; i++)
                dynamicTypes[i] = staticTypes[i];
            dynamicTypes[10] = SceneComponentType.Of<SceneDynamicTag>();
            m_ActiveDynamicArchetype = world.GetOrCreateArchetype(dynamicTypes, SceneChunkAllocationPolicy.Adaptive);

            Span<SceneComponentType> deformableTypes = stackalloc SceneComponentType[12];
            for (int i = 0; i < 11; i++)
                deformableTypes[i] = dynamicTypes[i];
            deformableTypes[11] = SceneComponentType.Of<SceneDeformableTag>();
            m_ActiveDeformableArchetype = world.GetOrCreateArchetype(deformableTypes, SceneChunkAllocationPolicy.Adaptive);

            m_StaticArchetypeId = m_ActiveStaticArchetype.Id;
            m_StaticInvCol = world.GetArchetypeColumnIndex<SceneMeshletInverseTransform>(m_ActiveStaticArchetype);
            m_DynamicArchetypeId = m_ActiveDynamicArchetype.Id;
            m_DynamicInvCol = world.GetArchetypeColumnIndex<SceneMeshletInverseTransform>(m_ActiveDynamicArchetype);
            m_DeformableArchetypeId = m_ActiveDeformableArchetype.Id;
            m_DeformableInvCol = world.GetArchetypeColumnIndex<SceneMeshletInverseTransform>(m_ActiveDeformableArchetype);
        }

        private void ApplyMeshletObjectChanges(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (m_IsDisposed || m_World == null)
                return;

            if (m_Database != null)
            {
                m_Database.ApplyObjectChangesFromEcs(changedIds, destroyedIds);
                return;
            }

            // Standalone module without a backing VividMeshletRendererDatabase:
            for (int i = 0; i < destroyedIds.Length; i++)
                RemovePrimitive(m_World, destroyedIds[i]);
        }

        private void ApplyMeshletTransformChanges(
            NativeArray<EntityId> transformedIds,
            NativeArray<Matrix4x4> localToWorldMatrices)
        {
            if (m_IsDisposed || m_World == null || transformedIds.Length == 0)
                return;

            if (localToWorldMatrices.IsCreated && localToWorldMatrices.Length == transformedIds.Length)
            {
                ApplyMeshletTransformsDirect(
                    m_World,
                    transformedIds,
                    localToWorldMatrices,
                    m_CurrentIngestionFrameNumber,
                    syncDatabaseMirror: true);
                return;
            }

            // Fallback when caller provides only EntityIds without GlobalTRS matrices.
            m_Database?.ApplyTransformIdsFallbackFromEcs(transformedIds);
        }

        private void ProcessAssetIdList(
            VividTrackedAssetKind kind,
            Dictionary<EntityId, List<EntityId>> reverseMap,
            NativeArray<EntityId> assetIds,
            bool isDestroyed)
        {
            if (!assetIds.IsCreated || assetIds.Length == 0)
                return;

            m_AffectedPrimitivesScratch.Clear();
            m_AffectedPrimitivesDedup.Clear();

            for (int i = 0; i < assetIds.Length; i++)
            {
                EntityId assetId = assetIds[i];
                if (assetId.Equals(EntityId.None) || !reverseMap.TryGetValue(assetId, out List<EntityId> primitives))
                    continue;

                for (int p = 0; p < primitives.Count; p++)
                {
                    EntityId primitiveId = primitives[p];
                    if (m_AffectedPrimitivesDedup.Add(primitiveId))
                        m_AffectedPrimitivesScratch.Add(primitiveId);
                }
            }

            if (m_AffectedPrimitivesScratch.Count == 0)
                return;

            bool openedScope = false;
            if (!m_World.IsInIngestionScope)
            {
                m_World.BeginAdditiveIngestionScope();
                openedScope = true;
            }

            try
            {
                for (int i = 0; i < m_AffectedPrimitivesScratch.Count; i++)
                {
                    EntityId primitiveId = m_AffectedPrimitivesScratch[i];
                    bool updatedByDatabase = m_Database != null
                        && m_Database.RefreshPrimitiveAfterAssetChange(primitiveId, kind, isDestroyed);

                    if (!updatedByDatabase && m_World.TryGetEntityByUnityId(primitiveId, out SceneEntity entity))
                    {
                        SceneMeshletRenderHeader header = m_World.GetComponent<SceneMeshletRenderHeader>(entity);
                        header.AssetDependencyRevision = SceneVersionUtility.Next(header.AssetDependencyRevision);
                        m_World.SetComponent(
                            entity,
                            in header,
                            SceneEntityChangeFlags.ResourcesChanged,
                            SceneDomainMask.MeshletPrimitive);
                    }
                }
            }
            finally
            {
                if (openedScope)
                    m_World.EndIngestionScope();
            }

            m_AffectedPrimitivesScratch.Clear();
            m_AffectedPrimitivesDedup.Clear();
        }

        private void UpdateAssetBindingsForPrimitive(
            EntityId primitiveId,
            EntityId sourceMeshId,
            in VividMeshletRendererResources trackedResources)
        {
            RemoveAssetBindingsForPrimitive(primitiveId);

            Material[] materials = trackedResources.SharedMaterials;
            bool hasMaterials = materials != null && materials.Length > 0;
            if (sourceMeshId.Equals(EntityId.None) && !hasMaterials)
                return;

            PrimitiveAssetBindings bindings = m_BindingPool.Count > 0
                ? m_BindingPool.Pop()
                : new PrimitiveAssetBindings();
            bindings.MeshId = sourceMeshId;
            bindings.MaterialIds.Clear();

            if (!sourceMeshId.Equals(EntityId.None))
                AddReverseEdge(m_MeshToPrimitives, sourceMeshId, primitiveId);

            if (hasMaterials)
            {
                for (int i = 0; i < materials.Length; i++)
                {
                    Material mat = materials[i];
                    if (mat == null)
                        continue;

                    EntityId matId = mat.GetEntityId();
                    if (matId.Equals(EntityId.None) || bindings.MaterialIds.Contains(matId))
                        continue;

                    bindings.MaterialIds.Add(matId);
                    AddReverseEdge(m_MaterialToPrimitives, matId, primitiveId);
                }
            }

            m_PrimitiveAssetBindings[primitiveId] = bindings;
        }

        private void RemoveAssetBindingsForPrimitive(EntityId primitiveId)
        {
            if (!m_PrimitiveAssetBindings.Remove(primitiveId, out PrimitiveAssetBindings bindings))
                return;

            if (!bindings.MeshId.Equals(EntityId.None))
                RemoveReverseEdge(m_MeshToPrimitives, bindings.MeshId, primitiveId);

            for (int i = 0; i < bindings.MaterialIds.Count; i++)
                RemoveReverseEdge(m_MaterialToPrimitives, bindings.MaterialIds[i], primitiveId);

            bindings.MeshId = EntityId.None;
            bindings.MaterialIds.Clear();
            m_BindingPool.Push(bindings);
        }

        private void ClearAllAssetBindings()
        {
            foreach (KeyValuePair<EntityId, List<EntityId>> kvp in m_MeshToPrimitives)
            {
                kvp.Value.Clear();
                m_IdListPool.Push(kvp.Value);
            }
            m_MeshToPrimitives.Clear();

            foreach (KeyValuePair<EntityId, List<EntityId>> kvp in m_MaterialToPrimitives)
            {
                kvp.Value.Clear();
                m_IdListPool.Push(kvp.Value);
            }
            m_MaterialToPrimitives.Clear();

            foreach (KeyValuePair<EntityId, PrimitiveAssetBindings> kvp in m_PrimitiveAssetBindings)
            {
                kvp.Value.MeshId = EntityId.None;
                kvp.Value.MaterialIds.Clear();
                m_BindingPool.Push(kvp.Value);
            }
            m_PrimitiveAssetBindings.Clear();
        }

        private void AddReverseEdge(
            Dictionary<EntityId, List<EntityId>> reverseMap,
            EntityId assetId,
            EntityId primitiveId)
        {
            if (!reverseMap.TryGetValue(assetId, out List<EntityId> list))
            {
                list = m_IdListPool.Count > 0 ? m_IdListPool.Pop() : new List<EntityId>(4);
                reverseMap.Add(assetId, list);
            }

            if (!list.Contains(primitiveId))
                list.Add(primitiveId);
        }

        private void RemoveReverseEdge(
            Dictionary<EntityId, List<EntityId>> reverseMap,
            EntityId assetId,
            EntityId primitiveId)
        {
            if (!reverseMap.TryGetValue(assetId, out List<EntityId> list))
                return;

            int idx = list.IndexOf(primitiveId);
            if (idx >= 0)
            {
                int last = list.Count - 1;
                if (idx != last)
                    list[idx] = list[last];
                list.RemoveAt(last);
            }

            if (list.Count == 0)
            {
                reverseMap.Remove(assetId);
                m_IdListPool.Push(list);
            }
        }

        private void TrackRecentlyMoved(SceneEntity entity)
        {
            if (!entity.IsValid || !m_RecentlyMovedSet.IsCreated)
                return;

            if (m_RecentlyMovedSet.Add(entity))
                m_RecentlyMovedEntities.Add(entity);
        }

        private void RemoveRecentlyMovedAtSwapBack(int index, SceneEntity entity)
        {
            m_RecentlyMovedSet.Remove(entity);
            int last = m_RecentlyMovedEntities.Length - 1;
            if (index != last)
                m_RecentlyMovedEntities[index] = m_RecentlyMovedEntities[last];
            m_RecentlyMovedEntities.RemoveAt(last);
        }

        private static void CollectEntitiesInSceneForArchetype(
            SceneWorld world,
            SceneArchetype archetype,
            int sceneHandle,
            List<EntityId> destination)
        {
            if (!archetype.IsValid || archetype.WorldId != world.WorldId)
                return;

            SceneArchetypeStorage storage = world.GetStorage(archetype);
            int metaTypeIndex = SceneComponentType.Of<SceneObjectMeta>().TypeIndex;
            for (int c = 0; c < storage.Chunks.Count; c++)
            {
                SceneChunkStorage chunk = storage.Chunks[c];
                int count = chunk.Count;
                for (int row = 0; row < count; row++)
                {
                    SceneObjectMeta meta = chunk.Get<SceneObjectMeta>(row, metaTypeIndex);
                    if (meta.SceneHandle == sceneHandle && !meta.UnityEntityId.Equals(EntityId.None))
                        destination.Add(meta.UnityEntityId);
                }
            }
        }

        private static void CollectAllEntitiesInArchetype(
            SceneWorld world,
            SceneArchetype archetype,
            List<SceneEntity> destination)
        {
            if (!archetype.IsValid || archetype.WorldId != world.WorldId)
                return;

            SceneArchetypeStorage storage = world.GetStorage(archetype);
            for (int c = 0; c < storage.Chunks.Count; c++)
            {
                SceneChunkStorage chunk = storage.Chunks[c];
                int count = chunk.Count;
                for (int row = 0; row < count; row++)
                    destination.Add(chunk.GetEntity(row));
            }
        }

        private static int ResolveSceneHandle(in VividMeshletRendererResources resources, out bool isPreviewScene)
        {
            Scene scene = default;
            if (resources.MeshletRenderer != null)
                scene = resources.MeshletRenderer.gameObject.scene;
            else if (resources.Terrain != null)
                scene = resources.Terrain.gameObject.scene;

            isPreviewScene = VividSceneEcsManager.IsScenePreview(scene);
            return VividSceneEcsManager.GetSceneHandleKey(scene);
        }

        private static VividPrimitiveHandle ResolvePrimitiveHandle(in VividMeshletRendererResources resources)
        {
            if (resources.MeshletRenderer != null)
                return resources.MeshletRenderer.primitiveHandle;
            if (resources.Terrain != null)
                return resources.Terrain.primitiveHandle;
            return VividPrimitiveHandle.Invalid;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static float4x4 ToFloat4x4(in Matrix4x4 m)
        {
            return new float4x4(
                new float4(m.m00, m.m10, m.m20, m.m30),
                new float4(m.m01, m.m11, m.m21, m.m31),
                new float4(m.m02, m.m12, m.m22, m.m32),
                new float4(m.m03, m.m13, m.m23, m.m33));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static Matrix4x4 ToMatrix4x4(in float4x4 m)
        {
            return new Matrix4x4(
                new Vector4(m.c0.x, m.c0.y, m.c0.z, m.c0.w),
                new Vector4(m.c1.x, m.c1.y, m.c1.z, m.c1.w),
                new Vector4(m.c2.x, m.c2.y, m.c2.z, m.c2.w),
                new Vector4(m.c3.x, m.c3.y, m.c3.z, m.c3.w));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ProcessSingleMeshletTransform(
            EntityId unityId,
            in float4x4 newLtw,
            in NativeHashMap<EntityId, SceneEntity>.ReadOnly unityIdToEntity,
            in NativeArray<SceneEntityLocation>.ReadOnly entityLocations,
            in NativeArray<SceneArchetypeNativeHeader>.ReadOnly archetypeHeaders,
            ref NativeList<SceneEntityChange>.ParallelWriter journalWriter,
            int staticArchetypeId,
            int staticInvCol,
            int dynamicArchetypeId,
            int dynamicInvCol,
            int deformableArchetypeId,
            int deformableInvCol,
            uint currentFrameNumber,
            uint writeVersion)
        {
            if (unityId == EntityId.None || !unityIdToEntity.TryGetValue(unityId, out SceneEntity entity))
                return;

            if ((uint)entity.Index >= (uint)entityLocations.Length)
                return;

            SceneEntityLocation loc = entityLocations[entity.Index];
            if (loc.Alive == 0 || loc.Version != entity.Version)
                return;

            int invCol;
            if (loc.ArchetypeId == staticArchetypeId)
                invCol = staticInvCol;
            else if (loc.ArchetypeId == dynamicArchetypeId)
                invCol = dynamicInvCol;
            else if (loc.ArchetypeId == deformableArchetypeId)
                invCol = deformableInvCol;
            else
                return;

            if ((uint)loc.ArchetypeId >= (uint)archetypeHeaders.Length)
                return;

            SceneArchetypeNativeHeader header = archetypeHeaders[loc.ArchetypeId];
            if (header.WorldTransformColumnIndex < 0 || (uint)loc.ChunkIndex >= (uint)header.ChunkCount)
                return;

            SceneChunk chunk = header.Chunks[loc.ChunkIndex];
            if ((uint)loc.Row >= (uint)chunk.Count)
                return;

            byte* buffer = chunk.GetBufferUnsafePtr();
            SceneChunkColumnDescriptor* columns = chunk.GetColumnsUnsafePtr();
            uint* versions = chunk.GetVersionsUnsafePtr();

            int wtCol = header.WorldTransformColumnIndex;
            SceneWorldTransform* wtPtr = (SceneWorldTransform*)(buffer + columns[wtCol].Offset) + loc.Row;
            float4x4 oldLtw = (*wtPtr).LocalToWorld;

            if (SceneTransformFastPath.AreMatricesBitEqual(in oldLtw, in newLtw))
                return;

            // Whole-struct pointer stores avoid Unity 7 Burst BC0102 on SIMD member stores.
            *wtPtr = new SceneWorldTransform { LocalToWorld = newLtw };
            versions[wtCol] = writeVersion;

            bool firstMoveThisFrame = true;
            int prevWtCol = header.PrevWorldTransformColumnIndex;
            if (prevWtCol >= 0)
            {
                ScenePreviousWorldTransform* prevPtr =
                    (ScenePreviousWorldTransform*)(buffer + columns[prevWtCol].Offset) + loc.Row;
                ScenePreviousWorldTransform prevValue = *prevPtr;
                firstMoveThisFrame = prevValue.LastMovedFrame != currentFrameNumber;
                if (firstMoveThisFrame)
                    prevValue.PrevLocalToWorld = oldLtw;
                prevValue.LastMovedFrame = currentFrameNumber;
                prevValue.StationaryFrames = 0u;
                *prevPtr = prevValue;
                versions[prevWtCol] = writeVersion;
            }

            if (invCol >= 0)
            {
                SceneMeshletInverseTransform* invPtr =
                    (SceneMeshletInverseTransform*)(buffer + columns[invCol].Offset) + loc.Row;
                float4x4 newWto = math.inverse(newLtw);
                *invPtr = new SceneMeshletInverseTransform { WorldToObject = newWto };
                versions[invCol] = writeVersion;
            }

            SceneEntityChangeFlags changeFlags = SceneEntityChangeFlags.TransformChanged;
            int localBoundsCol = header.LocalBoundsColumnIndex;
            int worldBoundsCol = header.WorldBoundsColumnIndex;
            if (localBoundsCol >= 0 && worldBoundsCol >= 0)
            {
                SceneLocalBounds localBounds =
                    *((SceneLocalBounds*)(buffer + columns[localBoundsCol].Offset) + loc.Row);
                SceneWorldBounds* worldBoundsPtr =
                    (SceneWorldBounds*)(buffer + columns[worldBoundsCol].Offset) + loc.Row;
                SceneWorldBounds oldWorldBounds = *worldBoundsPtr;

                int prevBoundsCol = header.PrevWorldBoundsColumnIndex;
                if (prevBoundsCol >= 0 && firstMoveThisFrame)
                {
                    ScenePreviousWorldBounds* prevBoundsPtr =
                        (ScenePreviousWorldBounds*)(buffer + columns[prevBoundsCol].Offset) + loc.Row;
                    *prevBoundsPtr = new ScenePreviousWorldBounds
                    {
                        Min = oldWorldBounds.Min,
                        Padding0 = 0.0f,
                        Max = oldWorldBounds.Max,
                        BoundsFlags = oldWorldBounds.BoundsFlags,
                    };
                    versions[prevBoundsCol] = writeVersion;
                }

                SceneTransformFastPath.TransformConservativeBounds(
                    in localBounds,
                    in newLtw,
                    out float3 worldMin,
                    out float3 worldMax);
                *worldBoundsPtr = new SceneWorldBounds
                {
                    Min = worldMin,
                    Padding0 = 0.0f,
                    Max = worldMax,
                    BoundsFlags = localBounds.BoundsFlags,
                };
                versions[worldBoundsCol] = writeVersion;
                changeFlags |= SceneEntityChangeFlags.BoundsChanged;
            }

            journalWriter.AddNoResize(
                new SceneEntityChange(entity, unityId, changeFlags, SceneDomainMask.MeshletPrimitive));
        }

        [BurstCompile]
        private struct ApplyMeshletTransformsSerialJob : IJob
        {
            [ReadOnly] public NativeArray<EntityId> TransformedIds;
            [ReadOnly] public NativeArray<Matrix4x4> LocalToWorldMatrices;
            public int Count;

            [ReadOnly] public NativeHashMap<EntityId, SceneEntity>.ReadOnly UnityIdToEntity;
            [ReadOnly] public NativeArray<SceneEntityLocation>.ReadOnly EntityLocations;
            [ReadOnly] public NativeArray<SceneArchetypeNativeHeader>.ReadOnly ArchetypeHeaders;

            public NativeList<SceneEntityChange>.ParallelWriter JournalWriter;
            public int StaticArchetypeId;
            public int StaticInvCol;
            public int DynamicArchetypeId;
            public int DynamicInvCol;
            public int DeformableArchetypeId;
            public int DeformableInvCol;
            public uint CurrentFrameNumber;
            public uint WriteVersion;

            public void Execute()
            {
                for (int i = 0; i < Count; i++)
                {
                    float4x4 ltw = LocalToWorldMatrices[i];
                    ProcessSingleMeshletTransform(
                        TransformedIds[i],
                        in ltw,
                        in UnityIdToEntity,
                        in EntityLocations,
                        in ArchetypeHeaders,
                        ref JournalWriter,
                        StaticArchetypeId,
                        StaticInvCol,
                        DynamicArchetypeId,
                        DynamicInvCol,
                        DeformableArchetypeId,
                        DeformableInvCol,
                        CurrentFrameNumber,
                        WriteVersion);
                }
            }
        }

        [BurstCompile]
        private struct ApplyMeshletTransformsParallelJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<EntityId> TransformedIds;
            [ReadOnly] public NativeArray<Matrix4x4> LocalToWorldMatrices;

            [ReadOnly] public NativeHashMap<EntityId, SceneEntity>.ReadOnly UnityIdToEntity;
            [ReadOnly] public NativeArray<SceneEntityLocation>.ReadOnly EntityLocations;
            [ReadOnly] public NativeArray<SceneArchetypeNativeHeader>.ReadOnly ArchetypeHeaders;

            public NativeList<SceneEntityChange>.ParallelWriter JournalWriter;
            public int StaticArchetypeId;
            public int StaticInvCol;
            public int DynamicArchetypeId;
            public int DynamicInvCol;
            public int DeformableArchetypeId;
            public int DeformableInvCol;
            public uint CurrentFrameNumber;
            public uint WriteVersion;

            public void Execute(int index)
            {
                float4x4 ltw = LocalToWorldMatrices[index];
                ProcessSingleMeshletTransform(
                    TransformedIds[index],
                    in ltw,
                    in UnityIdToEntity,
                    in EntityLocations,
                    in ArchetypeHeaders,
                    ref JournalWriter,
                    StaticArchetypeId,
                    StaticInvCol,
                    DynamicArchetypeId,
                    DynamicInvCol,
                    DeformableArchetypeId,
                    DeformableInvCol,
                    CurrentFrameNumber,
                    WriteVersion);
            }
        }
    }
}
