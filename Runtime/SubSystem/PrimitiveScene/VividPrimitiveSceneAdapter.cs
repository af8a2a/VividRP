using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.SceneECS;

namespace VividRP.Runtime.PrimitiveScene
{
    internal sealed class VividPrimitiveSceneAdapter
    {
        private static readonly ProfilerMarker s_SyncMarker = new("VividRP.PrimitiveScene.Sync");
        private static readonly ProfilerMarker s_SyncFromSceneEcsMarker = new("VividRP.PrimitiveScene.SyncFromSceneECS");
        private static readonly ProfilerMarker s_RebuildLegacyBridgeMarker = new("VividRP.PrimitiveScene.RebuildLegacyBridge");

        private readonly List<VividMeshletRendererChange> m_Changes = new();
        private readonly List<VividPrimitiveDrawSectionDescriptor> m_SectionDescriptors = new();
        private readonly HashSet<EntityId> m_CurrentPrimitiveIds = new(new EntityIdComparer());
        private readonly List<EntityId> m_RemovedPrimitiveIds = new();
        private readonly HashSet<EntityId> m_LastResourceJournalIds = new(new EntityIdComparer());
        private bool m_RequiresFullResync = true;
        private int m_SyncedEcsWorldId;
        private uint m_LastConsumedEcsEpoch;
        private uint m_LastConsumedEcsRevision;
        private uint m_LastDatabaseClearEpoch;

        internal bool LastSyncCoveredResourceChange(EntityId sourceId)
        {
            return m_LastResourceJournalIds.Contains(sourceId);
        }

        internal void Synchronize(
            VividPrimitiveScene primitiveScene,
            VividMeshletRendererDatabase database,
            VividGPUDrivenSceneData legacySceneData,
            bool staticDataChanged,
            bool materialDataChanged,
            int frameIndex,
            bool legacyInstanceDataRebuilt = true)
        {
            if (primitiveScene == null)
                throw new ArgumentNullException(nameof(primitiveScene));
            if (database == null)
                throw new ArgumentNullException(nameof(database));
            if (legacySceneData == null)
                throw new ArgumentNullException(nameof(legacySceneData));

            using (s_SyncMarker.Auto())
            {
                var shadowSettings = VividVolumeManagerUtility.GetVirtualShadowMapVolume();
                primitiveScene.FramesStaticThreshold = (uint)Mathf.Max(0,
                    shadowSettings?.virtualShadowMapCacheFramesStaticThreshold.value
                        ?? (int)VividPrimitiveScene.ShadowCacheFramesStaticThreshold);
                primitiveScene.BeginFrame(frameIndex);

                SceneWorld boundWorld = database.BoundSceneWorld;
                VividMeshletEcsModule ecsModule = database.EcsModule;
                if (boundWorld != null && ecsModule != null)
                {
                    SynchronizeFromSceneEcs(
                        primitiveScene,
                        database,
                        boundWorld,
                        ecsModule,
                        legacySceneData,
                        staticDataChanged,
                        materialDataChanged,
                        legacyInstanceDataRebuilt);
                    return;
                }

                database.ConsumePrimitiveChanges(m_Changes, out bool journalRequiresFullResync);
                bool fullResync = m_RequiresFullResync || journalRequiresFullResync;
                bool rebuildLegacyBridge = fullResync || staticDataChanged || materialDataChanged;
                m_LastResourceJournalIds.Clear();
                for (int index = 0; index < m_Changes.Count; index++)
                {
                    if ((m_Changes[index].Flags
                        & (VividMeshletRendererChangeFlags.Added
                            | VividMeshletRendererChangeFlags.Removed
                            | VividMeshletRendererChangeFlags.Resources)) != 0)
                    {
                        m_LastResourceJournalIds.Add(m_Changes[index].EntityId);
                    }
                }
                try
                {
                    if (fullResync)
                    {
                        primitiveScene.InvalidateAllShadows();
                        ReconcileAll(primitiveScene, database);
                        primitiveScene.RecordFullResync();
                    }
                    else
                    {
                        for (int index = 0; index < m_Changes.Count; index++)
                        {
                            VividMeshletRendererChange change = m_Changes[index];
                            VividMeshletRendererChangeFlags bridgeTriggerFlags =
                                VividMeshletRendererChangeFlags.Added
                                | VividMeshletRendererChangeFlags.Removed
                                | VividMeshletRendererChangeFlags.Resources;
                            if (legacyInstanceDataRebuilt)
                                bridgeTriggerFlags |= VividMeshletRendererChangeFlags.RenderState;
                            if ((change.Flags & bridgeTriggerFlags) != 0)
                            {
                                rebuildLegacyBridge = true;
                            }
                            ApplyChange(primitiveScene, database, change);
                        }
                    }

                    if (rebuildLegacyBridge)
                        RebuildLegacyBridge(primitiveScene, legacySceneData);
                    m_RequiresFullResync = false;
                }
                catch
                {
                    m_RequiresFullResync = true;
                    throw;
                }
            }
        }

