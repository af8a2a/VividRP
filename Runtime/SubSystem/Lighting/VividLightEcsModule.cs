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
using VividRP.Runtime.SceneECS;
using Object = UnityEngine.Object;

namespace VividRP.Runtime.Lighting
{
    /// <summary>
    /// Lighting domain ingestion module for SceneWorld.
    /// - Tracks UnityEngine.Light and VividAdditionalLightData via EntityId-only ObjectDispatcher
    ///   channels (noScriptingArray: true), resolving managed Objects strictly on changed IDs.
    /// - Drives Light transform updates through a Burst Transform Fast Path that updates
    ///   SceneWorldTransform and pre-packed local/directional light value components in-place with
    ///   bit-equal short-circuiting and 0 B GC, appending TransformChanged entries to SceneFrameChangeJournal.
    /// - Flushes explicit C# dirty notifications from VividAdditionalLightData into SceneWorld.
    /// </summary>
    internal unsafe sealed class VividLightEcsModule : ISceneEcsDomainModule
    {
        internal const int ParallelTransformBatchThreshold = SceneTransformFastPath.ParallelBatchThreshold;

        private static readonly ProfilerMarker s_BootstrapMarker =
            new("VividRP.LightECS.Bootstrap");
        private static readonly ProfilerMarker s_LightObjectChangesMarker =
            new("VividRP.LightECS.LightObjectChanges");
        private static readonly ProfilerMarker s_AdditionalDataChangesMarker =
            new("VividRP.LightECS.AdditionalDataChanges");
        private static readonly ProfilerMarker s_TransformFastPathMarker =
            new("VividRP.LightECS.BurstTransformFastPath");
        private static readonly ProfilerMarker s_FlushDirtyAdditionalMarker =
            new("VividRP.LightECS.FlushDirtyAdditionalData");

        private sealed class LightEntityIdTracker : EntityIdObjectTracker<Light>
        {
            private readonly VividLightEcsModule m_Owner;

            public LightEntityIdTracker(VividLightEcsModule owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects)
            {
                m_Owner = owner;
            }

            public override bool DiscardInitialSeedOnFirstActivation => true;

            protected override void ProcessIds(
                NativeArray<EntityId> changedId,
                NativeArray<EntityId> destroyedId)
            {
                m_Owner.ApplyLightObjectChanges(changedId, destroyedId);
            }
        }

        private sealed class LightTransformTracker : TransformTracker<Light>
        {
            private readonly VividLightEcsModule m_Owner;

            public LightTransformTracker(VividLightEcsModule owner)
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

        private sealed class AdditionalLightDataEntityIdTracker : EntityIdObjectTracker<VividAdditionalLightData>
        {
            private readonly VividLightEcsModule m_Owner;

            public AdditionalLightDataEntityIdTracker(VividLightEcsModule owner)
                : base(ObjectDispatcherService.TypeTrackingFlags.SceneObjects)
            {
                m_Owner = owner;
            }

            public override bool DiscardInitialSeedOnFirstActivation => true;

            protected override void ProcessIds(
                NativeArray<EntityId> changedId,
                NativeArray<EntityId> destroyedId)
            {
                m_Owner.ApplyAdditionalDataObjectChanges(changedId, destroyedId);
            }
        }

        private readonly LightEntityIdTracker m_LightObjectTracker;
        private readonly LightTransformTracker m_LightTransformTracker;
        private readonly AdditionalLightDataEntityIdTracker m_AdditionalObjectTracker;

        // Maps VividAdditionalLightData EntityId <-> host Light EntityId so removing
        // VividAdditionalLightData from an otherwise live Light restores default parameters.
        private readonly Dictionary<EntityId, EntityId> m_AdditionalIdToLightId = new(64);
        private readonly Dictionary<EntityId, EntityId> m_LightIdToAdditionalId = new(64);
        private readonly List<EntityId> m_SceneUnloadAdditionalScratch = new(32);

        private List<VividAdditionalLightData> m_PendingDirtyAdditionalData = new(32);
        private List<VividAdditionalLightData> m_PendingDirtyAdditionalDataScratch = new(32);

        private SceneWorld m_World;
        private SceneArchetype m_ActiveLocalArchetype = SceneArchetype.Invalid;
        private SceneArchetype m_ActiveDirectionalArchetype = SceneArchetype.Invalid;
        private SceneArchetype m_InactiveLightArchetype = SceneArchetype.Invalid;

        // Cached Burst column indices resolved once on Register().
        private int m_ActiveLocalArchetypeId = -1;
        private int m_ActiveLocalCullCol = -1;
        private int m_ActiveLocalShadingCol = -1;
        private int m_ActiveLocalCullRecordCol = -1;

        private int m_ActiveDirectionalArchetypeId = -1;
        private int m_ActiveDirectionalCol = -1;

        private uint m_CurrentIngestionFrameNumber;
        private bool m_TrackersRegistered;
        private bool m_IsDisposed;

