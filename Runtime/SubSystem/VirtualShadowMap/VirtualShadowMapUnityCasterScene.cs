using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.ObjectDispatching;
using VividRP.Runtime.PrimitiveScene;

namespace VividRP.Runtime.VirtualShadowMap
{
    // Phase 3: 112-byte GPU ABI matching VSMUnityRigidInstanceData in VSMUnityRigidIndirect.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    internal struct VSMUnityRigidInstanceData
    {
        internal const int Stride = 112;

        public Matrix4x4 ObjectToWorld;
        public Vector4 LocalBoundsCenterAndLayer; // xyz = centerOS, asuint(w) = 1u << gameObjectLayer
        public Vector4 LocalBoundsExtentAndBatch; // xyz = extentOS, asuint(w) = batchIndex
        public Vector4 WorldSphere;               // xyz = centerWS, w = radiusWS
    }

    // Phase 3: 16-byte GPU ABI matching VSMUnityRigidBatchMeshInfo in VSMUnityRigidIndirect.hlsl.
    [StructLayout(LayoutKind.Sequential)]
    internal struct VSMUnityRigidBatchMeshInfo
    {
        internal const int Stride = 16;

        public uint IndexCountPerInstance;
        public uint StartIndexLocation;
        public int BaseVertexLocation;
        public uint Reserved;
    }

    internal struct VSMUnityRigidBatchDesc
    {
        public Mesh Mesh;
        public int SubMeshIndex;
        public int CullMode; // 0 = Off, 1 = Front, 2 = Back
        public Material CustomMaterial; // null -> shared UnityRigidPageCaster
        public int CustomPassIndex;
        public Terrain TerrainRef;      // non-null -> Heightmap Chunk TerrainPageCaster
        public uint IndexCount;
        public uint StartIndex;
        public int BaseVertex;
        public float WpoPadding;
    }

    internal sealed class VSMUnityRigidIndirectLayerData : IDisposable
    {
        private readonly struct BatchKey : IEquatable<BatchKey>
        {
            public readonly ulong MeshId;
            public readonly int SubMeshIndex;
            public readonly int CullMode;
            public readonly ulong MaterialId;
            public readonly int PassIndex;
            public readonly ulong TerrainId;

            public BatchKey(ulong meshId, int subMeshIndex, int cullMode, ulong materialId, int passIndex, ulong terrainId)
            {
                MeshId = meshId;
                SubMeshIndex = subMeshIndex;
                CullMode = cullMode;
                MaterialId = materialId;
                PassIndex = passIndex;
                TerrainId = terrainId;
            }

            public bool Equals(BatchKey other)
                => MeshId == other.MeshId
                && SubMeshIndex == other.SubMeshIndex
                && CullMode == other.CullMode
                && MaterialId == other.MaterialId
                && PassIndex == other.PassIndex
                && TerrainId == other.TerrainId;

            public override bool Equals(object obj) => obj is BatchKey other && Equals(other);

            public override int GetHashCode()
                => HashCode.Combine(MeshId, SubMeshIndex, CullMode, MaterialId, PassIndex, TerrainId);
        }

        private NativeList<VSMUnityRigidInstanceData> m_Instances;
        private NativeList<VSMUnityRigidBatchMeshInfo> m_BatchMeshInfos;
        private VSMUnityRigidBatchDesc[] m_Batches = new VSMUnityRigidBatchDesc[16];
        private int m_BatchCount;
        private Renderer[] m_InstanceRenderers = new Renderer[64];
        private float[] m_InstanceWpoPadding = new float[64];
        private readonly Dictionary<BatchKey, int> m_BatchLookup = new(16);
        private uint m_Revision = 1u;

        internal NativeArray<VSMUnityRigidInstanceData> Instances =>
            m_Instances.IsCreated ? m_Instances.AsArray() : default;
        internal int InstanceCount => m_Instances.IsCreated ? m_Instances.Length : 0;
        internal NativeArray<VSMUnityRigidBatchMeshInfo> BatchMeshInfos =>
            m_BatchMeshInfos.IsCreated ? m_BatchMeshInfos.AsArray() : default;
        internal VSMUnityRigidBatchDesc[] Batches => m_Batches;
        internal int BatchCount => m_BatchCount;
        internal uint Revision => m_Revision;

        internal void EnsureCreated()
        {
            if (!m_Instances.IsCreated)
                m_Instances = new NativeList<VSMUnityRigidInstanceData>(64, Allocator.Persistent);
            if (!m_BatchMeshInfos.IsCreated)
                m_BatchMeshInfos = new NativeList<VSMUnityRigidBatchMeshInfo>(16, Allocator.Persistent);
        }

        internal void Clear()
        {
            EnsureCreated();
            m_Instances.Clear();
            m_BatchMeshInfos.Clear();
            if (m_BatchCount > 0)
                Array.Clear(m_Batches, 0, m_BatchCount);
            m_BatchCount = 0;
            m_BatchLookup.Clear();
        }

        internal void AddInstance(
            Renderer renderer,
            Mesh mesh,
            int subMeshIndex,
            int cullMode,
            int layer,
            Material customMaterial = null,
            int customPassIndex = 0,
            float wpoPadding = 0.0f)
        {
            EnsureCreated();
            float clampedWpo = Mathf.Max(wpoPadding, 0.0f);
            ulong meshId = EntityId.ToULong(mesh.GetEntityId());
            ulong materialId = customMaterial != null ? EntityId.ToULong(customMaterial.GetEntityId()) : 0ul;
            int resolvedPass = customMaterial != null ? customPassIndex : 0;
            var key = new BatchKey(meshId, subMeshIndex, cullMode, materialId, resolvedPass, 0ul);
            if (!m_BatchLookup.TryGetValue(key, out int batchIndex))
            {
                batchIndex = m_BatchCount++;
                if (m_Batches.Length < m_BatchCount)
                    Array.Resize(ref m_Batches, Mathf.NextPowerOfTwo(m_BatchCount));
                uint indexCount = mesh.GetIndexCount(subMeshIndex);
                uint startIndex = mesh.GetIndexStart(subMeshIndex);
                int baseVertex = (int)mesh.GetBaseVertex(subMeshIndex);
                m_Batches[batchIndex] = new VSMUnityRigidBatchDesc
                {
                    Mesh = mesh,
                    SubMeshIndex = subMeshIndex,
                    CullMode = cullMode,
                    CustomMaterial = customMaterial,
                    CustomPassIndex = resolvedPass,
                    TerrainRef = null,
                    IndexCount = indexCount,
                    StartIndex = startIndex,
                    BaseVertex = baseVertex,
                    WpoPadding = clampedWpo,
                };
                m_BatchMeshInfos.Add(new VSMUnityRigidBatchMeshInfo
                {
                    IndexCountPerInstance = indexCount,
                    StartIndexLocation = startIndex,
                    BaseVertexLocation = baseVertex,
                    Reserved = math.asuint(clampedWpo),
                });
                m_BatchLookup.Add(key, batchIndex);
            }

            int instIdx = m_Instances.Length;
            if (m_InstanceRenderers.Length <= instIdx)
            {
                int newLen = Mathf.NextPowerOfTwo(instIdx + 1);
                Array.Resize(ref m_InstanceRenderers, newLen);
                Array.Resize(ref m_InstanceWpoPadding, newLen);
            }
            m_InstanceRenderers[instIdx] = renderer;
            m_InstanceWpoPadding[instIdx] = clampedWpo;

            Bounds localBounds = mesh.bounds;
            Bounds worldBounds = renderer.bounds;
            uint layerMaskBit = (uint)layer < 32u ? (1u << layer) : 0u;
            m_Instances.Add(new VSMUnityRigidInstanceData
            {
                ObjectToWorld = renderer.localToWorldMatrix,
                LocalBoundsCenterAndLayer = new Vector4(
                    localBounds.center.x,
                    localBounds.center.y,
                    localBounds.center.z,
                    math.asfloat(layerMaskBit)),
                LocalBoundsExtentAndBatch = new Vector4(
                    localBounds.extents.x,
                    localBounds.extents.y,
                    localBounds.extents.z,
                    math.asfloat((uint)batchIndex)),
                WorldSphere = new Vector4(
                    worldBounds.center.x,
                    worldBounds.center.y,
                    worldBounds.center.z,
                    worldBounds.extents.magnitude + clampedWpo),
            });
        }