        /// <summary>
        /// Direct SceneECS consumption path: evaluates MeshletPrimitive domain journal state in O(1),
        /// applies Burst-computed transform changes via VividPrimitiveScene.UpdateTransformFromSceneEcs
        /// with zero managed resource work, and reads value-type ECS components for structural/property updates.
        /// </summary>
        internal void SynchronizeFromSceneEcs(
            VividPrimitiveScene primitiveScene,
            VividMeshletRendererDatabase database,
            SceneWorld world,
            VividMeshletEcsModule ecsModule,
            VividGPUDrivenSceneData legacySceneData,
            bool staticDataChanged,
            bool materialDataChanged,
            bool legacyInstanceDataRebuilt)
        {
            using (s_SyncFromSceneEcsMarker.Auto())
            {
                bool worldChanged = m_SyncedEcsWorldId != world.WorldId;
                bool clearEpochChanged = m_LastDatabaseClearEpoch != database.ClearEpoch;
                if (worldChanged || clearEpochChanged)
                {
                    m_SyncedEcsWorldId = world.WorldId;
                    m_LastConsumedEcsEpoch = 0u;
                    m_LastConsumedEcsRevision = 0u;
                    m_LastDatabaseClearEpoch = database.ClearEpoch;
                    m_RequiresFullResync = true;
                }

                SceneFrameChangeJournal journal = world.ChangeJournal;
                SceneDomainSyncDecision decision = journal.EvaluateDomainSync(
                    SceneDomainMask.MeshletPrimitive,
                    m_LastConsumedEcsEpoch,
                    m_LastConsumedEcsRevision);

                bool fullResync = m_RequiresFullResync || decision == SceneDomainSyncDecision.FullReconcile;
                bool rebuildLegacyBridge = fullResync || staticDataChanged || materialDataChanged;
                m_LastResourceJournalIds.Clear();

                try
                {
                    if (fullResync)
                    {
                        primitiveScene.InvalidateAllShadows();
                        ReconcileAllFromSceneEcs(primitiveScene, database, world, ecsModule);
                        primitiveScene.RecordFullResync();
                    }
                    else if (decision == SceneDomainSyncDecision.IncrementalJournal)
                    {
                        const SceneEntityChangeFlags resourceOrStructureFlags =
                            SceneEntityChangeFlags.Added
                            | SceneEntityChangeFlags.Destroyed
                            | SceneEntityChangeFlags.ResourcesChanged;

                        const SceneEntityChangeFlags nonTransformFlags =
                            SceneEntityChangeFlags.Added
                            | SceneEntityChangeFlags.PropertyChanged
                            | SceneEntityChangeFlags.ArchetypeChanged
                            | SceneEntityChangeFlags.ResourcesChanged;

                        SceneEntityChangeFlags bridgeTriggerFlags = resourceOrStructureFlags;
                        if (legacyInstanceDataRebuilt)
                            bridgeTriggerFlags |= SceneEntityChangeFlags.PropertyChanged | SceneEntityChangeFlags.ArchetypeChanged;

                        NativeArray<SceneEntityChange> changes = journal.Changes;
                        for (int i = 0; i < changes.Length; i++)
                        {
                            SceneEntityChange change = changes[i];
                            if ((change.DomainMask & SceneDomainMask.MeshletPrimitive) == 0)
                                continue;

                            EntityId entityId = change.UnityEntityId;
                            if (entityId.Equals(EntityId.None))
                                continue;

                            if ((change.Flags & resourceOrStructureFlags) != 0)
                                m_LastResourceJournalIds.Add(entityId);
                            if ((change.Flags & bridgeTriggerFlags) != 0)
                                rebuildLegacyBridge = true;

                            if (!world.TryGetEntityByUnityId(entityId, out SceneEntity liveEntity))
                            {
                                primitiveScene.Remove(entityId);
                                rebuildLegacyBridge = true;
                                m_LastResourceJournalIds.Add(entityId);
                                continue;
                            }

                            if ((change.Flags & nonTransformFlags) == 0
                                && (change.Flags & SceneEntityChangeFlags.TransformChanged) != 0)
                            {
                                SceneWorldTransform wt = world.GetComponent<SceneWorldTransform>(liveEntity);
                                SceneMeshletInverseTransform invWt = world.GetComponent<SceneMeshletInverseTransform>(liveEntity);
                                SceneWorldBounds wb = world.GetComponent<SceneWorldBounds>(liveEntity);
                                VividPrimitiveHandle candidateHandle = world.TryGetComponent(liveEntity, out ScenePrimitiveSlotBinding binding)
                                    ? binding.ToHandle()
                                    : VividPrimitiveHandle.Invalid;

                                if (primitiveScene.UpdateTransformFromSceneEcs(
                                    entityId,
                                    candidateHandle,
                                    in wt.LocalToWorld,
                                    in invWt.WorldToObject,
                                    in wb.Min,
                                    in wb.Max,
                                    out VividPrimitiveHandle resolvedHandle))
                                {
                                    if (!resolvedHandle.Equals(candidateHandle))
                                        ecsModule.SetPrimitiveSlotBinding(world, entityId, resolvedHandle);
                                    continue;
                                }
                            }

                            uint previousStaticShadowRevision = primitiveScene.StaticShadowRevision;
                            uint previousDynamicShadowRevision = primitiveScene.DynamicShadowRevision;
                            RegisterOrUpdateFromSceneEcs(primitiveScene, database, world, ecsModule, liveEntity);
                            if ((change.Flags & SceneEntityChangeFlags.ResourcesChanged) != 0
                                && primitiveScene.StaticShadowRevision == previousStaticShadowRevision
                                && primitiveScene.DynamicShadowRevision == previousDynamicShadowRevision)
                            {
                                primitiveScene.InvalidateShadowCaster(entityId);
                            }
                        }
                    }

                    if (rebuildLegacyBridge)
                        RebuildLegacyBridge(primitiveScene, legacySceneData);

                    database.ClearLegacyPrimitiveChanges();
                    m_LastConsumedEcsEpoch = journal.GetDomainEpoch(SceneDomainMask.MeshletPrimitive);
                    m_LastConsumedEcsRevision = journal.GetDomainRevision(SceneDomainMask.MeshletPrimitive);
                    m_RequiresFullResync = false;
                }
                catch
                {
                    m_RequiresFullResync = true;
                    throw;
                }
            }
        }