        public VividLightEcsModule()
        {
            m_LightObjectTracker = new LightEntityIdTracker(this);
            m_LightTransformTracker = new LightTransformTracker(this);
            m_AdditionalObjectTracker = new AdditionalLightDataEntityIdTracker(this);
        }

        public SceneDomainMask DomainMask => SceneDomainMask.Light;

        internal SceneArchetype ActiveLocalArchetype => m_ActiveLocalArchetype;
        internal SceneArchetype ActiveDirectionalArchetype => m_ActiveDirectionalArchetype;
        internal SceneArchetype InactiveLightArchetype => m_InactiveLightArchetype;
        internal bool HasPendingDirtyAdditionalData => m_PendingDirtyAdditionalData.Count > 0;

        public void Register(SceneWorld world)
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividLightEcsModule));
            if (world == null)
                throw new ArgumentNullException(nameof(world));

            m_World = world;
            InitializeArchetypes(world);

            if (!m_TrackersRegistered)
            {
                // Register before bootstrap so changes occurring during/after bootstrap are never missed.
                ObjectDispatcherService.RegisterObjectTracker(m_LightObjectTracker);
                ObjectDispatcherService.RegisterTransformTracker(m_LightTransformTracker);
                ObjectDispatcherService.RegisterObjectTracker(m_AdditionalObjectTracker);
                m_TrackersRegistered = true;
            }