        // Emits heightmap-bounded terrain chunks into a single DrawMeshInstancedIndirect batch
        // sharing a fixed unit grid mesh (16x16 quads), reusing the exact same GPU 4x4 page-window culler.
        internal void AddTerrainChunks(Terrain terrain, Mesh unitChunkGridMesh, int targetChunkQuads)
        {
            if (terrain == null || unitChunkGridMesh == null)
                return;
            TerrainData td = terrain.terrainData;
            if (td == null || td.heightmapTexture == null || td.heightmapResolution < 2)
                return;

            EnsureCreated();
            int hmRes = td.heightmapResolution;
            int totalCells = hmRes - 1;
            int chunkCells = Mathf.Max(targetChunkQuads, 1);
            // Keep per-terrain chunk count bounded (<= 32x32 = 1024 chunks) while covering full terrain.
            while (CoreUtils.DivRoundUp(totalCells, chunkCells) > 32)
                chunkCells <<= 1;

            int chunksPerAxis = CoreUtils.DivRoundUp(totalCells, chunkCells);
            Vector3 terrainPos = terrain.GetPosition();
            Vector3 terrainSize = td.size;
            int cullMode = terrain.shadowCastingMode == ShadowCastingMode.TwoSided ? 0 : 2;
            int layer = terrain.gameObject.layer;
            uint layerMaskBit = (uint)layer < 32u ? (1u << layer) : 0u;

            ulong meshId = EntityId.ToULong(unitChunkGridMesh.GetEntityId());
            ulong terrainId = EntityId.ToULong(terrain.GetEntityId());
            var key = new BatchKey(meshId, 0, cullMode, 0ul, 0, terrainId);
            if (!m_BatchLookup.TryGetValue(key, out int batchIndex))
            {
                batchIndex = m_BatchCount++;
                if (m_Batches.Length < m_BatchCount)
                    Array.Resize(ref m_Batches, Mathf.NextPowerOfTwo(m_BatchCount));
                uint indexCount = unitChunkGridMesh.GetIndexCount(0);
                uint startIndex = unitChunkGridMesh.GetIndexStart(0);
                int baseVertex = (int)unitChunkGridMesh.GetBaseVertex(0);
                m_Batches[batchIndex] = new VSMUnityRigidBatchDesc
                {
                    Mesh = unitChunkGridMesh,
                    SubMeshIndex = 0,
                    CullMode = cullMode,
                    CustomMaterial = null,
                    CustomPassIndex = 0,
                    TerrainRef = terrain,
                    IndexCount = indexCount,
                    StartIndex = startIndex,
                    BaseVertex = baseVertex,
                    WpoPadding = 0.0f,
                };
                m_BatchMeshInfos.Add(new VSMUnityRigidBatchMeshInfo
                {
                    IndexCountPerInstance = indexCount,
                    StartIndexLocation = startIndex,
                    BaseVertexLocation = baseVertex,
                    Reserved = 0u,
                });
                m_BatchLookup.Add(key, batchIndex);
            }

            float[,] heights = td.GetHeights(0, 0, hmRes, hmRes);
            float invTotalCells = 1.0f / totalCells;
            float heightScaleY = terrainSize.y;
            float padY = Mathf.Max(heightScaleY * 0.002f, 0.05f);

            for (int cz = 0; cz < chunksPerAxis; cz++)
            {
                int z0 = cz * chunkCells;
                int z1 = Mathf.Min(z0 + chunkCells, totalCells);
                float worldZ0 = terrainPos.z + z0 * invTotalCells * terrainSize.z;
                float worldZ1 = terrainPos.z + z1 * invTotalCells * terrainSize.z;
                float sizeZ = Mathf.Max(worldZ1 - worldZ0, 0.01f);

                for (int cx = 0; cx < chunksPerAxis; cx++)
                {
                    int x0 = cx * chunkCells;
                    int x1 = Mathf.Min(x0 + chunkCells, totalCells);
                    float worldX0 = terrainPos.x + x0 * invTotalCells * terrainSize.x;
                    float worldX1 = terrainPos.x + x1 * invTotalCells * terrainSize.x;
                    float sizeX = Mathf.Max(worldX1 - worldX0, 0.01f);

                    float minH = float.PositiveInfinity;
                    float maxH = float.NegativeInfinity;
                    for (int hz = z0; hz <= z1; hz++)
                    {
                        for (int hx = x0; hx <= x1; hx++)
                        {
                            float h = heights[hz, hx];
                            if (h < minH) minH = h;
                            if (h > maxH) maxH = h;
                        }
                    }

                    float minY = terrainPos.y + minH * heightScaleY - padY;
                    float maxY = terrainPos.y + maxH * heightScaleY + padY;
                    float sizeY = Mathf.Max(maxY - minY, 0.1f);

                    int instIdx = m_Instances.Length;
                    if (m_InstanceRenderers.Length <= instIdx)
                    {
                        int newLen = Mathf.NextPowerOfTwo(instIdx + 1);
                        Array.Resize(ref m_InstanceRenderers, newLen);
                        Array.Resize(ref m_InstanceWpoPadding, newLen);
                    }
                    m_InstanceRenderers[instIdx] = null;
                    m_InstanceWpoPadding[instIdx] = 0.0f;

                    Vector3 originWS = new Vector3(worldX0, minY, worldZ0);
                    Vector3 chunkSizeWS = new Vector3(sizeX, sizeY, sizeZ);
                    Matrix4x4 o2w = Matrix4x4.TRS(originWS, Quaternion.identity, chunkSizeWS);
                    Vector3 centerWS = originWS + chunkSizeWS * 0.5f;
                    float radiusWS = (chunkSizeWS * 0.5f).magnitude;

                    m_Instances.Add(new VSMUnityRigidInstanceData
                    {
                        ObjectToWorld = o2w,
                        LocalBoundsCenterAndLayer = new Vector4(0.5f, 0.5f, 0.5f, math.asfloat(layerMaskBit)),
                        LocalBoundsExtentAndBatch = new Vector4(0.5f, 0.5f, 0.5f, math.asfloat((uint)batchIndex)),
                        WorldSphere = new Vector4(centerWS.x, centerWS.y, centerWS.z, radiusWS),
                    });
                }
            }
        }

        internal void MarkChanged()
        {
            m_Revision++;
        }