        private void ReconcileAllFromSceneEcs(
            VividPrimitiveScene primitiveScene,
            VividMeshletRendererDatabase database,
            SceneWorld world,
            VividMeshletEcsModule ecsModule)
        {
            primitiveScene.CollectSourceEntityIds(m_RemovedPrimitiveIds);
            m_CurrentPrimitiveIds.Clear();

            ReconcileArchetypeFromSceneEcs(primitiveScene, database, world, ecsModule, ecsModule.ActiveStaticArchetype);
            ReconcileArchetypeFromSceneEcs(primitiveScene, database, world, ecsModule, ecsModule.ActiveDynamicArchetype);
            ReconcileArchetypeFromSceneEcs(primitiveScene, database, world, ecsModule, ecsModule.ActiveDeformableArchetype);

            for (int index = 0; index < m_RemovedPrimitiveIds.Count; index++)
            {
                EntityId entityId = m_RemovedPrimitiveIds[index];
                if (!m_CurrentPrimitiveIds.Contains(entityId))
                    primitiveScene.Remove(entityId);
            }
        }

        private void ReconcileArchetypeFromSceneEcs(
            VividPrimitiveScene primitiveScene,
            VividMeshletRendererDatabase database,
            SceneWorld world,
            VividMeshletEcsModule ecsModule,
            SceneArchetype archetype)
        {
            if (!archetype.IsValid || archetype.WorldId != world.WorldId)
                return;

            SceneArchetypeStorage storage = world.GetStorage(archetype);
            for (int c = 0; c < storage.Chunks.Count; c++)
            {
                SceneChunkStorage chunk = storage.Chunks[c];
                int count = chunk.Count;
                for (int row = 0; row < count; row++)
                {
                    SceneEntity entity = chunk.GetEntity(row);
                    EntityId entityId = RegisterOrUpdateFromSceneEcs(primitiveScene, database, world, ecsModule, entity);
                    if (!entityId.Equals(EntityId.None))
                        m_CurrentPrimitiveIds.Add(entityId);
                }
            }
        }

