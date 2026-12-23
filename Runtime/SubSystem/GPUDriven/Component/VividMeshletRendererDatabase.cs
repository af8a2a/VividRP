using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.SceneECS;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace VividRP.Runtime.GPUDriven
{
    [Flags]
    internal enum VividMeshletRendererChangeFlags : byte
    {
        None = 0,
        Added = 1 << 0,
        Removed = 1 << 1,
        Transform = 1 << 2,
        RenderState = 1 << 3,
        Resources = 1 << 4,
    }

    internal readonly struct VividMeshletRendererChange
    {
        internal VividMeshletRendererChange(EntityId entityId, VividMeshletRendererChangeFlags flags)
        {
            EntityId = entityId;
            Flags = flags;
        }

        internal EntityId EntityId { get; }

        internal VividMeshletRendererChangeFlags Flags { get; }
    }

    [Flags]
    public enum VividMeshletRendererFlags : uint
    {
        None = 0,
        ActiveInHierarchy = 1u << 0,
        Enabled = 1u << 1,
        Valid = 1u << 2,
        SourceRendererEnabled = 1u << 3,
        CastShadows = 1u << 4,
        ReceiveShadows = 1u << 5,
        Static = 1u << 6,
        Skinned = 1u << 7,
    }

    public struct VividMeshletRendererRenderData
    {
        public EntityId meshletRendererEntityId;
        public EntityId sourceRendererEntityId;
        public EntityId sourceMeshEntityId;
        public Matrix4x4 objectToWorldMatrix;
        public Matrix4x4 worldToObjectMatrix;
        public Bounds localBounds;
        public Bounds worldBounds;
        public float worldPositionOffsetPadding;
        public float worldPositionOffsetDisableDistance;
        internal uint cameraLayerMask;
        public uint renderingLayerMask;
        public uint shaderUserValue;
        public ShadowCastingMode shadowCastingMode;
        public MotionVectorGenerationMode motionVectorGenerationMode;
        public VividMeshletRendererFlags flags;
        public int subMeshCount;
        public int materialCount;
    }

    public readonly struct VividMeshletRendererResources
    {
        public VividMeshletRendererResources(
            MeshletRenderer meshletRenderer,
            Renderer sourceRenderer,
            Mesh sourceMesh,
            Material[] sourceMaterials,
            VividMeshletCollectionAsset[] meshletCollections,
            GPUDrivenMaterialProxy[] materialProxies
        )
        {
            MeshletRenderer = meshletRenderer;
            SourceRenderer = sourceRenderer;
            SourceMesh = sourceMesh;
            Terrain = null;
            TerrainData = null;
            SharedMaterials = sourceMaterials ?? Array.Empty<Material>();
            MeshletCollections = meshletCollections ?? Array.Empty<VividMeshletCollectionAsset>();
            MaterialProxies = materialProxies ?? Array.Empty<GPUDrivenMaterialProxy>();
            LocalBounds = Array.Empty<Bounds>();
        }

        public VividMeshletRendererResources(
            VividTerrain terrain,
            VividTerrainData terrainData,
            Material sourceMaterial,
            VividMeshletCollectionAsset[] meshletCollections,
            Bounds[] localBounds
        )
        {
            MeshletRenderer = null;
            SourceRenderer = null;
            SourceMesh = null;
            Terrain = terrain;
            TerrainData = terrainData;
            SharedMaterials = sourceMaterial != null
                ? new[] { sourceMaterial }
                : Array.Empty<Material>();
            MeshletCollections = meshletCollections ?? Array.Empty<VividMeshletCollectionAsset>();
            MaterialProxies = Array.Empty<GPUDrivenMaterialProxy>();
            LocalBounds = localBounds ?? Array.Empty<Bounds>();
        }

        public MeshletRenderer MeshletRenderer { get; }

        public Renderer SourceRenderer { get; }

        public Mesh SourceMesh { get; }

        public VividTerrain Terrain { get; }

        public VividTerrainData TerrainData { get; }

        public Material[] SharedMaterials { get; }

        public VividMeshletCollectionAsset[] MeshletCollections { get; }

        // Immutable database snapshot. Update bindings through
        // MeshletRenderer.SetMaterialProxies so resource revisions stay in sync.
        public GPUDrivenMaterialProxy[] MaterialProxies { get; }

        public Bounds[] LocalBounds { get; }

        public bool IsTerrain => Terrain != null;
    }

    public sealed class VividMeshletRendererDatabase
    {
        private static readonly ProfilerMarker s_SyncDirtyRenderersMarker =
            new("VividRP.GPUDriven.MeshletRendererDatabase.SyncDirtyRenderers");

        private readonly List<VividMeshletRendererRenderData> m_RendererData = new();
        private readonly List<VividMeshletRendererResources> m_RendererResources = new();
        private readonly Dictionary<EntityId, int> m_EntityIdToDataIndex = new();
        private readonly List<EntityId> m_SdfRenderers = new();
        private readonly Dictionary<EntityId, int> m_SdfRendererIndices = new();
        private readonly Dictionary<EntityId, VividMeshletRendererChangeFlags> m_PrimitiveChanges = new();
        private List<MeshletRenderer> m_DirtyRenderers = new();
        private List<MeshletRenderer> m_DirtyRenderersScratch = new();
        private readonly bool m_EnableEngineTracking;
        private VividMeshletEcsModule m_EcsModule;
        private bool m_EngineTrackingRegistered;
        private uint m_StructureRevision;
        private uint m_ResourceRevision;
        private uint m_InstanceRevision;
        private uint m_ClearEpoch;
        private bool m_PrimitiveChangeJournalRequiresFullResync = true;

        private static readonly VividMeshletRendererDatabase s_Instance = new(enableEngineTracking: true);

        public static VividMeshletRendererDatabase instance => s_Instance;

        public VividMeshletRendererDatabase()
            : this(enableEngineTracking: false)
        {
        }

        private VividMeshletRendererDatabase(bool enableEngineTracking)
        {
            m_EnableEngineTracking = enableEngineTracking;
            if (m_EnableEngineTracking)
            {
                EnsureEngineTrackingRegistered();
            }
        }

        public int rendererCount => m_RendererData.Count;

        public IReadOnlyList<VividMeshletRendererRenderData> rendererData => m_RendererData;

        public IReadOnlyList<VividMeshletRendererResources> rendererResources => m_RendererResources;

        internal uint StructureRevision => m_StructureRevision;

        internal uint ResourceRevision => m_ResourceRevision;

        internal uint InstanceRevision => m_InstanceRevision;

        internal int SdfRendererCount => m_SdfRenderers.Count;

        internal VividMeshletEcsModule EcsModule => m_EcsModule;

        internal SceneWorld BoundSceneWorld =>
            m_EnableEngineTracking && m_EcsModule != null && VividSceneEcsManager.IsInitialized
                ? VividSceneEcsManager.World
                : null;

        internal uint ClearEpoch => m_ClearEpoch;

        internal bool HasPendingDirtyRenderers => m_DirtyRenderers.Count > 0;

        internal void ClearLegacyPrimitiveChanges()
        {
            if (m_PrimitiveChanges.Count > 0)
                m_PrimitiveChanges.Clear();
            m_PrimitiveChangeJournalRequiresFullResync = false;
        }

        internal void GetSdfRenderer(int index, out VividMeshletRendererRenderData data, out MeshletRenderer renderer)
        {
            int rendererIndex = m_EntityIdToDataIndex[m_SdfRenderers[index]];
            data = m_RendererData[rendererIndex];
            renderer = m_RendererResources[rendererIndex].MeshletRenderer;
        }

        public void SyncDirtyRenderers()
        {
            using (s_SyncDirtyRenderersMarker.Auto())
            {
                if (m_EnableEngineTracking)
                {
                    EnsureEngineTrackingRegistered();
                    VividSceneEcsManager manager = VividSceneEcsManager.Instance;
                    if (!manager.SyncDomainIfOutsidePipelineFrame(m_EcsModule))
                    {
                        m_EcsModule.FlushLateDirtyRenderersIfAny(manager);
                    }
                    return;
                }

                ProcessDirtyRenderers();
            }
        }

        internal void EnqueueDirtyRenderer(MeshletRenderer meshletRenderer)
        {
            if (meshletRenderer == null || meshletRenderer.IsQueuedForDatabaseSync)
            {
                return;
            }

            meshletRenderer.NotifyQueuedForDatabaseSync();
            m_DirtyRenderers.Add(meshletRenderer);
        }

#if UNITY_EDITOR
        internal static void MarkAllDirtyFromEditor()
        {
            VividMeshletRendererDatabase db = s_Instance;
            if (db == null)
                return;

            for (int i = 0; i < db.m_RendererResources.Count; i++)
            {
                MeshletRenderer renderer = db.m_RendererResources[i].MeshletRenderer;
                if (renderer != null)
                {
                    renderer.MarkResourcesDirty();
                }
            }
        }
#endif

        internal VividMeshletRendererRenderData RegisterRenderer(MeshletRenderer meshletRenderer)
        {
            return UpdateRendererData(meshletRenderer);
        }

        internal VividMeshletRendererRenderData UpdateRendererData(MeshletRenderer meshletRenderer)
        {
            if (meshletRenderer == null)
            {
                return default;
            }

            if (m_EnableEngineTracking)
            {
                EnsureEngineTrackingRegistered();
            }

            VividMeshletRendererRenderData trackedData = CreateRendererData(meshletRenderer, refreshMaterialPadding: true);
            VividMeshletRendererResources trackedResources = CreateRendererResources(meshletRenderer);
            bool added = StoreRendererData(trackedData, trackedResources);
            UpdateSdfRegistration(trackedData.meshletRendererEntityId, meshletRenderer.meshSdf != null);
            if (added)
                MarkStructureChanged();
            else
                MarkResourcesChanged();
            MarkPrimitiveChanged(
                trackedData.meshletRendererEntityId,
                (added ? VividMeshletRendererChangeFlags.Added : VividMeshletRendererChangeFlags.None)
                | VividMeshletRendererChangeFlags.Transform
                | VividMeshletRendererChangeFlags.RenderState
                | VividMeshletRendererChangeFlags.Resources);
            SyncPrimitiveUpsertToEcs(
                in trackedData,
                in trackedResources,
                (added ? SceneEntityChangeFlags.Added : SceneEntityChangeFlags.None)
                | SceneEntityChangeFlags.TransformChanged
                | SceneEntityChangeFlags.PropertyChanged
                | SceneEntityChangeFlags.ResourcesChanged);
            meshletRenderer.NotifyRendererDataSynchronized(
                resourcesUpdated: true,
                registeredInSingleton: ReferenceEquals(this, s_Instance));
            return trackedData;
        }

        internal VividMeshletRendererRenderData UpdateRendererRenderData(MeshletRenderer meshletRenderer)
        {
            if (meshletRenderer == null)
            {
                return default;
            }

            EntityId meshletRendererEntityId = meshletRenderer.GetEntityId();
            if (!TryGetRendererData(meshletRendererEntityId, out VividMeshletRendererRenderData previousData)
                || !TryGetRendererResources(meshletRendererEntityId, out VividMeshletRendererResources trackedResources))
            {
                return UpdateRendererData(meshletRenderer);
            }

            VividMeshletRendererRenderData trackedData = CreateRendererData(meshletRenderer, refreshMaterialPadding: false);
            StoreRendererData(trackedData, trackedResources);
            bool validChanged = ((trackedData.flags ^ previousData.flags) & VividMeshletRendererFlags.Valid) != 0;
            if (validChanged)
                MarkResourcesChanged();
            else
                MarkInstancesChanged();
            MarkPrimitiveChanged(
                trackedData.meshletRendererEntityId,
                VividMeshletRendererChangeFlags.Transform
                | VividMeshletRendererChangeFlags.RenderState
                | (validChanged ? VividMeshletRendererChangeFlags.Resources : VividMeshletRendererChangeFlags.None));
            SyncPrimitiveUpsertToEcs(
                in trackedData,
                in trackedResources,
                SceneEntityChangeFlags.TransformChanged
                | SceneEntityChangeFlags.PropertyChanged
                | (validChanged ? SceneEntityChangeFlags.ResourcesChanged : SceneEntityChangeFlags.None));
            meshletRenderer.NotifyRendererDataSynchronized(
                resourcesUpdated: false,
                registeredInSingleton: ReferenceEquals(this, s_Instance));
            return trackedData;
        }

        internal VividMeshletRendererRenderData UpdateRendererTransformData(MeshletRenderer meshletRenderer)
        {
            if (meshletRenderer == null)
            {
                return default;
            }

            EntityId meshletRendererEntityId = meshletRenderer.GetEntityId();
            if (!TryGetRendererData(meshletRendererEntityId, out VividMeshletRendererRenderData trackedData)
                || !TryGetRendererResources(meshletRendererEntityId, out VividMeshletRendererResources trackedResources))
            {
                return UpdateRendererData(meshletRenderer);
            }

            VividMeshletRendererRenderData updatedTrackedData =
                CreateTransformOnlyRendererData(meshletRenderer, trackedData);
            StoreRendererData(updatedTrackedData, trackedResources);
            MarkInstancesChanged();
            MarkPrimitiveChanged(
                updatedTrackedData.meshletRendererEntityId,
                VividMeshletRendererChangeFlags.Transform);
            SyncPrimitiveTransformToEcs(
                updatedTrackedData.meshletRendererEntityId,
                in updatedTrackedData.objectToWorldMatrix,
                in updatedTrackedData.worldToObjectMatrix);
            meshletRenderer.NotifyRendererDataSynchronized(
                resourcesUpdated: false,
                registeredInSingleton: ReferenceEquals(this, s_Instance));
            return updatedTrackedData;
        }

        internal VividMeshletRendererRenderData UpdateTerrainData(VividTerrain terrain)
        {
            if (terrain == null)
            {
                return default;
            }

            VividMeshletRendererRenderData trackedData = CreateTerrainData(terrain);
            VividMeshletRendererResources trackedResources = CreateTerrainResources(terrain);
            bool added = StoreRendererData(trackedData, trackedResources);
            if (added)
                MarkStructureChanged();
            else
                MarkResourcesChanged();
            MarkPrimitiveChanged(
                trackedData.meshletRendererEntityId,
                (added ? VividMeshletRendererChangeFlags.Added : VividMeshletRendererChangeFlags.None)
                | VividMeshletRendererChangeFlags.Transform
                | VividMeshletRendererChangeFlags.RenderState
                | VividMeshletRendererChangeFlags.Resources);
            SyncPrimitiveUpsertToEcs(
                in trackedData,
                in trackedResources,
                (added ? SceneEntityChangeFlags.Added : SceneEntityChangeFlags.None)
                | SceneEntityChangeFlags.TransformChanged
                | SceneEntityChangeFlags.PropertyChanged
                | SceneEntityChangeFlags.ResourcesChanged);
            terrain.NotifyTerrainDataSynchronized();
            return trackedData;
        }

        internal VividMeshletRendererRenderData UpdateTerrainTransformData(VividTerrain terrain)
        {
            if (terrain == null)
            {
                return default;
            }

            EntityId terrainEntityId = terrain.GetEntityId();
            if (!TryGetRendererData(terrainEntityId, out VividMeshletRendererRenderData trackedData)
                || !TryGetRendererResources(terrainEntityId, out VividMeshletRendererResources trackedResources))
            {
                return UpdateTerrainData(terrain);
            }

            VividMeshletRendererRenderData updatedTrackedData =
                CreateTerrainTransformOnlyData(terrain, trackedData);
            StoreRendererData(updatedTrackedData, trackedResources);
            MarkInstancesChanged();
            MarkPrimitiveChanged(
                updatedTrackedData.meshletRendererEntityId,
                VividMeshletRendererChangeFlags.Transform);
            SyncPrimitiveTransformToEcs(
                updatedTrackedData.meshletRendererEntityId,
                in updatedTrackedData.objectToWorldMatrix,
                in updatedTrackedData.worldToObjectMatrix);
            terrain.NotifyTerrainDataSynchronized();
            return updatedTrackedData;
        }

        internal VividMeshletRendererRenderData UpdateTerrainRenderData(VividTerrain terrain)
        {
            if (terrain == null)
            {
                return default;
            }

            EntityId terrainEntityId = terrain.GetEntityId();
            if (!TryGetRendererData(terrainEntityId, out VividMeshletRendererRenderData previousData)
                || !TryGetRendererResources(terrainEntityId, out VividMeshletRendererResources trackedResources))
            {
                return UpdateTerrainData(terrain);
            }

            VividMeshletRendererRenderData trackedData = CreateTerrainData(terrain);
            StoreRendererData(trackedData, trackedResources);
            bool validChanged = ((trackedData.flags ^ previousData.flags) & VividMeshletRendererFlags.Valid) != 0;
            if (validChanged)
                MarkResourcesChanged();
            else
                MarkInstancesChanged();
            MarkPrimitiveChanged(
                trackedData.meshletRendererEntityId,
                VividMeshletRendererChangeFlags.Transform
                | VividMeshletRendererChangeFlags.RenderState
                | (validChanged ? VividMeshletRendererChangeFlags.Resources : VividMeshletRendererChangeFlags.None));
            SyncPrimitiveUpsertToEcs(
                in trackedData,
                in trackedResources,
                SceneEntityChangeFlags.TransformChanged
                | SceneEntityChangeFlags.PropertyChanged
                | (validChanged ? SceneEntityChangeFlags.ResourcesChanged : SceneEntityChangeFlags.None));
            terrain.NotifyTerrainDataSynchronized();
            return trackedData;
        }

        internal bool TryGetRendererData(MeshletRenderer meshletRenderer, out VividMeshletRendererRenderData trackedData)
        {
            trackedData = default;

            if (meshletRenderer == null)
            {
                return false;
            }

            return TryGetRendererData(meshletRenderer.GetEntityId(), out trackedData);
        }

        internal bool TryGetRendererResources(MeshletRenderer meshletRenderer, out VividMeshletRendererResources trackedResources)
        {
            trackedResources = default;

            if (meshletRenderer == null)
            {
                return false;
            }

            return TryGetRendererResources(meshletRenderer.GetEntityId(), out trackedResources);
        }

        internal bool TryGetTerrainData(VividTerrain terrain, out VividMeshletRendererRenderData trackedData)
        {
            trackedData = default;
            return terrain != null && TryGetRendererData(terrain.GetEntityId(), out trackedData);
        }

        internal bool TryGetTerrainResources(VividTerrain terrain, out VividMeshletRendererResources trackedResources)
        {
            trackedResources = default;
            return terrain != null && TryGetRendererResources(terrain.GetEntityId(), out trackedResources);
        }

        internal bool TryGetRendererData(EntityId meshletRendererEntityId, out VividMeshletRendererRenderData trackedData)
        {
            trackedData = default;

            if (meshletRendererEntityId.Equals(EntityId.None))
            {
                return false;
            }

            return m_EntityIdToDataIndex.TryGetValue(meshletRendererEntityId, out int dataIndex)
                && TryGetRendererData(dataIndex, out trackedData);
        }

        internal bool TryGetRendererResources(EntityId meshletRendererEntityId, out VividMeshletRendererResources trackedResources)
        {
            trackedResources = default;

            if (meshletRendererEntityId.Equals(EntityId.None))
            {
                return false;
            }

            return m_EntityIdToDataIndex.TryGetValue(meshletRendererEntityId, out int dataIndex)
                && TryGetRendererResources(dataIndex, out trackedResources);
        }

        internal void UnregisterRenderer(MeshletRenderer meshletRenderer)
        {
            if (meshletRenderer == null)
            {
                return;
            }

            meshletRenderer.InvalidatePrimitiveHandle();
            if (ReferenceEquals(this, s_Instance))
            {
                meshletRenderer.NotifyUnregisteredFromDatabase();
            }

            EntityId meshletRendererEntityId = meshletRenderer.GetEntityId();
            if (meshletRendererEntityId.Equals(EntityId.None)
                || !m_EntityIdToDataIndex.TryGetValue(meshletRendererEntityId, out int removedIndex))
            {
                return;
            }

            MarkPrimitiveChanged(meshletRendererEntityId, VividMeshletRendererChangeFlags.Removed);
            RemoveRendererAt(removedIndex);
            SyncPrimitiveRemoveToEcs(meshletRendererEntityId);
        }

        internal void UnregisterTerrain(VividTerrain terrain)
        {
            if (terrain == null)
            {
                return;
            }

            terrain.InvalidatePrimitiveHandle();

            EntityId terrainEntityId = terrain.GetEntityId();
            if (terrainEntityId.Equals(EntityId.None)
                || !m_EntityIdToDataIndex.TryGetValue(terrainEntityId, out int removedIndex))
            {
                return;
            }

            MarkPrimitiveChanged(terrainEntityId, VividMeshletRendererChangeFlags.Removed);
            RemoveRendererAt(removedIndex);
            SyncPrimitiveRemoveToEcs(terrainEntityId);
        }

        internal void Clear()
        {
            bool hadRenderers = m_RendererData.Count > 0
                || m_RendererResources.Count > 0
                || m_EntityIdToDataIndex.Count > 0;
            bool isSingleton = ReferenceEquals(this, s_Instance);
            for (int index = 0; index < m_RendererResources.Count; index++)
            {
                VividMeshletRendererResources resources = m_RendererResources[index];
                if (resources.MeshletRenderer != null)
                {
                    resources.MeshletRenderer.InvalidatePrimitiveHandle();
                    if (isSingleton)
                    {
                        resources.MeshletRenderer.NotifyUnregisteredFromDatabase();
                    }
                }
                if (resources.Terrain != null)
                {
                    resources.Terrain.InvalidatePrimitiveHandle();
                }
            }
            ClearDirtyRendererList(m_DirtyRenderers);
            ClearDirtyRendererList(m_DirtyRenderersScratch);
            m_RendererData.Clear();
            m_RendererResources.Clear();
            m_EntityIdToDataIndex.Clear();
            m_SdfRenderers.Clear();
            m_SdfRendererIndices.Clear();
            m_PrimitiveChanges.Clear();
            m_PrimitiveChangeJournalRequiresFullResync = true;
            m_ClearEpoch = IncrementRevision(m_ClearEpoch);
            if (m_EnableEngineTracking && m_EcsModule != null && VividSceneEcsManager.IsInitialized)
                m_EcsModule.ClearAllMeshletEntities(VividSceneEcsManager.World);
            if (hadRenderers)
                MarkStructureChanged();
        }

        internal void InvalidatePrimitiveHandles()
        {
            for (int index = 0; index < m_RendererResources.Count; index++)
            {
                VividMeshletRendererResources resources = m_RendererResources[index];
                if (resources.MeshletRenderer != null)
                    resources.MeshletRenderer.InvalidatePrimitiveHandle();
                if (resources.Terrain != null)
                    resources.Terrain.InvalidatePrimitiveHandle();
            }
        }

        internal void ConsumePrimitiveChanges(
            List<VividMeshletRendererChange> destination,
            out bool requiresFullResync)
        {
            if (destination == null)
                throw new ArgumentNullException(nameof(destination));

            destination.Clear();
            foreach (KeyValuePair<EntityId, VividMeshletRendererChangeFlags> change in m_PrimitiveChanges)
                destination.Add(new VividMeshletRendererChange(change.Key, change.Value));
            m_PrimitiveChanges.Clear();
            requiresFullResync = m_PrimitiveChangeJournalRequiresFullResync;
            m_PrimitiveChangeJournalRequiresFullResync = false;
        }

        private bool TryGetRendererData(int dataIndex, out VividMeshletRendererRenderData trackedData)
        {
            trackedData = default;

            if (dataIndex < 0 || dataIndex >= m_RendererData.Count)
            {
                return false;
            }

            trackedData = m_RendererData[dataIndex];
            return true;
        }

        private bool TryGetRendererResources(int dataIndex, out VividMeshletRendererResources trackedResources)
        {
            trackedResources = default;

            if (dataIndex < 0 || dataIndex >= m_RendererResources.Count)
            {
                return false;
            }

            trackedResources = m_RendererResources[dataIndex];
            return true;
        }

        private bool StoreRendererData(
            in VividMeshletRendererRenderData trackedData,
            in VividMeshletRendererResources trackedResources
        )
        {
            if (trackedData.meshletRendererEntityId.Equals(EntityId.None))
            {
                return false;
            }

            if (m_EntityIdToDataIndex.TryGetValue(trackedData.meshletRendererEntityId, out int dataIndex))
            {
                m_RendererData[dataIndex] = trackedData;
                m_RendererResources[dataIndex] = trackedResources;
                return false;
            }

            dataIndex = m_RendererData.Count;
            m_RendererData.Add(trackedData);
            m_RendererResources.Add(trackedResources);
            m_EntityIdToDataIndex.Add(trackedData.meshletRendererEntityId, dataIndex);
            return true;
        }

        private void RemoveRendererAt(int removedIndex)
        {
            VividMeshletRendererRenderData removedRendererData = m_RendererData[removedIndex];
            m_EntityIdToDataIndex.Remove(removedRendererData.meshletRendererEntityId);
            UpdateSdfRegistration(removedRendererData.meshletRendererEntityId, false);

            int lastIndex = m_RendererData.Count - 1;
            if (removedIndex != lastIndex)
            {
                VividMeshletRendererRenderData lastRendererData = m_RendererData[lastIndex];
                VividMeshletRendererResources lastResources = m_RendererResources[lastIndex];

                m_RendererData[removedIndex] = lastRendererData;
                m_RendererResources[removedIndex] = lastResources;
                m_EntityIdToDataIndex[lastRendererData.meshletRendererEntityId] = removedIndex;
            }

            m_RendererData.RemoveAt(lastIndex);
            m_RendererResources.RemoveAt(lastIndex);
            MarkStructureChanged();
        }

        private void UpdateSdfRegistration(EntityId id, bool hasSdf)
        {
            if (id.Equals(EntityId.None))
                return;
            if (hasSdf)
            {
                if (m_SdfRendererIndices.TryAdd(id, m_SdfRenderers.Count))
                    m_SdfRenderers.Add(id);
                return;
            }
            if (!m_SdfRendererIndices.Remove(id, out int index))
                return;

            int last = m_SdfRenderers.Count - 1;
            if (index != last)
            {
                var replacement = m_SdfRenderers[last];
                m_SdfRenderers[index] = replacement;
                m_SdfRendererIndices[replacement] = index;
            }
            m_SdfRenderers.RemoveAt(last);
        }

        private void MarkStructureChanged()
        {
            m_StructureRevision = IncrementRevision(m_StructureRevision);
            m_ResourceRevision = IncrementRevision(m_ResourceRevision);
            m_InstanceRevision = IncrementRevision(m_InstanceRevision);
        }

        private void MarkResourcesChanged()
        {
            m_ResourceRevision = IncrementRevision(m_ResourceRevision);
            m_InstanceRevision = IncrementRevision(m_InstanceRevision);
        }

        private void MarkInstancesChanged()
        {
            m_InstanceRevision = IncrementRevision(m_InstanceRevision);
        }

        private void MarkPrimitiveChanged(EntityId entityId, VividMeshletRendererChangeFlags flags)
        {
            if (entityId.Equals(EntityId.None) || flags == VividMeshletRendererChangeFlags.None)
                return;

            if ((flags & VividMeshletRendererChangeFlags.Removed) != 0)
            {
                m_PrimitiveChanges[entityId] = VividMeshletRendererChangeFlags.Removed;
                return;
            }

            if (m_PrimitiveChanges.TryGetValue(entityId, out VividMeshletRendererChangeFlags existingFlags))
            {
                if ((existingFlags & VividMeshletRendererChangeFlags.Removed) != 0
                    && (flags & VividMeshletRendererChangeFlags.Added) != 0)
                {
                    m_PrimitiveChanges[entityId] = flags;
                    return;
                }
                flags |= existingFlags;
            }
            m_PrimitiveChanges[entityId] = flags;
        }

        private static uint IncrementRevision(uint revision)
        {
            return revision == uint.MaxValue ? 1u : revision + 1u;
        }

        private static VividMeshletRendererRenderData CreateRendererData(
            MeshletRenderer meshletRenderer,
            bool refreshMaterialPadding = true)
        {
            Mesh sourceMesh = meshletRenderer.sourceMesh;
            // The database flag tracks component-owned geometry bindings. Material
            // proxy assets have independent revisions and are validated dynamically
            // by the scene-data builder so stale flags cannot lock recovery.
            bool isValid = meshletRenderer.HasValidGeometryBindings();
            Matrix4x4 objectToWorldMatrix = meshletRenderer.transform.localToWorldMatrix;
            Matrix4x4 worldToObjectMatrix = meshletRenderer.transform.worldToLocalMatrix;
            Bounds localBounds = meshletRenderer.localBounds;
            float wpoPadding = meshletRenderer.ComputeEffectiveWorldPositionOffsetPadding(refreshMaterialPadding);
            Bounds worldBounds = TransformBounds(localBounds, objectToWorldMatrix);
            if (wpoPadding > 0.0f)
                worldBounds.Expand(wpoPadding * 2.0f);
            int materialCount = meshletRenderer.sourceMaterials.Count;

            return new VividMeshletRendererRenderData
            {
                meshletRendererEntityId = meshletRenderer.GetEntityId(),
                sourceRendererEntityId = EntityId.None,
                sourceMeshEntityId = sourceMesh != null ? sourceMesh.GetEntityId() : EntityId.None,
                objectToWorldMatrix = objectToWorldMatrix,
                worldToObjectMatrix = worldToObjectMatrix,
                localBounds = localBounds,
                worldBounds = worldBounds,
                worldPositionOffsetPadding = wpoPadding,
                worldPositionOffsetDisableDistance = meshletRenderer.worldPositionOffsetDisableDistance,
                cameraLayerMask = GetCameraLayerMask(meshletRenderer.gameObject),
                renderingLayerMask = meshletRenderer.renderingLayerMask,
                shaderUserValue = meshletRenderer.GetShaderUserValue(),
                shadowCastingMode = meshletRenderer.shadowCastingMode,
                motionVectorGenerationMode = meshletRenderer.motionVectorGenerationMode,
                flags = BuildFlags(meshletRenderer, isValid),
                subMeshCount = sourceMesh != null ? Mathf.Max(1, sourceMesh.subMeshCount) : 0,
                materialCount = materialCount,
            };
        }

        private static VividMeshletRendererResources CreateRendererResources(MeshletRenderer meshletRenderer)
        {
            int sourceMaterialCount = meshletRenderer.sourceMaterials.Count;
            var sourceMaterials = new Material[sourceMaterialCount];
            for (int index = 0; index < sourceMaterialCount; index++)
            {
                sourceMaterials[index] = meshletRenderer.GetSourceMaterial(index);
            }

            int meshletCollectionCount = meshletRenderer.meshletCollections.Count;
            var meshletCollections = new VividMeshletCollectionAsset[meshletCollectionCount];
            for (int index = 0; index < meshletCollectionCount; index++)
            {
                meshletCollections[index] = meshletRenderer.GetMeshletCollection(index);
            }

            int materialProxyCount = meshletRenderer.materialProxies.Count;
            var materialProxies = new GPUDrivenMaterialProxy[materialProxyCount];
            for (int index = 0; index < materialProxyCount; index++)
            {
                materialProxies[index] = meshletRenderer.GetMaterialProxy(index);
            }

            return new VividMeshletRendererResources(
                meshletRenderer,
                null,
                meshletRenderer.sourceMesh,
                sourceMaterials,
                meshletCollections,
                materialProxies
            );
        }

        private void EnsureEngineTrackingRegistered()
        {
            if (!m_EnableEngineTracking || m_EngineTrackingRegistered)
            {
                return;
            }

            VividSceneEcsManager.EnsureInitialized();
            m_EcsModule ??= new VividMeshletEcsModule(this);
            VividSceneEcsManager.Instance.RegisterModule(m_EcsModule);
            m_EngineTrackingRegistered = true;

#if UNITY_EDITOR
            AssemblyReloadEvents.beforeAssemblyReload -= UnregisterEngineTracking;
            AssemblyReloadEvents.beforeAssemblyReload += UnregisterEngineTracking;
#endif
        }

        private void UnregisterEngineTracking()
        {
#if UNITY_EDITOR
            AssemblyReloadEvents.beforeAssemblyReload -= UnregisterEngineTracking;
#endif
            if (!m_EngineTrackingRegistered)
            {
                return;
            }

            if (m_EcsModule != null)
            {
                if (VividSceneEcsManager.IsInitialized)
                    VividSceneEcsManager.Instance.UnregisterModule(m_EcsModule);
                m_EcsModule.Dispose();
                m_EcsModule = null;
            }

            m_EngineTrackingRegistered = false;
        }

        private void SyncPrimitiveUpsertToEcs(
            in VividMeshletRendererRenderData trackedData,
            in VividMeshletRendererResources trackedResources,
            SceneEntityChangeFlags flags)
        {
            if (!m_EnableEngineTracking)
                return;

            EnsureEngineTrackingRegistered();
            if (m_EcsModule != null && VividSceneEcsManager.IsInitialized)
                m_EcsModule.UpsertPrimitive(VividSceneEcsManager.World, in trackedData, in trackedResources, flags);
        }

        private void SyncPrimitiveTransformToEcs(
            EntityId entityId,
            in Matrix4x4 objectToWorldMatrix,
            in Matrix4x4 worldToObjectMatrix)
        {
            if (!m_EnableEngineTracking)
                return;

            EnsureEngineTrackingRegistered();
            if (m_EcsModule != null && VividSceneEcsManager.IsInitialized)
            {
                m_EcsModule.UpdatePrimitiveTransformOnly(
                    VividSceneEcsManager.World,
                    entityId,
                    in objectToWorldMatrix,
                    in worldToObjectMatrix);
            }
        }

        private void SyncPrimitiveRemoveToEcs(EntityId entityId)
        {
            if (!m_EnableEngineTracking || m_EcsModule == null || !VividSceneEcsManager.IsInitialized)
                return;

            m_EcsModule.RemovePrimitive(VividSceneEcsManager.World, entityId);
        }

        internal bool ProcessDirtyRenderersFromEcs()
        {
            if (m_DirtyRenderers.Count == 0)
                return false;

            ProcessDirtyRenderers();
            return true;
        }

        internal bool ApplyBurstTransformSnapshotFromEcs(
            EntityId entityId,
            in float4x4 localToWorld,
            in float4x4 worldToObject,
            in float3 worldBoundsMin,
            in float3 worldBoundsMax)
        {
            if (entityId.Equals(EntityId.None) || !m_EntityIdToDataIndex.TryGetValue(entityId, out int dataIndex))
                return false;

            VividMeshletRendererRenderData trackedData = m_RendererData[dataIndex];
            trackedData.objectToWorldMatrix = VividMeshletEcsModule.ToMatrix4x4(in localToWorld);
            trackedData.worldToObjectMatrix = VividMeshletEcsModule.ToMatrix4x4(in worldToObject);
            Bounds wb = default;
            wb.SetMinMax(
                new Vector3(worldBoundsMin.x, worldBoundsMin.y, worldBoundsMin.z),
                new Vector3(worldBoundsMax.x, worldBoundsMax.y, worldBoundsMax.z));
            trackedData.worldBounds = wb;
            m_RendererData[dataIndex] = trackedData;
            MarkPrimitiveChanged(entityId, VividMeshletRendererChangeFlags.Transform);
            return true;
        }

        internal void MarkInstancesChangedFromEcs()
        {
            MarkInstancesChanged();
        }

        internal void ApplyObjectChangesFromEcs(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            ApplyObjectChanges(changedIds, destroyedIds);
        }

        internal void ApplyTransformIdsFallbackFromEcs(NativeArray<EntityId> transformedIds)
        {
            ApplyTransformChanges(transformedIds, default);
        }

        internal void RemovePrimitiveFromSceneUnload(EntityId entityId)
        {
            if (entityId.Equals(EntityId.None) || !m_EntityIdToDataIndex.TryGetValue(entityId, out int removedIndex))
                return;

            VividMeshletRendererResources resources = m_RendererResources[removedIndex];
            if (resources.MeshletRenderer != null)
            {
                resources.MeshletRenderer.InvalidatePrimitiveHandle();
                if (ReferenceEquals(this, s_Instance))
                    resources.MeshletRenderer.NotifyUnregisteredFromDatabase();
            }
            if (resources.Terrain != null)
                resources.Terrain.InvalidatePrimitiveHandle();

            MarkPrimitiveChanged(entityId, VividMeshletRendererChangeFlags.Removed);
            RemoveRendererAt(removedIndex);
        }

        internal bool RefreshPrimitiveAfterAssetChange(
            EntityId entityId,
            VividTrackedAssetKind kind,
            bool isDestroyed)
        {
            if (entityId.Equals(EntityId.None) || !m_EntityIdToDataIndex.TryGetValue(entityId, out int dataIndex))
                return false;

            VividMeshletRendererRenderData previousData = m_RendererData[dataIndex];
            VividMeshletRendererResources resources = m_RendererResources[dataIndex];
            MeshletRenderer renderer = resources.MeshletRenderer;
            if (renderer != null && renderer.isActiveAndEnabled)
            {
                VividMeshletRendererRenderData trackedData = CreateRendererData(renderer, refreshMaterialPadding: true);
                if (!isDestroyed && HasEquivalentAssetDerivedRenderData(in previousData, in trackedData))
                {
                    // Newly created Mesh/Material objects fire an initial ObjectDispatcher creation event
                    // after UpdateRendererData has already captured their exact bounds/WPO state.
                    return true;
                }

                StoreRendererData(trackedData, resources);
                MarkResourcesChanged();
                MarkPrimitiveChanged(
                    entityId,
                    VividMeshletRendererChangeFlags.Transform
                    | VividMeshletRendererChangeFlags.RenderState
                    | VividMeshletRendererChangeFlags.Resources);
                if (m_EcsModule != null && VividSceneEcsManager.IsInitialized)
                {
                    m_EcsModule.UpsertPrimitive(
                        VividSceneEcsManager.World,
                        in trackedData,
                        in resources,
                        SceneEntityChangeFlags.PropertyChanged | SceneEntityChangeFlags.ResourcesChanged);
                }
                return true;
            }

            if (!isDestroyed)
                return true;

            MarkResourcesChanged();
            MarkPrimitiveChanged(entityId, VividMeshletRendererChangeFlags.Resources);
            return false;
        }

        private static bool HasEquivalentAssetDerivedRenderData(
            in VividMeshletRendererRenderData previous,
            in VividMeshletRendererRenderData current)
        {
            return previous.sourceMeshEntityId.Equals(current.sourceMeshEntityId)
                && previous.localBounds.Equals(current.localBounds)
                && previous.worldPositionOffsetPadding == current.worldPositionOffsetPadding
                && previous.worldPositionOffsetDisableDistance == current.worldPositionOffsetDisableDistance
                && previous.subMeshCount == current.subMeshCount
                && previous.materialCount == current.materialCount
                && previous.flags == current.flags;
        }

        private static void ClearDirtyRendererList(List<MeshletRenderer> dirtyRenderers)
        {
            for (int index = 0; index < dirtyRenderers.Count; index++)
            {
                MeshletRenderer renderer = dirtyRenderers[index];
                if (renderer != null)
                {
                    renderer.NotifyDequeuedFromDatabaseSync();
                }
            }

            dirtyRenderers.Clear();
        }

        private void ProcessDirtyRenderers()
        {
            if (m_DirtyRenderers.Count == 0)
            {
                return;
            }

            List<MeshletRenderer> pending = m_DirtyRenderers;
            m_DirtyRenderers = m_DirtyRenderersScratch;
            m_DirtyRenderersScratch = pending;

            try
            {
                for (int index = 0; index < pending.Count; index++)
                {
                    MeshletRenderer renderer = pending[index];
                    if (renderer == null)
                    {
                        continue;
                    }

                    renderer.NotifyDequeuedFromDatabaseSync();
                    if (!renderer.isActiveAndEnabled)
                    {
                        continue;
                    }

                    if (renderer.HasPendingResourceDirty)
                    {
                        UpdateRendererData(renderer);
                    }
                    else if (renderer.HasPendingRenderDataDirty)
                    {
                        UpdateRendererRenderData(renderer);
                    }
                }
            }
            finally
            {
                for (int index = 0; index < pending.Count; index++)
                {
                    MeshletRenderer renderer = pending[index];
                    if (renderer != null && renderer.IsQueuedForDatabaseSync)
                    {
                        renderer.NotifyDequeuedFromDatabaseSync();
                    }
                }

                pending.Clear();
            }
        }

        private void ApplyTransformChanges(
            NativeArray<EntityId> transformedIds,
            NativeArray<Matrix4x4> localToWorldMatrices)
        {
            int count = transformedIds.Length;
            bool hasMatrices = localToWorldMatrices.IsCreated && localToWorldMatrices.Length == count;
            bool anyUpdated = false;

            for (int index = 0; index < count; index++)
            {
                EntityId entityId = transformedIds[index];
                if (entityId.Equals(EntityId.None)
                    || !m_EntityIdToDataIndex.TryGetValue(entityId, out int dataIndex))
                {
                    continue;
                }

                VividMeshletRendererRenderData trackedData = m_RendererData[dataIndex];
                Matrix4x4 objectToWorldMatrix;
                Matrix4x4 worldToObjectMatrix;
                if (hasMatrices)
                {
                    objectToWorldMatrix = localToWorldMatrices[index];
                    if (AreMatricesBitEqual(in trackedData.objectToWorldMatrix, in objectToWorldMatrix))
                    {
                        continue;
                    }

                    worldToObjectMatrix = Matrix4x4.Inverse(objectToWorldMatrix);
                }
                else
                {
                    MeshletRenderer renderer = m_RendererResources[dataIndex].MeshletRenderer;
                    if (renderer == null || !renderer.isActiveAndEnabled)
                    {
                        continue;
                    }

                    Transform transform = renderer.transform;
                    objectToWorldMatrix = transform.localToWorldMatrix;
                    if (AreMatricesBitEqual(in trackedData.objectToWorldMatrix, in objectToWorldMatrix))
                    {
                        continue;
                    }

                    worldToObjectMatrix = transform.worldToLocalMatrix;
                }

                m_RendererData[dataIndex] = CreateTransformOnlyRendererData(
                    in objectToWorldMatrix,
                    in worldToObjectMatrix,
                    trackedData);
                MarkPrimitiveChanged(entityId, VividMeshletRendererChangeFlags.Transform);
                SyncPrimitiveTransformToEcs(entityId, in objectToWorldMatrix, in worldToObjectMatrix);
                anyUpdated = true;
            }

            if (anyUpdated)
            {
                MarkInstancesChanged();
            }
        }

        private void ApplyObjectChanges(
            NativeArray<EntityId> changedIds,
            NativeArray<EntityId> destroyedIds)
        {
            for (int index = 0; index < destroyedIds.Length; index++)
            {
                EntityId entityId = destroyedIds[index];
                if (entityId.Equals(EntityId.None)
                    || !m_EntityIdToDataIndex.TryGetValue(entityId, out int removedIndex))
                {
                    continue;
                }

                MeshletRenderer removedRenderer = m_RendererResources[removedIndex].MeshletRenderer;
                if (removedRenderer != null)
                {
                    removedRenderer.InvalidatePrimitiveHandle();
                    if (ReferenceEquals(this, s_Instance))
                    {
                        removedRenderer.NotifyUnregisteredFromDatabase();
                    }
                }

                MarkPrimitiveChanged(entityId, VividMeshletRendererChangeFlags.Removed);
                RemoveRendererAt(removedIndex);
                SyncPrimitiveRemoveToEcs(entityId);
            }

            for (int index = 0; index < changedIds.Length; index++)
            {
                EntityId entityId = changedIds[index];
                if (entityId.Equals(EntityId.None)
                    || !m_EntityIdToDataIndex.TryGetValue(entityId, out int dataIndex))
                {
                    continue;
                }

                MeshletRenderer renderer = m_RendererResources[dataIndex].MeshletRenderer;
                if (renderer == null || !renderer.isActiveAndEnabled)
                {
                    if (renderer != null)
                    {
                        renderer.InvalidatePrimitiveHandle();
                        if (ReferenceEquals(this, s_Instance))
                        {
                            renderer.NotifyUnregisteredFromDatabase();
                        }
                    }

                    MarkPrimitiveChanged(entityId, VividMeshletRendererChangeFlags.Removed);
                    RemoveRendererAt(dataIndex);
                    SyncPrimitiveRemoveToEcs(entityId);
                    continue;
                }

                // If managed setters already queued a dirty update, let ProcessDirtyRenderers
                // handle the change once without duplicate work or premature revision bumps.
                if (renderer.HasPendingDirtyFlags)
                {
                    continue;
                }

                VividMeshletRendererRenderData trackedData = m_RendererData[dataIndex];
                Mesh sourceMesh = renderer.sourceMesh;
                EntityId currentSourceMeshId = sourceMesh != null ? sourceMesh.GetEntityId() : EntityId.None;
                if (!currentSourceMeshId.Equals(trackedData.sourceMeshEntityId)
                    || renderer.sourceMaterials.Count != trackedData.materialCount)
                {
                    UpdateRendererData(renderer);
                    continue;
                }

                uint currentCameraLayerMask = GetCameraLayerMask(renderer.gameObject);
                bool isValid = (trackedData.flags & VividMeshletRendererFlags.Valid) != 0;
                VividMeshletRendererFlags currentFlags = BuildFlags(renderer, isValid);
                float currentWpoPadding = renderer.ComputeEffectiveWorldPositionOffsetPadding(refreshMaterials: false);
                float currentWpoDisableDistance = renderer.worldPositionOffsetDisableDistance;
                if (currentCameraLayerMask != trackedData.cameraLayerMask
                    || currentFlags != trackedData.flags
                    || renderer.renderingLayerMask != trackedData.renderingLayerMask
                    || renderer.shadowCastingMode != trackedData.shadowCastingMode
                    || renderer.motionVectorGenerationMode != trackedData.motionVectorGenerationMode
                    || renderer.GetShaderUserValue() != trackedData.shaderUserValue
                    || currentWpoPadding != trackedData.worldPositionOffsetPadding
                    || currentWpoDisableDistance != trackedData.worldPositionOffsetDisableDistance)
                {
                    UpdateRendererRenderData(renderer);
                }
            }
        }

        private static bool AreMatricesBitEqual(in Matrix4x4 lhs, in Matrix4x4 rhs)
        {
            return lhs.m00 == rhs.m00 && lhs.m01 == rhs.m01 && lhs.m02 == rhs.m02 && lhs.m03 == rhs.m03
                && lhs.m10 == rhs.m10 && lhs.m11 == rhs.m11 && lhs.m12 == rhs.m12 && lhs.m13 == rhs.m13
                && lhs.m20 == rhs.m20 && lhs.m21 == rhs.m21 && lhs.m22 == rhs.m22 && lhs.m23 == rhs.m23
                && lhs.m30 == rhs.m30 && lhs.m31 == rhs.m31 && lhs.m32 == rhs.m32 && lhs.m33 == rhs.m33;
        }

        private static VividMeshletRendererRenderData CreateTransformOnlyRendererData(
            MeshletRenderer meshletRenderer,
            VividMeshletRendererRenderData trackedData
        )
        {
            Matrix4x4 objectToWorldMatrix = meshletRenderer.transform.localToWorldMatrix;
            Matrix4x4 worldToObjectMatrix = meshletRenderer.transform.worldToLocalMatrix;
            return CreateTransformOnlyRendererData(in objectToWorldMatrix, in worldToObjectMatrix, trackedData);
        }

        private static VividMeshletRendererRenderData CreateTransformOnlyRendererData(
            in Matrix4x4 objectToWorldMatrix,
            in Matrix4x4 worldToObjectMatrix,
            VividMeshletRendererRenderData trackedData
        )
        {
            Bounds localBounds = trackedData.localBounds;

            trackedData.objectToWorldMatrix = objectToWorldMatrix;
            trackedData.worldToObjectMatrix = worldToObjectMatrix;
            trackedData.localBounds = localBounds;
            Bounds worldBounds = TransformBounds(localBounds, objectToWorldMatrix);
            if (trackedData.worldPositionOffsetPadding > 0.0f)
                worldBounds.Expand(trackedData.worldPositionOffsetPadding * 2.0f);
            trackedData.worldBounds = worldBounds;
            return trackedData;
        }

        private static VividMeshletRendererRenderData CreateTerrainData(VividTerrain terrain)
        {
            VividTerrainData terrainData = terrain.Data;
            Matrix4x4 objectToWorldMatrix = terrain.transform.localToWorldMatrix;
            Matrix4x4 worldToObjectMatrix = terrain.transform.worldToLocalMatrix;
            Bounds localBounds = ResolveTerrainLocalBounds(terrainData);
            int chunkCount = terrainData?.Chunks.Count ?? 0;
            bool tessActive = terrain.IsNaniteTessellationActive;
            float wpoPadding = tessActive ? terrain.DisplacementMagnitude + 0.01f : 0.0f;
            float wpoDisableDistance = tessActive ? terrain.DisplacementFadeDistance : 0.0f;

            return new VividMeshletRendererRenderData
            {
                meshletRendererEntityId = terrain.GetEntityId(),
                sourceRendererEntityId = EntityId.None,
                sourceMeshEntityId = terrainData != null ? terrainData.GetEntityId() : EntityId.None,
                objectToWorldMatrix = objectToWorldMatrix,
                worldToObjectMatrix = worldToObjectMatrix,
                localBounds = localBounds,
                worldBounds = TransformBounds(localBounds, objectToWorldMatrix),
                cameraLayerMask = GetCameraLayerMask(terrain.gameObject),
                renderingLayerMask = terrain.RenderingLayerMask,
                shadowCastingMode = terrain.ShadowCastingMode,
                motionVectorGenerationMode = MotionVectorGenerationMode.Camera,
                flags = BuildTerrainFlags(terrain),
                subMeshCount = chunkCount,
                materialCount = terrainData != null ? 1 : 0,
                worldPositionOffsetPadding = wpoPadding,
                worldPositionOffsetDisableDistance = wpoDisableDistance,
            };
        }

        private static Bounds ResolveTerrainLocalBounds(VividTerrainData terrainData)
        {
            IReadOnlyList<VividTerrainChunkData> chunks = terrainData?.Chunks;
            if (chunks == null || chunks.Count == 0)
                return terrainData != null ? VividMeshletVertexPacking.ExpandBoundsForQuantization(terrainData.LocalBounds) : default;

            Bounds localBounds = chunks[0].LocalBounds;
            for (int chunkIndex = 1; chunkIndex < chunks.Count; chunkIndex++)
                localBounds.Encapsulate(chunks[chunkIndex].LocalBounds);
            return VividMeshletVertexPacking.ExpandBoundsForQuantization(localBounds);
        }

        private static VividMeshletRendererResources CreateTerrainResources(VividTerrain terrain)
        {
            VividTerrainData terrainData = terrain.Data;
            if (terrainData == null)
            {
                return new VividMeshletRendererResources(
                    terrain,
                    null,
                    null,
                    Array.Empty<VividMeshletCollectionAsset>(),
                    Array.Empty<Bounds>()
                );
            }

            IReadOnlyList<VividTerrainChunkData> chunks = terrainData.Chunks;
            var meshletCollections = new VividMeshletCollectionAsset[chunks.Count];
            var localBounds = new Bounds[chunks.Count];
            for (int chunkIndex = 0; chunkIndex < chunks.Count; chunkIndex++)
            {
                meshletCollections[chunkIndex] = chunks[chunkIndex].MeshletCollection;
                localBounds[chunkIndex] = VividMeshletVertexPacking.ExpandBoundsForQuantization(chunks[chunkIndex].LocalBounds);
            }

            return new VividMeshletRendererResources(
                terrain,
                terrainData,
                terrainData.SourceMaterial,
                meshletCollections,
                localBounds
            );
        }

        private static VividMeshletRendererRenderData CreateTerrainTransformOnlyData(
            VividTerrain terrain,
            VividMeshletRendererRenderData trackedData
        )
        {
            Matrix4x4 objectToWorldMatrix = terrain.transform.localToWorldMatrix;
            trackedData.objectToWorldMatrix = objectToWorldMatrix;
            trackedData.worldToObjectMatrix = terrain.transform.worldToLocalMatrix;
            trackedData.worldBounds = TransformBounds(trackedData.localBounds, objectToWorldMatrix);
            return trackedData;
        }

        private static VividMeshletRendererFlags BuildFlags(
            MeshletRenderer meshletRenderer,
            bool isValid
        )
        {
            VividMeshletRendererFlags flags = VividMeshletRendererFlags.None;
            GameObject targetGameObject = meshletRenderer.gameObject;

            if (targetGameObject.activeInHierarchy)
            {
                flags |= VividMeshletRendererFlags.ActiveInHierarchy;
            }

            if (meshletRenderer.enabled)
            {
                flags |= VividMeshletRendererFlags.Enabled;
            }

            if (isValid)
            {
                flags |= VividMeshletRendererFlags.Valid;
            }

            if (meshletRenderer.sourceRenderingEnabled)
            {
                flags |= VividMeshletRendererFlags.SourceRendererEnabled;
            }

            if (meshletRenderer.shadowCastingMode != ShadowCastingMode.Off)
            {
                flags |= VividMeshletRendererFlags.CastShadows;
            }

            if (meshletRenderer.receiveShadows)
            {
                flags |= VividMeshletRendererFlags.ReceiveShadows;
            }

            if (targetGameObject.isStatic)
            {
                flags |= VividMeshletRendererFlags.Static;
            }

            if (meshletRenderer.sourceWasSkinned)
            {
                flags |= VividMeshletRendererFlags.Skinned;
            }

            return flags;
        }

        private static uint GetCameraLayerMask(GameObject gameObject)
        {
            return 1u << gameObject.layer;
        }

        private static VividMeshletRendererFlags BuildTerrainFlags(VividTerrain terrain)
        {
            VividMeshletRendererFlags flags = VividMeshletRendererFlags.SourceRendererEnabled;
            GameObject targetGameObject = terrain.gameObject;

            if (targetGameObject.activeInHierarchy)
            {
                flags |= VividMeshletRendererFlags.ActiveInHierarchy;
            }

            if (terrain.enabled)
            {
                flags |= VividMeshletRendererFlags.Enabled;
            }

            if (terrain.HasBakedData)
            {
                flags |= VividMeshletRendererFlags.Valid;
            }

            if (terrain.ShadowCastingMode != ShadowCastingMode.Off)
            {
                flags |= VividMeshletRendererFlags.CastShadows;
            }

            if (terrain.ReceiveShadows)
            {
                flags |= VividMeshletRendererFlags.ReceiveShadows;
            }

            if (targetGameObject.isStatic)
            {
                flags |= VividMeshletRendererFlags.Static;
            }

            return flags;
        }

        internal static Bounds TransformBounds(Bounds localBounds, Matrix4x4 objectToWorldMatrix)
        {
            Vector3 center = objectToWorldMatrix.MultiplyPoint3x4(localBounds.center);
            Vector3 extents = localBounds.extents;
            Vector3 axisX = objectToWorldMatrix.MultiplyVector(new Vector3(extents.x, 0.0f, 0.0f));
            Vector3 axisY = objectToWorldMatrix.MultiplyVector(new Vector3(0.0f, extents.y, 0.0f));
            Vector3 axisZ = objectToWorldMatrix.MultiplyVector(new Vector3(0.0f, 0.0f, extents.z));
            extents.x = Mathf.Abs(axisX.x) + Mathf.Abs(axisY.x) + Mathf.Abs(axisZ.x);
            extents.y = Mathf.Abs(axisX.y) + Mathf.Abs(axisY.y) + Mathf.Abs(axisZ.y);
            extents.z = Mathf.Abs(axisX.z) + Mathf.Abs(axisY.z) + Mathf.Abs(axisZ.z);
            return new Bounds(center, extents * 2.0f);
        }
    }
}