        // Zero-GC in-place transform refresh for moving dynamic rigid/WPO instances.
        internal void RefreshTransformsInPlace()
        {
            if (!m_Instances.IsCreated || m_Instances.Length == 0)
                return;

            for (int i = 0; i < m_Instances.Length; i++)
            {
                Renderer r = m_InstanceRenderers[i];
                if (r == null)
                    continue;
                VSMUnityRigidInstanceData data = m_Instances[i];
                data.ObjectToWorld = r.localToWorldMatrix;
                Bounds worldBounds = r.bounds;
                float wpoPad = i < m_InstanceWpoPadding.Length ? m_InstanceWpoPadding[i] : 0.0f;
                data.WorldSphere = new Vector4(
                    worldBounds.center.x,
                    worldBounds.center.y,
                    worldBounds.center.z,
                    worldBounds.extents.magnitude + wpoPad);
                m_Instances[i] = data;
            }
            m_Revision++;
        }

        public void Dispose()
        {
            if (m_Instances.IsCreated) m_Instances.Dispose();
            if (m_BatchMeshInfos.IsCreated) m_BatchMeshInfos.Dispose();
            if (m_BatchCount > 0)
                Array.Clear(m_Batches, 0, m_BatchCount);
            Array.Clear(m_InstanceRenderers, 0, m_InstanceRenderers.Length);
            m_BatchCount = 0;
            m_BatchLookup.Clear();
        }
    }

    // Phase 2 & 3: Zero-GC incremental scene manager for traditional Unity shadow casters
    // (MeshRenderer / SkinnedMeshRenderer). Separates stationary rigid MeshRenderers
    // into Static layer (Slice 1, 0 draw calls in steady state) and moving / deformable
    // renderers into Dynamic layer (Slice 0), emitting exact per-object invalidation bounds
    // for both Directional Clipmaps and Local VSM pools, and packing opaque rigid MeshRenderers
    // into GPU indirect 4x4 page-window batches (Phase 3).
    internal sealed class VirtualShadowMapUnityCasterScene : IDisposable
    {
        internal const uint LocalInvalidationStaticBit = 1u << 0;
        internal const uint LocalInvalidationDynamicBit = 1u << 1;
        internal const int StationarySettleFrames = 2;
        internal const int ColdStaticWarmupFrames = 2;

        private struct TrackedCaster
        {
            public ulong EntityId;
            public Renderer Renderer;
            public Bounds PreviousBounds;
            public Bounds CurrentBounds;
            public float WpoPadding;
            public int Layer;
            public bool IsRigidConservative;
            public bool IsDeformable;
            public bool IsStaticLayer;
            public bool MovedThisFrame;
            public bool SeenInSync;
            public bool InvalidatedThisFrame;
            public int FramesSinceMove;
            public int EntryStart;
            public int EntryCount;
        }

        private struct TrackedTerrain
        {
            public ulong EntityId;
            public Terrain Terrain;
            public Bounds PreviousBounds;
            public Bounds CurrentBounds;
            public int Layer;
            public bool SeenInSync;
            public bool InvalidatedThisFrame;
        }

        private struct CameraSteadyState
        {
            public ulong CameraId;
            public Vector3 Position;
            public Quaternion Rotation;
            public float FieldOfView;
            public uint LastStaticSceneRevision;
            public int WarmupFramesRemaining;
            public bool Initialized;
        }

        private sealed class MeshRendererTransformTracker : TransformTracker<MeshRenderer>
        {
            private readonly VirtualShadowMapUnityCasterScene m_Owner;
            public MeshRendererTransformTracker(VirtualShadowMapUnityCasterScene owner) => m_Owner = owner;
            public override void ProcessTransformData(NativeArray<EntityId> transformedIds)
                => m_Owner.OnTransformsChanged(transformedIds);
        }

        private sealed class SkinnedMeshTransformTracker : TransformTracker<SkinnedMeshRenderer>
        {
            private readonly VirtualShadowMapUnityCasterScene m_Owner;
            public SkinnedMeshTransformTracker(VirtualShadowMapUnityCasterScene owner) => m_Owner = owner;
            public override void ProcessTransformData(NativeArray<EntityId> transformedIds)
                => m_Owner.OnTransformsChanged(transformedIds);
        }

        private TrackedCaster[] m_Casters = new TrackedCaster[64];
        private int m_CasterCount;
        private readonly Dictionary<ulong, int> m_EntityToSlot = new(64);
        private readonly List<ulong> m_PendingMovedIds = new(32);

        private TrackedTerrain[] m_Terrains = new TrackedTerrain[4];
        private int m_TerrainCount;
        private readonly Dictionary<ulong, int> m_TerrainEntityToSlot = new(4);
        private Mesh m_TerrainChunkUnitMesh;
        private const int TerrainChunkQuads = 16;

        // Tracks removed entity IDs pending removal from VividPrimitiveScene.ExternalShadowInvalidationTable.
        private readonly List<ulong> m_PendingRemovedExternalIds = new(16);
        private VividPrimitiveScene m_LastSyncedPrimitiveScene;
        private uint m_LastSyncedPrimitiveSceneToken;

        private static readonly int CullPropertyId = Shader.PropertyToID("_Cull");
        private static readonly int DoubleSidedEnablePropertyId = Shader.PropertyToID("_DoubleSidedEnable");