        private EntityId RegisterOrUpdateFromSceneEcs(
            VividPrimitiveScene primitiveScene,
            VividMeshletRendererDatabase database,
            SceneWorld world,
            VividMeshletEcsModule ecsModule,
            SceneEntity entity)
        {
            if (!world.TryGetComponent(entity, out SceneObjectMeta meta)
                || !world.TryGetComponent(entity, out SceneMeshletRenderHeader header))
            {
                return EntityId.None;
            }

            EntityId entityId = meta.UnityEntityId;
            if (entityId.Equals(EntityId.None))
                return EntityId.None;

            if (!database.TryGetRendererResources(entityId, out VividMeshletRendererResources trackedResources))
            {
                primitiveScene.Remove(entityId);
                return EntityId.None;
            }

            SceneWorldTransform wt = world.GetComponent<SceneWorldTransform>(entity);
            SceneMeshletInverseTransform invWt = world.GetComponent<SceneMeshletInverseTransform>(entity);
            SceneLocalBounds lb = world.GetComponent<SceneLocalBounds>(entity);
            SceneWorldBounds wb = world.GetComponent<SceneWorldBounds>(entity);

            Bounds worldBounds = default;
            worldBounds.SetMinMax(
                new Vector3(wb.Min.x, wb.Min.y, wb.Min.z),
                new Vector3(wb.Max.x, wb.Max.y, wb.Max.z));
            var localBounds = new Bounds(
                new Vector3(lb.Center.x, lb.Center.y, lb.Center.z),
                new Vector3(lb.Extents.x * 2.0f, lb.Extents.y * 2.0f, lb.Extents.z * 2.0f));

            var ecsRenderData = new VividMeshletRendererRenderData
            {
                meshletRendererEntityId = entityId,
                sourceRendererEntityId = header.SourceRendererEntityId,
                sourceMeshEntityId = header.SourceMeshEntityId,
                objectToWorldMatrix = VividMeshletEcsModule.ToMatrix4x4(in wt.LocalToWorld),
                worldToObjectMatrix = VividMeshletEcsModule.ToMatrix4x4(in invWt.WorldToObject),
                localBounds = localBounds,
                worldBounds = worldBounds,
                worldPositionOffsetPadding = lb.WpoPadding,
                worldPositionOffsetDisableDistance = header.WorldPositionOffsetDisableDistance,
                cameraLayerMask = meta.LayerBit,
                renderingLayerMask = meta.RenderingLayerMask,
                shaderUserValue = header.ShaderUserValue,
                shadowCastingMode = (ShadowCastingMode) header.ShadowCastingMode,
                motionVectorGenerationMode = (MotionVectorGenerationMode) header.MotionVectorGenerationMode,
                flags = header.Flags,
                subMeshCount = header.SubMeshCount,
                materialCount = header.MaterialCount,
            };

            VividPrimitiveHandle candidateHandle = world.TryGetComponent(entity, out ScenePrimitiveSlotBinding binding)
                ? binding.ToHandle()
                : VividPrimitiveHandle.Invalid;

            VividPrimitiveHandle handle = RegisterOrUpdateWithCandidateHandle(
                primitiveScene,
                candidateHandle,
                in ecsRenderData,
                in trackedResources);

            if (!handle.Equals(candidateHandle))
                ecsModule.SetPrimitiveSlotBinding(world, entityId, handle);

            return entityId;
        }

