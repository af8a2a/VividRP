using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.PrimitiveScene;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace VividRP.Runtime.GPUDriven
{
    internal sealed class VividGPUDrivenSceneDataBuilder
    {
        private static readonly int s_BaseColorPropertyId = Shader.PropertyToID("_BaseColor");
        private static readonly int s_BaseMapPropertyId = Shader.PropertyToID("_BaseMap");
        private static readonly int s_MainTexPropertyId = Shader.PropertyToID("_MainTex");
        private static readonly int s_BumpMapPropertyId = Shader.PropertyToID("_BumpMap");
        private static readonly int s_BumpScalePropertyId = Shader.PropertyToID("_BumpScale");
        private static readonly int s_MetallicPropertyId = Shader.PropertyToID("_Metallic");
        private static readonly int s_SmoothnessPropertyId = Shader.PropertyToID("_Smoothness");
        private static readonly int s_MetallicRemapMinPropertyId = Shader.PropertyToID("_MetallicRemapMin");
        private static readonly int s_MetallicRemapMaxPropertyId = Shader.PropertyToID("_MetallicRemapMax");
        private static readonly int s_SmoothnessRemapMinPropertyId = Shader.PropertyToID("_SmoothnessRemapMin");
        private static readonly int s_SmoothnessRemapMaxPropertyId = Shader.PropertyToID("_SmoothnessRemapMax");
        private static readonly int s_AORemapMinPropertyId = Shader.PropertyToID("_AORemapMin");
        private static readonly int s_AORemapMaxPropertyId = Shader.PropertyToID("_AORemapMax");
        private static readonly int s_RMOMapPropertyId = Shader.PropertyToID("_RMOMap");
        private static readonly int s_MetallicGlossMapPropertyId = Shader.PropertyToID("_MetallicGlossMap");
        private static readonly int s_RoughnessMapPropertyId = Shader.PropertyToID("_RoughnessMap");
        private static readonly int s_MaskMapPropertyId = Shader.PropertyToID("_MaskMap");
        private static readonly int s_EmissionColorPropertyId = Shader.PropertyToID("_EmissionColor");
        private static readonly int s_AlphaClipPropertyId = Shader.PropertyToID("_AlphaClip");
        private static readonly int s_CutoffPropertyId = Shader.PropertyToID("_Cutoff");
        private static readonly int s_CullPropertyId = Shader.PropertyToID("_Cull");
        private static readonly int s_SpecularIORPropertyId = Shader.PropertyToID("_SpecularIOR");
        private static readonly int s_ClearCoatMaskPropertyId = Shader.PropertyToID("_ClearCoatMask");
        private static readonly int s_ClearCoatSmoothnessPropertyId = Shader.PropertyToID("_ClearCoatSmoothness");
        private const string StandardLitShaderName = "VividRP/Material/Archived/StandardLit (Archived)";
        private const string StandardLitSlabShaderName = "VividRP/Material/StandardLitSlab";
        private const string SimpleForwardShaderName = "VividRP/Material/Archived/SimpleForward (Archived)";
        private static readonly EntityIdComparer s_EntityIdComparer = new();
        private static readonly EntityIdSubMeshIndexComparer s_EntityIdSubMeshIndexComparer = new();

        private readonly Dictionary<EntityId, int> m_MaterialIndexByObjectId = new(s_EntityIdComparer);
        private readonly Dictionary<EntityId, MaterialMetadata> m_MaterialMetadataByObjectId = new(s_EntityIdComparer);
        private readonly Dictionary<EntityId, uint> m_FallbackMaterialRevisionByObjectId = new(s_EntityIdComparer);
        private readonly Dictionary<EntityId, MeshletAssetMetadata> m_MeshMetadataByObjectId = new(s_EntityIdComparer);
        private readonly Dictionary<VividMeshLODGroup, uint> m_MeshLODGroupIndices = new();
        private uint[] m_MeshLODGroupRemap = Array.Empty<uint>();
        private readonly VividMeshLODGroupQuantizer m_MeshLODGroupQuantizer = new();
        private readonly HashSet<EntityId> m_PreviousReferencedMeshletAssetIds = new(s_EntityIdComparer);
        private readonly HashSet<EntityId> m_CurrentReferencedMeshletAssetIds = new(s_EntityIdComparer);
        private readonly HashSet<EntityId> m_PreviousReferencedMaterialProxyIds = new(s_EntityIdComparer);
        private readonly HashSet<EntityId> m_CurrentReferencedMaterialProxyIds = new(s_EntityIdComparer);
        private readonly HashSet<EntityId> m_PreviousReferencedFallbackMaterialIds = new(s_EntityIdComparer);
        private readonly HashSet<EntityId> m_CurrentReferencedFallbackMaterialIds = new(s_EntityIdComparer);
        private readonly HashSet<EntityId> m_PreviousReferencedTerrainDataIds = new(s_EntityIdComparer);
        private readonly HashSet<EntityId> m_CurrentReferencedTerrainDataIds = new(s_EntityIdComparer);
        private readonly HashSet<EntityId> m_ChangedMeshletAssetIds = new(s_EntityIdComparer);
        private readonly HashSet<EntityId> m_ChangedMaterialProxyIds = new(s_EntityIdComparer);
        private readonly HashSet<EntityId> m_ChangedFallbackMaterialIds = new(s_EntityIdComparer);
        private readonly HashSet<EntityId> m_ChangedTerrainDataIds = new(s_EntityIdComparer);
        private readonly HashSet<EntityId> m_ChangedShadowSourceIds = new(s_EntityIdComparer);
        private Dictionary<(EntityId entityId, int subMeshIndex), VividGPUDrivenInstanceSourceData>
            m_PreviousShadowSources = new(s_EntityIdSubMeshIndexComparer);
        private Dictionary<(EntityId entityId, int subMeshIndex), VividGPUDrivenInstanceSourceData>
            m_CurrentShadowSources = new(s_EntityIdSubMeshIndexComparer);
        private bool m_ShadowChangesRequireFullRefresh;
        private readonly HashSet<(EntityId entityId, int subMeshIndex)> m_MissingProxyWarningKeys = new(s_EntityIdSubMeshIndexComparer);
        private readonly List<VividMeshletCollectionAsset> m_CurrentReferencedMeshletAssets = new();
        private static bool s_MeshDestructionTrackerRegistered;

        private readonly List<VividMeshletCollectionAsset> m_TrackedMeshletAssets = new();
        private readonly List<GPUDrivenMaterialProxy> m_CurrentReferencedMaterialProxies = new();
        private readonly List<GPUDrivenMaterialProxy> m_TrackedMaterialProxies = new();
        private readonly List<GPUDrivenMaterialProxy> m_TrackedProxiesWithMutableExternalDeps = new();
        private readonly List<FallbackMaterialReference> m_CurrentReferencedFallbackMaterials = new();
        private readonly List<FallbackMaterialReference> m_TrackedFallbackMaterials = new();
        private readonly List<VividTerrainData> m_CurrentReferencedTerrainData = new();
        private readonly List<VividTerrainData> m_TrackedTerrainData = new();
        private readonly List<bool> m_RendererRenderability = new();
        private readonly Dictionary<EntityId, bool> m_MaterialProxyRenderabilityByObjectId = new(s_EntityIdComparer);
        private MaterialProgramCatalogAsset m_RenderabilityFrozenCatalog;
        private bool m_HasRenderabilityFrozenCatalog;
        private bool m_HasCachedRenderabilitySnapshot;
        private bool m_RenderabilityHasTerrain;
        private uint m_RenderabilityDatabaseStructureRevision;
        private uint m_RenderabilityDatabaseResourceRevision;
        private uint m_RenderabilityMeshletGlobalContentRevision;
        private uint m_RenderabilityProxyGlobalRevision;
        private uint m_RenderabilityDualSlabGlobalRevision;
        private uint m_RenderabilityGraphGlobalContentRevision;
        private uint m_RenderabilityFrozenCatalogGlobalRevision;
        private uint m_RenderabilityMeshDestructionRevision;
        private readonly List<VividInstanceData> m_PreviousInstanceData = new();
        private static readonly Dictionary<Shader, bool> s_SimpleForwardShaderMatchCache = new();
        private static Shader s_SimpleForwardShader;
        private static bool s_SimpleForwardShaderResolved;
        private bool m_HasBuiltStaticData;
        private IGPUDrivenTextureBackend m_PreviousTextureBackend;
        private uint m_PreviousSurfaceBindingRevision;
        private uint m_PreviousDatabaseStructureRevision;
        private uint m_PreviousDatabaseResourceRevision;
        private uint m_PreviousDatabaseInstanceRevision;
        private uint m_PreviousMeshletAssetGlobalContentRevision;
        private uint m_PreviousProxyGlobalRevision;
        private uint m_PreviousDualSlabGlobalRevision;
        private uint m_PreviousGraphGlobalContentRevision;
        private uint m_PreviousVirtualTextureGlobalContentRevision;
        private uint m_PreviousFrozenCatalogGlobalRevision;
        private bool m_PreviousGeometryStreamingEnabled;
        private uint m_PreviousGeometryStreamingResidencyRevision;
        private VividGeometryStreamingManager m_ActiveGeometryStreamingManager;
        private bool m_ActiveGeometryStreamingEnabled;
        private int m_ActiveGeometryStreamingFrameIndex;

        public bool Build(
            VividGPUDrivenSceneData sceneData,
            VividMeshletRendererDatabase database,
            IGPUDrivenTextureBackend textureBackend
        )
        {
            return Build(sceneData, database, textureBackend, out _);
        }

        public bool Build(
            VividGPUDrivenSceneData sceneData,
            VividMeshletRendererDatabase database,
            IGPUDrivenTextureBackend textureBackend,
            out bool materialDataChanged
        )
        {
            return Build(sceneData, database, textureBackend, out materialDataChanged, out _);
        }

        public bool Build(
            VividGPUDrivenSceneData sceneData,
            VividMeshletRendererDatabase database,
            IGPUDrivenTextureBackend textureBackend,
            out bool materialDataChanged,
            out bool instanceDataChanged
        )
        {
            return Build(
                sceneData,
                database,
                textureBackend,
                out materialDataChanged,
                out instanceDataChanged,
                skipInstanceOnlyRebuild: false);
        }

        internal bool Build(
            VividGPUDrivenSceneData sceneData,
            VividMeshletRendererDatabase database,
            IGPUDrivenTextureBackend textureBackend,
            out bool materialDataChanged,
            out bool instanceDataChanged,
            bool skipInstanceOnlyRebuild,
            VividGeometryStreamingManager geometryStreamingManager = null,
            bool enableGeometryStreaming = false,
            int frameIndex = 0
        )
        {
            if (sceneData == null)
            {
                throw new ArgumentNullException(nameof(sceneData));
            }

            if (database == null)
            {
                throw new ArgumentNullException(nameof(database));
            }

            if (textureBackend == null)
            {
                throw new ArgumentNullException(nameof(textureBackend));
            }

            bool effectiveStreamingEnabled = enableGeometryStreaming && geometryStreamingManager != null;
            uint currentStreamingRevision = effectiveStreamingEnabled
                ? geometryStreamingManager.ResidencyRevision
                : 0u;
            bool streamingStateChanged = m_PreviousGeometryStreamingEnabled != effectiveStreamingEnabled
                || (effectiveStreamingEnabled && m_PreviousGeometryStreamingResidencyRevision != currentStreamingRevision);

            m_ActiveGeometryStreamingManager = effectiveStreamingEnabled ? geometryStreamingManager : null;
            m_ActiveGeometryStreamingEnabled = effectiveStreamingEnabled;
            m_ActiveGeometryStreamingFrameIndex = frameIndex;

            m_ChangedMeshletAssetIds.Clear();
            m_ChangedMaterialProxyIds.Clear();
            m_ChangedFallbackMaterialIds.Clear();
            m_ChangedTerrainDataIds.Clear();
            m_ChangedShadowSourceIds.Clear();
            // Share validation within this build, including a failed skip check's
            // subsequent rebuild. Revalidate next time so invalid proxies can recover
            // and graph/catalog/content changes do not need a separate cache key.
            m_RenderabilityFrozenCatalog = null;
            m_HasRenderabilityFrozenCatalog = false;
            // Global changes cannot be explained by any object's resource journal.
            m_ShadowChangesRequireFullRefresh = !m_HasBuiltStaticData
                || streamingStateChanged
                || !ReferenceEquals(m_PreviousTextureBackend, textureBackend)
                || m_PreviousSurfaceBindingRevision != textureBackend.BindingRevision;

            if (!streamingStateChanged && CanSkipBuild(database, textureBackend, skipInstanceOnlyRebuild))
            {
                materialDataChanged = false;
                instanceDataChanged = false;
                return false;
            }

            bool staticDataChanged = !m_HasBuiltStaticData || streamingStateChanged;
            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataCollectReferencesMarker.Auto())
            {
                UpdateRendererRenderability(database);
                CollectReferencedMeshletAssetIds(database);
                CollectReferencedMaterialProxyIds(database);
                CollectReferencedTerrainDataIds(database);
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataDetectChangesMarker.Auto())
            {
                if (!staticDataChanged && !AreEntityIdSetsEqual(m_CurrentReferencedMeshletAssetIds, m_PreviousReferencedMeshletAssetIds))
                {
                    staticDataChanged = true;
                }

                bool meshletAssetVersionsChanged =
                    HasTrackedMeshletAssetVersionChanges(database);
                if (!staticDataChanged && meshletAssetVersionsChanged)
                    staticDataChanged = true;

                materialDataChanged = staticDataChanged
                                      || !ReferenceEquals(m_PreviousTextureBackend, textureBackend);
                if (!materialDataChanged && !AreEntityIdSetsEqual(m_CurrentReferencedMaterialProxyIds, m_PreviousReferencedMaterialProxyIds))
                {
                    materialDataChanged = true;
                }

                bool materialProxyVersionsChanged =
                    HasTrackedMaterialProxyVersionChanges(database, textureBackend);
                if (!materialDataChanged && materialProxyVersionsChanged)
                    materialDataChanged = true;

                if (!materialDataChanged && !AreEntityIdSetsEqual(m_CurrentReferencedFallbackMaterialIds, m_PreviousReferencedFallbackMaterialIds))
                {
                    materialDataChanged = true;
                }

                bool fallbackMaterialsChanged = HaveFallbackMaterialsChanged(
                    m_CurrentReferencedFallbackMaterials);
                if (!materialDataChanged && fallbackMaterialsChanged)
                    materialDataChanged = true;

                if (!materialDataChanged && !AreEntityIdSetsEqual(m_CurrentReferencedTerrainDataIds, m_PreviousReferencedTerrainDataIds))
                {
                    materialDataChanged = true;
                }

                bool terrainMaterialVersionsChanged =
                    HasTrackedTerrainMaterialVersionChanges(database);
                if (!materialDataChanged && terrainMaterialVersionsChanged)
                    materialDataChanged = true;

                if (!materialDataChanged && m_PreviousSurfaceBindingRevision != textureBackend.BindingRevision)
                {
                    materialDataChanged = true;
                }
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataClearSceneMarker.Auto())
            {
                if (staticDataChanged)
                {
                    sceneData.Clear();
                    m_MeshMetadataByObjectId.Clear();
                    m_MeshLODGroupIndices.Clear();
                    m_MaterialMetadataByObjectId.Clear();
                }
                else if (materialDataChanged)
                {
                    sceneData.ClearDynamic();
                    m_MaterialMetadataByObjectId.Clear();
                }
                else
                {
                    sceneData.ClearInstances();
                }

                m_MaterialIndexByObjectId.Clear();
            }

            IGPUDrivenTextureBindingLifecycle bindingLifecycle = materialDataChanged
                ? textureBackend as IGPUDrivenTextureBindingLifecycle
                : null;
            bindingLifecycle?.BeginSurfaceBindingUpdate();
            try
            {
                if (staticDataChanged)
                    ReserveMeshletSceneCapacity(sceneData);
                using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataAppendRenderersMarker.Auto())
                {
                    IReadOnlyList<VividMeshletRendererRenderData> rendererData = database.rendererData;
                    IReadOnlyList<VividMeshletRendererResources> rendererResources = database.rendererResources;
                    int rendererCount = Mathf.Min(rendererData.Count, rendererResources.Count);

                    for (int rendererIndex = 0; rendererIndex < rendererCount; rendererIndex++)
                    {
                        if (!m_RendererRenderability[rendererIndex])
                        {
                            continue;
                        }

                        AppendRendererSceneData(
                            sceneData,
                            rendererData[rendererIndex],
                            rendererResources[rendererIndex],
                            textureBackend
                        );
                    }
                }

                if (staticDataChanged)
                    m_MeshLODGroupQuantizer.Build(sceneData.MutableMeshLODNodes, sceneData.MutableMeshLODGroups,
                        sceneData.MutablePackedMeshLODGroups, sceneData.MutableMeshLODGroupOverflow);
                bindingLifecycle?.EndSurfaceBindingUpdate();
            }
            catch
            {
                bindingLifecycle?.CancelSurfaceBindingUpdate();
                // Renderability and scene buffers may already reflect the failed
                // attempt while dependency snapshots are committed only below.
                // Force the next frame through a complete rebuild.
                m_HasBuiltStaticData = false;
                m_HasCachedRenderabilitySnapshot = false;
                throw;
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataInstanceDiffMarker.Auto())
            {
                instanceDataChanged = !AreInstanceDataListsEqual(sceneData.MutableInstances, m_PreviousInstanceData);
                UpdatePreviousInstanceData(sceneData.MutableInstances);
                TrackShadowSourceChanges(sceneData.InstanceSources);
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataSwapReferencesMarker.Auto())
            {
                SwapReferencedMeshletAssetIds();
                SwapReferencedMaterialProxyIds();
                SwapReferencedFallbackMaterialIds();
                SwapReferencedTerrainDataIds();
                UpdateTrackedDependencies(textureBackend);
            }
            m_HasBuiltStaticData = true;
            m_PreviousTextureBackend = textureBackend;
            m_PreviousSurfaceBindingRevision = textureBackend.BindingRevision;
            m_PreviousDatabaseStructureRevision = database.StructureRevision;
            m_PreviousDatabaseResourceRevision = database.ResourceRevision;
            m_PreviousDatabaseInstanceRevision = database.InstanceRevision;
            m_PreviousMeshletAssetGlobalContentRevision = VividMeshletCollectionAsset.GlobalContentRevision;
            m_PreviousGeometryStreamingEnabled = effectiveStreamingEnabled;
            m_PreviousGeometryStreamingResidencyRevision = effectiveStreamingEnabled
                ? geometryStreamingManager.ResidencyRevision
                : 0u;
            CaptureTrackedMaterialProxyRevisions();
            return staticDataChanged;
        }

        internal void InvalidateChangedShadowCasters(
            VividPrimitiveScene primitiveScene,
            VividMeshletRendererDatabase database,
            VividPrimitiveSceneAdapter adapter)
        {
            bool requiresFullRefresh = m_ShadowChangesRequireFullRefresh;
            foreach (EntityId sourceId in m_ChangedShadowSourceIds)
            {
                // A different object's journal or tracked content does not cover
                // this source disappearing, appearing, or changing its resources.
                if (!adapter.LastSyncCoveredResourceChange(sourceId))
                {
                    requiresFullRefresh = true;
                    break;
                }
            }
            if (requiresFullRefresh)
            {
                primitiveScene.InvalidateAllShadows();
                return;
            }

            bool hasTrackedContentChanges = m_ChangedMeshletAssetIds.Count > 0
                || m_ChangedMaterialProxyIds.Count > 0
                || m_ChangedFallbackMaterialIds.Count > 0
                || m_ChangedTerrainDataIds.Count > 0;
            if (!hasTrackedContentChanges)
                return;

            IReadOnlyList<VividMeshletRendererRenderData> rendererData =
                database.rendererData;
            IReadOnlyList<VividMeshletRendererResources> rendererResources =
                database.rendererResources;
            int rendererCount = Mathf.Min(
                rendererData.Count,
                rendererResources.Count);
            for (int rendererIndex = 0;
                 rendererIndex < rendererCount;
                 rendererIndex++)
            {
                VividMeshletRendererResources resources =
                    rendererResources[rendererIndex];
                if (!ReferencesChangedShadowContent(resources))
                    continue;

                primitiveScene.InvalidateShadowCaster(
                    rendererData[rendererIndex].meshletRendererEntityId);
            }
        }

        internal void TrackShadowSourceChanges(
            IReadOnlyList<VividGPUDrivenInstanceSourceData> sources)
        {
            m_ChangedShadowSourceIds.Clear();
            m_CurrentShadowSources.Clear();
            for (int index = 0; index < sources.Count; index++)
            {
                VividGPUDrivenInstanceSourceData source = sources[index];
                var key = (source.PrimitiveEntityId, source.SourceSectionIndex);
                if (!m_PreviousShadowSources.TryGetValue(key, out var previous)
                    || EntityId.ToULong(previous.GeometryEntityId) != EntityId.ToULong(source.GeometryEntityId)
                    || EntityId.ToULong(previous.MaterialEntityId) != EntityId.ToULong(source.MaterialEntityId)
                    || previous.Flags != source.Flags)
                {
                    m_ChangedShadowSourceIds.Add(source.PrimitiveEntityId);
                }
                m_CurrentShadowSources.Add(key, source);
            }
            foreach (var previous in m_PreviousShadowSources)
            {
                if (!m_CurrentShadowSources.ContainsKey(previous.Key))
                    m_ChangedShadowSourceIds.Add(previous.Value.PrimitiveEntityId);
            }

            // Own the snapshots: SceneData clears/rebuilds its source list in place.
            var scratch = m_PreviousShadowSources;
            m_PreviousShadowSources = m_CurrentShadowSources;
            m_CurrentShadowSources = scratch;
        }

        private bool ReferencesChangedShadowContent(
            in VividMeshletRendererResources resources)
        {
            if (resources.TerrainData != null
                && m_ChangedTerrainDataIds.Contains(
                    resources.TerrainData.GetEntityId()))
            {
                return true;
            }

            VividMeshletCollectionAsset[] meshletCollections =
                resources.MeshletCollections;
            for (int index = 0;
                 meshletCollections != null && index < meshletCollections.Length;
                 index++)
            {
                VividMeshletCollectionAsset asset = meshletCollections[index];
                if (asset != null
                    && m_ChangedMeshletAssetIds.Contains(asset.GetEntityId()))
                {
                    return true;
                }
            }

            GPUDrivenMaterialProxy[] materialProxies = resources.MaterialProxies;
            for (int index = 0;
                 materialProxies != null && index < materialProxies.Length;
                 index++)
            {
                GPUDrivenMaterialProxy materialProxy = materialProxies[index];
                if (materialProxy != null
                    && m_ChangedMaterialProxyIds.Contains(
                        materialProxy.GetEntityId()))
                {
                    return true;
                }
            }

            Material[] materials = resources.SharedMaterials;
            for (int index = 0;
                 materials != null && index < materials.Length;
                 index++)
            {
                Material material = materials[index];
                EntityId materialId = material != null
                    ? material.GetEntityId()
                    : EntityId.None;
                if (m_ChangedFallbackMaterialIds.Contains(materialId))
                    return true;
            }

            return false;
        }

        private bool CanSkipBuild(
            VividMeshletRendererDatabase database,
            IGPUDrivenTextureBackend textureBackend,
            bool skipInstanceOnlyRebuild)
        {
            using var canSkipBuildScope = RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataCanSkipBuildMarker.Auto();
            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataCanSkipBuildRevisionGateMarker.Auto())
            {
                if (!m_HasBuiltStaticData
                    || !ReferenceEquals(m_PreviousTextureBackend, textureBackend)
                    || m_PreviousDatabaseStructureRevision != database.StructureRevision
                    || m_PreviousDatabaseResourceRevision != database.ResourceRevision
                    || (!skipInstanceOnlyRebuild && m_PreviousDatabaseInstanceRevision != database.InstanceRevision)
                    || m_PreviousSurfaceBindingRevision != textureBackend.BindingRevision)
                {
                    return false;
                }
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataCanSkipBuildRenderabilityMarker.Auto())
            {
                if (HaveRendererRenderabilityChanged(database))
                    return false;
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataCanSkipBuildMeshletRevisionMarker.Auto())
            {
                if (HaveTrackedMeshletAssetsChanged())
                    return false;
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataCanSkipBuildProxyRevisionMarker.Auto())
            {
                if (HaveTrackedMaterialProxiesChanged(textureBackend))
                    return false;
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataCanSkipBuildFallbackRevisionMarker.Auto())
            {
                if (HaveFallbackMaterialsChanged(m_TrackedFallbackMaterials))
                    return false;
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataCanSkipBuildTerrainRevisionMarker.Auto())
            {
                return !HaveTrackedTerrainDataChanged();
            }
        }

        private bool HaveRendererRenderabilityChanged(
            VividMeshletRendererDatabase database)
        {
            IReadOnlyList<VividMeshletRendererRenderData> rendererData = database.rendererData;
            IReadOnlyList<VividMeshletRendererResources> rendererResources = database.rendererResources;
            int rendererCount = Mathf.Min(rendererData.Count, rendererResources.Count);
            if (rendererCount != m_RendererRenderability.Count)
            {
                return true;
            }

            FlushMeshDestructionUpdates();
            if (m_HasCachedRenderabilitySnapshot
                && !m_RenderabilityHasTerrain
                && m_RenderabilityDatabaseStructureRevision == database.StructureRevision
                && m_RenderabilityDatabaseResourceRevision == database.ResourceRevision
                && m_RenderabilityMeshletGlobalContentRevision == VividMeshletCollectionAsset.GlobalContentRevision
                && m_RenderabilityProxyGlobalRevision == GPUDrivenMaterialProxy.GlobalRevision
                && m_RenderabilityDualSlabGlobalRevision == GPUDrivenDualSlabMaterialDefinition.GlobalRevision
                && m_RenderabilityGraphGlobalContentRevision == MaterialGraphImportAsset.GlobalContentRevision
                && m_RenderabilityFrozenCatalogGlobalRevision == MaterialProgramCatalogAsset.GlobalRuntimeRevision
                && m_RenderabilityMeshDestructionRevision == AssetRevisionBus.GetDestructionRevision(VividTrackedAssetKind.Mesh))
            {
                return false;
            }

            bool hasTerrain = false;
            for (int rendererIndex = 0; rendererIndex < rendererCount; rendererIndex++)
            {
                VividMeshletRendererResources resources = rendererResources[rendererIndex];
                if (resources.IsTerrain)
                    hasTerrain = true;
                if (m_RendererRenderability[rendererIndex]
                    != IsRenderable(rendererData[rendererIndex], resources))
                {
                    return true;
                }
            }

            CaptureRenderabilitySnapshot(database, hasTerrain);
            return false;
        }

        private bool HaveTrackedMeshletAssetsChanged()
        {
            uint globalContentRevision = VividMeshletCollectionAsset.GlobalContentRevision;
            if (m_PreviousMeshletAssetGlobalContentRevision == globalContentRevision)
            {
                return false;
            }

            for (int assetIndex = 0; assetIndex < m_TrackedMeshletAssets.Count; assetIndex++)
            {
                VividMeshletCollectionAsset asset = m_TrackedMeshletAssets[assetIndex];
                if (asset == null
                    || !m_MeshMetadataByObjectId.TryGetValue(asset.GetEntityId(), out MeshletAssetMetadata metadata)
                    || metadata.AssetVersion != asset.ContentVersion)
                {
                    return true;
                }
            }

            m_PreviousMeshletAssetGlobalContentRevision = globalContentRevision;
            return false;
        }

        private bool HaveTrackedMaterialProxiesChanged(
            IGPUDrivenTextureBackend textureBackend)
        {
            uint proxyGlobalRevision = GPUDrivenMaterialProxy.GlobalRevision;
            uint dualSlabGlobalRevision = GPUDrivenDualSlabMaterialDefinition.GlobalRevision;
            uint graphGlobalContentRevision = MaterialGraphImportAsset.GlobalContentRevision;
            uint vtGlobalContentRevision = VividVirtualTextureAsset.GlobalContentRevision;
            uint catalogGlobalRevision = MaterialProgramCatalogAsset.GlobalRuntimeRevision;

            if (m_PreviousProxyGlobalRevision == proxyGlobalRevision
                && m_PreviousDualSlabGlobalRevision == dualSlabGlobalRevision
                && m_PreviousGraphGlobalContentRevision == graphGlobalContentRevision
                && m_PreviousVirtualTextureGlobalContentRevision == vtGlobalContentRevision
                && m_PreviousFrozenCatalogGlobalRevision == catalogGlobalRevision)
            {
                if (m_TrackedProxiesWithMutableExternalDeps.Count == 0)
                    return false;

                return HaveMaterialProxiesChanged(m_TrackedProxiesWithMutableExternalDeps, textureBackend);
            }

            if (HaveMaterialProxiesChanged(m_TrackedMaterialProxies, textureBackend))
                return true;

            m_PreviousProxyGlobalRevision = proxyGlobalRevision;
            m_PreviousDualSlabGlobalRevision = dualSlabGlobalRevision;
            m_PreviousGraphGlobalContentRevision = graphGlobalContentRevision;
            m_PreviousVirtualTextureGlobalContentRevision = vtGlobalContentRevision;
            m_PreviousFrozenCatalogGlobalRevision = catalogGlobalRevision;
            return false;
        }

        private bool HaveMaterialProxiesChanged(
            List<GPUDrivenMaterialProxy> proxies,
            IGPUDrivenTextureBackend textureBackend)
        {
            for (int proxyIndex = 0; proxyIndex < proxies.Count; proxyIndex++)
            {
                GPUDrivenMaterialProxy materialProxy = proxies[proxyIndex];
                if (materialProxy == null
                    || !m_MaterialMetadataByObjectId.TryGetValue(materialProxy.GetEntityId(), out MaterialMetadata metadata)
                    || metadata.Revision != ComputeMaterialProxyRevision(materialProxy, textureBackend))
                {
                    return true;
                }
            }

            return false;
        }

        private bool HaveTrackedTerrainDataChanged()
        {
            for (int terrainIndex = 0; terrainIndex < m_TrackedTerrainData.Count; terrainIndex++)
            {
                VividTerrainData terrainData = m_TrackedTerrainData[terrainIndex];
                if (terrainData == null
                    || !m_MaterialMetadataByObjectId.TryGetValue(terrainData.GetEntityId(), out MaterialMetadata metadata)
                    || metadata.Revision != ComputeTerrainMaterialRevision(terrainData))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool AreEntityIdSetsEqual(HashSet<EntityId> current, HashSet<EntityId> previous)
        {
            if (ReferenceEquals(current, previous))
            {
                return true;
            }

            if (current == null || previous == null || current.Count != previous.Count)
            {
                return false;
            }

            foreach (EntityId entityId in current)
            {
                if (!previous.Contains(entityId))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool AreInstanceDataListsEqual(
            List<VividInstanceData> currentInstanceData,
            List<VividInstanceData> previousInstanceData
        )
        {
            if (ReferenceEquals(currentInstanceData, previousInstanceData))
            {
                return true;
            }

            if (currentInstanceData == null || previousInstanceData == null || currentInstanceData.Count != previousInstanceData.Count)
            {
                return false;
            }

            for (int index = 0; index < currentInstanceData.Count; index++)
            {
                if (!InstanceDataEquals(currentInstanceData[index], previousInstanceData[index]))
                {
                    return false;
                }
            }

            return true;
        }

        private void UpdatePreviousInstanceData(List<VividInstanceData> currentInstanceData)
        {
            m_PreviousInstanceData.Clear();
            if (currentInstanceData is { Count: > 0 })
            {
                m_PreviousInstanceData.AddRange(currentInstanceData);
            }
        }

        private static bool InstanceDataEquals(in VividInstanceData lhs, in VividInstanceData rhs)
        {
            return Float4x4Equals(lhs.ObjectToWorldMatrix, rhs.ObjectToWorldMatrix)
                   && Float4x4Equals(lhs.WorldToObjectMatrix, rhs.WorldToObjectMatrix)
                   && Float4Equals(lhs.AABBMin, rhs.AABBMin)
                   && Float4Equals(lhs.AABBMax, rhs.AABBMax)
                   && lhs.TopMeshLODStartIndex == rhs.TopMeshLODStartIndex
                   && lhs.TotalMeshLODCount == rhs.TotalMeshLODCount
                   && lhs.MaterialIndex == rhs.MaterialIndex
                   && lhs.MeshLODLevelCount == rhs.MeshLODLevelCount
                   && lhs.LODErrorScale == rhs.LODErrorScale
                   && lhs.PassMask == rhs.PassMask
                   && lhs.Flags == rhs.Flags
                   && lhs.ShaderUserValue == rhs.ShaderUserValue;
        }

        private static bool Float4x4Equals(in float4x4 lhs, in float4x4 rhs)
        {
            return Float4Equals(lhs.c0, rhs.c0)
                   && Float4Equals(lhs.c1, rhs.c1)
                   && Float4Equals(lhs.c2, rhs.c2)
                   && Float4Equals(lhs.c3, rhs.c3);
        }

        private static bool Float4Equals(in float4 lhs, in float4 rhs)
        {
            return lhs.x == rhs.x
                   && lhs.y == rhs.y
                   && lhs.z == rhs.z
                   && lhs.w == rhs.w;
        }

        private void CollectReferencedMeshletAssetIds(VividMeshletRendererDatabase database)
        {
            m_CurrentReferencedMeshletAssetIds.Clear();
            m_CurrentReferencedMeshletAssets.Clear();

            IReadOnlyList<VividMeshletRendererResources> rendererResources = database.rendererResources;
            int rendererCount = m_RendererRenderability.Count;

            for (int rendererIndex = 0; rendererIndex < rendererCount; rendererIndex++)
            {
                if (!m_RendererRenderability[rendererIndex])
                {
                    continue;
                }

                VividMeshletCollectionAsset[] meshletCollections = rendererResources[rendererIndex].MeshletCollections;
                for (int subMeshIndex = 0; subMeshIndex < meshletCollections.Length; subMeshIndex++)
                {
                    VividMeshletCollectionAsset meshletCollection = meshletCollections[subMeshIndex];
                    if (meshletCollection == null)
                    {
                        continue;
                    }

                    if (m_CurrentReferencedMeshletAssetIds.Add(meshletCollection.GetEntityId()))
                        m_CurrentReferencedMeshletAssets.Add(meshletCollection);
                }
            }
        }

        private void CollectReferencedMaterialProxyIds(VividMeshletRendererDatabase database)
        {
            m_CurrentReferencedMaterialProxyIds.Clear();
            m_CurrentReferencedMaterialProxies.Clear();
            m_CurrentReferencedFallbackMaterialIds.Clear();
            m_CurrentReferencedFallbackMaterials.Clear();

            IReadOnlyList<VividMeshletRendererResources> rendererResources = database.rendererResources;
            int rendererCount = m_RendererRenderability.Count;

            for (int rendererIndex = 0; rendererIndex < rendererCount; rendererIndex++)
            {
                VividMeshletRendererResources resources = rendererResources[rendererIndex];
                if (resources.IsTerrain || !m_RendererRenderability[rendererIndex])
                {
                    continue;
                }

                VividMeshletCollectionAsset[] meshletCollections = resources.MeshletCollections;
                for (int subMeshIndex = 0; subMeshIndex < meshletCollections.Length; subMeshIndex++)
                {
                    if (meshletCollections[subMeshIndex] == null)
                    {
                        continue;
                    }

                    GPUDrivenMaterialProxy materialProxy = GetMaterialProxyForSubMesh(resources.MaterialProxies, subMeshIndex);
                    if (materialProxy != null)
                    {
                        if (m_CurrentReferencedMaterialProxyIds.Add(materialProxy.GetEntityId()))
                            m_CurrentReferencedMaterialProxies.Add(materialProxy);
                    }
                    else
                    {
                        TrackFallbackMaterial(
                            GetMaterialForSubMesh(resources.SharedMaterials, subMeshIndex));
                    }
                }
            }
        }

        private void SwapReferencedMeshletAssetIds()
        {
            m_PreviousReferencedMeshletAssetIds.Clear();
            foreach (EntityId assetId in m_CurrentReferencedMeshletAssetIds)
            {
                m_PreviousReferencedMeshletAssetIds.Add(assetId);
            }
        }

        private void SwapReferencedMaterialProxyIds()
        {
            m_PreviousReferencedMaterialProxyIds.Clear();
            foreach (EntityId proxyId in m_CurrentReferencedMaterialProxyIds)
            {
                m_PreviousReferencedMaterialProxyIds.Add(proxyId);
            }
        }

        private void SwapReferencedFallbackMaterialIds()
        {
            m_PreviousReferencedFallbackMaterialIds.Clear();
            foreach (EntityId materialId in m_CurrentReferencedFallbackMaterialIds)
            {
                m_PreviousReferencedFallbackMaterialIds.Add(materialId);
            }

            m_FallbackMaterialRevisionByObjectId.Clear();
            for (int materialIndex = 0;
                 materialIndex < m_CurrentReferencedFallbackMaterials.Count;
                 materialIndex++)
            {
                FallbackMaterialReference materialReference =
                    m_CurrentReferencedFallbackMaterials[materialIndex];
                m_FallbackMaterialRevisionByObjectId[materialReference.MaterialId] =
                    ComputeFallbackMaterialRevision(materialReference.Material);
            }
        }

        private void CollectReferencedTerrainDataIds(VividMeshletRendererDatabase database)
        {
            m_CurrentReferencedTerrainDataIds.Clear();
            m_CurrentReferencedTerrainData.Clear();

            IReadOnlyList<VividMeshletRendererResources> rendererResources = database.rendererResources;
            int rendererCount = m_RendererRenderability.Count;
            for (int rendererIndex = 0; rendererIndex < rendererCount; rendererIndex++)
            {
                VividMeshletRendererResources resources = rendererResources[rendererIndex];
                if (!resources.IsTerrain || !m_RendererRenderability[rendererIndex])
                {
                    continue;
                }

                VividTerrainData terrainData = resources.TerrainData;
                if (terrainData != null)
                {
                    if (m_CurrentReferencedTerrainDataIds.Add(terrainData.GetEntityId()))
                        m_CurrentReferencedTerrainData.Add(terrainData);
                    if (terrainData.Layers.Count == 0)
                    {
                        TrackFallbackMaterial(
                            GetMaterialForSubMesh(resources.SharedMaterials, 0));
                    }
                }
            }
        }

        private void UpdateTrackedDependencies(IGPUDrivenTextureBackend textureBackend)
        {
            m_TrackedMeshletAssets.Clear();
            m_TrackedMeshletAssets.AddRange(m_CurrentReferencedMeshletAssets);
            m_TrackedMaterialProxies.Clear();
            m_TrackedMaterialProxies.AddRange(m_CurrentReferencedMaterialProxies);
            m_TrackedProxiesWithMutableExternalDeps.Clear();
            for (int proxyIndex = 0; proxyIndex < m_TrackedMaterialProxies.Count; proxyIndex++)
            {
                GPUDrivenMaterialProxy proxy = m_TrackedMaterialProxies[proxyIndex];
                if (HasMutableExternalRevisionDeps(proxy, textureBackend, depth: 0))
                    m_TrackedProxiesWithMutableExternalDeps.Add(proxy);
            }
            m_TrackedFallbackMaterials.Clear();
            m_TrackedFallbackMaterials.AddRange(m_CurrentReferencedFallbackMaterials);
            m_TrackedTerrainData.Clear();
            m_TrackedTerrainData.AddRange(m_CurrentReferencedTerrainData);
        }

        private static bool HasMutableExternalRevisionDeps(
            GPUDrivenMaterialProxy materialProxy,
            IGPUDrivenTextureBackend textureBackend,
            int depth)
        {
            if (materialProxy == null || depth > 1)
                return false;

            IReadOnlyList<GPUDrivenMaterialTextureOverride> textureOverrides = materialProxy.TextureOverrides;
            if (textureOverrides != null)
            {
                for (int overrideIndex = 0; overrideIndex < textureOverrides.Count; overrideIndex++)
                {
                    if (textureOverrides[overrideIndex].Texture != null)
                        return true;
                }
            }

            if (!UsesVirtualTexturePayload(materialProxy, textureBackend)
                && materialProxy.TextureMode == GPUDrivenMaterialProxyTextureMode.VirtualTexture)
            {
                return true;
            }

            if (materialProxy.Model == GPUDrivenMaterialProxyModel.DualSlab)
            {
                GPUDrivenDualSlabMaterialDefinition definition = materialProxy.DualSlabDefinition;
                GPUDrivenMaterialProxy topSlab = definition != null ? definition.TopSlab : null;
                if (topSlab != null
                    && !ReferenceEquals(topSlab, materialProxy)
                    && HasMutableExternalRevisionDeps(topSlab, textureBackend, depth + 1))
                {
                    return true;
                }
            }

            return false;
        }

        private void CaptureTrackedMaterialProxyRevisions()
        {
            m_PreviousProxyGlobalRevision = GPUDrivenMaterialProxy.GlobalRevision;
            m_PreviousDualSlabGlobalRevision = GPUDrivenDualSlabMaterialDefinition.GlobalRevision;
            m_PreviousGraphGlobalContentRevision = MaterialGraphImportAsset.GlobalContentRevision;
            m_PreviousVirtualTextureGlobalContentRevision = VividVirtualTextureAsset.GlobalContentRevision;
            m_PreviousFrozenCatalogGlobalRevision = MaterialProgramCatalogAsset.GlobalRuntimeRevision;
        }

        private void CaptureRenderabilitySnapshot(
            VividMeshletRendererDatabase database,
            bool hasTerrain)
        {
            m_RenderabilityHasTerrain = hasTerrain;
            m_RenderabilityDatabaseStructureRevision = database.StructureRevision;
            m_RenderabilityDatabaseResourceRevision = database.ResourceRevision;
            m_RenderabilityMeshletGlobalContentRevision = VividMeshletCollectionAsset.GlobalContentRevision;
            m_RenderabilityProxyGlobalRevision = GPUDrivenMaterialProxy.GlobalRevision;
            m_RenderabilityDualSlabGlobalRevision = GPUDrivenDualSlabMaterialDefinition.GlobalRevision;
            m_RenderabilityGraphGlobalContentRevision = MaterialGraphImportAsset.GlobalContentRevision;
            m_RenderabilityFrozenCatalogGlobalRevision = MaterialProgramCatalogAsset.GlobalRuntimeRevision;
            m_RenderabilityMeshDestructionRevision = AssetRevisionBus.GetDestructionRevision(VividTrackedAssetKind.Mesh);
            m_HasCachedRenderabilitySnapshot = true;
        }

        private static void EnsureMeshDestructionTrackerRegistered()
        {
            if (s_MeshDestructionTrackerRegistered)
                return;

            AssetRevisionBus.AcquireCategory(VividTrackedAssetKind.Mesh);
            s_MeshDestructionTrackerRegistered = true;

#if UNITY_EDITOR
            AssemblyReloadEvents.beforeAssemblyReload -= UnregisterMeshDestructionTracker;
            AssemblyReloadEvents.beforeAssemblyReload += UnregisterMeshDestructionTracker;
#endif
        }

        private static void UnregisterMeshDestructionTracker()
        {
#if UNITY_EDITOR
            AssemblyReloadEvents.beforeAssemblyReload -= UnregisterMeshDestructionTracker;
#endif
            if (!s_MeshDestructionTrackerRegistered)
                return;

            AssetRevisionBus.ReleaseCategory(VividTrackedAssetKind.Mesh);
            s_MeshDestructionTrackerRegistered = false;
        }

        private static void FlushMeshDestructionUpdates()
        {
            EnsureMeshDestructionTrackerRegistered();
            AssetRevisionBus.EnsureSyncedIfOutsidePipelineFrame(VividTrackedAssetKind.Mesh);
        }

        private void TrackFallbackMaterial(Material material)
        {
            EntityId materialId = material != null
                ? material.GetEntityId()
                : EntityId.None;
            if (m_CurrentReferencedFallbackMaterialIds.Add(materialId))
            {
                m_CurrentReferencedFallbackMaterials.Add(
                    new FallbackMaterialReference(material, materialId));
            }
        }

        private bool HaveFallbackMaterialsChanged(
            List<FallbackMaterialReference> materialReferences)
        {
            bool changed = false;
            for (int materialIndex = 0; materialIndex < materialReferences.Count; materialIndex++)
            {
                FallbackMaterialReference materialReference = materialReferences[materialIndex];
                if ((materialReference.Material == null
                    && !materialReference.MaterialId.Equals(EntityId.None))
                    || !m_FallbackMaterialRevisionByObjectId.TryGetValue(
                        materialReference.MaterialId,
                        out uint previousRevision)
                    || previousRevision
                    != ComputeFallbackMaterialRevision(materialReference.Material))
                {
                    m_ChangedFallbackMaterialIds.Add(
                        materialReference.MaterialId);
                    changed = true;
                }
            }

            return changed;
        }

        private void SwapReferencedTerrainDataIds()
        {
            m_PreviousReferencedTerrainDataIds.Clear();
            foreach (EntityId terrainDataId in m_CurrentReferencedTerrainDataIds)
            {
                m_PreviousReferencedTerrainDataIds.Add(terrainDataId);
            }
        }

        private bool HasTrackedMeshletAssetVersionChanges(VividMeshletRendererDatabase database)
        {
            IReadOnlyList<VividMeshletRendererResources> rendererResources = database.rendererResources;
            int rendererCount = m_RendererRenderability.Count;
            bool changed = false;

            for (int rendererIndex = 0; rendererIndex < rendererCount; rendererIndex++)
            {
                if (!m_RendererRenderability[rendererIndex])
                {
                    continue;
                }

                VividMeshletCollectionAsset[] meshletCollections = rendererResources[rendererIndex].MeshletCollections;
                for (int subMeshIndex = 0; subMeshIndex < meshletCollections.Length; subMeshIndex++)
                {
                    VividMeshletCollectionAsset meshletCollection = meshletCollections[subMeshIndex];
                    if (meshletCollection == null)
                    {
                        continue;
                    }

                    EntityId assetId = meshletCollection.GetEntityId();
                    if (!m_MeshMetadataByObjectId.TryGetValue(assetId, out MeshletAssetMetadata metadata) ||
                        metadata.AssetVersion != meshletCollection.ContentVersion)
                    {
                        m_ChangedMeshletAssetIds.Add(assetId);
                        changed = true;
                    }
                }
            }

            return changed;
        }

        private bool HasTrackedMaterialProxyVersionChanges(
            VividMeshletRendererDatabase database,
            IGPUDrivenTextureBackend textureBackend)
        {
            IReadOnlyList<VividMeshletRendererResources> rendererResources = database.rendererResources;
            int rendererCount = m_RendererRenderability.Count;
            bool changed = false;

            for (int rendererIndex = 0; rendererIndex < rendererCount; rendererIndex++)
            {
                VividMeshletRendererResources resources = rendererResources[rendererIndex];
                if (resources.IsTerrain || !m_RendererRenderability[rendererIndex])
                {
                    continue;
                }

                VividMeshletCollectionAsset[] meshletCollections = resources.MeshletCollections;
                for (int subMeshIndex = 0; subMeshIndex < meshletCollections.Length; subMeshIndex++)
                {
                    if (meshletCollections[subMeshIndex] == null)
                    {
                        continue;
                    }

                    GPUDrivenMaterialProxy materialProxy = GetMaterialProxyForSubMesh(resources.MaterialProxies, subMeshIndex);
                    if (materialProxy == null)
                    {
                        continue;
                    }

                    EntityId materialProxyId = materialProxy.GetEntityId();
                    if (!m_MaterialMetadataByObjectId.TryGetValue(materialProxyId, out MaterialMetadata metadata) ||
                        metadata.Revision != ComputeMaterialProxyRevision(materialProxy, textureBackend))
                    {
                        m_ChangedMaterialProxyIds.Add(materialProxyId);
                        changed = true;
                    }
                }
            }

            return changed;
        }

        private bool HasTrackedTerrainMaterialVersionChanges(VividMeshletRendererDatabase database)
        {
            IReadOnlyList<VividMeshletRendererResources> rendererResources = database.rendererResources;
            int rendererCount = m_RendererRenderability.Count;
            bool changed = false;

            for (int rendererIndex = 0; rendererIndex < rendererCount; rendererIndex++)
            {
                VividMeshletRendererResources resources = rendererResources[rendererIndex];
                if (!resources.IsTerrain || !m_RendererRenderability[rendererIndex])
                {
                    continue;
                }

                VividTerrainData terrainData = resources.TerrainData;
                if (terrainData == null)
                {
                    continue;
                }

                EntityId terrainDataId = terrainData.GetEntityId();
                uint revision = ComputeTerrainMaterialRevision(terrainData);
                if (!m_MaterialMetadataByObjectId.TryGetValue(terrainDataId, out MaterialMetadata metadata)
                    || metadata.Revision != revision)
                {
                    m_ChangedTerrainDataIds.Add(terrainDataId);
                    changed = true;
                }
            }

            return changed;
        }

        private void AppendRendererSceneData(
            VividGPUDrivenSceneData sceneData,
            in VividMeshletRendererRenderData trackedData,
            in VividMeshletRendererResources trackedResources,
            IGPUDrivenTextureBackend textureBackend
        )
        {
            int subMeshCount = trackedResources.MeshletCollections.Length;
            for (int subMeshIndex = 0; subMeshIndex < subMeshCount; subMeshIndex++)
            {
                VividMeshletCollectionAsset meshletCollection = trackedResources.MeshletCollections[subMeshIndex];
                if (meshletCollection == null)
                {
                    continue;
                }

                MeshletAssetMetadata meshMetadata = GetOrAppendMeshletAsset(sceneData, meshletCollection);
                Material material = GetMaterialForSubMesh(trackedResources.SharedMaterials, subMeshIndex);
                GPUDrivenMaterialProxy materialProxy = GetMaterialProxyForSubMesh(trackedResources.MaterialProxies, subMeshIndex);
                int materialIndex = trackedResources.IsTerrain
                    ? GetOrAppendTerrainMaterial(
                        sceneData,
                        trackedResources.Terrain,
                        trackedResources.TerrainData,
                        material,
                        textureBackend)
                    : GetOrAppendMaterial(
                        sceneData,
                        trackedResources.MeshletRenderer,
                        materialProxy,
                        material,
                        subMeshIndex,
                        textureBackend
                    );
                Bounds localBounds = trackedResources.LocalBounds != null
                                     && subMeshIndex < trackedResources.LocalBounds.Length
                    ? trackedResources.LocalBounds[subMeshIndex]
                    : trackedData.localBounds;

                float wpoPaddingWS = Mathf.Max(
                    trackedData.worldPositionOffsetPadding,
                    VividSlabProgramDescriptor.ResolveMaterialWorldPositionOffsetPadding(material));
                float wpoDisableDistance = VividSlabProgramDescriptor.CombineWorldPositionOffsetDisableDistance(
                    trackedData.worldPositionOffsetDisableDistance,
                    VividSlabProgramDescriptor.ResolveMaterialWorldPositionOffsetDisableDistance(material));
                VividInstanceData instanceData = CreateInstanceData(
                    trackedData,
                    materialIndex,
                    meshMetadata,
                    localBounds,
                    wpoPaddingWS,
                    wpoDisableDistance);
                sceneData.AddInstance(
                    instanceData,
                    CreateInstanceSourceData(
                        trackedData,
                        trackedResources,
                        meshletCollection,
                        materialProxy,
                        material,
                        subMeshIndex),
                    meshMetadata.MaxVisibleMeshletRenderRequestCount);
            }
        }

        private static VividGPUDrivenInstanceSourceData CreateInstanceSourceData(
            in VividMeshletRendererRenderData trackedData,
            in VividMeshletRendererResources trackedResources,
            VividMeshletCollectionAsset meshletCollection,
            GPUDrivenMaterialProxy materialProxy,
            Material material,
            int sourceSectionIndex)
        {
            VividGPUDrivenInstanceSourceFlags flags = VividGPUDrivenInstanceSourceFlags.None;
            EntityId materialEntityId;
            if (trackedResources.IsTerrain)
            {
                flags |= VividGPUDrivenInstanceSourceFlags.TerrainGeometry
                    | VividGPUDrivenInstanceSourceFlags.TerrainMaterial;
                materialEntityId = trackedData.meshletRendererEntityId;
            }
            else if (materialProxy != null)
            {
                flags |= VividGPUDrivenInstanceSourceFlags.MaterialProxy;
                materialEntityId = materialProxy.GetEntityId();
            }
            else if (material != null)
            {
                materialEntityId = material.GetEntityId();
            }
            else
            {
                flags |= VividGPUDrivenInstanceSourceFlags.MissingMaterial;
                materialEntityId = EntityId.None;
            }

            return new VividGPUDrivenInstanceSourceData(
                trackedData.meshletRendererEntityId,
                meshletCollection != null ? meshletCollection.GetEntityId() : EntityId.None,
                materialEntityId,
                sourceSectionIndex,
                flags);
        }

        private void UpdateRendererRenderability(VividMeshletRendererDatabase database)
        {
            FlushMeshDestructionUpdates();
            m_RendererRenderability.Clear();

            IReadOnlyList<VividMeshletRendererRenderData> rendererData = database.rendererData;
            IReadOnlyList<VividMeshletRendererResources> rendererResources = database.rendererResources;
            int rendererCount = Mathf.Min(rendererData.Count, rendererResources.Count);
            bool hasTerrain = false;
            for (int rendererIndex = 0; rendererIndex < rendererCount; rendererIndex++)
            {
                VividMeshletRendererResources resources = rendererResources[rendererIndex];
                if (resources.IsTerrain)
                    hasTerrain = true;
                m_RendererRenderability.Add(IsRenderable(rendererData[rendererIndex], resources));
            }

            CaptureRenderabilitySnapshot(database, hasTerrain);
        }

        private bool IsRenderable(
            in VividMeshletRendererRenderData trackedData,
            in VividMeshletRendererResources trackedResources
        )
        {
            if ((trackedData.flags & VividMeshletRendererFlags.Valid) == 0)
            {
                return false;
            }

            if (trackedResources.SourceMesh == null && !trackedResources.IsTerrain)
            {
                return false;
            }

            if (trackedResources.MeshletCollections == null || trackedResources.MeshletCollections.Length == 0)
            {
                return false;
            }

            if (trackedResources.IsTerrain)
            {
                bool hasGeometry = false;
                int maximumLODLevelCount = trackedResources.TerrainData != null
                    ? trackedResources.TerrainData.BakeSettings.MaxMeshLODLevelCount
                    : VividTerrainBakeSettings.LegacyMaxMeshLODLevelCount;
                for (int chunkIndex = 0; chunkIndex < trackedResources.MeshletCollections.Length; chunkIndex++)
                {
                    VividMeshletCollectionAsset chunkGeometry = trackedResources.MeshletCollections[chunkIndex];
                    if (chunkGeometry == null)
                    {
                        continue;
                    }

                    if (chunkGeometry.MeshLODLevelCount < VividTerrainData.MinimumChunkLODCount
                        || chunkGeometry.MeshLODLevelCount > maximumLODLevelCount)
                    {
                        return false;
                    }

                    hasGeometry = true;
                }

                return hasGeometry;
            }

            GPUDrivenMaterialProxy[] materialProxies = trackedResources.MaterialProxies;
            if (materialProxies != null)
            {
                for (int proxyIndex = 0; proxyIndex < materialProxies.Length; proxyIndex++)
                {
                    GPUDrivenMaterialProxy materialProxy = materialProxies[proxyIndex];
                    if (materialProxy != null
                        && !IsMaterialProxyRenderable(materialProxy))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private bool IsMaterialProxyRenderable(GPUDrivenMaterialProxy materialProxy)
        {
            if (!m_HasRenderabilityFrozenCatalog)
            {
                // Clear lazily inside the renderability scan so its marker includes
                // the scratch reset and scenes without proxies do not resolve a catalog.
                m_MaterialProxyRenderabilityByObjectId.Clear();
                // Resolve through the compiler so its default-catalog identity and
                // RuntimeRevision validation caches remain in use by the overload.
                m_RenderabilityFrozenCatalog = GPUDrivenMaterialCompiler.GetDefaultFrozenCatalog();
                m_HasRenderabilityFrozenCatalog = true;
            }

            EntityId proxyId = materialProxy.GetEntityId();
            if (m_MaterialProxyRenderabilityByObjectId.TryGetValue(proxyId, out bool isRenderable))
                return isRenderable;

            isRenderable = GPUDrivenMaterialCompiler.TryValidateMaterialProxy(
                materialProxy,
                m_RenderabilityFrozenCatalog,
                out _);
            m_MaterialProxyRenderabilityByObjectId.Add(proxyId, isRenderable);
            return isRenderable;
        }

        private void ReserveMeshletSceneCapacity(VividGPUDrivenSceneData sceneData)
        {
            int meshlets = 0;
            int nodes = 0;
            int groups = 0;
            int maxAssetGroups = 0;
            int vertices = 0;
            int indices = 0;
            // This list already contains only unique assets referenced by renderable renderers.
            for (int index = 0; index < m_CurrentReferencedMeshletAssets.Count; index++)
            {
                VividMeshletCollectionAsset asset = m_CurrentReferencedMeshletAssets[index];
                meshlets = checked(meshlets + (asset.Meshlets?.Length ?? 0));
                nodes = checked(nodes + (asset.MeshLODNodes?.Length ?? 0));
                groups = checked(groups + asset.MeshLODGroups.Length);
                maxAssetGroups = Math.Max(maxAssetGroups, asset.MeshLODGroups.Length);
                vertices = checked(vertices + (asset.VertexBuffer?.Length ?? 0));
                indices = checked(indices + (asset.IndexBuffer?.Length ?? 0));
            }
            if (sceneData.MutableMeshlets.Capacity < meshlets)
                sceneData.MutableMeshlets.Capacity = meshlets;
            if (sceneData.MutableMeshLODNodes.Capacity < nodes)
                sceneData.MutableMeshLODNodes.Capacity = nodes;
            if (sceneData.MutableMeshLODGroups.Capacity < groups)
                sceneData.MutableMeshLODGroups.Capacity = groups;
            m_MeshLODGroupIndices.EnsureCapacity(groups);
            if (m_MeshLODGroupRemap.Length < maxAssetGroups)
                m_MeshLODGroupRemap = new uint[maxAssetGroups];
            if (sceneData.MutableVertices.Capacity < vertices)
                sceneData.MutableVertices.Capacity = vertices;
            if (sceneData.MutableIndices.Capacity < indices)
                sceneData.MutableIndices.Capacity = indices;
        }

        private MeshletAssetMetadata GetOrAppendMeshletAsset(
            VividGPUDrivenSceneData sceneData,
            VividMeshletCollectionAsset meshletCollection
        )
        {
            EntityId objectId = meshletCollection.GetEntityId();
            if (m_MeshMetadataByObjectId.TryGetValue(objectId, out MeshletAssetMetadata metadata))
            {
                return metadata;
            }

            uint meshletBaseOffset = (uint) sceneData.MeshletCount;
            uint vertexBaseOffset = (uint) sceneData.VertexCount;
            uint indexBaseOffset = (uint) sceneData.IndexCount;
            uint meshLODStartIndex = (uint) sceneData.MeshLODNodeCount;

            VividMeshlet[] sourceMeshlets = meshletCollection.Meshlets ?? Array.Empty<VividMeshlet>();
            VividMeshletVertex[] sourceVertices = meshletCollection.VertexBuffer ?? Array.Empty<VividMeshletVertex>();
            VividMeshletVertexAux[] sourceVertexAux = meshletCollection.VertexAuxBuffer ?? Array.Empty<VividMeshletVertexAux>();
            bool assetHasVertexAux = sourceVertexAux.Length == sourceVertices.Length && sourceVertexAux.Length > 0;
            byte[] sourceIndices = meshletCollection.IndexBuffer ?? Array.Empty<byte>();
            var sourceMeshLODNodes = meshletCollection.MeshLODNodes;
            var sourceGroups = meshletCollection.MeshLODGroups;
            int totalLevelCount = Mathf.Max(1, meshletCollection.MeshLODLevelCount);

            uint feedbackMapValue = 0u;
            int residentLevelCount = totalLevelCount;
            if (m_ActiveGeometryStreamingEnabled && m_ActiveGeometryStreamingManager != null)
            {
                int assetSlot = m_ActiveGeometryStreamingManager.RegisterOrGetAssetSlot(
                    objectId,
                    meshletCollection,
                    m_ActiveGeometryStreamingFrameIndex,
                    startAtRootOnly: true);
                residentLevelCount = Mathf.Clamp(
                    m_ActiveGeometryStreamingManager.GetResidentLevelCount(objectId, totalLevelCount),
                    1,
                    totalLevelCount);
                feedbackMapValue = (uint)(assetSlot + 1);
            }

            // This path runs once per unique asset during a static rebuild.
            // Exact float-bit equality preserves every parent/child cut input.
            // Dynamic-only builds reuse the cached node ranges and group IDs.
            for (int groupIndex = 0; groupIndex < sourceGroups.Length; groupIndex++)
            {
                VividMeshLODGroup group = sourceGroups[groupIndex];
                if (!m_MeshLODGroupIndices.TryGetValue(group, out uint sceneGroupIndex))
                {
                    sceneGroupIndex = (uint)sceneData.MeshLODGroupCount;
                    m_MeshLODGroupIndices.Add(group, sceneGroupIndex);
                    sceneData.MutableMeshLODGroups.Add(group);
                }
                m_MeshLODGroupRemap[groupIndex] = sceneGroupIndex;
            }

            int maxVisibleMeshletRenderRequestCount = 0;
            uint appendedNodeCount = 0u;

            if (residentLevelCount >= totalLevelCount)
            {
                for (int meshletIndex = 0; meshletIndex < sourceMeshlets.Length; meshletIndex++)
                {
                    VividMeshlet meshlet = sourceMeshlets[meshletIndex];
                    meshlet.VertexOffset += vertexBaseOffset;
                    meshlet.TriangleOffset += indexBaseOffset;
                    sceneData.MutableMeshlets.Add(meshlet);
                }

                for (int nodeIndex = 0; nodeIndex < sourceMeshLODNodes.Length; nodeIndex++)
                {
                    VividMeshLODNodePacked node = sourceMeshLODNodes[nodeIndex];
                    node.GroupIndex = m_MeshLODGroupRemap[node.GroupIndex];
                    if (node.HasParent) node.ParentGroupIndex = m_MeshLODGroupRemap[node.ParentGroupIndex];
                    node.MeshletStartIndex += meshletBaseOffset;
                    sceneData.MutableMeshLODNodes.Add(node);
                    sceneData.MutableMeshLODStreamingFeedbackMap.Add(feedbackMapValue);
                    appendedNodeCount++;
                    maxVisibleMeshletRenderRequestCount = (int) Math.Min(
                        int.MaxValue,
                        (ulong) maxVisibleMeshletRenderRequestCount + node.MeshletCount);
                }

                sceneData.MutableVertices.AddRange(sourceVertices);
                AppendVertexAuxFull(sceneData, (int) vertexBaseOffset, sourceVertices.Length, sourceVertexAux, assetHasVertexAux);
                sceneData.MutableIndices.AddRange(sourceIndices);
            }
            else
            {
                // Partial residency: upload only LOD levels [0 .. residentLevelCount - 1]
                // and compact their referenced meshlets, vertices, and index slices.
                // VirtualShadowMapLODHierarchy automatically flags the finest resident level
                // as StreamingLeafMask so rendering seamlessly falls back with zero holes.
                for (int nodeIndex = 0; nodeIndex < sourceMeshLODNodes.Length; nodeIndex++)
                {
                    VividMeshLODNodePacked node = sourceMeshLODNodes[nodeIndex];
                    if ((int)node.LevelIndex >= residentLevelCount)
                        continue;

                    uint newMeshletStart = (uint)sceneData.MeshletCount;
                    uint srcMeshletStart = node.MeshletStartIndex;
                    uint srcMeshletCount = node.MeshletCount;
                    uint copiedMeshletCount = 0u;

                    for (uint m = 0u; m < srcMeshletCount; m++)
                    {
                        uint srcMeshletIndex = srcMeshletStart + m;
                        if (srcMeshletIndex >= (uint)sourceMeshlets.Length)
                            break;

                        VividMeshlet meshlet = sourceMeshlets[srcMeshletIndex];
                        uint srcVertexStart = meshlet.VertexOffset;
                        uint srcVertexCount = meshlet.VertexCount;
                        uint srcIndexStart = meshlet.TriangleOffset;
                        uint srcIndexCount = meshlet.TriangleCount * 3u;

                        uint newVertexOffset = (uint)sceneData.VertexCount;
                        uint clampedVertexCount = srcVertexStart < (uint)sourceVertices.Length
                            ? (uint)Math.Min(srcVertexCount, (uint)sourceVertices.Length - srcVertexStart)
                            : 0u;
                        for (uint vi = 0u; vi < clampedVertexCount; vi++)
                            sceneData.MutableVertices.Add(sourceVertices[srcVertexStart + vi]);
                        AppendVertexAuxSlice(
                            sceneData,
                            (int) newVertexOffset,
                            srcVertexStart,
                            clampedVertexCount,
                            sourceVertexAux,
                            assetHasVertexAux);

                        uint newIndexOffset = (uint)sceneData.IndexCount;
                        uint clampedIndexCount = srcIndexStart < (uint)sourceIndices.Length
                            ? (uint)Math.Min(srcIndexCount, (uint)sourceIndices.Length - srcIndexStart)
                            : 0u;
                        for (uint ii = 0u; ii < clampedIndexCount; ii++)
                            sceneData.MutableIndices.Add(sourceIndices[srcIndexStart + ii]);

                        meshlet.VertexOffset = newVertexOffset;
                        meshlet.TriangleOffset = newIndexOffset;
                        sceneData.MutableMeshlets.Add(meshlet);
                        copiedMeshletCount++;
                    }

                    node.GroupIndex = m_MeshLODGroupRemap[node.GroupIndex];
                    if (node.HasParent) node.ParentGroupIndex = m_MeshLODGroupRemap[node.ParentGroupIndex];
                    node.MeshletStartIndex = newMeshletStart;
                    node.PackedMeshletCountLevel = (copiedMeshletCount & 0xFFFFu) | (node.LevelIndex << 16);
                    sceneData.MutableMeshLODNodes.Add(node);
                    sceneData.MutableMeshLODStreamingFeedbackMap.Add(feedbackMapValue);
                    appendedNodeCount++;
                    maxVisibleMeshletRenderRequestCount = (int) Math.Min(
                        int.MaxValue,
                        (ulong) maxVisibleMeshletRenderRequestCount + copiedMeshletCount);
                }
            }

            metadata = new MeshletAssetMetadata(
                meshLODStartIndex,
                appendedNodeCount,
                (uint) totalLevelCount,
                meshletCollection.ContentVersion,
                maxVisibleMeshletRenderRequestCount
            );

            m_MeshMetadataByObjectId[objectId] = metadata;
            return metadata;
        }

        private static void AppendVertexAuxFull(
            VividGPUDrivenSceneData sceneData,
            int previousVertexCount,
            int appendedVertexCount,
            VividMeshletVertexAux[] sourceVertexAux,
            bool assetHasVertexAux)
        {
            List<VividMeshletVertexAux> dst = sceneData.MutableVertexAux;
            if (!assetHasVertexAux && dst.Count == 0)
            {
                return;
            }

            if (dst.Count < previousVertexCount)
            {
                int backfillCount = previousVertexCount - dst.Count;
                for (int i = 0; i < backfillCount; i++)
                {
                    dst.Add(VividMeshletVertexAux.Default);
                }
            }

            if (assetHasVertexAux)
            {
                dst.AddRange(sourceVertexAux);
            }
            else
            {
                for (int i = 0; i < appendedVertexCount; i++)
                {
                    dst.Add(VividMeshletVertexAux.Default);
                }
            }
        }

        private static void AppendVertexAuxSlice(
            VividGPUDrivenSceneData sceneData,
            int previousVertexCount,
            uint srcVertexStart,
            uint clampedVertexCount,
            VividMeshletVertexAux[] sourceVertexAux,
            bool assetHasVertexAux)
        {
            List<VividMeshletVertexAux> dst = sceneData.MutableVertexAux;
            if (!assetHasVertexAux && dst.Count == 0)
            {
                return;
            }

            if (dst.Count < previousVertexCount)
            {
                int backfillCount = previousVertexCount - dst.Count;
                for (int i = 0; i < backfillCount; i++)
                {
                    dst.Add(VividMeshletVertexAux.Default);
                }
            }

            if (assetHasVertexAux)
            {
                for (uint vi = 0u; vi < clampedVertexCount; vi++)
                {
                    dst.Add(sourceVertexAux[srcVertexStart + vi]);
                }
            }
            else
            {
                for (uint vi = 0u; vi < clampedVertexCount; vi++)
                {
                    dst.Add(VividMeshletVertexAux.Default);
                }
            }
        }

        private int GetOrAppendTerrainMaterial(
            VividGPUDrivenSceneData sceneData,
            VividTerrain terrain,
            VividTerrainData terrainData,
            Material sourceMaterial,
            IGPUDrivenTextureBackend textureBackend
        )
        {
            Texture2D liveControl0 = null;
            Texture2D liveControl1 = null;
            uint liveAlphamapRevision = 0u;
            bool hasLiveAlphamap = terrain != null
                && terrain.TryGetLiveAlphamapOverride(
                    out liveControl0,
                    out liveControl1,
                    out liveAlphamapRevision);
            bool enableNaniteTess = terrain != null && terrain.IsNaniteTessellationActive;
            bool invertDisplacementHeight = enableNaniteTess && terrain.InvertDisplacementHeight;
            Vector4 terrainDisplacementParams = enableNaniteTess
                ? terrain.TerrainDisplacementParams
                : Vector4.zero;
            float tessellationDensity = enableNaniteTess ? terrain.TessellationDensity : 1.0f;
            if (enableNaniteTess)
            {
                sceneData.RecordTerrainTessellationDensityScale(tessellationDensity);
            }
            uint terrainSurfaceRevision = ComputeTerrainMaterialRevision(
                terrainData,
                hasLiveAlphamap,
                liveAlphamapRevision);
            uint terrainRevision = ComputeTerrainMaterialRevision(
                terrainData,
                hasLiveAlphamap,
                liveAlphamapRevision,
                enableNaniteTess,
                terrainDisplacementParams,
                tessellationDensity,
                invertDisplacementHeight);
            uint terrainRVTRecordIndex = 0u;
            bool usesTerrainRVT = !hasLiveAlphamap
                                  && terrainData != null
                                  && textureBackend is IGPUDrivenTerrainRuntimeVirtualTextureBackend terrainRVTBackend
                                  && terrainRVTBackend.TryGetOrCreateTerrainRuntimeVirtualTexture(
                                      terrain,
                                      terrainData,
                                      terrainSurfaceRevision,
                                      out terrainRVTRecordIndex);
            EntityId objectId = (usesTerrainRVT || hasLiveAlphamap || enableNaniteTess) && terrain != null
                ? terrain.GetEntityId()
                : terrainData != null
                    ? terrainData.GetEntityId()
                    : EntityId.None;
            if (m_MaterialIndexByObjectId.TryGetValue(objectId, out int materialIndex))
            {
                return materialIndex;
            }

            if (terrainData != null
                && m_MaterialMetadataByObjectId.TryGetValue(objectId, out MaterialMetadata metadata)
                && metadata.Revision == terrainRevision)
            {
                materialIndex = metadata.MaterialIndex;
                m_MaterialIndexByObjectId.Add(objectId, materialIndex);
                return materialIndex;
            }

            uint surfaceBindingIndex = (uint) sceneData.SurfaceBindingCount;
            VividMaterialData materialData;
            if (terrainData != null && terrainData.Layers.Count > 0)
            {
                int supportedLayerCount = terrainData.SupportedSurfaceLayerCount;
                VividVirtualTextureAsset compositeVirtualTexture = terrainData.CompositeVirtualTexture;
                bool usesComposite = !hasLiveAlphamap
                                     && supportedLayerCount > 1
                                     && compositeVirtualTexture != null
                                     && textureBackend.CanUseStreamedVirtualTexture(compositeVirtualTexture);
                if (usesComposite)
                {
                    surfaceBindingIndex = AppendSurfaceBinding(
                        sceneData,
                        textureBackend,
                        new GPUDrivenSurfaceTextureSet(
                            compositeVirtualTexture,
                            null,
                            null,
                            null,
                            GPUDrivenMaterialMaskMode.PackedMetallicOcclusionSmoothness));
                    materialData = CreateCompositeTerrainMaterialData(
                        surfaceBindingIndex,
                        usesTerrainRVT,
                        terrainRVTRecordIndex);
                }
                else
                {
                    uint terrainMaterialIndex = VividSurfaceBindingData.InvalidResource;
                    bool usesLayerBlend = supportedLayerCount > 1;
                    for (int layerIndex = 0; layerIndex < supportedLayerCount; layerIndex++)
                    {
                        VividTerrainLayerData layer = terrainData.Layers[layerIndex];
                        uint layerSurfaceBindingIndex = AppendSurfaceBinding(
                            sceneData,
                            textureBackend,
                            new GPUDrivenSurfaceTextureSet(
                                layer.StreamedVirtualTexture,
                                layer.DiffuseTexture,
                                layer.NormalMapTexture,
                                layer.MaskMapTexture,
                                layer.MaskMapTexture != null
                                    ? GPUDrivenMaterialMaskMode.PackedMetallicOcclusionSmoothness
                                    : GPUDrivenMaterialMaskMode.None,
                                allowRuntimeTextureProducer: hasLiveAlphamap)
                        );
                        if (usesLayerBlend)
                        {
                            sceneData.MutableTerrainLayers.Add(CreateTerrainLayerGPUData(
                                terrainData,
                                layer,
                                layerSurfaceBindingIndex));
                        }
                    }

                    if (usesLayerBlend)
                    {
                        uint controlBindingIndex0 = hasLiveAlphamap
                            ? AppendLiveTerrainControlBinding(sceneData, textureBackend, liveControl0, liveAlphamapRevision)
                            : AppendTerrainControlBinding(sceneData, textureBackend, terrainData, 0);
                        uint controlBindingIndex1 = supportedLayerCount > 4
                            ? (hasLiveAlphamap
                                ? AppendLiveTerrainControlBinding(sceneData, textureBackend, liveControl1, liveAlphamapRevision)
                                : AppendTerrainControlBinding(sceneData, textureBackend, terrainData, 1))
                            : VividSurfaceBindingData.InvalidResource;
                        terrainMaterialIndex = (uint) sceneData.TerrainMaterialCount;
                        sceneData.MutableTerrainMaterials.Add(new VividTerrainMaterialData
                        {
                            LayerStartIndex = (uint) (sceneData.TerrainLayerCount - supportedLayerCount),
                            LayerCount = (uint) supportedLayerCount,
                            ControlBindingIndex0 = controlBindingIndex0,
                            ControlBindingIndex1 = controlBindingIndex1,
                        });
                    }

                    materialData = CreateTerrainMaterialData(
                        terrainData,
                        terrainData.Layers[0],
                        surfaceBindingIndex,
                        terrainMaterialIndex);
                }
            }
            else
            {
                GPUDrivenSurfaceTextureSet surfaceTextures = ExtractSurfaceTextures(sourceMaterial);
                materialData = CreateMaterialData(sourceMaterial, surfaceBindingIndex);
                sceneData.MutableSurfaceBindings.Add(textureBackend.CreateSurfaceBinding(surfaceTextures));
            }

            if (enableNaniteTess)
            {
                materialData.MaterialFlags |= VividMaterialFlags.TerrainNaniteTessellation;
                if (invertDisplacementHeight)
                    materialData.MaterialFlags |= VividMaterialFlags.TerrainInvertDisplacementHeight;
                materialData.TerrainDisplacementParams = new float4(
                    terrainDisplacementParams.x,
                    terrainDisplacementParams.y,
                    terrainDisplacementParams.z,
                    terrainDisplacementParams.w);
            }

            bool usesSpecialTerrainResolve = (materialData.MaterialFlags
                & (VividMaterialFlags.Terrain
                    | VividMaterialFlags.TerrainRuntimeVirtualTexture
                    | VividMaterialFlags.TerrainNaniteTessellation)) != 0;
            if (!usesSpecialTerrainResolve
                && surfaceBindingIndex < (uint) sceneData.SurfaceBindingCount)
            {
                uint parameterLaneAddress = (uint) sceneData.MaterialParameterLaneCount;
                uint resourceBindingAddress = (uint) sceneData.MaterialResourceCount;
                GPUDrivenCompiledMaterialInstance compiledMaterial =
                    GPUDrivenMaterialCompiler.CompileStandardSingleSlab(
                        materialData,
                        parameterLaneAddress,
                        resourceBindingAddress,
                        surfaceBindingIndex);
                sceneData.MutableMaterialParameterLanes.AddRange(
                    compiledMaterial.ParameterLanes);
                AppendGenericMaterialResources(
                    sceneData,
                    compiledMaterial,
                    materialData,
                    sceneData.SurfaceBindings[(int) surfaceBindingIndex]);
                materialIndex = sceneData.AddMaterial(
                    compiledMaterial.LegacyMaterialData,
                    compiledMaterial.RuntimeHeader);
            }
            else
            {
                materialIndex = sceneData.AddLegacyMaterial(materialData);
            }
            m_MaterialIndexByObjectId.Add(objectId, materialIndex);
            if (terrainData != null)
            {
                m_MaterialMetadataByObjectId[objectId] = new MaterialMetadata(
                    materialIndex,
                    terrainRevision
                );
            }
            return materialIndex;
        }

        private static uint ComputeTerrainMaterialRevision(
            VividTerrainData terrainData,
            bool hasLiveAlphamap = false,
            uint liveAlphamapRevision = 0u,
            bool enableNaniteTessellation = false,
            Vector4 terrainDisplacementParams = default,
            float tessellationDensity = 1.0f,
            bool invertDisplacementHeight = false)
        {
            if (terrainData == null)
            {
                return 0u;
            }

            unchecked
            {
                uint hash = 2166136261u;
                hash = (hash ^ (hasLiveAlphamap ? 1u : 0u)) * 16777619u;
                hash = (hash ^ liveAlphamapRevision) * 16777619u;
                hash = (hash ^ (enableNaniteTessellation ? 1u : 0u)) * 16777619u;
                hash = (hash ^ (uint) terrainDisplacementParams.GetHashCode()) * 16777619u;
                hash = (hash ^ (uint) tessellationDensity.GetHashCode()) * 16777619u;
                hash = (hash ^ (invertDisplacementHeight ? 1u : 0u)) * 16777619u;
                hash = (hash ^ (uint) terrainData.Layers.Count) * 16777619u;
                hash = (hash ^ (uint) terrainData.Size.GetHashCode()) * 16777619u;
                hash = (hash ^ GetObjectRevisionId(terrainData.SourceMaterial)) * 16777619u;
                VividVirtualTextureAsset compositeVirtualTexture = terrainData.CompositeVirtualTexture;
                hash = (hash ^ GetObjectRevisionId(compositeVirtualTexture)) * 16777619u;
                hash = (hash ^ (compositeVirtualTexture != null
                    ? compositeVirtualTexture.ContentVersion
                    : 0u)) * 16777619u;
                int supportedLayerCount = terrainData.SupportedSurfaceLayerCount;
                if (supportedLayerCount == 0)
                {
                    return hash;
                }

                for (int layerIndex = 0; layerIndex < supportedLayerCount; layerIndex++)
                {
                    VividTerrainLayerData layer = terrainData.Layers[layerIndex];
                    hash = (hash ^ GetObjectRevisionId(layer.DiffuseTexture)) * 16777619u;
                    hash = (hash ^ GetObjectRevisionId(layer.NormalMapTexture)) * 16777619u;
                    hash = (hash ^ GetObjectRevisionId(layer.MaskMapTexture)) * 16777619u;
                    hash = (hash ^ GetObjectRevisionId(layer.StreamedVirtualTexture)) * 16777619u;
                    hash = (hash ^ (layer.StreamedVirtualTexture != null
                        ? layer.StreamedVirtualTexture.ContentVersion
                        : 0u)) * 16777619u;
                    hash = (hash ^ (uint) layer.TileSize.GetHashCode()) * 16777619u;
                    hash = (hash ^ (uint) layer.TileOffset.GetHashCode()) * 16777619u;
                    hash = (hash ^ (uint) layer.Metallic.GetHashCode()) * 16777619u;
                    hash = (hash ^ (uint) layer.Smoothness.GetHashCode()) * 16777619u;
                    hash = (hash ^ (uint) layer.NormalScale.GetHashCode()) * 16777619u;
                }

                hash = (hash ^ (uint) terrainData.ControlMaps.Count) * 16777619u;
                int controlMapCount = Mathf.Min(
                    terrainData.ControlMaps.Count,
                    VividTerrainData.MaximumControlMapCount);
                for (int controlMapIndex = 0; controlMapIndex < controlMapCount; controlMapIndex++)
                {
                    hash = (hash ^ GetObjectRevisionId(terrainData.ControlMaps[controlMapIndex])) * 16777619u;
                    VividVirtualTextureAsset controlVirtualTexture = controlMapIndex < terrainData.ControlVirtualTextures.Count
                        ? terrainData.ControlVirtualTextures[controlMapIndex]
                        : null;
                    hash = (hash ^ GetObjectRevisionId(controlVirtualTexture)) * 16777619u;
                    hash = (hash ^ (controlVirtualTexture != null
                        ? controlVirtualTexture.ContentVersion
                        : 0u)) * 16777619u;
                }
                return hash;
            }
        }

        private static uint GetObjectRevisionId(UnityEngine.Object target)
        {
            if (target == null)
            {
                return 0u;
            }

            ulong entityId = EntityId.ToULong(target.GetEntityId());
            return (uint) (entityId ^ (entityId >> 32));
        }

        private int GetOrAppendMaterial(
            VividGPUDrivenSceneData sceneData,
            MeshletRenderer meshletRenderer,
            GPUDrivenMaterialProxy materialProxy,
            Material material,
            int subMeshIndex,
            IGPUDrivenTextureBackend textureBackend
        )
        {
            EntityId objectId = materialProxy != null
                ? materialProxy.GetEntityId()
                : material != null
                    ? material.GetEntityId()
                    : EntityId.None;
            if (m_MaterialIndexByObjectId.TryGetValue(objectId, out int materialIndex))
            {
                return materialIndex;
            }

            if (m_MaterialMetadataByObjectId.TryGetValue(objectId, out MaterialMetadata metadata))
            {
                materialIndex = metadata.MaterialIndex;
                m_MaterialIndexByObjectId.Add(objectId, materialIndex);
                return materialIndex;
            }

            VividMaterialData materialData;
            VividMaterialRuntimeHeader runtimeHeader;
            uint surfaceBindingIndex = (uint) sceneData.SurfaceBindingCount;
            uint parameterLaneAddress = (uint) sceneData.MaterialParameterLaneCount;
            uint resourceBindingAddress = (uint) sceneData.MaterialResourceCount;
            if (materialProxy != null)
            {
                GPUDrivenCompiledMaterialInstance compiledMaterial;
                if (materialProxy.Model == GPUDrivenMaterialProxyModel.DualSlab)
                {
                    GPUDrivenDualSlabMaterialDefinition definition =
                        materialProxy.DualSlabDefinition;
                    GPUDrivenMaterialProxy topSlab = definition != null
                        ? definition.TopSlab
                        : null;
                    compiledMaterial = GPUDrivenMaterialCompiler.CompileDualSlab(
                        materialProxy,
                        parameterLaneAddress,
                        resourceBindingAddress,
                        surfaceBindingIndex);
                    VividSurfaceBindingData baseBinding =
                        textureBackend.CreateSurfaceBinding(
                            ExtractSurfaceTextures(materialProxy, textureBackend));
                    VividSurfaceBindingData topBinding =
                        textureBackend.CreateSurfaceBinding(
                            ExtractSurfaceTextures(topSlab, textureBackend));
                    sceneData.MutableSurfaceBindings.Add(baseBinding);
                    sceneData.MutableSurfaceBindings.Add(topBinding);
                    AppendGenericMaterialResources(
                        sceneData,
                        compiledMaterial,
                        materialProxy,
                        topSlab,
                        baseBinding,
                        topBinding,
                        textureBackend);
                    sceneData.MutableDualSlabMaterials.Add(
                        compiledMaterial.DualSlabMaterialData);
                    sceneData.MutableMaterialParameterLanes.AddRange(
                        compiledMaterial.ParameterLanes);
                    int appendedResourceRecordCount = sceneData.MaterialResourceCount
                        - (int) resourceBindingAddress;
                    int requiredResourceRecordCount =
                        compiledMaterial.ProgramBinding.ResourceCount;
                    if (appendedResourceRecordCount != requiredResourceRecordCount)
                    {
                        throw new InvalidOperationException(
                            $"Material program '{compiledMaterial.ProgramID}' requires {requiredResourceRecordCount} resource records, but the material compiler appended {appendedResourceRecordCount}.");
                    }
                    materialData = compiledMaterial.LegacyMaterialData;
                    runtimeHeader = compiledMaterial.RuntimeHeader;
                }
                else if (materialProxy.EffectiveMaterialGraph == null
                    && materialProxy.SourceMaterial != null
                    && VividSlabProgramRegistry.TryGetDescriptor(
                        materialProxy.SourceMaterial.shader,
                        out VividSlabProgramDescriptor proxySlabDescriptor)
                    && proxySlabDescriptor.IsGPUDrivenResolveReady)
                {
                    VividMaterialProgramID dynamicProgramId =
                        sceneData.RegisterDynamicSlabProgram(proxySlabDescriptor);
                    VividSurfaceBindingData baseBinding =
                        textureBackend.CreateSurfaceBinding(
                            ExtractSurfaceTextures(materialProxy, textureBackend));
                    sceneData.MutableSurfaceBindings.Add(baseBinding);
                    materialData = GPUDrivenMaterialCompiler.CreateLegacyMaterialData(
                        materialProxy,
                        surfaceBindingIndex);
                    proxySlabDescriptor.PackParameterLanes(
                        materialProxy.SourceMaterial,
                        materialProxy,
                        sceneData.MutableMaterialParameterLanes);
                    AppendDynamicSlabMaterialResources(
                        sceneData,
                        proxySlabDescriptor,
                        materialProxy.SourceMaterial,
                        materialProxy,
                        materialData,
                        baseBinding,
                        textureBackend);
                    runtimeHeader = new VividMaterialRuntimeHeader
                    {
                        ProgramID = dynamicProgramId,
                        ParameterAddress = parameterLaneAddress,
                        ResourceBindingAddress = resourceBindingAddress,
                        Flags = materialProxy.AlphaClip
                            ? VividMaterialRuntimeFlags.AlphaClip
                            : VividMaterialRuntimeFlags.None,
                    };
                    if (materialProxy.DisableLighting)
                        runtimeHeader.Flags |= VividMaterialRuntimeFlags.Unlit;
                }
                else
                {
                    compiledMaterial = GPUDrivenMaterialCompiler.CompileStandardSingleSlab(
                        materialProxy,
                        parameterLaneAddress,
                        resourceBindingAddress,
                        surfaceBindingIndex);
                    VividSurfaceBindingData baseBinding =
                        textureBackend.CreateSurfaceBinding(
                            ExtractSurfaceTextures(materialProxy, textureBackend));
                    sceneData.MutableSurfaceBindings.Add(baseBinding);
                    AppendGenericMaterialResources(
                        sceneData,
                        compiledMaterial,
                        materialProxy,
                        null,
                        baseBinding,
                        default,
                        textureBackend);
                    sceneData.MutableMaterialParameterLanes.AddRange(
                        compiledMaterial.ParameterLanes);
                    int appendedResourceRecordCount = sceneData.MaterialResourceCount
                        - (int) resourceBindingAddress;
                    int requiredResourceRecordCount =
                        compiledMaterial.ProgramBinding.ResourceCount;
                    if (appendedResourceRecordCount != requiredResourceRecordCount)
                    {
                        throw new InvalidOperationException(
                            $"Material program '{compiledMaterial.ProgramID}' requires {requiredResourceRecordCount} resource records, but the material compiler appended {appendedResourceRecordCount}.");
                    }
                    materialData = compiledMaterial.LegacyMaterialData;
                    runtimeHeader = compiledMaterial.RuntimeHeader;
                }
            }
            else
            {
                materialData = CreateMaterialData(material, surfaceBindingIndex);
                VividSurfaceBindingData baseBinding =
                    textureBackend.CreateSurfaceBinding(ExtractSurfaceTextures(material));
                sceneData.MutableSurfaceBindings.Add(baseBinding);
                if (material != null
                    && VividSlabProgramRegistry.TryGetDescriptor(
                        material.shader,
                        out VividSlabProgramDescriptor directSlabDescriptor)
                    && directSlabDescriptor.IsGPUDrivenResolveReady)
                {
                    VividMaterialProgramID dynamicProgramId =
                        sceneData.RegisterDynamicSlabProgram(directSlabDescriptor);
                    directSlabDescriptor.PackParameterLanes(
                        material,
                        null,
                        sceneData.MutableMaterialParameterLanes);
                    AppendDynamicSlabMaterialResources(
                        sceneData,
                        directSlabDescriptor,
                        material,
                        null,
                        materialData,
                        baseBinding,
                        textureBackend);
                    VividMaterialRuntimeFlags flags = VividMaterialRuntimeFlags.None;
                    if (materialData.AlphaClipThreshold > 0.0f
                        || (materialData.RendererListID & VividRendererListID.AlphaTest) != 0)
                    {
                        flags |= VividMaterialRuntimeFlags.AlphaClip;
                    }
                    if ((materialData.MaterialFlags & VividMaterialFlags.Unlit) != 0)
                        flags |= VividMaterialRuntimeFlags.Unlit;
                    runtimeHeader = new VividMaterialRuntimeHeader
                    {
                        ProgramID = dynamicProgramId,
                        ParameterAddress = parameterLaneAddress,
                        ResourceBindingAddress = resourceBindingAddress,
                        Flags = flags,
                    };
                }
                else if (IsStandardLitShader(material != null ? material.shader : null))
                {
                    GPUDrivenCompiledMaterialInstance compiledMaterial =
                        GPUDrivenMaterialCompiler.CompileStandardSingleSlab(
                            materialData,
                            parameterLaneAddress,
                            resourceBindingAddress,
                            surfaceBindingIndex);
                    sceneData.MutableMaterialParameterLanes.AddRange(
                        compiledMaterial.ParameterLanes);
                    AppendGenericMaterialResources(
                        sceneData,
                        compiledMaterial,
                        materialData,
                        baseBinding);
                    materialData = compiledMaterial.LegacyMaterialData;
                    runtimeHeader = compiledMaterial.RuntimeHeader;
                }
                else
                {
                    WarnMissingMaterialProxy(meshletRenderer, material, subMeshIndex);
                    runtimeHeader = GPUDrivenMaterialCompiler.CreateLegacyFallbackHeader(
                        (uint) sceneData.MaterialCount,
                        surfaceBindingIndex);
                }
            }

            materialIndex = sceneData.AddMaterial(materialData, runtimeHeader);
            m_MaterialIndexByObjectId.Add(objectId, materialIndex);
            uint materialRevision = materialProxy != null
                ? ComputeMaterialProxyRevision(materialProxy, textureBackend)
                : ComputeFallbackMaterialRevision(material);
            m_MaterialMetadataByObjectId[objectId] = new MaterialMetadata(
                materialIndex,
                materialRevision);
            return materialIndex;
        }

        private static uint ComputeFallbackMaterialRevision(Material material)
        {
            if (material == null)
                return 0u;

            // The material CRC covers the texture binding. The emission tint can also depend on its texel.
            return unchecked((uint) material.ComputeCRC() * 16777619u ^ GPUDrivenMaterialCompiler.GetEmissionTexelRevision(material));
        }

        private static void AppendDynamicSlabMaterialResources(
            VividGPUDrivenSceneData sceneData,
            VividSlabProgramDescriptor descriptor,
            Material sourceMaterial,
            GPUDrivenMaterialProxy overrideProxy,
            in VividMaterialData materialData,
            in VividSurfaceBindingData fallbackSurfaceBinding,
            IGPUDrivenTextureBackend textureBackend)
        {
            bool proxyUsesVirtualTexture = overrideProxy != null
                && UsesVirtualTexturePayload(overrideProxy, textureBackend);
            IReadOnlyList<VividSlabResourceSlot> resources = descriptor.Resources;
            for (int i = 0; i < resources.Count; i++)
            {
                VividSlabResourceSlot slot = resources[i];
                MaterialTextureSampleClass sampleClass = slot.SampleKind switch
                {
                    VividSlabTextureSampleKind.Normal => MaterialTextureSampleClass.Normal,
                    VividSlabTextureSampleKind.Mask => MaterialTextureSampleClass.Mask,
                    VividSlabTextureSampleKind.Raw => MaterialTextureSampleClass.Raw,
                    _ => MaterialTextureSampleClass.Color,
                };

                var decl = new MaterialResourceDeclaration(
                    slot.Symbol,
                    MaterialValueType.Texture2D,
                    sampleClass);

                VividSurfaceBindingData resolvedBinding =
                    slot.DefaultTexture == VividSlabDefaultTextureKind.InheritFallback
                        ? fallbackSurfaceBinding
                        : default;
                float4 tilingOffset = materialData.TextureTilingOffset;

                if (overrideProxy != null
                    && overrideProxy.TryGetTextureOverride(in decl, out GPUDrivenMaterialTextureOverride texOverride))
                {
                    GPUDrivenSurfaceTextureSet texSet = CreateAuthoredOverrideTextureSet(
                        in decl,
                        in texOverride,
                        textureBackend);
                    resolvedBinding = textureBackend.CreateSurfaceBinding(texSet);
                    tilingOffset = new float4(
                        texOverride.TilingOffset.x,
                        texOverride.TilingOffset.y,
                        texOverride.TilingOffset.z,
                        texOverride.TilingOffset.w);
                }
                else if (proxyUsesVirtualTexture
                    && TryResolveDynamicSlabVirtualTextureSlot(slot, in fallbackSurfaceBinding, out VividSurfaceBindingData vtBinding))
                {
                    resolvedBinding = vtBinding;
                    if (sourceMaterial != null && slot.PropertyId != 0 && sourceMaterial.HasProperty(slot.PropertyId))
                    {
                        Vector2 scale = sourceMaterial.GetTextureScale(slot.PropertyId);
                        Vector2 offset = sourceMaterial.GetTextureOffset(slot.PropertyId);
                        tilingOffset = new float4(scale.x, scale.y, offset.x, offset.y);
                    }
                }
                else if (sourceMaterial != null)
                {
                    int propId = slot.PropertyId;
                    if (propId != 0 && sourceMaterial.HasProperty(propId))
                    {
                        if (!proxyUsesVirtualTexture)
                        {
                            Texture tex = sourceMaterial.GetTexture(propId);
                            if (tex is Texture2D tex2D)
                            {
                                GPUDrivenSurfaceTextureSet texSet = CreateGenericOverrideTextureSet(
                                    sampleClass,
                                    tex2D);
                                resolvedBinding = textureBackend.CreateSurfaceBinding(texSet);
                            }
                        }
                        Vector2 scale = sourceMaterial.GetTextureScale(propId);
                        Vector2 offset = sourceMaterial.GetTextureOffset(propId);
                        tilingOffset = new float4(scale.x, scale.y, offset.x, offset.y);
                    }
                }

                VividMaterialResourceData resourceRecord = CreateGenericMaterialResource(
                    materialData,
                    resolvedBinding);
                resourceRecord.TextureTilingOffset = tilingOffset;
                sceneData.MutableMaterialResources.Add(resourceRecord);
            }
        }

        private static bool TryResolveDynamicSlabVirtualTextureSlot(
            VividSlabResourceSlot slot,
            in VividSurfaceBindingData fallbackSurfaceBinding,
            out VividSurfaceBindingData resolvedBinding)
        {
            string propName = slot.PropertyName;
            if (slot.SampleKind == VividSlabTextureSampleKind.Normal
                || string.Equals(propName, "_BumpMap", StringComparison.Ordinal))
            {
                if ((fallbackSurfaceBinding.Flags & VividSurfaceBindingFlags.Normal) != 0)
                {
                    resolvedBinding = fallbackSurfaceBinding;
                    return true;
                }
                resolvedBinding = default;
                return false;
            }

            if (string.Equals(propName, "_BaseMap", StringComparison.Ordinal)
                || string.Equals(propName, "_MainTex", StringComparison.Ordinal))
            {
                if ((fallbackSurfaceBinding.Flags & VividSurfaceBindingFlags.BaseColor) != 0)
                {
                    resolvedBinding = fallbackSurfaceBinding;
                    return true;
                }
                resolvedBinding = default;
                return false;
            }

            if (slot.SampleKind == VividSlabTextureSampleKind.Mask
                || string.Equals(propName, "_MaskMap", StringComparison.Ordinal)
                || string.Equals(propName, "_RMOMap", StringComparison.Ordinal)
                || string.Equals(propName, "_MetallicGlossMap", StringComparison.Ordinal)
                || string.Equals(propName, "_RoughnessMap", StringComparison.Ordinal)
                || string.Equals(propName, "_HeightMap", StringComparison.Ordinal)
                || string.Equals(propName, "_DisplacementMap", StringComparison.Ordinal))
            {
                if ((fallbackSurfaceBinding.Flags & VividSurfaceBindingFlags.Mask) != 0)
                {
                    resolvedBinding = fallbackSurfaceBinding;
                    return true;
                }
                resolvedBinding = default;
                return false;
            }

            resolvedBinding = default;
            return false;
        }

        private static void AppendGenericMaterialResources(
            VividGPUDrivenSceneData sceneData,
            in GPUDrivenCompiledMaterialInstance compiledMaterial,
            GPUDrivenMaterialProxy baseProxy,
            GPUDrivenMaterialProxy topProxy,
            in VividSurfaceBindingData baseBinding,
            in VividSurfaceBindingData topBinding,
            IGPUDrivenTextureBackend textureBackend)
        {
            if (textureBackend == null)
                throw new ArgumentNullException(nameof(textureBackend));
            MaterialProgramRuntimeBinding program =
                compiledMaterial.ProgramBinding;
            var resources = new VividMaterialResourceData[program.ResourceCount];
            for (int bindingIndex = 0;
                 bindingIndex < program.ResourceBindings.Count;
                 bindingIndex++)
            {
                MaterialRuntimeResourceBindingDescriptor binding =
                    program.ResourceBindings[bindingIndex];

                if (baseProxy.TryGetTextureOverride(
                        binding.Declaration,
                        out GPUDrivenMaterialTextureOverride textureOverride))
                {
                    resources[binding.Slot] = CreateTextureOverrideResource(
                        binding.Declaration,
                        textureOverride,
                        baseProxy,
                        topProxy,
                        textureBackend);
                    continue;
                }

                resources[binding.Slot] =
                    CreateStandardLitCompatibilityResource(
                        binding.Declaration,
                        baseProxy,
                        topProxy,
                        baseBinding,
                        topBinding);
            }
            sceneData.MutableMaterialResources.AddRange(resources);
        }

        internal static VividMaterialResourceData CreateTextureOverrideResource(
            in MaterialResourceDeclaration declaration,
            in GPUDrivenMaterialTextureOverride textureOverride,
            GPUDrivenMaterialProxy baseProxy,
            GPUDrivenMaterialProxy topProxy,
            IGPUDrivenTextureBackend textureBackend)
        {
            if (textureOverride.Texture != null
                && textureBackend is IGPUDrivenVirtualTextureBackend)
            {
                throw new NotSupportedException(
                    $"Material resource '{declaration.Symbol}' uses a raw Texture2D "
                    + "override, which is not supported by the Virtual Texture "
                    + "backend. Use the Bindless backend until generic VT resource "
                    + "overrides are available.");
            }

            GPUDrivenSurfaceTextureSet authoredOverride =
                CreateAuthoredOverrideTextureSet(
                    declaration,
                    textureOverride,
                    textureBackend);

            if (!MaterialNativeTemplateDeclarationAdapter.TryGetTexture(
                    declaration,
                    out MaterialTextureResource compatibilityResource))
            {
                VividSurfaceBindingData genericBinding =
                    textureBackend.CreateSurfaceBinding(authoredOverride);
                return CreateGenericMaterialResource(
                    textureOverride,
                    genericBinding);
            }

            bool useTop = MaterialNativeTemplateDeclarationAdapter.IsTopSlabTexture(
                compatibilityResource);
            GPUDrivenMaterialProxy sourceProxy = useTop ? topProxy : baseProxy;
            if (sourceProxy == null)
            {
                throw new InvalidOperationException(
                    $"StandardLit compatibility resource '{declaration.Symbol}' requires a missing top-slab proxy.");
            }

            GPUDrivenSurfaceTextureSet sourceTextures =
                ExtractSurfaceTextures(sourceProxy, textureBackend);
            GPUDrivenSurfaceTextureSet overrideTextures =
                textureOverride.StreamedVirtualTexture != null
                    ? authoredOverride
                    : CreateCompatibilityOverrideTextureSet(
                        compatibilityResource,
                        textureOverride.Texture,
                        sourceTextures);
            VividSurfaceBindingData overrideBinding =
                textureBackend.CreateSurfaceBinding(overrideTextures);
            VividMaterialResourceData resource = CreateGenericMaterialResource(
                sourceProxy,
                overrideBinding);
            resource.TextureTilingOffset = new float4(
                textureOverride.TilingOffset.x,
                textureOverride.TilingOffset.y,
                textureOverride.TilingOffset.z,
                textureOverride.TilingOffset.w);
            return resource;
        }

        private static GPUDrivenSurfaceTextureSet
            CreateAuthoredOverrideTextureSet(
                in MaterialResourceDeclaration declaration,
                in GPUDrivenMaterialTextureOverride textureOverride,
                IGPUDrivenTextureBackend textureBackend)
        {
            VividVirtualTextureAsset streamedVirtualTexture =
                textureOverride.StreamedVirtualTexture;
            if (streamedVirtualTexture != null)
            {
                if (!textureBackend.CanUseStreamedVirtualTexture(
                        streamedVirtualTexture))
                {
                    throw new NotSupportedException(
                        $"Material resource '{declaration.Symbol}' uses a streamed "
                        + "Virtual Texture override that is not supported by the "
                        + $"'{textureBackend.DisplayName}' texture backend.");
                }

                return new GPUDrivenSurfaceTextureSet(
                    streamedVirtualTexture,
                    null,
                    null,
                    null);
            }

            return CreateGenericOverrideTextureSet(
                declaration.SampleClass,
                textureOverride.Texture);
        }

        private static GPUDrivenSurfaceTextureSet
            CreateGenericOverrideTextureSet(
                MaterialTextureSampleClass sampleClass,
                Texture2D texture)
        {
            switch (sampleClass)
            {
                case MaterialTextureSampleClass.Raw:
                case MaterialTextureSampleClass.Mask:
                    return new GPUDrivenSurfaceTextureSet(null, null, texture);
                case MaterialTextureSampleClass.Color:
                    return new GPUDrivenSurfaceTextureSet(texture, null, null);
                case MaterialTextureSampleClass.Normal:
                    return new GPUDrivenSurfaceTextureSet(null, texture, null);
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(sampleClass),
                        sampleClass,
                        null);
            }
        }

        private static GPUDrivenSurfaceTextureSet
            CreateCompatibilityOverrideTextureSet(
                MaterialTextureResource resource,
                Texture2D textureOverride,
                in GPUDrivenSurfaceTextureSet source)
        {
            switch (resource)
            {
                case MaterialTextureResource.BaseColor:
                case MaterialTextureResource.TopBaseColor:
                    return new GPUDrivenSurfaceTextureSet(
                        null,
                        textureOverride,
                        source.Normal,
                        source.Mask,
                        source.MaskMode);
                case MaterialTextureResource.BaseNormal:
                case MaterialTextureResource.TopNormal:
                    return new GPUDrivenSurfaceTextureSet(
                        null,
                        source.BaseColor,
                        textureOverride,
                        source.Mask,
                        source.MaskMode);
                case MaterialTextureResource.BaseMask:
                case MaterialTextureResource.TopMask:
                    return new GPUDrivenSurfaceTextureSet(
                        null,
                        source.BaseColor,
                        source.Normal,
                        textureOverride,
                        source.MaskMode);
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(resource),
                        resource,
                        null);
            }
        }

        private static void AppendGenericMaterialResources(
            VividGPUDrivenSceneData sceneData,
            in GPUDrivenCompiledMaterialInstance compiledMaterial,
            in VividMaterialData materialData,
            in VividSurfaceBindingData surfaceBinding)
        {
            for (int bindingIndex = 0;
                 bindingIndex < compiledMaterial.ProgramBinding.ResourceCount;
                 bindingIndex++)
            {
                sceneData.MutableMaterialResources.Add(
                    CreateGenericMaterialResource(materialData, surfaceBinding));
            }
        }

        private static VividMaterialResourceData CreateGenericMaterialResource(
            GPUDrivenMaterialProxy proxy,
            in VividSurfaceBindingData surfaceBinding)
        {
            return new VividMaterialResourceData
            {
                SurfaceBinding = surfaceBinding,
                TextureTilingOffset = new float4(
                    proxy.TextureTilingOffset.x,
                    proxy.TextureTilingOffset.y,
                    proxy.TextureTilingOffset.z,
                    proxy.TextureTilingOffset.w),
                MetallicSmoothnessRemap = new float4(
                    proxy.MetallicRemap.x,
                    proxy.MetallicRemap.y,
                    proxy.SmoothnessRemap.x,
                    proxy.SmoothnessRemap.y),
                AmbientOcclusionRemap = new float4(
                    proxy.AmbientOcclusionRemap.x,
                    proxy.AmbientOcclusionRemap.y,
                    0.0f,
                    0.0f),
                NormalsStrength = proxy.BumpScale,
                MaskMode = (uint) proxy.MaskMode,
            };
        }

        private static VividMaterialResourceData CreateGenericMaterialResource(
            in GPUDrivenMaterialTextureOverride textureOverride,
            in VividSurfaceBindingData surfaceBinding)
        {
            return new VividMaterialResourceData
            {
                SurfaceBinding = surfaceBinding,
                TextureTilingOffset = new float4(
                    textureOverride.TilingOffset.x,
                    textureOverride.TilingOffset.y,
                    textureOverride.TilingOffset.z,
                    textureOverride.TilingOffset.w),
                MetallicSmoothnessRemap = new float4(0.0f, 1.0f, 0.0f, 1.0f),
                AmbientOcclusionRemap = new float4(0.0f, 1.0f, 0.0f, 0.0f),
                NormalsStrength = 1.0f,
                MaskMode = (uint) GPUDrivenMaterialMaskMode.None,
            };
        }

        private static VividMaterialResourceData
            CreateStandardLitCompatibilityResource(
                in MaterialResourceDeclaration declaration,
                GPUDrivenMaterialProxy baseProxy,
                GPUDrivenMaterialProxy topProxy,
                in VividSurfaceBindingData baseBinding,
                in VividSurfaceBindingData topBinding)
        {
            if (!MaterialNativeTemplateDeclarationAdapter.TryGetTexture(
                    declaration,
                    out MaterialTextureResource resource))
            {
                throw new InvalidOperationException(
                    $"Material resource '{declaration.Symbol}' ({declaration.Type}) has no texture override on proxy '{baseProxy.name}'.");
            }

            bool useTop = MaterialNativeTemplateDeclarationAdapter.IsTopSlabTexture(
                resource);
            GPUDrivenMaterialProxy sourceProxy = useTop ? topProxy : baseProxy;
            if (sourceProxy == null)
            {
                throw new InvalidOperationException(
                    $"StandardLit compatibility resource '{declaration.Symbol}' requires a missing top-slab proxy.");
            }
            VividMaterialResourceData materialResource =
                CreateGenericMaterialResource(
                sourceProxy,
                useTop ? topBinding : baseBinding);
            materialResource.SurfaceBinding = RemapCompatibilitySampleBinding(
                materialResource.SurfaceBinding,
                resource);
            return materialResource;
        }

        private static VividSurfaceBindingData RemapCompatibilitySampleBinding(
            in VividSurfaceBindingData source,
            MaterialTextureResource resource)
        {
            VividSurfaceBindingData result = source;
            switch (resource)
            {
                case MaterialTextureResource.BaseColor:
                case MaterialTextureResource.TopBaseColor:
                    return result;
                case MaterialTextureResource.BaseNormal:
                case MaterialTextureResource.TopNormal:
                    result.BaseColorResource = source.NormalResource;
                    result.Flags &= ~VividSurfaceBindingFlags.BaseColor;
                    if ((source.Flags & VividSurfaceBindingFlags.Normal) != 0)
                        result.Flags |= VividSurfaceBindingFlags.BaseColor;
                    return result;
                case MaterialTextureResource.BaseMask:
                case MaterialTextureResource.TopMask:
                    result.BaseColorResource = source.MaskResource;
                    result.Flags &= ~VividSurfaceBindingFlags.BaseColor;
                    if ((source.Flags & VividSurfaceBindingFlags.Mask) != 0)
                        result.Flags |= VividSurfaceBindingFlags.BaseColor;
                    return result;
                default:
                    throw new ArgumentOutOfRangeException(
                        nameof(resource),
                        resource,
                        null);
            }
        }

        private static VividMaterialResourceData CreateGenericMaterialResource(
            in VividMaterialData materialData,
            in VividSurfaceBindingData surfaceBinding)
        {
            return new VividMaterialResourceData
            {
                SurfaceBinding = surfaceBinding,
                TextureTilingOffset = materialData.TextureTilingOffset,
                MetallicSmoothnessRemap = materialData.MetallicSmoothnessRemap,
                AmbientOcclusionRemap = materialData.AmbientOcclusionRemap,
                NormalsStrength = materialData.NormalsStrength,
                MaskMode = materialData.Padding0,
            };
        }

        private void WarnMissingMaterialProxy(
            MeshletRenderer meshletRenderer,
            Material material,
            int subMeshIndex
        )
        {
            var warningKey = material != null
                ? (material.GetEntityId(), -1)
                : (meshletRenderer != null ? meshletRenderer.GetEntityId() : EntityId.None, subMeshIndex);

            if (!m_MissingProxyWarningKeys.Add(warningKey))
            {
                return;
            }

            string rendererName = meshletRenderer != null ? meshletRenderer.name : "<unknown>";
            string materialName = material != null ? material.name : "<null>";
            Debug.LogWarning(
                $"[VividRP] MeshletRenderer '{rendererName}' submesh {subMeshIndex} uses unsupported material '{materialName}' without a GPUDriven material proxy; Visibility Deferred will resolve it as Error.",
                meshletRenderer
            );
        }

        private static VividMaterialData CreateMaterialData(
            Material material,
            uint surfaceBindingIndex
        )
        {
            return new VividMaterialData
            {
                AlbedoColor = GetColor(material, s_BaseColorPropertyId, Color.white),
                TextureTilingOffset = GetTilingOffset(material),
                Emission = material != null && IsStandardLitShader(material.shader)
                    ? ConvertMaterialColorForGPU(GPUDrivenMaterialCompiler.ResolveStandardLitEmissionColor(material, out _))
                    : GetColor(material, s_EmissionColorPropertyId, Color.black),
                MetallicSmoothnessRemap = new float4(
                    GetFloat(material, s_MetallicRemapMinPropertyId, 0.0f),
                    GetFloat(material, s_MetallicRemapMaxPropertyId, 1.0f),
                    GetFloat(material, s_SmoothnessRemapMinPropertyId, 0.0f),
                    GetFloat(material, s_SmoothnessRemapMaxPropertyId, 1.0f)),
                AmbientOcclusionRemap = new float4(
                    GetFloat(material, s_AORemapMinPropertyId, 0.0f),
                    GetFloat(material, s_AORemapMaxPropertyId, 1.0f),
                    0.0f,
                    0.0f),
                SurfaceBindingIndex = surfaceBindingIndex,
                NormalsStrength = GetFloat(material, s_BumpScalePropertyId, 1.0f),
                Roughness = GetRoughness(material),
                Metallic = GetFloat(material, s_MetallicPropertyId, 0.0f),
                SpecularAAScreenSpaceVariance = 0.0f,
                SpecularAAThreshold = 0.0f,
                GeometryFlags = VividGeometryFlags.None,
                MaterialFlags = GetMaterialFlags(material),
                RendererListID = GetRendererListId(material),
                AlphaClipThreshold = GetAlphaClipThreshold(material),
                Padding0 = (uint) GetMaskMode(material),
                Padding1 = 0,
                SpecularIOR = Mathf.Clamp(GetFloat(material, s_SpecularIORPropertyId, 1.5f), 1.0f, 3.0f),
                ClearCoatMask = GetFloat(material, s_ClearCoatMaskPropertyId, 0.0f) > 0.001f
                    ? Mathf.Clamp01(GetFloat(material, s_ClearCoatMaskPropertyId, 0.0f))
                    : 0.0f,
                ClearCoatSmoothness = Mathf.Clamp01(GetFloat(material, s_ClearCoatSmoothnessPropertyId, 1.0f)),
                Padding2 = 0.0f,
            };
        }

        private static VividMaterialData CreateTerrainMaterialData(
            VividTerrainData terrainData,
            in VividTerrainLayerData layer,
            uint surfaceBindingIndex,
            uint terrainMaterialIndex
        )
        {
            float4 textureTilingOffset = GetTerrainLayerTilingOffset(terrainData, layer);
            bool usesLayerBlend = terrainMaterialIndex != VividSurfaceBindingData.InvalidResource;

            return new VividMaterialData
            {
                AlbedoColor = new float4(1.0f),
                TextureTilingOffset = textureTilingOffset,
                Emission = new float4(0.0f),
                MetallicSmoothnessRemap = new float4(0.0f, 1.0f, 0.0f, 1.0f),
                AmbientOcclusionRemap = new float4(0.0f, 1.0f, 0.0f, 0.0f),
                SurfaceBindingIndex = surfaceBindingIndex,
                NormalsStrength = layer.NormalScale,
                Roughness = 1.0f - Mathf.Clamp01(layer.Smoothness),
                Metallic = Mathf.Clamp01(layer.Metallic),
                SpecularAAScreenSpaceVariance = 0.0f,
                SpecularAAThreshold = 0.0f,
                GeometryFlags = VividGeometryFlags.None,
                MaterialFlags = usesLayerBlend ? VividMaterialFlags.Terrain : VividMaterialFlags.None,
                RendererListID = VividRendererListID.Default,
                AlphaClipThreshold = 0.0f,
                Padding0 = layer.MaskMapTexture != null
                    ? (uint) GPUDrivenMaterialMaskMode.PackedMetallicOcclusionSmoothness
                    : (uint) GPUDrivenMaterialMaskMode.None,
                Padding1 = usesLayerBlend ? terrainMaterialIndex : 0u,
                SpecularIOR = 1.5f,
                ClearCoatMask = 0.0f,
                ClearCoatSmoothness = 0.0f,
                Padding2 = 0.0f,
            };
        }

        private static VividMaterialData CreateCompositeTerrainMaterialData(
            uint surfaceBindingIndex,
            bool usesTerrainRVT = false,
            uint terrainRVTRecordIndex = 0u)
        {
            return new VividMaterialData
            {
                AlbedoColor = new float4(1.0f),
                TextureTilingOffset = new float4(1.0f, 1.0f, 0.0f, 0.0f),
                Emission = new float4(0.0f),
                MetallicSmoothnessRemap = new float4(0.0f, 1.0f, 0.0f, 1.0f),
                AmbientOcclusionRemap = new float4(0.0f, 1.0f, 0.0f, 0.0f),
                SurfaceBindingIndex = surfaceBindingIndex,
                NormalsStrength = 1.0f,
                Roughness = 1.0f,
                Metallic = 0.0f,
                SpecularAAScreenSpaceVariance = 0.0f,
                SpecularAAThreshold = 0.0f,
                GeometryFlags = VividGeometryFlags.None,
                MaterialFlags = usesTerrainRVT
                    ? VividMaterialFlags.TerrainRuntimeVirtualTexture
                    : VividMaterialFlags.None,
                RendererListID = VividRendererListID.Default,
                AlphaClipThreshold = 0.0f,
                Padding0 = (uint) GPUDrivenMaterialMaskMode.PackedMetallicOcclusionSmoothness,
                Padding1 = usesTerrainRVT ? terrainRVTRecordIndex : 0u,
                SpecularIOR = 1.5f,
                ClearCoatMask = 0.0f,
                ClearCoatSmoothness = 0.0f,
                Padding2 = 0.0f,
            };
        }

        private static VividTerrainLayerGPUData CreateTerrainLayerGPUData(
            VividTerrainData terrainData,
            in VividTerrainLayerData layer,
            uint surfaceBindingIndex)
        {
            return new VividTerrainLayerGPUData
            {
                TextureTilingOffset = GetTerrainLayerTilingOffset(terrainData, layer),
                SurfaceBindingIndex = surfaceBindingIndex,
                NormalsStrength = layer.NormalScale,
                Roughness = 1.0f - Mathf.Clamp01(layer.Smoothness),
                Metallic = Mathf.Clamp01(layer.Metallic),
                MaskMode = layer.MaskMapTexture != null
                    ? (uint) GPUDrivenMaterialMaskMode.PackedMetallicOcclusionSmoothness
                    : (uint) GPUDrivenMaterialMaskMode.None,
            };
        }

        private static float4 GetTerrainLayerTilingOffset(
            VividTerrainData terrainData,
            in VividTerrainLayerData layer)
        {
            Vector4 tilingOffset = VividTerrainSurfaceUtility.GetLayerTilingOffset(
                terrainData.Size,
                layer.TileSize,
                layer.TileOffset);
            return new float4(tilingOffset.x, tilingOffset.y, tilingOffset.z, tilingOffset.w);
        }

        private static uint AppendLiveTerrainControlBinding(
            VividGPUDrivenSceneData sceneData,
            IGPUDrivenTextureBackend textureBackend,
            Texture2D liveControlMap,
            uint liveRevision)
        {
            if (liveControlMap == null)
            {
                return VividSurfaceBindingData.InvalidResource;
            }

            return AppendSurfaceBinding(
                sceneData,
                textureBackend,
                new GPUDrivenSurfaceTextureSet(
                    streamedVirtualTexture: null,
                    baseColor: null,
                    normal: null,
                    mask: liveControlMap,
                    maskMode: GPUDrivenMaterialMaskMode.PackedMetallicOcclusionSmoothness,
                    allowRuntimeTextureProducer: true,
                    runtimeContentRevision: liveRevision));
        }

        private static uint AppendTerrainControlBinding(
            VividGPUDrivenSceneData sceneData,
            IGPUDrivenTextureBackend textureBackend,
            VividTerrainData terrainData,
            int controlMapIndex)
        {
            if (controlMapIndex < 0 || controlMapIndex >= terrainData.ControlMaps.Count)
            {
                return VividSurfaceBindingData.InvalidResource;
            }

            Texture2D controlMap = terrainData.ControlMaps[controlMapIndex];
            if (controlMap == null)
            {
                return VividSurfaceBindingData.InvalidResource;
            }

            VividVirtualTextureAsset streamedAsset = controlMapIndex < terrainData.ControlVirtualTextures.Count
                ? terrainData.ControlVirtualTextures[controlMapIndex]
                : null;

            return AppendSurfaceBinding(
                sceneData,
                textureBackend,
                new GPUDrivenSurfaceTextureSet(
                    streamedAsset,
                    null,
                    null,
                    controlMap,
                    GPUDrivenMaterialMaskMode.PackedMetallicOcclusionSmoothness));
        }

        private static uint AppendSurfaceBinding(
            VividGPUDrivenSceneData sceneData,
            IGPUDrivenTextureBackend textureBackend,
            in GPUDrivenSurfaceTextureSet surfaceTextures)
        {
            uint surfaceBindingIndex = (uint) sceneData.SurfaceBindingCount;
            sceneData.MutableSurfaceBindings.Add(textureBackend.CreateSurfaceBinding(surfaceTextures));
            return surfaceBindingIndex;
        }

        private static GPUDrivenSurfaceTextureSet ExtractSurfaceTextures(
            GPUDrivenMaterialProxy materialProxy,
            IGPUDrivenTextureBackend textureBackend)
        {
            if (UsesVirtualTexturePayload(materialProxy, textureBackend))
            {
                if (materialProxy.HasPerLayerVirtualTextures)
                {
                    return new GPUDrivenSurfaceTextureSet(
                        materialProxy.BaseVirtualTexture,
                        materialProxy.NormalVirtualTexture,
                        materialProxy.MaskVirtualTexture,
                        materialProxy.MaskMode);
                }

                return new GPUDrivenSurfaceTextureSet(
                    materialProxy.StreamedVirtualTexture,
                    null,
                    null,
                    null,
                    materialProxy.MaskMode);
            }

            if (materialProxy.TextureMode == GPUDrivenMaterialProxyTextureMode.VirtualTexture)
            {
                return ExtractSurfaceTextures(materialProxy.SourceMaterial);
            }

            return new GPUDrivenSurfaceTextureSet(
                null,
                materialProxy.BaseMap,
                materialProxy.BumpMap,
                materialProxy.MaskMap,
                materialProxy.MaskMode);
        }

        private static uint ComputeMaterialProxyRevision(
            GPUDrivenMaterialProxy materialProxy,
            IGPUDrivenTextureBackend textureBackend)
        {
            if (materialProxy == null)
                return 0u;

            unchecked
            {
                uint hash = 2166136261u;
                hash = (hash ^ materialProxy.EffectiveRevision) * 16777619u;
                MaterialGraphImportAsset materialGraph =
                    materialProxy.EffectiveMaterialGraph;
                hash = (hash ^ GetObjectRevisionId(materialGraph)) * 16777619u;
                hash = (hash ^ (materialGraph != null
                    ? materialGraph.ContentVersion
                    : 0u)) * 16777619u;
                IReadOnlyList<GPUDrivenMaterialTextureOverride> textureOverrides =
                    materialProxy.TextureOverrides;
                for (int overrideIndex = 0;
                     textureOverrides != null
                     && overrideIndex < textureOverrides.Count;
                     overrideIndex++)
                {
                    GPUDrivenMaterialTextureOverride textureOverride =
                        textureOverrides[overrideIndex];
                    hash = (hash ^ GetObjectRevisionId(textureOverride.Texture))
                        * 16777619u;
                    VividVirtualTextureAsset overrideVirtualTexture =
                        textureOverride.StreamedVirtualTexture;
                    hash = (hash ^ GetObjectRevisionId(overrideVirtualTexture))
                        * 16777619u;
                    hash = (hash ^ (overrideVirtualTexture != null
                        ? overrideVirtualTexture.ContentVersion
                        : 0u)) * 16777619u;
                }
                if (UsesVirtualTexturePayload(materialProxy, textureBackend))
                {
                    VividVirtualTextureAsset asset = materialProxy.StreamedVirtualTexture;
                    hash = (hash ^ GetObjectRevisionId(asset)) * 16777619u;
                    hash = (hash ^ (asset != null ? asset.ContentVersion : 0u)) * 16777619u;

                    VividVirtualTextureAsset baseVt = materialProxy.BaseVirtualTexture;
                    hash = (hash ^ GetObjectRevisionId(baseVt)) * 16777619u;
                    hash = (hash ^ (baseVt != null ? baseVt.ContentVersion : 0u)) * 16777619u;

                    VividVirtualTextureAsset normalVt = materialProxy.NormalVirtualTexture;
                    hash = (hash ^ GetObjectRevisionId(normalVt)) * 16777619u;
                    hash = (hash ^ (normalVt != null ? normalVt.ContentVersion : 0u)) * 16777619u;

                    VividVirtualTextureAsset maskVt = materialProxy.MaskVirtualTexture;
                    hash = (hash ^ GetObjectRevisionId(maskVt)) * 16777619u;
                    hash = (hash ^ (maskVt != null ? maskVt.ContentVersion : 0u)) * 16777619u;
                }
                else if (materialProxy.TextureMode == GPUDrivenMaterialProxyTextureMode.VirtualTexture)
                {
                    GPUDrivenSurfaceTextureSet fallbackTextures =
                        ExtractSurfaceTextures(materialProxy.SourceMaterial);
                    hash = (hash ^ GetObjectRevisionId(fallbackTextures.BaseColor)) * 16777619u;
                    hash = (hash ^ GetObjectRevisionId(fallbackTextures.Normal)) * 16777619u;
                    hash = (hash ^ GetObjectRevisionId(fallbackTextures.Mask)) * 16777619u;
                }
                if (materialProxy.Model == GPUDrivenMaterialProxyModel.DualSlab)
                {
                    GPUDrivenDualSlabMaterialDefinition definition =
                        materialProxy.DualSlabDefinition;
                    hash = (hash ^ GetObjectRevisionId(definition)) * 16777619u;
                    hash = (hash ^ (definition != null ? definition.Revision : 0u)) * 16777619u;
                    GPUDrivenMaterialProxy topSlab = definition != null
                        ? definition.TopSlab
                        : null;
                    if (topSlab != null
                        && GPUDrivenMaterialCompiler.TryValidateMaterialProxy(
                            materialProxy,
                            out _))
                    {
                        hash = (hash ^ ComputeMaterialProxyRevision(topSlab, textureBackend))
                               * 16777619u;
                    }
                    else if (topSlab != null)
                    {
                        // Invalid nested/self-referential topology must remain
                        // hashable so validation can report it without recursing.
                        hash = (hash ^ GetObjectRevisionId(topSlab)) * 16777619u;
                        hash = (hash ^ topSlab.Revision) * 16777619u;
                    }
                }
                return hash;
            }
        }

        private static bool UsesVirtualTexturePayload(
            GPUDrivenMaterialProxy materialProxy,
            IGPUDrivenTextureBackend textureBackend)
        {
            if (textureBackend is IGPUDrivenVirtualTextureBackend)
                return true;

            if (materialProxy == null)
                return false;

            if (materialProxy.StreamedVirtualTexture != null
                && textureBackend.CanUseStreamedVirtualTexture(materialProxy.StreamedVirtualTexture))
            {
                return true;
            }

            return (materialProxy.BaseVirtualTexture != null
                    && textureBackend.CanUseStreamedVirtualTexture(materialProxy.BaseVirtualTexture))
                   || (materialProxy.NormalVirtualTexture != null
                       && textureBackend.CanUseStreamedVirtualTexture(materialProxy.NormalVirtualTexture))
                   || (materialProxy.MaskVirtualTexture != null
                       && textureBackend.CanUseStreamedVirtualTexture(materialProxy.MaskVirtualTexture));
        }

        private static GPUDrivenSurfaceTextureSet ExtractSurfaceTextures(Material material)
        {
            Texture baseColor = GetTexture(material, s_BaseMapPropertyId) ?? GetTexture(material, s_MainTexPropertyId);
            Texture normal = GetTexture(material, s_BumpMapPropertyId);
            Texture mask = GetTexture(material, s_MaskMapPropertyId)
                           ?? GetTexture(material, s_RMOMapPropertyId)
                           ?? GetTexture(material, s_MetallicGlossMapPropertyId)
                           ?? GetTexture(material, s_RoughnessMapPropertyId);
            return new GPUDrivenSurfaceTextureSet(null, baseColor, normal, mask, GetMaskMode(material));
        }

        private static GPUDrivenMaterialMaskMode GetMaskMode(Material material)
        {
            if (GetTexture(material, s_MaskMapPropertyId) != null)
                return GPUDrivenMaterialMaskMode.PackedMetallicOcclusionSmoothness;
            if (GetTexture(material, s_RMOMapPropertyId) != null)
                return GPUDrivenMaterialMaskMode.RoughnessMetallicOcclusion;
            if (GetTexture(material, s_MetallicGlossMapPropertyId) != null)
                return GPUDrivenMaterialMaskMode.MetallicSmoothness;
            if (GetTexture(material, s_RoughnessMapPropertyId) != null)
                return GPUDrivenMaterialMaskMode.Roughness;

            return GPUDrivenMaterialMaskMode.None;
        }

        private static VividInstanceData CreateInstanceData(
            in VividMeshletRendererRenderData trackedData,
            int materialIndex,
            in MeshletAssetMetadata meshMetadata,
            in Bounds localBounds,
            float worldPositionOffsetPaddingWS = 0.0f,
            float worldPositionOffsetDisableDistance = 0.0f
        )
        {
            float wpoPad = float.IsFinite(worldPositionOffsetPaddingWS)
                ? Mathf.Max(0.0f, worldPositionOffsetPaddingWS)
                : 0.0f;
            float wpoDisableDist = float.IsFinite(worldPositionOffsetDisableDistance)
                ? Mathf.Max(0.0f, worldPositionOffsetDisableDistance)
                : 0.0f;
            return new VividInstanceData
            {
                ObjectToWorldMatrix = ToFloat4x4(trackedData.objectToWorldMatrix),
                WorldToObjectMatrix = ToFloat4x4(trackedData.worldToObjectMatrix),
                AABBMin = new float4(localBounds.min.x, localBounds.min.y, localBounds.min.z, wpoDisableDist),
                AABBMax = new float4(localBounds.max.x, localBounds.max.y, localBounds.max.z, wpoPad),
                TopMeshLODStartIndex = meshMetadata.TopMeshLODStartIndex,
                TotalMeshLODCount = meshMetadata.TotalMeshLODCount,
                MaterialIndex = (uint) materialIndex,
                MeshLODLevelCount = meshMetadata.MeshLODLevelCount,
                LODErrorScale = 1.0f,
                PassMask = ExtractPassMask(trackedData.shadowCastingMode),
                Flags = ExtractInstanceFlags(trackedData),
                ShaderUserValue = trackedData.shaderUserValue,
            };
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

        private static VividInstanceFlags ExtractInstanceFlags(in VividMeshletRendererRenderData trackedData)
        {
            VividInstanceFlags flags = VividInstanceFlags.None;
            VividMeshletRendererFlags rendererFlags = trackedData.flags;

            bool isDisabled = (rendererFlags & VividMeshletRendererFlags.ActiveInHierarchy) == 0
                || (rendererFlags & VividMeshletRendererFlags.Enabled) == 0
                || (rendererFlags & VividMeshletRendererFlags.SourceRendererEnabled) == 0;

            if (isDisabled)
            {
                flags |= VividInstanceFlags.Disabled;
            }

            if (trackedData.objectToWorldMatrix.determinant < 0.0f)
            {
                flags |= VividInstanceFlags.FlipWindingOrder;
            }

            if (trackedData.shadowCastingMode == ShadowCastingMode.TwoSided)
            {
                flags |= VividInstanceFlags.TwoSidedShadows;
            }

            return flags;
        }

        private static Material GetMaterialForSubMesh(Material[] sharedMaterials, int subMeshIndex)
        {
            if (sharedMaterials == null || sharedMaterials.Length == 0)
            {
                return null;
            }

            int materialIndex = Mathf.Clamp(subMeshIndex, 0, sharedMaterials.Length - 1);
            return sharedMaterials[materialIndex];
        }

        private static GPUDrivenMaterialProxy GetMaterialProxyForSubMesh(
            GPUDrivenMaterialProxy[] materialProxies,
            int subMeshIndex
        )
        {
            if (materialProxies == null || materialProxies.Length == 0)
            {
                return null;
            }

            int materialIndex = Mathf.Clamp(subMeshIndex, 0, materialProxies.Length - 1);
            return materialProxies[materialIndex];
        }

        private static Texture GetTexture(Material material, int propertyId)
        {
            return material != null && material.HasProperty(propertyId) ? material.GetTexture(propertyId) : null;
        }

        private static float4 GetColor(Material material, int propertyId, Color fallback)
        {
            Color color = material != null && material.HasProperty(propertyId)
                ? material.GetColor(propertyId)
                : fallback;
            return ConvertMaterialColorForGPU(color);
        }

        internal static float4 ConvertMaterialColorForGPU(Color color)
        {
            return GPUDrivenMaterialCompiler.ConvertMaterialColorForGPU(color);
        }

        private static float4 GetTilingOffset(Material material)
        {
            int texturePropertyId = material != null && material.HasProperty(s_BaseMapPropertyId)
                ? s_BaseMapPropertyId
                : s_MainTexPropertyId;

            if (material == null || !material.HasProperty(texturePropertyId))
            {
                return new float4(1.0f, 1.0f, 0.0f, 0.0f);
            }

            Vector2 scale = material.GetTextureScale(texturePropertyId);
            Vector2 offset = material.GetTextureOffset(texturePropertyId);
            return new float4(scale.x, scale.y, offset.x, offset.y);
        }

        private static float GetFloat(Material material, int propertyId, float fallback)
        {
            return material != null && material.HasProperty(propertyId) ? material.GetFloat(propertyId) : fallback;
        }

        private static float GetRoughness(Material material)
        {
            if (material == null)
            {
                return 1.0f;
            }

            if (material.HasProperty(s_SmoothnessPropertyId))
            {
                return 1.0f - Mathf.Clamp01(material.GetFloat(s_SmoothnessPropertyId));
            }

            return 1.0f;
        }

        private static VividMaterialFlags GetMaterialFlags(Material material)
        {
            if (IsSimpleForwardShader(material != null ? material.shader : null))
            {
                return VividMaterialFlags.Unlit;
            }

            return VividMaterialFlags.None;
        }

        private static bool IsSimpleForwardShader(Shader shader)
        {
            if (shader == null)
            {
                return false;
            }

            if (!s_SimpleForwardShaderResolved)
            {
                s_SimpleForwardShader = Shader.Find(SimpleForwardShaderName);
                s_SimpleForwardShaderResolved = true;
            }

            if (s_SimpleForwardShader != null)
            {
                return shader == s_SimpleForwardShader;
            }

            if (s_SimpleForwardShaderMatchCache.TryGetValue(shader, out bool isSimpleForwardShader))
            {
                return isSimpleForwardShader;
            }

            isSimpleForwardShader = string.Equals(shader.name, SimpleForwardShaderName, StringComparison.Ordinal);
            s_SimpleForwardShaderMatchCache.Add(shader, isSimpleForwardShader);
            return isSimpleForwardShader;
        }

        private static bool IsStandardLitShader(Shader shader)
        {
            return shader != null
                && (string.Equals(
                        shader.name,
                        StandardLitShaderName,
                        StringComparison.Ordinal)
                    || string.Equals(
                        shader.name,
                        StandardLitSlabShaderName,
                        StringComparison.Ordinal));
        }

        private static VividRendererListID GetRendererListId(Material material)
        {
            VividRendererListID rendererListId = VividRendererListID.Default;

            if (material != null)
            {
                int cullMode = material.HasProperty(s_CullPropertyId)
                    ? Mathf.RoundToInt(material.GetFloat(s_CullPropertyId))
                    : (int) CullMode.Back;

                if (cullMode == (int) CullMode.Front)
                {
                    rendererListId |= VividRendererListID.CullFront;
                }
                else if (cullMode == (int) CullMode.Off)
                {
                    rendererListId |= VividRendererListID.CullOff;
                }

                if (IsAlphaClipEnabled(material))
                {
                    rendererListId |= VividRendererListID.AlphaTest;
                }
            }

            return rendererListId;
        }

        private static bool IsAlphaClipEnabled(Material material)
        {
            return material != null &&
                   ((material.HasProperty(s_AlphaClipPropertyId) && material.GetFloat(s_AlphaClipPropertyId) > 0.5f) ||
                    material.IsKeywordEnabled("_ALPHATEST_ON"));
        }

        private static float GetAlphaClipThreshold(Material material)
        {
            return IsAlphaClipEnabled(material) && material.HasProperty(s_CutoffPropertyId)
                ? material.GetFloat(s_CutoffPropertyId)
                : 0.0f;
        }

        private static float4 ToFloat4(Vector3 value)
        {
            return new float4(value.x, value.y, value.z, 0.0f);
        }

        private static float4x4 ToFloat4x4(Matrix4x4 value)
        {
            return new float4x4(
                new float4(value.m00, value.m10, value.m20, value.m30),
                new float4(value.m01, value.m11, value.m21, value.m31),
                new float4(value.m02, value.m12, value.m22, value.m32),
                new float4(value.m03, value.m13, value.m23, value.m33)
            );
        }

        private readonly struct MeshletAssetMetadata
        {
            public MeshletAssetMetadata(
                uint topMeshLODStartIndex,
                uint totalMeshLODCount,
                uint meshLODLevelCount,
                uint assetVersion,
                int maxVisibleMeshletRenderRequestCount)
            {
                TopMeshLODStartIndex = topMeshLODStartIndex;
                TotalMeshLODCount = totalMeshLODCount;
                MeshLODLevelCount = meshLODLevelCount;
                AssetVersion = assetVersion;
                MaxVisibleMeshletRenderRequestCount = maxVisibleMeshletRenderRequestCount;
            }

            public uint TopMeshLODStartIndex { get; }

            public uint TotalMeshLODCount { get; }

            public uint MeshLODLevelCount { get; }

            public uint AssetVersion { get; }

            public int MaxVisibleMeshletRenderRequestCount { get; }
        }

        private readonly struct MaterialMetadata
        {
            public MaterialMetadata(int materialIndex, uint revision)
            {
                MaterialIndex = materialIndex;
                Revision = revision;
            }

            public int MaterialIndex { get; }

            public uint Revision { get; }
        }

        private readonly struct FallbackMaterialReference
        {
            public FallbackMaterialReference(Material material, EntityId materialId)
            {
                Material = material;
                MaterialId = materialId;
            }

            public Material Material { get; }

            public EntityId MaterialId { get; }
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

        private sealed class EntityIdSubMeshIndexComparer : IEqualityComparer<(EntityId entityId, int subMeshIndex)>
        {
            public bool Equals(
                (EntityId entityId, int subMeshIndex) x,
                (EntityId entityId, int subMeshIndex) y)
            {
                return x.subMeshIndex == y.subMeshIndex
                       && EntityId.ToULong(x.entityId) == EntityId.ToULong(y.entityId);
            }

            public int GetHashCode((EntityId entityId, int subMeshIndex) obj)
            {
                unchecked
                {
                    return (EntityId.ToULong(obj.entityId).GetHashCode() * 397) ^ obj.subMeshIndex;
                }
            }
        }
    }
}