        private VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] m_AllEntries = new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[64];
        private int m_AllEntryCount;
        private VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] m_StaticEntries = new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[64];
        private int m_StaticEntryCount;
        private VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] m_DynamicEntries = new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[32];
        private int m_DynamicEntryCount;
        private VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] m_StaticFallbackEntries = new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[32];
        private int m_StaticFallbackEntryCount;
        private VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] m_DynamicFallbackEntries = new VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[32];
        private int m_DynamicFallbackEntryCount;

        private readonly VSMUnityRigidIndirectLayerData m_StaticIndirectLayer = new();
        private readonly VSMUnityRigidIndirectLayerData m_DynamicIndirectLayer = new();

        private NativeList<VividStaticShadowInvalidationBounds> m_StaticInvalidationBounds;
        private NativeList<VividStaticShadowInvalidationBounds> m_DynamicInvalidationBounds;
        private NativeList<VividStaticShadowInvalidationBounds> m_LocalInvalidationBounds;

        private CameraSteadyState[] m_CameraStates = new CameraSteadyState[4];
        private int m_CameraStateCount;

        private MeshRendererTransformTracker m_MeshTransformTracker;
        private SkinnedMeshTransformTracker m_SkinnedTransformTracker;
        private bool m_TrackingRegistered;
        private uint m_LastSyncedValidationRevision = uint.MaxValue;
        private uint m_StaticSceneRevision = 1u;
        private bool m_EntryListsDirty = true;
        private bool m_DynamicTransformsDirty;
        private bool m_HasTrulyUnboundedCasters;
        private bool m_HasTerrainCasters;

        internal VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] StaticEntries => m_StaticEntries;
        internal int StaticEntryCount => m_StaticEntryCount;
        internal VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] DynamicEntries => m_DynamicEntries;
        internal int DynamicEntryCount => m_DynamicEntryCount;
        internal VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] StaticFallbackEntries => m_StaticFallbackEntries;
        internal int StaticFallbackEntryCount => m_StaticFallbackEntryCount;
        internal VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] DynamicFallbackEntries => m_DynamicFallbackEntries;
        internal int DynamicFallbackEntryCount => m_DynamicFallbackEntryCount;
        internal VSMUnityRigidIndirectLayerData StaticIndirectLayer => m_StaticIndirectLayer;
        internal VSMUnityRigidIndirectLayerData DynamicIndirectLayer => m_DynamicIndirectLayer;
        internal int TrackedCasterCount => m_CasterCount;
        internal int TrackedTerrainCount => m_TerrainCount;
        internal uint StaticSceneRevision => m_StaticSceneRevision;
        internal bool HasTrulyUnboundedCasters => m_HasTrulyUnboundedCasters;
        internal bool HasTerrainCasters => m_HasTerrainCasters;
        internal NativeArray<VividStaticShadowInvalidationBounds> StaticInvalidationBounds =>
            m_StaticInvalidationBounds.IsCreated ? m_StaticInvalidationBounds.AsArray() : default;
        internal NativeArray<VividStaticShadowInvalidationBounds> DynamicInvalidationBounds =>
            m_DynamicInvalidationBounds.IsCreated ? m_DynamicInvalidationBounds.AsArray() : default;
        internal NativeArray<VividStaticShadowInvalidationBounds> LocalInvalidationBounds =>
            m_LocalInvalidationBounds.IsCreated ? m_LocalInvalidationBounds.AsArray() : default;
        internal int StaticInvalidationCount => m_StaticInvalidationBounds.IsCreated ? m_StaticInvalidationBounds.Length : 0;
        internal int DynamicInvalidationCount => m_DynamicInvalidationBounds.IsCreated ? m_DynamicInvalidationBounds.Length : 0;
        internal int LocalInvalidationCount => m_LocalInvalidationBounds.IsCreated ? m_LocalInvalidationBounds.Length : 0;

        internal void EnsureTracking()
        {
            if (m_TrackingRegistered)
                return;
            m_TrackingRegistered = true;
            m_MeshTransformTracker = new MeshRendererTransformTracker(this);
            m_SkinnedTransformTracker = new SkinnedMeshTransformTracker(this);
            ObjectDispatcherService.RegisterTransformTracker(m_MeshTransformTracker);
            ObjectDispatcherService.RegisterTransformTracker(m_SkinnedTransformTracker);
        }

        private void EnsureInvalidationLists()
        {
            if (!m_StaticInvalidationBounds.IsCreated)
                m_StaticInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(16, Allocator.Persistent);
            if (!m_DynamicInvalidationBounds.IsCreated)
                m_DynamicInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(32, Allocator.Persistent);
            if (!m_LocalInvalidationBounds.IsCreated)
                m_LocalInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(32, Allocator.Persistent);
        }

        private void OnTransformsChanged(NativeArray<EntityId> transformedIds)
        {
            for (int i = 0; i < transformedIds.Length; i++)
            {
                ulong id = EntityId.ToULong(transformedIds[i]);
                if (m_EntityToSlot.ContainsKey(id))
                    m_PendingMovedIds.Add(id);
            }
        }

        internal void NotifyTransformMovedForTests(ulong rendererEntityId)
        {
            if (m_EntityToSlot.ContainsKey(rendererEntityId))
                m_PendingMovedIds.Add(rendererEntityId);
        }

        // Advances scene state by one render step (zero GC in steady state).
        internal void BeginFrameUpdate()
        {
            EnsureTracking();
            EnsureInvalidationLists();
            m_StaticInvalidationBounds.Clear();
            m_DynamicInvalidationBounds.Clear();
            m_LocalInvalidationBounds.Clear();

            // Drains both type trackers (VirtualShadowMapUnityCasterCompatibility) and transform trackers.
            VirtualShadowMapUnityCasterCompatibility.EnsureUpdated();

            uint compatRevision = VirtualShadowMapUnityCasterCompatibility.ValidationRevision;
            if (compatRevision != m_LastSyncedValidationRevision)
            {
                SyncFromCompatibilityCache();
                m_LastSyncedValidationRevision = compatRevision;
            }

            // Apply incremental transform changes detected since last render.
            for (int i = 0; i < m_PendingMovedIds.Count; i++)
            {
                if (m_EntityToSlot.TryGetValue(m_PendingMovedIds[i], out int slot) && slot < m_CasterCount)
                    m_Casters[slot].MovedThisFrame = true;
            }
            m_PendingMovedIds.Clear();

            // Update bounds, static/dynamic state machine, and emit exact per-object invalidations.
            for (int i = 0; i < m_CasterCount; i++)
            {
                ref TrackedCaster caster = ref m_Casters[i];
                Renderer renderer = caster.Renderer;
                if (renderer == null || !renderer.enabled || renderer.forceRenderingOff)
                    continue;

                if (caster.MovedThisFrame)
                {
                    caster.MovedThisFrame = false;
                    caster.FramesSinceMove = 0;
                    Bounds newBounds = renderer.bounds;
                    if (caster.WpoPadding > 0.0f)
                        newBounds.Expand(caster.WpoPadding * 2.0f);

                    if (caster.IsStaticLayer)
                    {
                        // Transition Static -> Dynamic: erase old static footprint and mark dynamic dirty.
                        caster.IsStaticLayer = false;
                        m_EntryListsDirty = true;
                        EmitInvalidation(caster.PreviousBounds, invalidateStatic: true, invalidateDynamic: true);
                        if (!newBounds.Equals(caster.PreviousBounds))
                            EmitInvalidation(newBounds, invalidateStatic: false, invalidateDynamic: true);
                    }
                    else
                    {
                        m_DynamicTransformsDirty = true;
                        EmitInvalidation(caster.PreviousBounds, invalidateStatic: false, invalidateDynamic: true);
                        if (!newBounds.Equals(caster.PreviousBounds))
                            EmitInvalidation(newBounds, invalidateStatic: false, invalidateDynamic: true);
                    }

                    caster.PreviousBounds = newBounds;
                    caster.CurrentBounds = newBounds;
                    caster.InvalidatedThisFrame = true;
                    continue;
                }

                if (caster.IsDeformable)
                {
                    // SkinnedMeshRenderer & WPO-animated casters (e.g. wind-swaying foliage):
                    // always Dynamic with exact per-object previous+current bounds invalidation.
                    Bounds newBounds = renderer.bounds;
                    if (caster.WpoPadding > 0.0f)
                        newBounds.Expand(caster.WpoPadding * 2.0f);
                    EmitInvalidation(caster.PreviousBounds, invalidateStatic: false, invalidateDynamic: true);
                    if (!newBounds.Equals(caster.PreviousBounds))
                    {
                        EmitInvalidation(newBounds, invalidateStatic: false, invalidateDynamic: true);
                        caster.InvalidatedThisFrame = true;
                        m_DynamicTransformsDirty = true;
                    }
                    caster.PreviousBounds = newBounds;
                    caster.CurrentBounds = newBounds;
                    continue;
                }

                if (!caster.IsStaticLayer)
                {
                    if (caster.IsRigidConservative)
                    {
                        caster.FramesSinceMove++;
                        Bounds newBounds = renderer.bounds;
                        if (caster.FramesSinceMove >= StationarySettleFrames)
                        {
                            // Transition Dynamic -> Static: bake into Static Slice 1 and erase from Dynamic Slice 0.
                            caster.IsStaticLayer = true;
                            m_EntryListsDirty = true;
                            EmitInvalidation(caster.PreviousBounds, invalidateStatic: true, invalidateDynamic: true);
                            if (!newBounds.Equals(caster.PreviousBounds))
                                EmitInvalidation(newBounds, invalidateStatic: true, invalidateDynamic: true);
                            caster.PreviousBounds = newBounds;
                            caster.CurrentBounds = newBounds;
                            caster.InvalidatedThisFrame = true;
                        }
                        else
                        {
                            EmitInvalidation(caster.PreviousBounds, invalidateStatic: false, invalidateDynamic: true);
                            if (!newBounds.Equals(caster.PreviousBounds))
                            {
                                EmitInvalidation(newBounds, invalidateStatic: false, invalidateDynamic: true);
                                caster.InvalidatedThisFrame = true;
                            }
                            caster.PreviousBounds = newBounds;
                            caster.CurrentBounds = newBounds;
                        }
                    }
                    else
                    {
                        Bounds newBounds = renderer.bounds;
                        EmitInvalidation(caster.PreviousBounds, invalidateStatic: false, invalidateDynamic: true);
                        if (!newBounds.Equals(caster.PreviousBounds))
                        {
                            EmitInvalidation(newBounds, invalidateStatic: false, invalidateDynamic: true);
                            caster.InvalidatedThisFrame = true;
                        }
                        caster.PreviousBounds = newBounds;
                        caster.CurrentBounds = newBounds;
                    }
                }
            }

            if (m_EntryListsDirty)
            {
                RebuildLayerEntryArrays();
                m_EntryListsDirty = false;
                m_DynamicTransformsDirty = false;
            }
            else if (m_DynamicTransformsDirty)
            {
                m_DynamicIndirectLayer.RefreshTransformsInPlace();
                m_DynamicTransformsDirty = false;
            }

            if (m_StaticInvalidationBounds.Length > 0)
                m_StaticSceneRevision++;
        }

        // Evaluates whether Static Unity casters need to be rasterized for this camera this frame.
        // Returns true on cold warmup, camera motion, static scene invalidation, or forced dirty;
        // returns false in steady state (0 static draw calls).
        internal bool EvaluateStaticRasterNeeded(
            ulong cameraId,
            Vector3 cameraPosition,
            Quaternion cameraRotation,
            float cameraFov,
            bool forceDirty)
        {
            int idx = -1;
            for (int i = 0; i < m_CameraStateCount; i++)
            {
                if (m_CameraStates[i].CameraId == cameraId)
                {
                    idx = i;
                    break;
                }
            }

            if (idx < 0)
            {
                if (m_CameraStateCount >= m_CameraStates.Length)
                    Array.Resize(ref m_CameraStates, m_CameraStates.Length * 2);
                idx = m_CameraStateCount++;
                m_CameraStates[idx] = new CameraSteadyState
                {
                    CameraId = cameraId,
                    Position = cameraPosition,
                    Rotation = cameraRotation,
                    FieldOfView = cameraFov,
                    LastStaticSceneRevision = m_StaticSceneRevision,
                    WarmupFramesRemaining = ColdStaticWarmupFrames,
                    Initialized = true,
                };
                return true;
            }

            ref CameraSteadyState state = ref m_CameraStates[idx];
            bool cameraMoved = (state.Position - cameraPosition).sqrMagnitude > 1e-8f
                || !state.Rotation.Equals(cameraRotation)
                || Mathf.Abs(state.FieldOfView - cameraFov) > 1e-4f;
            bool staticSceneChanged = state.LastStaticSceneRevision != m_StaticSceneRevision;

            state.Position = cameraPosition;
            state.Rotation = cameraRotation;
            state.FieldOfView = cameraFov;
            state.LastStaticSceneRevision = m_StaticSceneRevision;

            if (cameraMoved)
            {
                state.WarmupFramesRemaining = Mathf.Max(state.WarmupFramesRemaining, ColdStaticWarmupFrames - 1);
                return true;
            }

            if (forceDirty || staticSceneChanged)
                return true;

            if (state.WarmupFramesRemaining > 0)
            {
                state.WarmupFramesRemaining--;
                return true;
            }

            return false;
        }

        internal void ResetCameraSteadyStates()
        {
            m_CameraStateCount = 0;
        }

        private void SyncFromCompatibilityCache()
        {
            for (int i = 0; i < m_CasterCount; i++)
                m_Casters[i].SeenInSync = false;
            for (int i = 0; i < m_TerrainCount; i++)
                m_Terrains[i].SeenInSync = false;

            int srcCount = VirtualShadowMapUnityCasterCompatibility.ActiveCompatibleLocalCasterCount;
            var srcEntries = VirtualShadowMapUnityCasterCompatibility.ActiveCompatibleLocalCasters;
            m_HasTerrainCasters = VirtualShadowMapUnityCasterCompatibility.HasActiveTerrainCasters;
            m_HasTrulyUnboundedCasters = VirtualShadowMapUnityCasterCompatibility.HasUnboundedTerrainCasters;

            if (m_AllEntries.Length < srcCount)
                Array.Resize(ref m_AllEntries, Mathf.NextPowerOfTwo(Mathf.Max(srcCount, 64)));
            m_AllEntryCount = srcCount;
            if (srcCount > 0)
                Array.Copy(srcEntries, m_AllEntries, srcCount);

            // Entries from CompatibilityCache are contiguous per Renderer.
            int cursor = 0;
            while (cursor < srcCount)
            {
                Renderer renderer = m_AllEntries[cursor].Renderer;
                int start = cursor;
                while (cursor < srcCount && ReferenceEquals(m_AllEntries[cursor].Renderer, renderer))
                    cursor++;
                int count = cursor - start;
                if (renderer == null)
                    continue;

                ulong entityId = EntityId.ToULong(renderer.GetEntityId());
                float wpoPadding = 0.0f;
                for (int e = start; e < start + count; e++)
                {
                    float pad = m_AllEntries[e].WpoPadding;
                    if (pad > wpoPadding)
                        wpoPadding = pad;
                }
                bool isDeformable = renderer is SkinnedMeshRenderer || wpoPadding > 0.0f;
                bool isRigidConservative = !isDeformable && VirtualShadowMapUnityCasterCompatibility.HasConservativeBounds(renderer);
                if (!isRigidConservative && !isDeformable)
                    m_HasTrulyUnboundedCasters = true;

                Bounds bounds = renderer.bounds;
                if (wpoPadding > 0.0f)
                    bounds.Expand(wpoPadding * 2.0f);
                if (m_EntityToSlot.TryGetValue(entityId, out int existingSlot))
                {
                    ref TrackedCaster existing = ref m_Casters[existingSlot];
                    bool wasStatic = existing.IsStaticLayer;
                    existing.Renderer = renderer;
                    existing.SeenInSync = true;
                    existing.WpoPadding = wpoPadding;
                    existing.Layer = renderer.gameObject.layer;
                    existing.IsRigidConservative = isRigidConservative;
                    existing.IsDeformable = isDeformable;
                    existing.InvalidatedThisFrame = true;
                    if (isDeformable && existing.IsStaticLayer)
                    {
                        existing.IsStaticLayer = false;
                        existing.FramesSinceMove = 0;
                        m_EntryListsDirty = true;
                    }
                    existing.EntryStart = start;
                    existing.EntryCount = count;
                    bool invalidateStatic = wasStatic || existing.IsStaticLayer;
                    if (!bounds.Equals(existing.CurrentBounds))
                    {
                        EmitInvalidation(existing.PreviousBounds, invalidateStatic, true);
                        EmitInvalidation(bounds, invalidateStatic, true);
                        existing.PreviousBounds = bounds;
                        existing.CurrentBounds = bounds;
                    }
                    else
                    {
                        // Material/renderer property may have changed; conservatively invalidate current footprint.
                        EmitInvalidation(bounds, invalidateStatic, true);
                    }
                }
                else
                {
                    if (m_CasterCount >= m_Casters.Length)
                        Array.Resize(ref m_Casters, Mathf.NextPowerOfTwo(m_CasterCount + 1));

                    int slot = m_CasterCount++;
                    bool startStatic = isRigidConservative;
                    m_Casters[slot] = new TrackedCaster
                    {
                        EntityId = entityId,
                        Renderer = renderer,
                        PreviousBounds = bounds,
                        CurrentBounds = bounds,
                        WpoPadding = wpoPadding,
                        Layer = renderer.gameObject.layer,
                        IsRigidConservative = isRigidConservative,
                        IsDeformable = isDeformable,
                        IsStaticLayer = startStatic,
                        MovedThisFrame = false,
                        SeenInSync = true,
                        InvalidatedThisFrame = true,
                        FramesSinceMove = startStatic ? StationarySettleFrames : 0,
                        EntryStart = start,
                        EntryCount = count,
                    };
                    m_EntityToSlot[entityId] = slot;
                    EmitInvalidation(bounds, invalidateStatic: startStatic, invalidateDynamic: true);
                }
            }

            // Compact out removed or disabled casters and invalidate their last known footprints.
            int writeIdx = 0;
            for (int readIdx = 0; readIdx < m_CasterCount; readIdx++)
            {
                ref TrackedCaster c = ref m_Casters[readIdx];
                if (!c.SeenInSync)
                {
                    EmitInvalidation(c.PreviousBounds, invalidateStatic: c.IsStaticLayer, invalidateDynamic: true);
                    m_EntityToSlot.Remove(c.EntityId);
                    m_PendingRemovedExternalIds.Add(c.EntityId);
                    continue;
                }
                if (writeIdx != readIdx)
                {
                    m_Casters[writeIdx] = c;
                    m_EntityToSlot[c.EntityId] = writeIdx;
                }
                writeIdx++;
            }
            if (writeIdx < m_CasterCount)
                Array.Clear(m_Casters, writeIdx, m_CasterCount - writeIdx);
            m_CasterCount = writeIdx;

            // Sync bounded heightmap Terrains for GPU Heightmap Chunk DrawMeshInstancedIndirect.
            int terrainSrcCount = VirtualShadowMapUnityCasterCompatibility.ActiveCompatibleTerrainCount;
            var terrainSrc = VirtualShadowMapUnityCasterCompatibility.ActiveCompatibleTerrains;
            for (int t = 0; t < terrainSrcCount; t++)
            {
                Terrain terrain = terrainSrc[t];
                if (terrain == null || terrain.terrainData == null)
                    continue;
                ulong entityId = EntityId.ToULong(terrain.GetEntityId());
                Vector3 tPos = terrain.GetPosition();
                Vector3 tSize = terrain.terrainData.size;
                Bounds tBounds = new Bounds(tPos + tSize * 0.5f, tSize);
                if (m_TerrainEntityToSlot.TryGetValue(entityId, out int existingSlot))
                {
                    ref TrackedTerrain existing = ref m_Terrains[existingSlot];
                    existing.Terrain = terrain;
                    existing.Layer = terrain.gameObject.layer;
                    existing.SeenInSync = true;
                    existing.InvalidatedThisFrame = true;
                    EmitInvalidation(existing.PreviousBounds, invalidateStatic: true, invalidateDynamic: true);
                    if (!tBounds.Equals(existing.PreviousBounds))
                        EmitInvalidation(tBounds, invalidateStatic: true, invalidateDynamic: true);
                    existing.PreviousBounds = tBounds;
                    existing.CurrentBounds = tBounds;
                }
                else
                {
                    if (m_TerrainCount >= m_Terrains.Length)
                        Array.Resize(ref m_Terrains, Mathf.NextPowerOfTwo(m_TerrainCount + 1));
                    int slot = m_TerrainCount++;
                    m_Terrains[slot] = new TrackedTerrain
                    {
                        EntityId = entityId,
                        Terrain = terrain,
                        PreviousBounds = tBounds,
                        CurrentBounds = tBounds,
                        Layer = terrain.gameObject.layer,
                        SeenInSync = true,
                        InvalidatedThisFrame = true,
                    };
                    m_TerrainEntityToSlot[entityId] = slot;
                    EmitInvalidation(tBounds, invalidateStatic: true, invalidateDynamic: true);
                }
            }

            int terrainWrite = 0;
            for (int readIdx = 0; readIdx < m_TerrainCount; readIdx++)
            {
                ref TrackedTerrain tt = ref m_Terrains[readIdx];
                if (!tt.SeenInSync)
                {
                    EmitInvalidation(tt.PreviousBounds, invalidateStatic: true, invalidateDynamic: true);
                    m_TerrainEntityToSlot.Remove(tt.EntityId);
                    m_PendingRemovedExternalIds.Add(tt.EntityId);
                    continue;
                }
                if (terrainWrite != readIdx)
                {
                    m_Terrains[terrainWrite] = tt;
                    m_TerrainEntityToSlot[tt.EntityId] = terrainWrite;
                }
                terrainWrite++;
            }
            if (terrainWrite < m_TerrainCount)
                Array.Clear(m_Terrains, terrainWrite, m_TerrainCount - terrainWrite);
            m_TerrainCount = terrainWrite;

            m_EntryListsDirty = true;
        }

        // Control-plane unification: incrementally syncs loose Unity MeshRenderer/SkinnedMeshRenderer/Terrain
        // shadow casters into VividPrimitiveScene.ExternalShadowInvalidationTable so VSMCacheInvalidation
        // (with Static HZB occlusion culling) handles BOTH Meshlets and Unity casters in one unified GPU pass.
        internal void SyncInvalidationSourcesToPrimitiveScene(VividPrimitiveScene primitiveScene)
        {
            if (primitiveScene == null)
                return;

            bool fullResync = !ReferenceEquals(primitiveScene, m_LastSyncedPrimitiveScene)
                || primitiveScene.SceneToken != m_LastSyncedPrimitiveSceneToken;
            if (fullResync)
            {
                primitiveScene.ClearExternalShadowInvalidationSources();
                m_LastSyncedPrimitiveScene = primitiveScene;
                m_LastSyncedPrimitiveSceneToken = primitiveScene.SceneToken;
                m_PendingRemovedExternalIds.Clear();
            }
            else if (m_PendingRemovedExternalIds.Count > 0)
            {
                for (int i = 0; i < m_PendingRemovedExternalIds.Count; i++)
                    primitiveScene.RemoveExternalShadowInvalidationSource(m_PendingRemovedExternalIds[i]);
                m_PendingRemovedExternalIds.Clear();
            }

            for (int i = 0; i < m_CasterCount; i++)
            {
                ref TrackedCaster c = ref m_Casters[i];
                if (!fullResync && !c.InvalidatedThisFrame)
                    continue;
                c.InvalidatedThisFrame = false;

                Renderer r = c.Renderer;
                bool active = r != null && r.enabled && !r.forceRenderingOff;
                uint layerMask = (uint)c.Layer < 32u ? (1u << c.Layer) : 0u;
                bool unbounded = !c.IsRigidConservative && !c.IsDeformable;
                primitiveScene.UpsertExternalShadowInvalidationSource(
                    c.EntityId,
                    in c.CurrentBounds,
                    layerMask,
                    isStatic: c.IsStaticLayer,
                    isDeformable: c.IsDeformable,
                    isUnbounded: unbounded,
                    active: active);
            }

            for (int i = 0; i < m_TerrainCount; i++)
            {
                ref TrackedTerrain t = ref m_Terrains[i];
                if (!fullResync && !t.InvalidatedThisFrame)
                    continue;
                t.InvalidatedThisFrame = false;

                Terrain terrain = t.Terrain;
                bool active = terrain != null && terrain.enabled && terrain.terrainData != null;
                uint layerMask = (uint)t.Layer < 32u ? (1u << t.Layer) : 0u;
                primitiveScene.UpsertExternalShadowInvalidationSource(
                    t.EntityId,
                    in t.CurrentBounds,
                    layerMask,
                    isStatic: true,
                    isDeformable: false,
                    isUnbounded: false,
                    active: active);
            }
        }

        private Mesh EnsureTerrainChunkUnitMesh()
        {
            if (m_TerrainChunkUnitMesh != null)
                return m_TerrainChunkUnitMesh;

            const int n = TerrainChunkQuads;
            int vertsPerSide = n + 1;
            var vertices = new Vector3[vertsPerSide * vertsPerSide];
            var indices = new int[n * n * 6];
            float invN = 1.0f / n;
            int vi = 0;
            for (int z = 0; z < vertsPerSide; z++)
            for (int x = 0; x < vertsPerSide; x++)
                vertices[vi++] = new Vector3(x * invN, 0.0f, z * invN);

            int ii = 0;
            for (int z = 0; z < n; z++)
            for (int x = 0; x < n; x++)
            {
                int v00 = z * vertsPerSide + x;
                int v10 = v00 + 1;
                int v01 = v00 + vertsPerSide;
                int v11 = v01 + 1;
                // Clockwise looking from +Y (left-handed Unity front-face +Y normal)
                indices[ii++] = v00;
                indices[ii++] = v01;
                indices[ii++] = v11;
                indices[ii++] = v00;
                indices[ii++] = v11;
                indices[ii++] = v10;
            }

            var mesh = new Mesh
            {
                name = "VSMTerrainChunkUnitGrid16x16",
                hideFlags = HideFlags.HideAndDontSave,
            };
            mesh.SetVertices(vertices);
            mesh.SetIndices(indices, MeshTopology.Triangles, 0, calculateBounds: false);
            mesh.bounds = new Bounds(new Vector3(0.5f, 0.5f, 0.5f), Vector3.one);
            mesh.UploadMeshData(markNoLongerReadable: true);
            m_TerrainChunkUnitMesh = mesh;
            return mesh;
        }

        // Classifies custom-material MeshRenderers (e.g. FoliageSlab with WPO + AlphaTest,
        // alpha-tested StandardLitSlab) whose shader implements the VividVSMUnityPageCaster pass
        // onto the GPU 4x4 page-window DrawMeshInstancedIndirect pipeline.
        internal static bool TryClassifyCustomMaterialIndirect(
            in VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry entry,
            out Mesh mesh,
            out int cullMode,
            out Material customMaterial,
            out int customPassIndex)
        {
            mesh = null;
            cullMode = 2;
            customMaterial = null;
            customPassIndex = -1;

            if (entry.PageCasterPassIndex < 0 || entry.Renderer is not MeshRenderer mr)
                return false;

            Material mat = entry.Material;
            if (mat == null)
                return false;

            // Renderers with MaterialPropertyBlock overrides stay on the DrawRenderer fallback path.
            if (mr.HasPropertyBlock())
                return false;

            Mesh candidateMesh = entry.SharedMesh;
            if (candidateMesh == null && mr.TryGetComponent(out MeshFilter mf))
                candidateMesh = mf.sharedMesh;
            if (candidateMesh == null
                || entry.SubmeshIndex < 0
                || entry.SubmeshIndex >= candidateMesh.subMeshCount
                || candidateMesh.GetIndexCount(entry.SubmeshIndex) == 0u)
            {
                return false;
            }

            if (mr.shadowCastingMode == ShadowCastingMode.TwoSided && !entry.MaterialDoubleSided)
                return false;

            if (!entry.MaterialDoubleSided)
            {
                Matrix4x4 l2w = mr.localToWorldMatrix;
                if (Matrix3x3Determinant(in l2w) < 0.0f)
                    return false;
            }

            int resolvedCull = entry.MaterialDoubleSided ? 0 : 2;
            if (!entry.MaterialDoubleSided && mat.HasProperty(CullPropertyId))
            {
                int propCull = Mathf.RoundToInt(mat.GetFloat(CullPropertyId));
                resolvedCull = propCull == 0 ? 0 : (propCull == 1 ? 1 : 2);
            }

            mesh = candidateMesh;
            cullMode = resolvedCull;
            customMaterial = mat;
            customPassIndex = entry.PageCasterPassIndex;
            return true;
        }

        private static float Matrix3x3Determinant(in Matrix4x4 m)
        {
            return m.m00 * (m.m11 * m.m22 - m.m12 * m.m21)
                - m.m01 * (m.m10 * m.m22 - m.m12 * m.m20)
                + m.m02 * (m.m10 * m.m21 - m.m11 * m.m20);
        }

        internal static bool TryClassifyRigidOpaqueIndirect(
            in VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry entry,
            bool isRigidConservative,
            out Mesh mesh,
            out int cullMode)
        {
            mesh = null;
            cullMode = 2; // Cull Back

            if (!isRigidConservative || entry.Renderer is not MeshRenderer mr)
                return false;

            Material mat = entry.Material;
            if (mat == null || entry.ShadowCasterPassIndex < 0)
                return false;

            if (!mr.TryGetComponent(out MeshFilter mf) || mf.sharedMesh == null)
                return false;

            Mesh candidateMesh = mf.sharedMesh;
            if (entry.SubmeshIndex < 0 || entry.SubmeshIndex >= candidateMesh.subMeshCount
                || candidateMesh.GetIndexCount(entry.SubmeshIndex) == 0u)
            {
                return false;
            }

            // Transparent materials (e.g. SheerFabric IGN dithered shadow, Glass) and alpha-clipped
            // materials remain on the Phase 2 DrawRenderer path so their custom ShadowCaster runs verbatim.
            if (mat.renderQueue > (int)RenderQueue.GeometryLast)
                return false;
            if (!string.Equals(mat.GetTag("RenderType", false), "Opaque", StringComparison.Ordinal))
                return false;
            if (mat.IsKeywordEnabled("_ALPHATEST_ON") || mat.IsKeywordEnabled("_SURFACE_TYPE_TRANSPARENT"))
                return false;

            int resolvedCull = 2;
            if (mr.shadowCastingMode == ShadowCastingMode.TwoSided)
            {
                resolvedCull = 0;
            }
            else if (mat.HasProperty(DoubleSidedEnablePropertyId) && mat.GetFloat(DoubleSidedEnablePropertyId) > 0.5f)
            {
                resolvedCull = 0;
            }
            else if (mat.HasProperty(CullPropertyId))
            {
                int propCull = Mathf.RoundToInt(mat.GetFloat(CullPropertyId));
                resolvedCull = propCull == 0 ? 0 : (propCull == 1 ? 1 : 2);
            }

            // Flip Front/Back winding if the object transform has negative determinant (mirrored scale).
            if (resolvedCull != 0)
            {
                Matrix4x4 l2w = mr.localToWorldMatrix;
                if (Matrix3x3Determinant(in l2w) < 0.0f)
                    resolvedCull = resolvedCull == 2 ? 1 : 2;
            }

            mesh = candidateMesh;
            cullMode = resolvedCull;
            return true;
        }

        private void RebuildLayerEntryArrays()
        {
            m_StaticEntryCount = 0;
            m_DynamicEntryCount = 0;
            m_StaticFallbackEntryCount = 0;
            m_DynamicFallbackEntryCount = 0;
            m_StaticIndirectLayer.Clear();
            m_DynamicIndirectLayer.Clear();

            for (int i = 0; i < m_CasterCount; i++)
            {
                ref readonly TrackedCaster c = ref m_Casters[i];
                if (c.EntryCount <= 0)
                    continue;

                if (c.IsStaticLayer)
                {
                    int needed = m_StaticEntryCount + c.EntryCount;
                    if (m_StaticEntries.Length < needed)
                        Array.Resize(ref m_StaticEntries, Mathf.NextPowerOfTwo(needed));
                    Array.Copy(m_AllEntries, c.EntryStart, m_StaticEntries, m_StaticEntryCount, c.EntryCount);
                    m_StaticEntryCount = needed;

                    for (int e = 0; e < c.EntryCount; e++)
                    {
                        ref readonly var entry = ref m_AllEntries[c.EntryStart + e];
                        if (TryClassifyRigidOpaqueIndirect(in entry, c.IsRigidConservative, out Mesh mesh, out int cullMode))
                        {
                            m_StaticIndirectLayer.AddInstance(entry.Renderer, mesh, entry.SubmeshIndex, cullMode, entry.Layer);
                        }
                        else if (TryClassifyCustomMaterialIndirect(
                                     in entry, out Mesh customMesh, out int customCull,
                                     out Material customMat, out int customPass))
                        {
                            m_StaticIndirectLayer.AddInstance(
                                entry.Renderer, customMesh, entry.SubmeshIndex, customCull,
                                entry.Layer, customMat, customPass, entry.WpoPadding);
                        }
                        else
                        {
                            if (m_StaticFallbackEntryCount >= m_StaticFallbackEntries.Length)
                                Array.Resize(ref m_StaticFallbackEntries, Mathf.NextPowerOfTwo(m_StaticFallbackEntryCount + 1));
                            m_StaticFallbackEntries[m_StaticFallbackEntryCount++] = entry;
                        }
                    }
                }
                else
                {
                    int needed = m_DynamicEntryCount + c.EntryCount;
                    if (m_DynamicEntries.Length < needed)
                        Array.Resize(ref m_DynamicEntries, Mathf.NextPowerOfTwo(needed));
                    Array.Copy(m_AllEntries, c.EntryStart, m_DynamicEntries, m_DynamicEntryCount, c.EntryCount);
                    m_DynamicEntryCount = needed;

                    for (int e = 0; e < c.EntryCount; e++)
                    {
                        ref readonly var entry = ref m_AllEntries[c.EntryStart + e];
                        if (TryClassifyRigidOpaqueIndirect(in entry, c.IsRigidConservative, out Mesh mesh, out int cullMode))
                        {
                            m_DynamicIndirectLayer.AddInstance(entry.Renderer, mesh, entry.SubmeshIndex, cullMode, entry.Layer);
                        }
                        else if (TryClassifyCustomMaterialIndirect(
                                     in entry, out Mesh customMesh, out int customCull,
                                     out Material customMat, out int customPass))
                        {
                            m_DynamicIndirectLayer.AddInstance(
                                entry.Renderer, customMesh, entry.SubmeshIndex, customCull,
                                entry.Layer, customMat, customPass, entry.WpoPadding);
                        }
                        else
                        {
                            if (m_DynamicFallbackEntryCount >= m_DynamicFallbackEntries.Length)
                                Array.Resize(ref m_DynamicFallbackEntries, Mathf.NextPowerOfTwo(m_DynamicFallbackEntryCount + 1));
                            m_DynamicFallbackEntries[m_DynamicFallbackEntryCount++] = entry;
                        }
                    }
                }
            }

            // Append bounded heightmap Terrains into StaticIndirectLayer (1 DrawMeshInstancedIndirect batch per Terrain).
            if (m_TerrainCount > 0)
            {
                Mesh chunkMesh = EnsureTerrainChunkUnitMesh();
                for (int t = 0; t < m_TerrainCount; t++)
                {
                    Terrain terrain = m_Terrains[t].Terrain;
                    if (terrain != null && terrain.enabled && terrain.terrainData != null)
                        m_StaticIndirectLayer.AddTerrainChunks(terrain, chunkMesh, TerrainChunkQuads);
                }
            }

            m_StaticIndirectLayer.MarkChanged();
            m_DynamicIndirectLayer.MarkChanged();
        }

        private void EmitInvalidation(Bounds bounds, bool invalidateStatic, bool invalidateDynamic)
        {
            if (bounds.extents.sqrMagnitude <= 1e-10f)
                return;

            var item = new VividStaticShadowInvalidationBounds
            {
                BoundsMin = new float4(bounds.min, 0.0f),
                BoundsMax = new float4(bounds.max, 0.0f),
            };
            if (invalidateStatic)
                m_StaticInvalidationBounds.Add(item);
            if (invalidateDynamic)
                m_DynamicInvalidationBounds.Add(item);

            uint flags = (invalidateStatic ? LocalInvalidationStaticBit : 0u)
                | (invalidateDynamic ? LocalInvalidationDynamicBit : 0u);
            if (flags != 0u)
            {
                item.BoundsMin.w = math.asfloat(flags);
                m_LocalInvalidationBounds.Add(item);
            }
        }

        public void Dispose()
        {
            if (m_TrackingRegistered)
            {
                ObjectDispatcherService.UnregisterTransformTracker(m_MeshTransformTracker);
                ObjectDispatcherService.UnregisterTransformTracker(m_SkinnedTransformTracker);
                m_MeshTransformTracker = null;
                m_SkinnedTransformTracker = null;
                m_TrackingRegistered = false;
            }
            if (m_StaticInvalidationBounds.IsCreated) m_StaticInvalidationBounds.Dispose();
            if (m_DynamicInvalidationBounds.IsCreated) m_DynamicInvalidationBounds.Dispose();
            if (m_LocalInvalidationBounds.IsCreated) m_LocalInvalidationBounds.Dispose();
            m_StaticIndirectLayer.Dispose();
            m_DynamicIndirectLayer.Dispose();
            if (m_TerrainChunkUnitMesh != null)
            {
                CoreUtils.Destroy(m_TerrainChunkUnitMesh);
                m_TerrainChunkUnitMesh = null;
            }
            m_EntityToSlot.Clear();
            m_TerrainEntityToSlot.Clear();
            m_PendingMovedIds.Clear();
            m_PendingRemovedExternalIds.Clear();
            if (m_TerrainCount > 0)
                Array.Clear(m_Terrains, 0, m_TerrainCount);
            m_TerrainCount = 0;
            m_LastSyncedPrimitiveScene = null;
            m_LastSyncedPrimitiveSceneToken = 0u;
            m_CasterCount = 0;
            m_AllEntryCount = 0;
            m_StaticEntryCount = 0;
            m_DynamicEntryCount = 0;
            m_StaticFallbackEntryCount = 0;
            m_DynamicFallbackEntryCount = 0;
            m_CameraStateCount = 0;
            m_LastSyncedValidationRevision = uint.MaxValue;
        }
    }
}