        private void ReconcileAll(
            VividPrimitiveScene primitiveScene,
            VividMeshletRendererDatabase database)
        {
            primitiveScene.CollectSourceEntityIds(m_RemovedPrimitiveIds);
            m_CurrentPrimitiveIds.Clear();
            IReadOnlyList<VividMeshletRendererRenderData> rendererData = database.rendererData;
            IReadOnlyList<VividMeshletRendererResources> rendererResources = database.rendererResources;
            int rendererCount = Mathf.Min(rendererData.Count, rendererResources.Count);
            for (int rendererIndex = 0; rendererIndex < rendererCount; rendererIndex++)
            {
                VividMeshletRendererRenderData trackedData = rendererData[rendererIndex];
                EntityId entityId = trackedData.meshletRendererEntityId;
                if (entityId.Equals(EntityId.None))
                    continue;

                RegisterOrUpdate(primitiveScene, trackedData, rendererResources[rendererIndex]);
                m_CurrentPrimitiveIds.Add(entityId);
            }

            for (int index = 0; index < m_RemovedPrimitiveIds.Count; index++)
            {
                EntityId entityId = m_RemovedPrimitiveIds[index];
                if (!m_CurrentPrimitiveIds.Contains(entityId))
                    primitiveScene.Remove(entityId);
            }
        }

        private void ApplyChange(
            VividPrimitiveScene primitiveScene,
            VividMeshletRendererDatabase database,
            in VividMeshletRendererChange change)
        {
            if ((change.Flags & VividMeshletRendererChangeFlags.Removed) != 0
                || !database.TryGetRendererData(change.EntityId, out VividMeshletRendererRenderData trackedData)
                || !database.TryGetRendererResources(change.EntityId, out VividMeshletRendererResources trackedResources))
            {
                primitiveScene.Remove(change.EntityId);
                return;
            }

            uint previousStaticShadowRevision = primitiveScene.StaticShadowRevision;
            uint previousDynamicShadowRevision = primitiveScene.DynamicShadowRevision;
            RegisterOrUpdate(primitiveScene, trackedData, trackedResources);
            if ((change.Flags & VividMeshletRendererChangeFlags.Resources) != 0
                && primitiveScene.StaticShadowRevision == previousStaticShadowRevision
                && primitiveScene.DynamicShadowRevision == previousDynamicShadowRevision)
            {
                primitiveScene.InvalidateShadowCaster(change.EntityId);
            }
        }

        private void RegisterOrUpdate(
            VividPrimitiveScene primitiveScene,
            in VividMeshletRendererRenderData trackedData,
            in VividMeshletRendererResources trackedResources)
        {
            VividPrimitiveHandle candidateHandle = trackedResources.MeshletRenderer != null
                ? trackedResources.MeshletRenderer.primitiveHandle
                : trackedResources.Terrain != null
                    ? trackedResources.Terrain.primitiveHandle
                    : VividPrimitiveHandle.Invalid;
            RegisterOrUpdateWithCandidateHandle(primitiveScene, candidateHandle, in trackedData, in trackedResources);
        }