            BootstrapExistingSceneLights(world);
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
            FlushPendingDirtyAdditionalData(world);
        }

        public void SyncTrackedChannelsOutsidePipelineFrame()
        {
            if (m_IsDisposed || !m_TrackersRegistered)
                return;

            ObjectDispatcherService.EnsureTypeAndTransformSyncedIfOutsidePipelineFrame(typeof(Light));
            ObjectDispatcherService.EnsureTypeSyncedIfOutsidePipelineFrame(typeof(VividAdditionalLightData));
        }

        public void OnSceneUnloaded(SceneWorld world, int sceneHandle)
        {
            if (m_IsDisposed || world == null || sceneHandle == 0 || m_AdditionalIdToLightId.Count == 0)
                return;

            m_SceneUnloadAdditionalScratch.Clear();
            foreach (KeyValuePair<EntityId, EntityId> kvp in m_AdditionalIdToLightId)
            {
                if (world.TryGetEntityByUnityId(kvp.Value, out SceneEntity entity)
                    && world.TryGetComponent(entity, out SceneObjectMeta meta)
                    && meta.SceneHandle == sceneHandle)
                {
                    m_SceneUnloadAdditionalScratch.Add(kvp.Key);
                }
            }

            for (int i = 0; i < m_SceneUnloadAdditionalScratch.Count; i++)
            {
                EntityId additionalId = m_SceneUnloadAdditionalScratch[i];
                if (m_AdditionalIdToLightId.TryGetValue(additionalId, out EntityId lightId))
                {
                    m_AdditionalIdToLightId.Remove(additionalId);
                    m_LightIdToAdditionalId.Remove(lightId);
                }
            }

            m_SceneUnloadAdditionalScratch.Clear();
        }

        public void EnqueueDirtyAdditionalData(VividAdditionalLightData additionalData)
        {
            if (m_IsDisposed || additionalData == null || additionalData.IsQueuedForLightSceneSync)
                return;

            additionalData.NotifyQueuedForLightSceneSync();
            m_PendingDirtyAdditionalData.Add(additionalData);
        }

        /// <summary>
        /// Zero-GC O(1) check used when a mid-frame callback mutates VividAdditionalLightData after
        /// ObjectDispatcherService.SyncPipelineFrame already ran on the current frame.
        /// </summary>
        internal bool FlushLateDirtyAdditionalDataIfAny(VividSceneEcsManager manager)
        {
            if (m_IsDisposed || m_PendingDirtyAdditionalData.Count == 0 || manager == null)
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
                return FlushPendingDirtyAdditionalData(world) > 0;
            }
            finally
            {
                if (openedScope)
                    world.EndIngestionScope();
            }
        }

        internal void BootstrapExistingSceneLights(SceneWorld world)
        {
            if (m_IsDisposed || world == null)
                return;

            EnsureArchetypesBound(world);
            using (s_BootstrapMarker.Auto())
            {
                var seedIds = new NativeList<EntityId>(64, Allocator.Temp);
                try
                {
                    ObjectDispatcherService.CollectExistingSceneEntityIds(typeof(Light), seedIds);
                    for (int i = 0; i < seedIds.Length; i++)
                    {
                        if (Resources.EntityIdToObject(seedIds[i]) is Light light)
                            UpsertLightEntity(world, light, additionalData: null);
                    }
                }
                finally
                {
                    seedIds.Dispose();
                }
            }
        }

        /// <summary>
        /// Upserts a UnityEngine.Light (and optional VividAdditionalLightData) into SceneWorld,
        /// migrating cleanly between ActiveLocalLight / ActiveDirectionalLight / InactiveLight
        /// archetypes in a single hop and recording coalesced Light domain journal flags.
        /// </summary>
        internal SceneEntity UpsertLightEntity(
            SceneWorld world,
            Light light,
            VividAdditionalLightData additionalData = null)
        {
            if (m_IsDisposed || world == null || light == null)
                return SceneEntity.Invalid;

            EnsureArchetypesBound(world);

            EntityId entityId = light.GetEntityId();
            ulong entityIdKey = EntityId.ToULong(entityId);
            if (entityIdKey == 0ul)
                return SceneEntity.Invalid;

            if (additionalData == null)
                light.TryGetComponent(out additionalData);

            UpdateAdditionalDataMapping(entityId, additionalData);

            Scene lightScene = light.gameObject.scene;
            int sceneHandle = VividSceneEcsManager.GetSceneHandleKey(lightScene);
            bool isPreviewScene = VividSceneEcsManager.IsScenePreview(lightScene);

            bool isActiveRealtime = light.enabled
                && light.gameObject.activeInHierarchy
                && light.lightmapBakeType != LightmapBakeType.Baked
                && light.intensity > 0.0f;

            SceneLightDomain targetDomain = SceneLightDomain.None;
            VividLocalLightKind localKind = default;
            float2 areaSize = float2.zero;
            SceneArchetype targetArchetype = m_InactiveLightArchetype;

            if (isActiveRealtime)
            {
                if (light.type == LightType.Directional)
                {
                    targetDomain = SceneLightDomain.Directional;
                    targetArchetype = m_ActiveDirectionalArchetype;
                }
                else if (VividLocalLightPacker.TryMapLocalLightKind(light.type, out localKind))
                {
                    areaSize = ResolveAreaSize(light);
                    if (VividLocalLightPacker.IsLocalLightGeometricallyValid(localKind, light.range, areaSize))
                    {
                        targetDomain = SceneLightDomain.Local;
                        targetArchetype = m_ActiveLocalArchetype;
                    }
                }
            }

            if (!world.TryGetEntityByUnityId(entityId, out SceneEntity entity))
            {
                entity = world.CreateEntity(targetArchetype, entityId, SceneDomainMask.Light);
            }
            else
            {
                world.SetEntityArchetype(entity, targetArchetype, SceneDomainMask.Light);
            }

            float4x4 ltw = light.transform.localToWorldMatrix;
            uint objectFlags = 0u;
            if (targetDomain != SceneLightDomain.None)
                objectFlags |= (uint)SceneObjectFlags.Active;
            if (isPreviewScene)
                objectFlags |= (uint)SceneObjectFlags.PreviewScene;

            var objectMeta = new SceneObjectMeta
            {
                UnityEntityId = entityId,
                SceneHandle = sceneHandle,
                LayerBit = 1u << (light.gameObject.layer & 31),
                RenderingLayerMask = (uint)light.renderingLayerMask,
                Flags = objectFlags,
            };

            var worldTransform = new SceneWorldTransform { LocalToWorld = ltw };
            var lightHeader = new SceneLightHeader
            {
                Domain = targetDomain,
                IsActiveRealtime = targetDomain != SceneLightDomain.None ? (byte)1 : (byte)0,
                IsPreviewScene = isPreviewScene ? (byte)1 : (byte)0,
                LocalKind = localKind,
                CullingMask = light.cullingMask,
                Intensity = math.max(light.intensity, 0.0f),
            };

            world.SetComponent(entity, in objectMeta);
            world.SetComponent(entity, in worldTransform);

            if (targetDomain == SceneLightDomain.Local)
            {
                PackLocalLightComponents(
                    entityIdKey,
                    sceneHandle,
                    isPreviewScene,
                    in ltw,
                    light,
                    additionalData,
                    localKind,
                    areaSize,
                    out SceneLocalLightCullComponent cullComp,
                    out SceneLocalLightShadingComponent shadingComp,
                    out SceneLocalLightCullRecordComponent cullRecordComp,
                    out SceneLocalLightShadowMetaComponent shadowMetaComp);

                world.SetComponent(entity, in lightHeader);
                world.SetComponent(entity, in cullComp);
                world.SetComponent(entity, in shadingComp);
                world.SetComponent(entity, in cullRecordComp);
                world.SetComponent(
                    entity,
                    in shadowMetaComp,
                    SceneEntityChangeFlags.PropertyChanged,
                    SceneDomainMask.Light);
            }
            else if (targetDomain == SceneLightDomain.Directional)
            {
                PackDirectionalLightComponent(
                    entityIdKey,
                    sceneHandle,
                    isPreviewScene,
                    in ltw,
                    light,
                    additionalData,
                    out SceneDirectionalLightComponent dirComp);

                world.SetComponent(entity, in lightHeader);
                world.SetComponent(
                    entity,
                    in dirComp,
                    SceneEntityChangeFlags.PropertyChanged,
                    SceneDomainMask.Light);
            }
            else
            {
                world.SetComponent(
                    entity,
                    in lightHeader,
                    SceneEntityChangeFlags.PropertyChanged,
                    SceneDomainMask.Light);
            }

            return entity;
        }

        internal bool RemoveLightByEntityId(SceneWorld world, EntityId lightEntityId)
        {
            if (m_IsDisposed || world == null || lightEntityId.Equals(EntityId.None))
                return false;

            RemoveAdditionalDataMappingForLight(lightEntityId);
            return world.DestroyEntityByUnityId(lightEntityId, SceneDomainMask.Light);
        }

        /// <summary>
        /// Pure Burst Light Transform Fast Path directly consuming ObjectDispatcher TransformDispatchData.
        /// Updates SceneWorldTransform plus pre-packed local/directional ECS components in-place with
        /// bit-equal short-circuiting and 0 B GC, committing TransformChanged entries to SceneFrameChangeJournal.
        /// </summary>
        internal int ApplyLightTransformsDirect(
            SceneWorld world,
            NativeArray<EntityId> transformedIds,
            NativeArray<Matrix4x4> localToWorldMatrices,
            uint currentFrameNumber)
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
                    var serialJob = new ApplyLightTransformsSerialJob
                    {
                        TransformedIds = transformedIds,
                        LocalToWorldMatrices = localToWorldMatrices,
                        Count = count,
                        UnityIdToEntity = world.UnityIdToEntityReadOnly,
                        EntityLocations = world.EntityLocationsReadOnly,
                        ArchetypeHeaders = world.ArchetypeNativeHeadersReadOnly,
                        JournalWriter = journalWriter,
                        ActiveLocalArchetypeId = m_ActiveLocalArchetypeId,
                        ActiveLocalCullCol = m_ActiveLocalCullCol,
                        ActiveLocalShadingCol = m_ActiveLocalShadingCol,
                        ActiveLocalCullRecordCol = m_ActiveLocalCullRecordCol,
                        ActiveDirectionalArchetypeId = m_ActiveDirectionalArchetypeId,
                        ActiveDirectionalCol = m_ActiveDirectionalCol,
                        WriteVersion = writeVersion,
                    };
                    serialJob.Run();
                }
                else
                {
                    var parallelJob = new ApplyLightTransformsParallelJob
                    {
                        TransformedIds = transformedIds,
                        LocalToWorldMatrices = localToWorldMatrices,
                        UnityIdToEntity = world.UnityIdToEntityReadOnly,
                        EntityLocations = world.EntityLocationsReadOnly,
                        ArchetypeHeaders = world.ArchetypeNativeHeadersReadOnly,
                        JournalWriter = journalWriter,
                        ActiveLocalArchetypeId = m_ActiveLocalArchetypeId,
                        ActiveLocalCullCol = m_ActiveLocalCullCol,
                        ActiveLocalShadingCol = m_ActiveLocalShadingCol,
                        ActiveLocalCullRecordCol = m_ActiveLocalCullRecordCol,
                        ActiveDirectionalArchetypeId = m_ActiveDirectionalArchetypeId,
                        ActiveDirectionalCol = m_ActiveDirectionalCol,
                        WriteVersion = writeVersion,
                    };
                    parallelJob.Schedule(count, 32).Complete();
                }

                int appendedCount = journal.Count - countBefore;
                journal.CommitParallelAppends(countBefore);
                return appendedCount;
            }
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            m_IsDisposed = true;

            if (m_TrackersRegistered)
            {
                ObjectDispatcherService.UnregisterObjectTracker(m_LightObjectTracker);
                ObjectDispatcherService.UnregisterTransformTracker(m_LightTransformTracker);
                ObjectDispatcherService.UnregisterObjectTracker(m_AdditionalObjectTracker);
                m_TrackersRegistered = false;
            }

            ClearPendingAdditionalData(m_PendingDirtyAdditionalData);
            ClearPendingAdditionalData(m_PendingDirtyAdditionalDataScratch);
            m_AdditionalIdToLightId.Clear();
            m_LightIdToAdditionalId.Clear();
            m_SceneUnloadAdditionalScratch.Clear();
            m_World = null;
        }

        private void EnsureArchetypesBound(SceneWorld world)
        {
            if (m_ActiveLocalArchetype.IsValid && m_ActiveLocalArchetype.WorldId == world.WorldId)
                return;

            InitializeArchetypes(world);
        }

        private void InitializeArchetypes(SceneWorld world)
        {
            m_ActiveLocalArchetype = world.GetOrCreateArchetype(
                SceneComponentType.Of<SceneObjectMeta>(),
                SceneComponentType.Of<SceneWorldTransform>(),
                SceneComponentType.Of<SceneLightHeader>(),
                SceneComponentType.Of<SceneLocalLightCullComponent>(),
                SceneComponentType.Of<SceneLocalLightShadingComponent>(),
                SceneComponentType.Of<SceneLocalLightCullRecordComponent>(),
                SceneComponentType.Of<SceneLocalLightShadowMetaComponent>(),
                SceneComponentType.Of<SceneActiveTag>(),
                SceneChunkAllocationPolicy.Adaptive);

            m_ActiveDirectionalArchetype = world.GetOrCreateArchetype(
                SceneComponentType.Of<SceneObjectMeta>(),
                SceneComponentType.Of<SceneWorldTransform>(),
                SceneComponentType.Of<SceneLightHeader>(),
                SceneComponentType.Of<SceneDirectionalLightComponent>(),
                SceneComponentType.Of<SceneActiveTag>(),
                SceneChunkAllocationPolicy.Adaptive);

            m_InactiveLightArchetype = world.GetOrCreateArchetype(
                SceneComponentType.Of<SceneObjectMeta>(),
                SceneComponentType.Of<SceneWorldTransform>(),
                SceneComponentType.Of<SceneLightHeader>(),
                SceneChunkAllocationPolicy.Adaptive);

            m_ActiveLocalArchetypeId = m_ActiveLocalArchetype.Id;
            m_ActiveLocalCullCol = world.GetArchetypeColumnIndex<SceneLocalLightCullComponent>(m_ActiveLocalArchetype);
            m_ActiveLocalShadingCol = world.GetArchetypeColumnIndex<SceneLocalLightShadingComponent>(m_ActiveLocalArchetype);
            m_ActiveLocalCullRecordCol = world.GetArchetypeColumnIndex<SceneLocalLightCullRecordComponent>(m_ActiveLocalArchetype);

            m_ActiveDirectionalArchetypeId = m_ActiveDirectionalArchetype.Id;
            m_ActiveDirectionalCol = world.GetArchetypeColumnIndex<SceneDirectionalLightComponent>(m_ActiveDirectionalArchetype);
        }

        private void ApplyLightObjectChanges(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (m_IsDisposed || m_World == null)
                return;

            if (changedIds.Length == 0 && destroyedIds.Length == 0)
                return;

            using (s_LightObjectChangesMarker.Auto())
            {
                for (int i = 0; i < destroyedIds.Length; i++)
                    RemoveLightByEntityId(m_World, destroyedIds[i]);

                for (int i = 0; i < changedIds.Length; i++)
                {
                    EntityId id = changedIds[i];
                    Object resolved = Resources.EntityIdToObject(id);
                    if (resolved is Light light && light != null)
                        UpsertLightEntity(m_World, light, additionalData: null);
                    else
                        RemoveLightByEntityId(m_World, id);
                }
            }
        }

        private void ApplyLightTransformChanges(
            NativeArray<EntityId> transformedIds,
            NativeArray<Matrix4x4> localToWorldMatrices)
        {
            if (m_IsDisposed || m_World == null || transformedIds.Length == 0)
                return;

            if (localToWorldMatrices.IsCreated && localToWorldMatrices.Length == transformedIds.Length)
            {
                ApplyLightTransformsDirect(m_World, transformedIds, localToWorldMatrices, m_CurrentIngestionFrameNumber);
                return;
            }

            // Fallback path when caller only provides EntityIds without GlobalTRS matrices.
            for (int i = 0; i < transformedIds.Length; i++)
            {
                Object resolved = Resources.EntityIdToObject(transformedIds[i]);
                if (resolved is Light light && light != null)
                    UpsertLightEntity(m_World, light, additionalData: null);
            }
        }

        private void ApplyAdditionalDataObjectChanges(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            if (m_IsDisposed || m_World == null)
                return;

            if (changedIds.Length == 0 && destroyedIds.Length == 0)
                return;

            using (s_AdditionalDataChangesMarker.Auto())
            {
                for (int i = 0; i < destroyedIds.Length; i++)
                {
                    EntityId destroyedAdditionalId = destroyedIds[i];
                    if (m_AdditionalIdToLightId.TryGetValue(destroyedAdditionalId, out EntityId hostLightId))
                    {
                        m_AdditionalIdToLightId.Remove(destroyedAdditionalId);
                        m_LightIdToAdditionalId.Remove(hostLightId);
                        if (Resources.EntityIdToObject(hostLightId) is Light hostLight && hostLight != null)
                            UpsertLightEntity(m_World, hostLight, additionalData: null);
                    }
                }

                for (int i = 0; i < changedIds.Length; i++)
                {
                    Object resolved = Resources.EntityIdToObject(changedIds[i]);
                    if (resolved is VividAdditionalLightData additionalData && additionalData != null)
                    {
                        Light hostLight = additionalData.light;
                        if (hostLight != null)
                            UpsertLightEntity(m_World, hostLight, additionalData);
                    }
                }
            }
        }

        private int FlushPendingDirtyAdditionalData(SceneWorld world)
        {
            if (m_PendingDirtyAdditionalData.Count == 0 || world == null)
                return 0;

            using (s_FlushDirtyAdditionalMarker.Auto())
            {
                List<VividAdditionalLightData> pending = m_PendingDirtyAdditionalData;
                m_PendingDirtyAdditionalData = m_PendingDirtyAdditionalDataScratch;
                m_PendingDirtyAdditionalDataScratch = pending;

                int processed = 0;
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
                        {
                            UpsertLightEntity(world, hostLight, additionalData);
                            processed++;
                        }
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

                return processed;
            }
        }

        private void UpdateAdditionalDataMapping(EntityId lightId, VividAdditionalLightData additionalData)
        {
            if (additionalData != null)
            {
                EntityId additionalId = additionalData.GetEntityId();
                if (!additionalId.Equals(EntityId.None))
                {
                    if (m_LightIdToAdditionalId.TryGetValue(lightId, out EntityId previousAdditionalId)
                        && !previousAdditionalId.Equals(additionalId))
                    {
                        m_AdditionalIdToLightId.Remove(previousAdditionalId);
                    }

                    m_LightIdToAdditionalId[lightId] = additionalId;
                    m_AdditionalIdToLightId[additionalId] = lightId;
                }
            }
            else
            {
                RemoveAdditionalDataMappingForLight(lightId);
            }
        }

        private void RemoveAdditionalDataMappingForLight(EntityId lightId)
        {
            if (m_LightIdToAdditionalId.TryGetValue(lightId, out EntityId additionalId))
            {
                m_LightIdToAdditionalId.Remove(lightId);
                m_AdditionalIdToLightId.Remove(additionalId);
            }
        }

        private static void PackLocalLightComponents(
            ulong entityIdKey,
            int sceneHandle,
            bool isPreviewScene,
            in float4x4 ltw,
            Light light,
            VividAdditionalLightData additionalData,
            VividLocalLightKind kind,
            float2 areaSize,
            out SceneLocalLightCullComponent cullComponent,
            out SceneLocalLightShadingComponent shadingComponent,
            out SceneLocalLightCullRecordComponent cullRecordComponent,
            out SceneLocalLightShadowMetaComponent shadowMetaComponent)
        {
            VividLocalLightPacker.ExtractOrthonormalBasis(
                ltw,
                out float3 positionWS,
                out float3 rightWS,
                out float3 upWS,
                out float3 forwardWS,
                out float4 rotationWS);

            Color finalColor = VividLightRenderDatabase.EvaluateLightColor(light);
            float3 linearColor = new float3(finalColor.r, finalColor.g, finalColor.b);
            bool castShadows = light.shadows != LightShadows.None;
            float shadowStrength = castShadows ? light.shadowStrength : 0.0f;
            bool affectVolumetric = additionalData == null || additionalData.affectsVolumetric;
            float volDimmer = additionalData != null ? additionalData.volumetricDimmer : VividAdditionalLightData.DefaultVolumetricDimmer;
            float volShadowDimmer = additionalData != null ? additionalData.volumetricShadowDimmer : VividAdditionalLightData.DefaultVolumetricShadowDimmer;
            float volFade = additionalData != null ? additionalData.volumetricFadeDistance : VividAdditionalLightData.DefaultVolumetricFadeDistance;
            float barnDoorAngle = additionalData != null ? additionalData.barnDoorAngle : VividAdditionalLightData.DefaultBarnDoorAngle;
            float barnDoorLength = additionalData != null ? additionalData.barnDoorLength : VividAdditionalLightData.DefaultBarnDoorLength;

            VividLocalLightPacker.PackLocalLight(
                stableSlotIndex: -1,
                lightEntityId: entityIdKey,
                kind: kind,
                positionWS: positionWS,
                rightWS: rightWS,
                upWS: upWS,
                forwardWS: forwardWS,
                rotationWS: rotationWS,
                range: light.range,
                linearColor: linearColor,
                spotAngleDegrees: light.spotAngle,
                innerSpotAngleDegrees: light.innerSpotAngle,
                areaSize: areaSize,
                shapeRadius: light.shapeRadius,
                barnDoorAngleDegrees: barnDoorAngle,
                barnDoorLength: barnDoorLength,
                shadowStrength: shadowStrength,
                castShadows: castShadows,
                affectVolumetric: affectVolumetric,
                volumetricDimmer: volDimmer,
                volumetricShadowDimmer: volShadowDimmer,
                volumetricFadeDistance: volFade,
                renderingLayerMask: (uint)light.renderingLayerMask,
                indirectMultiplier: math.max(light.bounceIntensity, 0.0f),
                sceneHandle: sceneHandle,
                cullingMask: light.cullingMask,
                isDynamicZone: false,
                isPreviewScene: isPreviewScene,
                out VividLocalLightCullGpuData cullData,
                out VividLocalLightShadingGpuData shadingData,
                out VividLocalLightCullRecord cullRecord,
                out VividLocalLightShadowMeta shadowMeta);

            cullComponent = new SceneLocalLightCullComponent { Value = cullData };
            shadingComponent = new SceneLocalLightShadingComponent { Value = shadingData };
            cullRecordComponent = new SceneLocalLightCullRecordComponent { Value = cullRecord };
            shadowMetaComponent = new SceneLocalLightShadowMetaComponent { Value = shadowMeta };
        }

        private static void PackDirectionalLightComponent(
            ulong entityIdKey,
            int sceneHandle,
            bool isPreviewScene,
            in float4x4 ltw,
            Light light,
            VividAdditionalLightData additionalData,
            out SceneDirectionalLightComponent directionalComponent)
        {
            float3 forwardWS = VividLocalLightPacker.NormalizeSafe(ltw.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
            Color finalColor = VividLightRenderDatabase.EvaluateLightColor(light);
            float3 linearColor = new float3(finalColor.r, finalColor.g, finalColor.b);
            bool castShadows = light.shadows != LightShadows.None;
            bool affectVolumetric = additionalData == null || additionalData.affectsVolumetric;
            bool interactsWithSky = additionalData == null || additionalData.interactsWithSky;
            float volDimmer = affectVolumetric
                ? math.clamp(additionalData != null ? additionalData.volumetricDimmer : VividAdditionalLightData.DefaultVolumetricDimmer, 0.0f, VividAdditionalLightData.MaxVolumetricDimmer)
                : 0.0f;
            float volShadowDimmer = affectVolumetric
                ? math.saturate(additionalData != null ? additionalData.volumetricShadowDimmer : VividAdditionalLightData.DefaultVolumetricShadowDimmer)
                : 0.0f;
            float volFade = math.max(additionalData != null ? additionalData.volumetricFadeDistance : VividAdditionalLightData.DefaultVolumetricFadeDistance, 0.0f);
            float angularDiameterRad = additionalData != null
                ? math.radians(math.clamp(additionalData.angularDiameter, 0.0f, 90.0f))
                : 0.0f;

            VividDirectionalLightFlags dirFlags = VividDirectionalLightFlags.Active;
            if (castShadows) dirFlags |= VividDirectionalLightFlags.CastShadows;
            if (affectVolumetric && volDimmer > 0.0f) dirFlags |= VividDirectionalLightFlags.AffectVolumetric;
            if (interactsWithSky) dirFlags |= VividDirectionalLightFlags.InteractsWithSky;
            if (isPreviewScene) dirFlags |= VividDirectionalLightFlags.IsPreviewScene;

            directionalComponent = new SceneDirectionalLightComponent
            {
                Value = new VividDirectionalLightRecord
                {
                    lightEntityId = entityIdKey,
                    sceneHandle = sceneHandle,
                    cullingMask = light.cullingMask,
                    intensity = math.max(linearColor.x, math.max(linearColor.y, linearColor.z)),
                    gpuData = new VividDirectionalLightGpuData
                    {
                        directionWS = -forwardWS,
                        shadowStrength = castShadows ? math.saturate(light.shadowStrength) : 0.0f,
                        color = linearColor,
                        renderingLayerMask = (uint)light.renderingLayerMask,
                        volumetricDimmer = volDimmer,
                        volumetricShadowDimmer = volShadowDimmer,
                        volumetricFadeDistance = volFade,
                        affectVolumetric = (affectVolumetric && volDimmer > 0.0f) ? 1u : 0u,
                        angularDiameter = angularDiameterRad,
                        flags = (uint)dirFlags,
                        padding = float2.zero,
                    },
                },
            };
        }

        private static float2 ResolveAreaSize(Light light)
        {
            return light.type switch
            {
                LightType.Box => new float2(math.max(light.areaSize.x, 0.0f), math.max(light.areaSize.y, 0.0f)),
                LightType.Rectangle => new float2(math.max(light.areaSize.x, 0.0f), math.max(light.areaSize.y, 0.0f)),
                LightType.Tube => new float2(math.max(light.areaSize.x, 0.0f), 0.0f),
                _ => float2.zero,
            };
        }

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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void ProcessSingleLightTransform(
            EntityId unityId,
            in float4x4 newLtw,
            in NativeHashMap<EntityId, SceneEntity>.ReadOnly unityIdToEntity,
            in NativeArray<SceneEntityLocation>.ReadOnly entityLocations,
            in NativeArray<SceneArchetypeNativeHeader>.ReadOnly archetypeHeaders,
            ref NativeList<SceneEntityChange>.ParallelWriter journalWriter,
            int activeLocalArchetypeId,
            int activeLocalCullCol,
            int activeLocalShadingCol,
            int activeLocalCullRecordCol,
            int activeDirectionalArchetypeId,
            int activeDirectionalCol,
            uint writeVersion)
        {
            if (unityId == EntityId.None || !unityIdToEntity.TryGetValue(unityId, out SceneEntity entity))
                return;

            if ((uint)entity.Index >= (uint)entityLocations.Length)
                return;

            SceneEntityLocation loc = entityLocations[entity.Index];
            if (loc.Alive == 0 || loc.Version != entity.Version)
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

            if (loc.ArchetypeId == activeLocalArchetypeId)
            {
                SceneLocalLightCullComponent* cullPtr =
                    (SceneLocalLightCullComponent*)(buffer + columns[activeLocalCullCol].Offset) + loc.Row;
                SceneLocalLightShadingComponent* shadingPtr =
                    (SceneLocalLightShadingComponent*)(buffer + columns[activeLocalShadingCol].Offset) + loc.Row;
                SceneLocalLightCullRecordComponent* recordPtr =
                    (SceneLocalLightCullRecordComponent*)(buffer + columns[activeLocalCullRecordCol].Offset) + loc.Row;

                SceneLocalLightCullComponent cullComp = *cullPtr;
                SceneLocalLightShadingComponent shadingComp = *shadingPtr;
                SceneLocalLightCullRecordComponent recordComp = *recordPtr;

                VividLocalLightPacker.UpdateTransformOnly(
                    newLtw,
                    ref cullComp.Value,
                    ref shadingComp.Value,
                    ref recordComp.Value);

                *cullPtr = cullComp;
                *shadingPtr = shadingComp;
                *recordPtr = recordComp;

                versions[activeLocalCullCol] = writeVersion;
                versions[activeLocalShadingCol] = writeVersion;
                versions[activeLocalCullRecordCol] = writeVersion;

                journalWriter.AddNoResize(
                    new SceneEntityChange(entity, unityId, SceneEntityChangeFlags.TransformChanged, SceneDomainMask.Light));
            }
            else if (loc.ArchetypeId == activeDirectionalArchetypeId)
            {
                SceneDirectionalLightComponent* dirPtr =
                    (SceneDirectionalLightComponent*)(buffer + columns[activeDirectionalCol].Offset) + loc.Row;
                SceneDirectionalLightComponent dirComp = *dirPtr;

                float3 forwardWS = VividLocalLightPacker.NormalizeSafe(newLtw.c2.xyz, new float3(0.0f, 0.0f, 1.0f));
                dirComp.Value.gpuData.directionWS = -forwardWS;
                *dirPtr = dirComp;

                versions[activeDirectionalCol] = writeVersion;

                journalWriter.AddNoResize(
                    new SceneEntityChange(entity, unityId, SceneEntityChangeFlags.TransformChanged, SceneDomainMask.Light));
            }
        }

        [BurstCompile]
        private struct ApplyLightTransformsSerialJob : IJob
        {
            [ReadOnly] public NativeArray<EntityId> TransformedIds;
            [ReadOnly] public NativeArray<Matrix4x4> LocalToWorldMatrices;
            public int Count;

            [ReadOnly] public NativeHashMap<EntityId, SceneEntity>.ReadOnly UnityIdToEntity;
            [ReadOnly] public NativeArray<SceneEntityLocation>.ReadOnly EntityLocations;
            [ReadOnly] public NativeArray<SceneArchetypeNativeHeader>.ReadOnly ArchetypeHeaders;

            public NativeList<SceneEntityChange>.ParallelWriter JournalWriter;
            public int ActiveLocalArchetypeId;
            public int ActiveLocalCullCol;
            public int ActiveLocalShadingCol;
            public int ActiveLocalCullRecordCol;
            public int ActiveDirectionalArchetypeId;
            public int ActiveDirectionalCol;
            public uint WriteVersion;

            public void Execute()
            {
                for (int i = 0; i < Count; i++)
                {
                    float4x4 ltw = LocalToWorldMatrices[i];
                    ProcessSingleLightTransform(
                        TransformedIds[i],
                        in ltw,
                        in UnityIdToEntity,
                        in EntityLocations,
                        in ArchetypeHeaders,
                        ref JournalWriter,
                        ActiveLocalArchetypeId,
                        ActiveLocalCullCol,
                        ActiveLocalShadingCol,
                        ActiveLocalCullRecordCol,
                        ActiveDirectionalArchetypeId,
                        ActiveDirectionalCol,
                        WriteVersion);
                }
            }
        }

        [BurstCompile]
        private struct ApplyLightTransformsParallelJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<EntityId> TransformedIds;
            [ReadOnly] public NativeArray<Matrix4x4> LocalToWorldMatrices;

            [ReadOnly] public NativeHashMap<EntityId, SceneEntity>.ReadOnly UnityIdToEntity;
            [ReadOnly] public NativeArray<SceneEntityLocation>.ReadOnly EntityLocations;
            [ReadOnly] public NativeArray<SceneArchetypeNativeHeader>.ReadOnly ArchetypeHeaders;

            public NativeList<SceneEntityChange>.ParallelWriter JournalWriter;
            public int ActiveLocalArchetypeId;
            public int ActiveLocalCullCol;
            public int ActiveLocalShadingCol;
            public int ActiveLocalCullRecordCol;
            public int ActiveDirectionalArchetypeId;
            public int ActiveDirectionalCol;
            public uint WriteVersion;

            public void Execute(int index)
            {
                float4x4 ltw = LocalToWorldMatrices[index];
                ProcessSingleLightTransform(
                    TransformedIds[index],
                    in ltw,
                    in UnityIdToEntity,
                    in EntityLocations,
                    in ArchetypeHeaders,
                    ref JournalWriter,
                    ActiveLocalArchetypeId,
                    ActiveLocalCullCol,
                    ActiveLocalShadingCol,
                    ActiveLocalCullRecordCol,
                    ActiveDirectionalArchetypeId,
                    ActiveDirectionalCol,
                    WriteVersion);
            }
        }
    }
}