        private VividPrimitiveHandle RegisterOrUpdateWithCandidateHandle(
            VividPrimitiveScene primitiveScene,
            VividPrimitiveHandle candidateHandle,
            in VividMeshletRendererRenderData trackedData,
            in VividMeshletRendererResources trackedResources)
        {
            m_SectionDescriptors.Clear();
            int sectionCount = Mathf.Max(0, trackedData.subMeshCount);
            for (int sourceSectionIndex = 0; sourceSectionIndex < sectionCount; sourceSectionIndex++)
            {
                VividMeshletCollectionAsset geometry = GetArrayValue(
                    trackedResources.MeshletCollections,
                    sourceSectionIndex);
                GPUDrivenMaterialProxy materialProxy = GetClampedArrayValue(
                    trackedResources.MaterialProxies,
                    sourceSectionIndex);
                Material material = GetClampedArrayValue(
                    trackedResources.SharedMaterials,
                    sourceSectionIndex);
                VividPrimitiveResourceKey geometryKey = CreateGeometryKey(
                    geometry,
                    trackedResources.IsTerrain);
                VividPrimitiveResourceKey materialKey = CreateMaterialKey(
                    trackedData.meshletRendererEntityId,
                    trackedResources,
                    materialProxy,
                    material,
                    sourceSectionIndex);
                VividPrimitiveDrawSectionFlags sectionFlags = geometryKey.IsValid
                    ? VividPrimitiveDrawSectionFlags.Valid
                    : VividPrimitiveDrawSectionFlags.None;
                if (trackedResources.IsTerrain)
                    sectionFlags |= VividPrimitiveDrawSectionFlags.Terrain;
                Bounds localBounds = trackedResources.LocalBounds != null
                    && sourceSectionIndex < trackedResources.LocalBounds.Length
                    ? trackedResources.LocalBounds[sourceSectionIndex]
                    : trackedData.localBounds;
                float wpoPaddingWS = Mathf.Max(
                    trackedData.worldPositionOffsetPadding,
                    VividSlabProgramDescriptor.ResolveMaterialWorldPositionOffsetPadding(material));
                float wpoDisableDistance = VividSlabProgramDescriptor.CombineWorldPositionOffsetDisableDistance(
                    trackedData.worldPositionOffsetDisableDistance,
                    VividSlabProgramDescriptor.ResolveMaterialWorldPositionOffsetDisableDistance(material));
                m_SectionDescriptors.Add(new VividPrimitiveDrawSectionDescriptor(
                    sourceSectionIndex,
                    geometryKey,
                    materialKey,
                    sectionFlags,
                    localBounds,
                    wpoPaddingWS,
                    1.0f,
                    wpoDisableDistance));
            }

            if (!candidateHandle.IsValid)
            {
                candidateHandle = trackedResources.MeshletRenderer != null
                    ? trackedResources.MeshletRenderer.primitiveHandle
                    : trackedResources.Terrain != null
                        ? trackedResources.Terrain.primitiveHandle
                        : VividPrimitiveHandle.Invalid;
            }

            VividPrimitiveHandle handle = primitiveScene.RegisterOrUpdate(
                candidateHandle,
                new VividPrimitiveSourceDescriptor(
                    trackedData.meshletRendererEntityId,
                    trackedData.objectToWorldMatrix,
                    trackedData.worldToObjectMatrix,
                    trackedData.worldBounds,
                    trackedData.renderingLayerMask,
                    trackedData.cameraLayerMask,
                    ExtractPassMask(trackedData.shadowCastingMode),
                    ExtractPrimitiveFlags(trackedData, trackedResources.IsTerrain),
                    m_SectionDescriptors,
                    trackedData.shaderUserValue));
            if (trackedResources.MeshletRenderer != null)
                trackedResources.MeshletRenderer.NotifyPrimitiveHandleAssigned(handle);
            if (trackedResources.Terrain != null)
                trackedResources.Terrain.NotifyPrimitiveHandleAssigned(handle);
            return handle;
        }

        internal static void RebuildLegacyBridge(
            VividPrimitiveScene primitiveScene,
            VividGPUDrivenSceneData legacySceneData)
        {
            using (s_RebuildLegacyBridgeMarker.Auto())
            {
                primitiveScene.InvalidateLegacyResourcePayloads();
                primitiveScene.ResizeLegacyInstanceMappings(legacySceneData.InstanceCount);
                primitiveScene.BeginDrawSetSourceRebuild();
                IReadOnlyList<VividGPUDrivenInstanceSourceData> sources = legacySceneData.InstanceSources;
                int sourceCount = Mathf.Min(legacySceneData.InstanceCount, sources.Count);
                for (int instanceIndex = 0; instanceIndex < legacySceneData.InstanceCount; instanceIndex++)
                {
                    VividLegacyInstanceMappingData mapping = CreateInvalidLegacyMapping();
                    if (instanceIndex < sourceCount)
                    {
                        VividGPUDrivenInstanceSourceData source = sources[instanceIndex];
                        VividInstanceData legacyInstance = legacySceneData.Instances[instanceIndex];
                        VividPrimitiveResourceKey geometryKey = CreateGeometryKey(source);
                        VividPrimitiveResourceKey materialKey = CreateMaterialKey(source);
                        primitiveScene.UpdateGeometryPayload(geometryKey, legacyInstance);
                        bool hasLegacyMaterial = legacyInstance.MaterialIndex < (uint) legacySceneData.MaterialCount;
                        VividMaterialData legacyMaterial = hasLegacyMaterial
                            ? legacySceneData.Materials[(int) legacyInstance.MaterialIndex]
                            : default;
                        if (hasLegacyMaterial)
                        {
                            primitiveScene.UpdateMaterialPayload(
                                materialKey,
                                legacyInstance.MaterialIndex,
                                legacyMaterial);
                        }

                        if (primitiveScene.TryGetAbsoluteDrawSectionIndex(
                            source.PrimitiveEntityId,
                            source.SourceSectionIndex,
                            out VividPrimitiveHandle primitiveHandle,
                            out int drawSectionIndex))
                        {
                            mapping = new VividLegacyInstanceMappingData
                            {
                                PrimitiveIndex = (uint) primitiveHandle.Index,
                                PrimitiveGeneration = primitiveHandle.Generation,
                                DrawSectionIndex = (uint) drawSectionIndex,
                                Flags = 1u,
                            };

                            if (hasLegacyMaterial
                                && primitiveScene.IsDrawSectionRenderable(drawSectionIndex))
                            {
                                primitiveScene.SetDrawSetSource(
                                    drawSectionIndex,
                                    new VividPrimitiveDrawSourceData
                                    {
                                        PrimitiveHandle = primitiveHandle,
                                        AbsoluteDrawSectionIndex = (uint) drawSectionIndex,
                                        LegacyInstanceIndex = (uint) instanceIndex,
                                        RendererListID = legacyMaterial.RendererListID,
                                        Flags = VividPrimitiveDrawSourceFlags.Valid,
                                    });
                            }
                        }
                    }
                    primitiveScene.SetLegacyInstanceMapping(instanceIndex, mapping);
                }
            }
        }

        private static VividPrimitiveFlags ExtractPrimitiveFlags(
            in VividMeshletRendererRenderData trackedData,
            bool isTerrain)
        {
            VividMeshletRendererFlags rendererFlags = trackedData.flags;
            VividPrimitiveFlags flags = VividPrimitiveFlags.None;
            if ((rendererFlags & VividMeshletRendererFlags.Valid) != 0)
                flags |= VividPrimitiveFlags.Valid;
            if ((rendererFlags & VividMeshletRendererFlags.Static) != 0
                && (rendererFlags & VividMeshletRendererFlags.Skinned) == 0)
                flags |= VividPrimitiveFlags.Static;
            if ((rendererFlags & VividMeshletRendererFlags.Skinned) != 0)
                flags |= VividPrimitiveFlags.Skinned;
            if ((rendererFlags & VividMeshletRendererFlags.ReceiveShadows) != 0)
                flags |= VividPrimitiveFlags.ReceiveShadows;
            if (trackedData.motionVectorGenerationMode == UnityEngine.MotionVectorGenerationMode.Object)
                flags |= VividPrimitiveFlags.ObjectMotion;
            else if (trackedData.motionVectorGenerationMode == UnityEngine.MotionVectorGenerationMode.ForceNoMotion)
                flags |= VividPrimitiveFlags.ForceNoMotion;
            if (trackedData.shadowCastingMode == ShadowCastingMode.TwoSided)
                flags |= VividPrimitiveFlags.TwoSidedShadows;
            if (isTerrain)
                flags |= VividPrimitiveFlags.Terrain;

            bool disabled = (rendererFlags & VividMeshletRendererFlags.ActiveInHierarchy) == 0
                || (rendererFlags & VividMeshletRendererFlags.Enabled) == 0
                || (rendererFlags & VividMeshletRendererFlags.SourceRendererEnabled) == 0;
            if (disabled)
                flags |= VividPrimitiveFlags.Disabled;
            if (trackedData.objectToWorldMatrix.determinant < 0.0f)
                flags |= VividPrimitiveFlags.FlipWindingOrder;
            return flags;
        }

        private static VividInstancePassMask ExtractPassMask(ShadowCastingMode shadowCastingMode)
        {
            return shadowCastingMode switch
            {
                ShadowCastingMode.Off => VividInstancePassMask.Main,
                ShadowCastingMode.On => VividInstancePassMask.Main | VividInstancePassMask.Shadows,
                ShadowCastingMode.TwoSided => VividInstancePassMask.Main | VividInstancePassMask.Shadows,
                ShadowCastingMode.ShadowsOnly => VividInstancePassMask.Shadows,
                _ => VividInstancePassMask.Main,
            };
        }

        private static VividPrimitiveResourceKey CreateGeometryKey(
            VividMeshletCollectionAsset geometry,
            bool isTerrain)
        {
            if (geometry == null)
                return VividPrimitiveResourceKey.Invalid;
            return new VividPrimitiveResourceKey(
                isTerrain
                    ? VividPrimitiveResourceDomain.TerrainGeometry
                    : VividPrimitiveResourceDomain.MeshletGeometry,
                geometry.GetEntityId(),
                EntityId.None,
                -1);
        }

        private static VividPrimitiveResourceKey CreateMaterialKey(
            EntityId primitiveEntityId,
            in VividMeshletRendererResources resources,
            GPUDrivenMaterialProxy materialProxy,
            Material material,
            int sourceSectionIndex)
        {
            if (resources.IsTerrain)
            {
                return new VividPrimitiveResourceKey(
                    VividPrimitiveResourceDomain.TerrainMaterial,
                    primitiveEntityId,
                    EntityId.None,
                    -1);
            }
            if (materialProxy != null)
            {
                return new VividPrimitiveResourceKey(
                    VividPrimitiveResourceDomain.MaterialProxy,
                    materialProxy.GetEntityId(),
                    EntityId.None,
                    -1);
            }
            if (material != null)
            {
                return new VividPrimitiveResourceKey(
                    VividPrimitiveResourceDomain.UnityMaterial,
                    material.GetEntityId(),
                    EntityId.None,
                    -1);
            }
            return new VividPrimitiveResourceKey(
                VividPrimitiveResourceDomain.MissingMaterial,
                EntityId.None,
                primitiveEntityId,
                sourceSectionIndex);
        }

        private static VividPrimitiveResourceKey CreateGeometryKey(
            in VividGPUDrivenInstanceSourceData source)
        {
            if (source.GeometryEntityId.Equals(EntityId.None))
                return VividPrimitiveResourceKey.Invalid;
            return new VividPrimitiveResourceKey(
                (source.Flags & VividGPUDrivenInstanceSourceFlags.TerrainGeometry) != 0
                    ? VividPrimitiveResourceDomain.TerrainGeometry
                    : VividPrimitiveResourceDomain.MeshletGeometry,
                source.GeometryEntityId,
                EntityId.None,
                -1);
        }

        private static VividPrimitiveResourceKey CreateMaterialKey(
            in VividGPUDrivenInstanceSourceData source)
        {
            if ((source.Flags & VividGPUDrivenInstanceSourceFlags.TerrainMaterial) != 0
                && !source.MaterialEntityId.Equals(EntityId.None))
            {
                return new VividPrimitiveResourceKey(
                    VividPrimitiveResourceDomain.TerrainMaterial,
                    source.MaterialEntityId,
                    EntityId.None,
                    -1);
            }
            if ((source.Flags & VividGPUDrivenInstanceSourceFlags.MaterialProxy) != 0
                && !source.MaterialEntityId.Equals(EntityId.None))
            {
                return new VividPrimitiveResourceKey(
                    VividPrimitiveResourceDomain.MaterialProxy,
                    source.MaterialEntityId,
                    EntityId.None,
                    -1);
            }
            if ((source.Flags & VividGPUDrivenInstanceSourceFlags.MissingMaterial) == 0
                && !source.MaterialEntityId.Equals(EntityId.None))
            {
                return new VividPrimitiveResourceKey(
                    VividPrimitiveResourceDomain.UnityMaterial,
                    source.MaterialEntityId,
                    EntityId.None,
                    -1);
            }
            return new VividPrimitiveResourceKey(
                VividPrimitiveResourceDomain.MissingMaterial,
                EntityId.None,
                source.PrimitiveEntityId,
                source.SourceSectionIndex);
        }

        private static VividLegacyInstanceMappingData CreateInvalidLegacyMapping()
        {
            return new VividLegacyInstanceMappingData
            {
                PrimitiveIndex = VividPrimitiveScene.InvalidIndex,
                PrimitiveGeneration = 0u,
                DrawSectionIndex = VividPrimitiveScene.InvalidIndex,
                Flags = 0u,
            };
        }

        private static T GetArrayValue<T>(T[] values, int index)
            where T : UnityEngine.Object
        {
            return values != null && (uint) index < (uint) values.Length ? values[index] : null;
        }

        private static T GetClampedArrayValue<T>(T[] values, int index)
            where T : UnityEngine.Object
        {
            if (values == null || values.Length == 0)
                return null;
            return values[Mathf.Clamp(index, 0, values.Length - 1)];
        }

        private sealed class EntityIdComparer : IEqualityComparer<EntityId>
        {
            public bool Equals(EntityId x, EntityId y)
            {
                return EntityId.ToULong(x) == EntityId.ToULong(y);
            }

            public int GetHashCode(EntityId obj)
            {
                return EntityId.ToULong(obj).GetHashCode();
            }
        }
    }
}
