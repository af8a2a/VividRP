using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.PrimitiveScene;
using VividRP.Runtime.SceneECS;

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
        private NativeList<EntityId> m_InstanceUnityIds;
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
            if (!m_InstanceUnityIds.IsCreated)
                m_InstanceUnityIds = new NativeList<EntityId>(64, Allocator.Persistent);
        }

        internal void Clear()
        {
            EnsureCreated();
            m_Instances.Clear();
            m_BatchMeshInfos.Clear();
            m_InstanceUnityIds.Clear();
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
            int batchIndex = GetOrCreateBatch(mesh, subMeshIndex, cullMode, customMaterial, customPassIndex, clampedWpo);

            int instIdx = m_Instances.Length;
            EnsureInstanceBackingCapacity(instIdx + 1);
            m_InstanceRenderers[instIdx] = renderer;
            m_InstanceWpoPadding[instIdx] = clampedWpo;
            m_InstanceUnityIds.Add(renderer != null ? renderer.GetEntityId() : EntityId.None);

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

        /// <summary>
        /// Zero-managed-read ECS overload consuming SceneWorld value-type transform and bounds directly.
        /// </summary>
        internal void AddInstanceFromEcs(
            EntityId unityId,
            Renderer renderer,
            in SceneWorldTransform worldTransform,
            in SceneLocalBounds localBounds,
            in SceneWorldBounds worldBounds,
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
            int batchIndex = GetOrCreateBatch(mesh, subMeshIndex, cullMode, customMaterial, customPassIndex, clampedWpo);

            int instIdx = m_Instances.Length;
            EnsureInstanceBackingCapacity(instIdx + 1);
            m_InstanceRenderers[instIdx] = renderer;
            m_InstanceWpoPadding[instIdx] = clampedWpo;
            m_InstanceUnityIds.Add(unityId);

            float3 wbCenter = (worldBounds.Min + worldBounds.Max) * 0.5f;
            float3 wbExtents = math.max((worldBounds.Max - worldBounds.Min) * 0.5f, float3.zero);
            uint layerMaskBit = (uint)layer < 32u ? (1u << layer) : 0u;
            m_Instances.Add(new VSMUnityRigidInstanceData
            {
                ObjectToWorld = ToMatrix4x4(in worldTransform.LocalToWorld),
                LocalBoundsCenterAndLayer = new Vector4(
                    localBounds.Center.x,
                    localBounds.Center.y,
                    localBounds.Center.z,
                    math.asfloat(layerMaskBit)),
                LocalBoundsExtentAndBatch = new Vector4(
                    localBounds.Extents.x,
                    localBounds.Extents.y,
                    localBounds.Extents.z,
                    math.asfloat((uint)batchIndex)),
                WorldSphere = new Vector4(
                    wbCenter.x,
                    wbCenter.y,
                    wbCenter.z,
                    math.length(wbExtents)),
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
                    EnsureInstanceBackingCapacity(instIdx + 1);
                    m_InstanceRenderers[instIdx] = null;
                    m_InstanceWpoPadding[instIdx] = 0.0f;
                    m_InstanceUnityIds.Add(EntityId.None);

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

        // O(1) per-entity in-place transform refresh reading unmanaged SceneWorld components directly
        // without scanning untouched stationary WPO foliage instances in the same dynamic indirect layer.
        internal void UpdateInstanceRangeFromEcs(
            int startIndex,
            int count,
            in SceneWorldTransform wt,
            in SceneWorldBounds wb)
        {
            if (!m_Instances.IsCreated || startIndex < 0 || count <= 0)
                return;

            int end = math.min(startIndex + count, m_Instances.Length);
            Matrix4x4 o2w = ToMatrix4x4(in wt.LocalToWorld);
            float3 center = (wb.Min + wb.Max) * 0.5f;
            float3 extents = math.max((wb.Max - wb.Min) * 0.5f, float3.zero);
            var worldSphere = new Vector4(center.x, center.y, center.z, math.length(extents));
            for (int i = startIndex; i < end; i++)
            {
                VSMUnityRigidInstanceData data = m_Instances[i];
                data.ObjectToWorld = o2w;
                data.WorldSphere = worldSphere;
                m_Instances[i] = data;
            }
        }

        // Zero-GC in-place transform refresh reading unmanaged SceneWorld components directly
        // (zero managed Renderer.localToWorldMatrix / Renderer.bounds calls).
        internal void RefreshTransformsInPlace(SceneWorld world = null)
        {
            if (!m_Instances.IsCreated || m_Instances.Length == 0)
                return;

            for (int i = 0; i < m_Instances.Length; i++)
            {
                if (world != null && m_InstanceUnityIds.IsCreated)
                {
                    EntityId unityId = m_InstanceUnityIds[i];
                    if (!unityId.Equals(EntityId.None)
                        && world.TryGetEntityByUnityId(unityId, out SceneEntity entity)
                        && world.TryGetComponent(entity, out SceneWorldTransform wt)
                        && world.TryGetComponent(entity, out SceneWorldBounds wb))
                    {
                        VSMUnityRigidInstanceData data = m_Instances[i];
                        data.ObjectToWorld = ToMatrix4x4(in wt.LocalToWorld);
                        float3 center = (wb.Min + wb.Max) * 0.5f;
                        float3 extents = math.max((wb.Max - wb.Min) * 0.5f, float3.zero);
                        data.WorldSphere = new Vector4(center.x, center.y, center.z, math.length(extents));
                        m_Instances[i] = data;
                        continue;
                    }
                }

                Renderer r = m_InstanceRenderers[i];
                if (r == null)
                    continue;
                VSMUnityRigidInstanceData legacyData = m_Instances[i];
                legacyData.ObjectToWorld = r.localToWorldMatrix;
                Bounds worldBounds = r.bounds;
                float wpoPad = i < m_InstanceWpoPadding.Length ? m_InstanceWpoPadding[i] : 0.0f;
                legacyData.WorldSphere = new Vector4(
                    worldBounds.center.x,
                    worldBounds.center.y,
                    worldBounds.center.z,
                    worldBounds.extents.magnitude + wpoPad);
                m_Instances[i] = legacyData;
            }
            m_Revision++;
        }

        private int GetOrCreateBatch(
            Mesh mesh,
            int subMeshIndex,
            int cullMode,
            Material customMaterial,
            int customPassIndex,
            float clampedWpo)
        {
            ulong meshId = EntityId.ToULong(mesh.GetEntityId());
            ulong materialId = customMaterial != null ? EntityId.ToULong(customMaterial.GetEntityId()) : 0ul;
            int resolvedPass = customMaterial != null ? customPassIndex : 0;
            var key = new BatchKey(meshId, subMeshIndex, cullMode, materialId, resolvedPass, 0ul);
            if (m_BatchLookup.TryGetValue(key, out int batchIndex))
                return batchIndex;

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
            return batchIndex;
        }

        private void EnsureInstanceBackingCapacity(int required)
        {
            if (m_InstanceRenderers.Length < required)
            {
                int newLen = Mathf.NextPowerOfTwo(required);
                Array.Resize(ref m_InstanceRenderers, newLen);
                Array.Resize(ref m_InstanceWpoPadding, newLen);
            }
        }

        private static Matrix4x4 ToMatrix4x4(in float4x4 m)
        {
            Matrix4x4 result = default;
            result.m00 = m.c0.x; result.m01 = m.c1.x; result.m02 = m.c2.x; result.m03 = m.c3.x;
            result.m10 = m.c0.y; result.m11 = m.c1.y; result.m12 = m.c2.y; result.m13 = m.c3.y;
            result.m20 = m.c0.z; result.m21 = m.c1.z; result.m22 = m.c2.z; result.m23 = m.c3.z;
            result.m30 = m.c0.w; result.m31 = m.c1.w; result.m32 = m.c2.w; result.m33 = m.c3.w;
            return result;
        }

        public void Dispose()
        {
            if (m_Instances.IsCreated) m_Instances.Dispose();
            if (m_BatchMeshInfos.IsCreated) m_BatchMeshInfos.Dispose();
            if (m_InstanceUnityIds.IsCreated) m_InstanceUnityIds.Dispose();
            if (m_BatchCount > 0)
                Array.Clear(m_Batches, 0, m_BatchCount);
            Array.Clear(m_InstanceRenderers, 0, m_InstanceRenderers.Length);
            m_BatchCount = 0;
            m_BatchLookup.Clear();
        }
    }

    // Phase 2C: Zero-GC SceneECS consumer for traditional Unity shadow casters
    // (MeshRenderer / SkinnedMeshRenderer / Terrain). Consumes SceneFrameChangeJournal and
    // SceneWorld unmanaged components (driven by VividUnityCasterEcsModule + Burst Transform Fast Path),
    // eliminating per-frame static caster managed polling while maintaining Static/Dynamic layers,
    // exact per-object invalidation bounds, and GPU indirect 4x4 page-window batches.
    internal sealed class VirtualShadowMapUnityCasterScene : IDisposable
    {
        internal const uint LocalInvalidationStaticBit = 1u << 0;
        internal const uint LocalInvalidationDynamicBit = 1u << 1;
        internal const int StationarySettleFrames = 2;
        internal const int ColdStaticWarmupFrames = 2;

        private static readonly ProfilerMarker s_BeginFrameMarker =
            new("VividRP.VSM.UnityCasterScene.BeginFrameUpdate");
        private static readonly ProfilerMarker s_IncrementalSyncMarker =
            new("VividRP.VSM.UnityCasterScene.IncrementalJournalSync");
        private static readonly ProfilerMarker s_FullReconcileMarker =
            new("VividRP.VSM.UnityCasterScene.FullReconcile");
        private static readonly ProfilerMarker s_RebuildEntriesMarker =
            new("VividRP.VSM.UnityCasterScene.RebuildLayerEntries");

        private struct TrackedCaster
        {
            public EntityId UnityEntityId;
            public ulong EntityIdKey;
            public Renderer Renderer;
            public Bounds PreviousBounds;
            public Bounds CurrentBounds;
            public float WpoPadding;
            public int Layer;
            public bool IsRigidConservative;
            public bool IsDeformable;
            public bool IsStaticLayer;
            public bool HasPropertyBlock;
            public bool SeenInSync;
            public bool InvalidatedThisFrame;
            public int EntryStart;
            public int EntryCount;
            public int DynamicIndirectStart;
            public int DynamicIndirectCount;
            public int PersistentDeformableSlot;
        }

        private struct TrackedTerrain
        {
            public EntityId UnityEntityId;
            public ulong EntityIdKey;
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

        private TrackedCaster[] m_Casters = new TrackedCaster[64];
        private int m_CasterCount;
        private readonly Dictionary<ulong, int> m_EntityToSlot = new(64);

        private TrackedTerrain[] m_Terrains = new TrackedTerrain[4];
        private int m_TerrainCount;
        private readonly Dictionary<ulong, int> m_TerrainEntityToSlot = new(4);
        private Mesh m_TerrainChunkUnitMesh;
        private const int TerrainChunkQuads = 16;

        // Tracks removed entity IDs pending removal from VividPrimitiveScene.ExternalShadowInvalidationTable.
        private readonly List<ulong> m_PendingRemovedExternalIds = new(16);
        private VividPrimitiveScene m_LastSyncedPrimitiveScene;
        private uint m_LastSyncedPrimitiveSceneToken;
        private bool m_HasDirtyExternalSources;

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
        private NativeList<VividStaticShadowInvalidationBounds> m_DeltaDynamicInvalidationBounds;
        private NativeList<VividStaticShadowInvalidationBounds> m_DeltaLocalInvalidationBounds;
        private NativeList<VividStaticShadowInvalidationBounds> m_PersistentDeformableDynamicBounds;
        private NativeList<VividStaticShadowInvalidationBounds> m_PersistentDeformableLocalBounds;
        private NativeList<VividStaticShadowInvalidationBounds> m_CombinedDynamicInvalidationBounds;
        private NativeList<VividStaticShadowInvalidationBounds> m_CombinedLocalInvalidationBounds;

        private CameraSteadyState[] m_CameraStates = new CameraSteadyState[4];
        private int m_CameraStateCount;

        private int m_SyncedWorldId;
        private uint m_LastConsumedDomainEpoch;
        private uint m_LastConsumedDomainRevision;
        private uint m_LastSyncedValidationRevision = uint.MaxValue;
        private uint m_StaticSceneRevision = 1u;
        private uint m_PersistentDeformableBoundsRevision = 1u;
        private bool m_EntryListsDirty = true;
        private bool m_DynamicTransformsDirty;
        private bool m_PersistentDeformableBoundsDirty = true;
        private bool m_CombinedDynamicInvalidationDirty;
        private bool m_CombinedLocalInvalidationDirty;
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
        internal NativeArray<VividStaticShadowInvalidationBounds> DynamicInvalidationBounds
        {
            get
            {
                int deltaLen = m_DeltaDynamicInvalidationBounds.IsCreated ? m_DeltaDynamicInvalidationBounds.Length : 0;
                int persistLen = m_PersistentDeformableDynamicBounds.IsCreated ? m_PersistentDeformableDynamicBounds.Length : 0;
                if (deltaLen == 0)
                    return persistLen > 0 ? m_PersistentDeformableDynamicBounds.AsArray() : default;
                if (persistLen == 0)
                    return m_DeltaDynamicInvalidationBounds.AsArray();

                if (m_CombinedDynamicInvalidationDirty)
                {
                    if (!m_CombinedDynamicInvalidationBounds.IsCreated)
                        m_CombinedDynamicInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(deltaLen + persistLen, Allocator.Persistent);
                    m_CombinedDynamicInvalidationBounds.Clear();
                    m_CombinedDynamicInvalidationBounds.AddRange(m_PersistentDeformableDynamicBounds.AsArray());
                    m_CombinedDynamicInvalidationBounds.AddRange(m_DeltaDynamicInvalidationBounds.AsArray());
                    m_CombinedDynamicInvalidationDirty = false;
                }

                return m_CombinedDynamicInvalidationBounds.AsArray();
            }
        }
        internal NativeArray<VividStaticShadowInvalidationBounds> LocalInvalidationBounds
        {
            get
            {
                int deltaLen = m_DeltaLocalInvalidationBounds.IsCreated ? m_DeltaLocalInvalidationBounds.Length : 0;
                int persistLen = m_PersistentDeformableLocalBounds.IsCreated ? m_PersistentDeformableLocalBounds.Length : 0;
                if (deltaLen == 0)
                    return persistLen > 0 ? m_PersistentDeformableLocalBounds.AsArray() : default;
                if (persistLen == 0)
                    return m_DeltaLocalInvalidationBounds.AsArray();

                if (m_CombinedLocalInvalidationDirty)
                {
                    if (!m_CombinedLocalInvalidationBounds.IsCreated)
                        m_CombinedLocalInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(deltaLen + persistLen, Allocator.Persistent);
                    m_CombinedLocalInvalidationBounds.Clear();
                    m_CombinedLocalInvalidationBounds.AddRange(m_PersistentDeformableLocalBounds.AsArray());
                    m_CombinedLocalInvalidationBounds.AddRange(m_DeltaLocalInvalidationBounds.AsArray());
                    m_CombinedLocalInvalidationDirty = false;
                }

                return m_CombinedLocalInvalidationBounds.AsArray();
            }
        }
        internal int StaticInvalidationCount => m_StaticInvalidationBounds.IsCreated ? m_StaticInvalidationBounds.Length : 0;
        internal int DynamicInvalidationCount =>
            (m_DeltaDynamicInvalidationBounds.IsCreated ? m_DeltaDynamicInvalidationBounds.Length : 0)
            + (m_PersistentDeformableDynamicBounds.IsCreated ? m_PersistentDeformableDynamicBounds.Length : 0);
        internal int LocalInvalidationCount =>
            (m_DeltaLocalInvalidationBounds.IsCreated ? m_DeltaLocalInvalidationBounds.Length : 0)
            + (m_PersistentDeformableLocalBounds.IsCreated ? m_PersistentDeformableLocalBounds.Length : 0);
        internal int DeltaLocalInvalidationCount =>
            m_DeltaLocalInvalidationBounds.IsCreated ? m_DeltaLocalInvalidationBounds.Length : 0;
        internal NativeArray<VividStaticShadowInvalidationBounds> DeltaLocalInvalidationBounds =>
            m_DeltaLocalInvalidationBounds.IsCreated ? m_DeltaLocalInvalidationBounds.AsArray() : default;
        internal bool DeltaLocalHasStaticInvalidations =>
            m_StaticInvalidationBounds.IsCreated && m_StaticInvalidationBounds.Length > 0;
        internal int PersistentDeformableLocalCount =>
            m_PersistentDeformableLocalBounds.IsCreated ? m_PersistentDeformableLocalBounds.Length : 0;
        internal NativeArray<VividStaticShadowInvalidationBounds> PersistentDeformableLocalBounds =>
            m_PersistentDeformableLocalBounds.IsCreated ? m_PersistentDeformableLocalBounds.AsArray() : default;
        internal uint PersistentDeformableBoundsRevision => m_PersistentDeformableBoundsRevision;

        internal void EnsureTracking()
        {
            VividUnityCasterEcsModule.EnsureRegistered();
        }

        private void EnsureInvalidationLists()
        {
            if (!m_StaticInvalidationBounds.IsCreated)
                m_StaticInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(16, Allocator.Persistent);
            if (!m_DeltaDynamicInvalidationBounds.IsCreated)
                m_DeltaDynamicInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(32, Allocator.Persistent);
            if (!m_DeltaLocalInvalidationBounds.IsCreated)
                m_DeltaLocalInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(32, Allocator.Persistent);
            if (!m_PersistentDeformableDynamicBounds.IsCreated)
                m_PersistentDeformableDynamicBounds = new NativeList<VividStaticShadowInvalidationBounds>(32, Allocator.Persistent);
            if (!m_PersistentDeformableLocalBounds.IsCreated)
                m_PersistentDeformableLocalBounds = new NativeList<VividStaticShadowInvalidationBounds>(32, Allocator.Persistent);
            if (!m_CombinedDynamicInvalidationBounds.IsCreated)
                m_CombinedDynamicInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(32, Allocator.Persistent);
            if (!m_CombinedLocalInvalidationBounds.IsCreated)
                m_CombinedLocalInvalidationBounds = new NativeList<VividStaticShadowInvalidationBounds>(32, Allocator.Persistent);
        }

        internal void NotifyTransformMovedForTests(ulong rendererEntityId)
        {
            if (rendererEntityId == 0ul)
                return;

            VividUnityCasterEcsModule module = VividUnityCasterEcsModule.EnsureRegistered();
            module.NotifyTransformMovedForTests(EntityId.FromULong(rendererEntityId));
        }

        // Advances scene state by one render step consuming SceneWorld + SceneFrameChangeJournal
        // (O(1) early-out in steady state, 0 managed static caster polling, 0 B GC).
        internal void BeginFrameUpdate()
        {
            using (s_BeginFrameMarker.Auto())
            {
                EnsureInvalidationLists();
                m_StaticInvalidationBounds.Clear();
                m_DeltaDynamicInvalidationBounds.Clear();
                m_DeltaLocalInvalidationBounds.Clear();
                m_CombinedDynamicInvalidationDirty = true;
                m_CombinedLocalInvalidationDirty = true;

                VividUnityCasterEcsModule module = VividUnityCasterEcsModule.EnsureFrameStepSynced();
                SceneWorld world = module.BoundWorld;
                if (world == null)
                    return;

                SceneFrameChangeJournal journal = world.ChangeJournal;
                uint compatRevision = module.ValidationRevision;
                bool worldChanged = world.WorldId != m_SyncedWorldId;
                bool compatChanged = compatRevision != m_LastSyncedValidationRevision;

                SceneDomainSyncDecision decision = worldChanged
                    ? SceneDomainSyncDecision.FullReconcile
                    : journal.EvaluateDomainSync(
                        SceneDomainMask.UnityCaster,
                        m_LastConsumedDomainEpoch,
                        m_LastConsumedDomainRevision);

                // Steady-state O(1) fast path: zero UnityCaster changes in SceneWorld and zero
                // compatibility / deformable-cache changes -> 0 loops, 0 managed reads, 0 B GC!
                // Persistent deformable WPO/Skinned bounds remain directly readable with zero copies.
                if (decision == SceneDomainSyncDecision.UpToDate
                    && !compatChanged
                    && !m_EntryListsDirty
                    && !m_DynamicTransformsDirty
                    && !m_PersistentDeformableBoundsDirty)
                {
                    return;
                }

                if (decision == SceneDomainSyncDecision.FullReconcile)
                {
                    FullReconcileFromSceneEcs(world, module);
                }
                else
                {
                    IncrementalSyncFromSceneEcs(world, module, journal, compatChanged);
                }

                m_SyncedWorldId = world.WorldId;
                m_LastConsumedDomainEpoch = journal.GetDomainEpoch(SceneDomainMask.UnityCaster);
                m_LastConsumedDomainRevision = journal.GetDomainRevision(SceneDomainMask.UnityCaster);
                m_LastSyncedValidationRevision = compatRevision;

                if (m_PersistentDeformableBoundsDirty)
                {
                    RebuildPersistentDeformableBounds();
                    m_PersistentDeformableBoundsDirty = false;
                }

                if (m_EntryListsDirty)
                {
                    RebuildLayerEntryArrays(world);
                    m_EntryListsDirty = false;
                    m_DynamicTransformsDirty = false;
                }
                else if (m_DynamicTransformsDirty)
                {
                    m_DynamicIndirectLayer.MarkChanged();
                    m_DynamicTransformsDirty = false;
                }

                if (m_StaticInvalidationBounds.Length > 0)
                    m_StaticSceneRevision++;
            }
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

        private void CopyAllEntriesFromModule(VividUnityCasterEcsModule module)
        {
            int srcCount = module.CompatibleLocalCasterCount;
            var srcEntries = module.CompatibleLocalCasters;
            m_HasTerrainCasters = module.HasActiveTerrainCasters;
            if (m_AllEntries.Length < srcCount)
                Array.Resize(ref m_AllEntries, Mathf.NextPowerOfTwo(Mathf.Max(srcCount, 64)));
            m_AllEntryCount = srcCount;
            if (srcCount > 0)
                Array.Copy(srcEntries, m_AllEntries, srcCount);
        }

        private void FullReconcileFromSceneEcs(SceneWorld world, VividUnityCasterEcsModule module)
        {
            using (s_FullReconcileMarker.Auto())
            {
                for (int i = 0; i < m_CasterCount; i++)
                    m_Casters[i].SeenInSync = false;
                for (int i = 0; i < m_TerrainCount; i++)
                    m_Terrains[i].SeenInSync = false;

                CopyAllEntriesFromModule(module);
                m_HasTrulyUnboundedCasters = module.HasUnboundedTerrainCasters;

                ReconcileRendererArchetype(world, module, module.StaticArchetype);
                ReconcileRendererArchetype(world, module, module.DynamicArchetype);
                ReconcileRendererArchetype(world, module, module.WpoDeformableArchetype);
                ReconcileRendererArchetype(world, module, module.SkinnedDeformableArchetype);

                // Compact removed casters and emit invalidation for their last known footprints.
                int writeIdx = 0;
                for (int readIdx = 0; readIdx < m_CasterCount; readIdx++)
                {
                    ref TrackedCaster c = ref m_Casters[readIdx];
                    if (!c.SeenInSync)
                    {
                        EmitInvalidation(c.PreviousBounds, invalidateStatic: c.IsStaticLayer, invalidateDynamic: true);
                        m_EntityToSlot.Remove(c.EntityIdKey);
                        m_PendingRemovedExternalIds.Add(c.EntityIdKey);
                        continue;
                    }
                    if (writeIdx != readIdx)
                    {
                        m_Casters[writeIdx] = c;
                        m_EntityToSlot[c.EntityIdKey] = writeIdx;
                    }
                    writeIdx++;
                }
                if (writeIdx < m_CasterCount)
                    Array.Clear(m_Casters, writeIdx, m_CasterCount - writeIdx);
                m_CasterCount = writeIdx;

                ReconcileTerrainArchetype(world, module, module.TerrainArchetype);

                int terrainWrite = 0;
                for (int readIdx = 0; readIdx < m_TerrainCount; readIdx++)
                {
                    ref TrackedTerrain tt = ref m_Terrains[readIdx];
                    if (!tt.SeenInSync)
                    {
                        EmitInvalidation(tt.PreviousBounds, invalidateStatic: true, invalidateDynamic: true);
                        m_TerrainEntityToSlot.Remove(tt.EntityIdKey);
                        m_PendingRemovedExternalIds.Add(tt.EntityIdKey);
                        continue;
                    }
                    if (terrainWrite != readIdx)
                    {
                        m_Terrains[terrainWrite] = tt;
                        m_TerrainEntityToSlot[tt.EntityIdKey] = terrainWrite;
                    }
                    terrainWrite++;
                }
                if (terrainWrite < m_TerrainCount)
                    Array.Clear(m_Terrains, terrainWrite, m_TerrainCount - terrainWrite);
                m_TerrainCount = terrainWrite;

                m_EntryListsDirty = true;
                m_PersistentDeformableBoundsDirty = true;
                m_HasDirtyExternalSources = true;
            }
        }

        private void ReconcileRendererArchetype(
            SceneWorld world,
            VividUnityCasterEcsModule module,
            SceneArchetype archetype)
        {
            if (!archetype.IsValid || archetype.WorldId != world.WorldId)
                return;

            SceneArchetypeStorage storage = world.GetStorage(archetype);
            if (storage.Chunks.Count == 0)
                return;

            int metaTypeIndex = SceneComponentType.Of<SceneObjectMeta>().TypeIndex;
            int headerTypeIndex = SceneComponentType.Of<SceneUnityCasterHeader>().TypeIndex;
            int wbTypeIndex = SceneComponentType.Of<SceneWorldBounds>().TypeIndex;
            int prevWbTypeIndex = SceneComponentType.Of<ScenePreviousWorldBounds>().TypeIndex;

            for (int c = 0; c < storage.Chunks.Count; c++)
            {
                SceneChunkStorage chunk = storage.Chunks[c];
                int count = chunk.Count;
                for (int row = 0; row < count; row++)
                {
                    SceneObjectMeta meta = chunk.Get<SceneObjectMeta>(row, metaTypeIndex);
                    SceneUnityCasterHeader header = chunk.Get<SceneUnityCasterHeader>(row, headerTypeIndex);
                    SceneWorldBounds wb = chunk.Get<SceneWorldBounds>(row, wbTypeIndex);
                    ScenePreviousWorldBounds prevWb = chunk.Get<ScenePreviousWorldBounds>(row, prevWbTypeIndex);

                    EntityId unityId = meta.UnityEntityId;
                    ulong idKey = EntityId.ToULong(unityId);
                    if (idKey == 0ul)
                        continue;

                    if (header.IsUnbounded)
                        m_HasTrulyUnboundedCasters = true;

                    module.TryGetManagedRenderer(unityId, out Renderer renderer);
                    Bounds newBounds = SceneUnityCasterBoundsUtility.ToUnityBounds(in wb);
                    Bounds prevBounds = SceneUnityCasterBoundsUtility.ToUnityBounds(in prevWb);

                    if (m_EntityToSlot.TryGetValue(idKey, out int existingSlot))
                    {
                        ref TrackedCaster existing = ref m_Casters[existingSlot];
                        bool wasStatic = existing.IsStaticLayer;
                        bool nowStatic = header.IsStaticLayer;

                        existing.UnityEntityId = unityId;
                        existing.Renderer = renderer;
                        existing.SeenInSync = true;
                        existing.WpoPadding = header.WpoPadding;
                        existing.Layer = header.Layer;
                        existing.IsRigidConservative = header.IsRigidConservative;
                        existing.IsDeformable = header.IsDeformable;
                        existing.IsStaticLayer = nowStatic;
                        existing.HasPropertyBlock = header.HasPropertyBlock;
                        existing.EntryStart = header.EntryStart;
                        existing.EntryCount = header.EntryCount;
                        existing.InvalidatedThisFrame = true;

                        bool invalidateStatic = wasStatic || nowStatic;
                        if (header.IsDeformable)
                        {
                            // New deformable bounds are populated in m_PersistentDeformable*Bounds;
                            // emit previous bounds only if static slice must be cleared or bounds moved.
                            bool boundsChanged = !newBounds.Equals(existing.PreviousBounds);
                            if (invalidateStatic || boundsChanged)
                                EmitInvalidation(existing.PreviousBounds, invalidateStatic, invalidateDynamic: boundsChanged);
                        }
                        else
                        {
                            EmitInvalidation(existing.PreviousBounds, invalidateStatic, invalidateDynamic: true);
                            if (!newBounds.Equals(existing.PreviousBounds))
                                EmitInvalidation(newBounds, invalidateStatic, invalidateDynamic: true);
                        }
                        existing.PreviousBounds = newBounds;
                        existing.CurrentBounds = newBounds;
                    }
                    else
                    {
                        if (m_CasterCount >= m_Casters.Length)
                            Array.Resize(ref m_Casters, Mathf.NextPowerOfTwo(m_CasterCount + 1));

                        int slot = m_CasterCount++;
                        m_Casters[slot] = new TrackedCaster
                        {
                            UnityEntityId = unityId,
                            EntityIdKey = idKey,
                            Renderer = renderer,
                            PreviousBounds = newBounds,
                            CurrentBounds = newBounds,
                            WpoPadding = header.WpoPadding,
                            Layer = header.Layer,
                            IsRigidConservative = header.IsRigidConservative,
                            IsDeformable = header.IsDeformable,
                            IsStaticLayer = header.IsStaticLayer,
                            HasPropertyBlock = header.HasPropertyBlock,
                            SeenInSync = true,
                            InvalidatedThisFrame = true,
                            EntryStart = header.EntryStart,
                            EntryCount = header.EntryCount,
                            DynamicIndirectStart = -1,
                            DynamicIndirectCount = 0,
                            PersistentDeformableSlot = -1,
                        };
                        m_EntityToSlot[idKey] = slot;

                        if (header.IsDeformable)
                        {
                            if (!prevBounds.Equals(newBounds))
                                EmitInvalidation(prevBounds, invalidateStatic: false, invalidateDynamic: true);
                        }
                        else
                        {
                            bool invalidateStatic = header.IsStaticLayer;
                            EmitInvalidation(newBounds, invalidateStatic, invalidateDynamic: true);
                            if (!prevBounds.Equals(newBounds))
                                EmitInvalidation(prevBounds, invalidateStatic, invalidateDynamic: true);
                        }
                    }
                }
            }
        }

        private void ReconcileTerrainArchetype(
            SceneWorld world,
            VividUnityCasterEcsModule module,
            SceneArchetype archetype)
        {
            if (!archetype.IsValid || archetype.WorldId != world.WorldId)
                return;

            SceneArchetypeStorage storage = world.GetStorage(archetype);
            if (storage.Chunks.Count == 0)
                return;

            int metaTypeIndex = SceneComponentType.Of<SceneObjectMeta>().TypeIndex;
            int headerTypeIndex = SceneComponentType.Of<SceneUnityCasterTerrainHeader>().TypeIndex;
            int wbTypeIndex = SceneComponentType.Of<SceneWorldBounds>().TypeIndex;

            for (int c = 0; c < storage.Chunks.Count; c++)
            {
                SceneChunkStorage chunk = storage.Chunks[c];
                int count = chunk.Count;
                for (int row = 0; row < count; row++)
                {
                    SceneObjectMeta meta = chunk.Get<SceneObjectMeta>(row, metaTypeIndex);
                    SceneUnityCasterTerrainHeader header = chunk.Get<SceneUnityCasterTerrainHeader>(row, headerTypeIndex);
                    SceneWorldBounds wb = chunk.Get<SceneWorldBounds>(row, wbTypeIndex);

                    EntityId unityId = meta.UnityEntityId;
                    ulong idKey = EntityId.ToULong(unityId);
                    if (idKey == 0ul)
                        continue;

                    module.TryGetManagedTerrain(unityId, out Terrain terrain);
                    Bounds tBounds = SceneUnityCasterBoundsUtility.ToUnityBounds(in wb);

                    if (m_TerrainEntityToSlot.TryGetValue(idKey, out int existingSlot))
                    {
                        ref TrackedTerrain existing = ref m_Terrains[existingSlot];
                        existing.UnityEntityId = unityId;
                        existing.Terrain = terrain;
                        existing.Layer = header.Layer;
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
                            UnityEntityId = unityId,
                            EntityIdKey = idKey,
                            Terrain = terrain,
                            PreviousBounds = tBounds,
                            CurrentBounds = tBounds,
                            Layer = header.Layer,
                            SeenInSync = true,
                            InvalidatedThisFrame = true,
                        };
                        m_TerrainEntityToSlot[idKey] = slot;
                        EmitInvalidation(tBounds, invalidateStatic: true, invalidateDynamic: true);
                    }
                }
            }
        }

        private void IncrementalSyncFromSceneEcs(
            SceneWorld world,
            VividUnityCasterEcsModule module,
            SceneFrameChangeJournal journal,
            bool compatChanged)
        {
            using (s_IncrementalSyncMarker.Auto())
            {
                if (compatChanged)
                {
                    CopyAllEntriesFromModule(module);
                    m_EntryListsDirty = true;
                }

                NativeArray<SceneEntityChange> changes = journal.Changes;
                if (changes.IsCreated)
                {
                    for (int i = 0; i < changes.Length; i++)
                    {
                        SceneEntityChange change = changes[i];
                        if ((change.DomainMask & SceneDomainMask.UnityCaster) == 0)
                            continue;

                        EntityId unityId = change.UnityEntityId;
                        ulong idKey = EntityId.ToULong(unityId);
                        if (idKey == 0ul)
                            continue;

                        // Handle destroyed or removed entities first (or if entity is no longer alive).
                        SceneEntity liveEntity = SceneEntity.Invalid;
                        bool isLiveInWorld = !unityId.Equals(EntityId.None)
                            && world.TryGetEntityByUnityId(unityId, out liveEntity)
                            && world.Exists(liveEntity);

                        if ((change.Flags & SceneEntityChangeFlags.Destroyed) != 0 && !isLiveInWorld)
                        {
                            RemoveCasterOrTerrainByKey(idKey);
                            continue;
                        }

                        if (!isLiveInWorld)
                        {
                            RemoveCasterOrTerrainByKey(idKey);
                            continue;
                        }

                        if (world.TryGetComponent(liveEntity, out SceneUnityCasterTerrainHeader terrainHeader))
                        {
                            ApplyTerrainJournalChange(world, module, liveEntity, unityId, idKey, in terrainHeader);
                            continue;
                        }

                        if (world.TryGetComponent(liveEntity, out SceneUnityCasterHeader casterHeader))
                        {
                            ApplyRendererJournalChange(world, module, liveEntity, unityId, idKey, in casterHeader, change.Flags);
                        }
                    }
                }

                if (compatChanged)
                {
                    // Refresh shifted EntryStart / EntryCount offsets from unmanaged SceneUnityCasterHeader
                    // without emitting spurious invalidations for untouched static casters.
                    m_HasTrulyUnboundedCasters = module.HasUnboundedTerrainCasters;
                    for (int i = 0; i < m_CasterCount; i++)
                    {
                        ref TrackedCaster c = ref m_Casters[i];
                        if (world.TryGetEntityByUnityId(c.UnityEntityId, out SceneEntity entity)
                            && world.TryGetComponent(entity, out SceneUnityCasterHeader header))
                        {
                            c.EntryStart = header.EntryStart;
                            c.EntryCount = header.EntryCount;
                            if (header.IsUnbounded)
                                m_HasTrulyUnboundedCasters = true;
                        }
                    }
                }
            }
        }

        private void ApplyRendererJournalChange(
            SceneWorld world,
            VividUnityCasterEcsModule module,
            SceneEntity entity,
            EntityId unityId,
            ulong idKey,
            in SceneUnityCasterHeader header,
            SceneEntityChangeFlags flags)
        {
            SceneWorldBounds wb = world.GetComponent<SceneWorldBounds>(entity);
            ScenePreviousWorldBounds prevWb = world.GetComponent<ScenePreviousWorldBounds>(entity);
            Bounds newBounds = SceneUnityCasterBoundsUtility.ToUnityBounds(in wb);
            Bounds prevBounds = SceneUnityCasterBoundsUtility.ToUnityBounds(in prevWb);

            if (!m_EntityToSlot.TryGetValue(idKey, out int slot))
            {
                if (m_CasterCount >= m_Casters.Length)
                    Array.Resize(ref m_Casters, Mathf.NextPowerOfTwo(m_CasterCount + 1));

                module.TryGetManagedRenderer(unityId, out Renderer renderer);
                slot = m_CasterCount++;
                m_Casters[slot] = new TrackedCaster
                {
                    UnityEntityId = unityId,
                    EntityIdKey = idKey,
                    Renderer = renderer,
                    PreviousBounds = newBounds,
                    CurrentBounds = newBounds,
                    WpoPadding = header.WpoPadding,
                    Layer = header.Layer,
                    IsRigidConservative = header.IsRigidConservative,
                    IsDeformable = header.IsDeformable,
                    IsStaticLayer = header.IsStaticLayer,
                    HasPropertyBlock = header.HasPropertyBlock,
                    SeenInSync = true,
                    InvalidatedThisFrame = true,
                    EntryStart = header.EntryStart,
                    EntryCount = header.EntryCount,
                    DynamicIndirectStart = -1,
                    DynamicIndirectCount = 0,
                    PersistentDeformableSlot = -1,
                };
                m_EntityToSlot[idKey] = slot;
                if (header.IsUnbounded)
                    m_HasTrulyUnboundedCasters = true;

                if (header.IsDeformable)
                    m_PersistentDeformableBoundsDirty = true;
                else
                    EmitInvalidation(newBounds, invalidateStatic: header.IsStaticLayer, invalidateDynamic: true);
                m_EntryListsDirty = true;
                m_HasDirtyExternalSources = true;
                return;
            }

            ref TrackedCaster caster = ref m_Casters[slot];
            bool wasStatic = caster.IsStaticLayer;
            bool nowStatic = header.IsStaticLayer;
            bool wasDeformable = caster.IsDeformable;
            bool nowDeformable = header.IsDeformable;
            bool boundsChanged = !newBounds.Equals(caster.CurrentBounds);
            bool resourcesChanged = (flags & (SceneEntityChangeFlags.ResourcesChanged | SceneEntityChangeFlags.PropertyChanged | SceneEntityChangeFlags.Added)) != 0;
            bool transformChanged = (flags & SceneEntityChangeFlags.TransformChanged) != 0;

            if (resourcesChanged && module.TryGetManagedRenderer(unityId, out Renderer updatedRenderer))
                caster.Renderer = updatedRenderer;

            caster.WpoPadding = header.WpoPadding;
            caster.Layer = header.Layer;
            caster.IsRigidConservative = header.IsRigidConservative;
            caster.IsDeformable = nowDeformable;
            caster.IsStaticLayer = nowStatic;
            caster.HasPropertyBlock = header.HasPropertyBlock;
            caster.EntryStart = header.EntryStart;
            caster.EntryCount = header.EntryCount;
            if (header.IsUnbounded)
                m_HasTrulyUnboundedCasters = true;

            if (wasDeformable != nowDeformable)
            {
                m_PersistentDeformableBoundsDirty = true;
            }
            else if (nowDeformable && boundsChanged)
            {
                UpdatePersistentDeformableSlotInPlace(ref caster, in newBounds);
            }

            if (wasStatic && !nowStatic)
            {
                // Transition Static -> Dynamic: erase old static footprint and invalidate new dynamic footprint.
                m_EntryListsDirty = true;
                EmitInvalidation(prevBounds, invalidateStatic: true, invalidateDynamic: true);
                if (!nowDeformable && !newBounds.Equals(prevBounds))
                    EmitInvalidation(newBounds, invalidateStatic: false, invalidateDynamic: true);
                caster.InvalidatedThisFrame = true;
                m_HasDirtyExternalSources = true;
            }
            else if (!wasStatic && nowStatic)
            {
                // Transition Dynamic -> Static: bake into Static Slice 1 and erase from Dynamic Slice 0.
                m_EntryListsDirty = true;
                EmitInvalidation(prevBounds, invalidateStatic: true, invalidateDynamic: true);
                if (!newBounds.Equals(prevBounds))
                    EmitInvalidation(newBounds, invalidateStatic: true, invalidateDynamic: true);
                caster.InvalidatedThisFrame = true;
                m_HasDirtyExternalSources = true;
            }
            else if (resourcesChanged)
            {
                m_EntryListsDirty = true;
                if (nowDeformable)
                {
                    if (!newBounds.Equals(prevBounds))
                        EmitInvalidation(prevBounds, invalidateStatic: false, invalidateDynamic: true);
                }
                else
                {
                    EmitInvalidation(prevBounds, invalidateStatic: nowStatic, invalidateDynamic: true);
                    if (!newBounds.Equals(prevBounds))
                        EmitInvalidation(newBounds, invalidateStatic: nowStatic, invalidateDynamic: true);
                }
                caster.InvalidatedThisFrame = true;
                m_HasDirtyExternalSources = true;
            }
            else
            {
                // Staying Dynamic or Deformable: zero Static invalidations!
                if (transformChanged && !m_EntryListsDirty && caster.DynamicIndirectCount > 0)
                {
                    SceneWorldTransform ecsWt = world.GetComponent<SceneWorldTransform>(entity);
                    m_DynamicIndirectLayer.UpdateInstanceRangeFromEcs(
                        caster.DynamicIndirectStart,
                        caster.DynamicIndirectCount,
                        in ecsWt,
                        in wb);
                    m_DynamicTransformsDirty = true;
                }

                if (nowDeformable)
                {
                    if (!newBounds.Equals(prevBounds))
                        EmitInvalidation(prevBounds, invalidateStatic: false, invalidateDynamic: true);
                    if (boundsChanged || transformChanged)
                    {
                        caster.InvalidatedThisFrame = true;
                        m_HasDirtyExternalSources = true;
                    }
                }
                else
                {
                    EmitInvalidation(prevBounds, invalidateStatic: false, invalidateDynamic: true);
                    if (!newBounds.Equals(prevBounds))
                    {
                        EmitInvalidation(newBounds, invalidateStatic: false, invalidateDynamic: true);
                        caster.InvalidatedThisFrame = true;
                        m_HasDirtyExternalSources = true;
                    }
                    else if (transformChanged)
                    {
                        caster.InvalidatedThisFrame = true;
                        m_HasDirtyExternalSources = true;
                    }
                }
            }

            caster.PreviousBounds = newBounds;
            caster.CurrentBounds = newBounds;
        }

        private void ApplyTerrainJournalChange(
            SceneWorld world,
            VividUnityCasterEcsModule module,
            SceneEntity entity,
            EntityId unityId,
            ulong idKey,
            in SceneUnityCasterTerrainHeader header)
        {
            SceneWorldBounds wb = world.GetComponent<SceneWorldBounds>(entity);
            ScenePreviousWorldBounds prevWb = world.GetComponent<ScenePreviousWorldBounds>(entity);
            Bounds tBounds = SceneUnityCasterBoundsUtility.ToUnityBounds(in wb);
            Bounds prevBounds = SceneUnityCasterBoundsUtility.ToUnityBounds(in prevWb);
            module.TryGetManagedTerrain(unityId, out Terrain terrain);

            if (m_TerrainEntityToSlot.TryGetValue(idKey, out int slot))
            {
                ref TrackedTerrain existing = ref m_Terrains[slot];
                existing.Terrain = terrain;
                existing.Layer = header.Layer;
                existing.InvalidatedThisFrame = true;
                EmitInvalidation(prevBounds, invalidateStatic: true, invalidateDynamic: true);
                if (!tBounds.Equals(prevBounds))
                    EmitInvalidation(tBounds, invalidateStatic: true, invalidateDynamic: true);
                existing.PreviousBounds = tBounds;
                existing.CurrentBounds = tBounds;
            }
            else
            {
                if (m_TerrainCount >= m_Terrains.Length)
                    Array.Resize(ref m_Terrains, Mathf.NextPowerOfTwo(m_TerrainCount + 1));

                slot = m_TerrainCount++;
                m_Terrains[slot] = new TrackedTerrain
                {
                    UnityEntityId = unityId,
                    EntityIdKey = idKey,
                    Terrain = terrain,
                    PreviousBounds = tBounds,
                    CurrentBounds = tBounds,
                    Layer = header.Layer,
                    SeenInSync = true,
                    InvalidatedThisFrame = true,
                };
                m_TerrainEntityToSlot[idKey] = slot;
                EmitInvalidation(tBounds, invalidateStatic: true, invalidateDynamic: true);
            }

            m_EntryListsDirty = true;
            m_HasDirtyExternalSources = true;
        }

        private void RemoveCasterOrTerrainByKey(ulong idKey)
        {
            if (m_EntityToSlot.TryGetValue(idKey, out int slot))
            {
                ref TrackedCaster removed = ref m_Casters[slot];
                if (removed.IsDeformable)
                    m_PersistentDeformableBoundsDirty = true;
                EmitInvalidation(removed.PreviousBounds, invalidateStatic: removed.IsStaticLayer, invalidateDynamic: true);
                m_EntityToSlot.Remove(idKey);
                m_PendingRemovedExternalIds.Add(idKey);

                int last = --m_CasterCount;
                if (slot != last)
                {
                    m_Casters[slot] = m_Casters[last];
                    m_EntityToSlot[m_Casters[slot].EntityIdKey] = slot;
                }
                m_Casters[last] = default;
                m_EntryListsDirty = true;
                return;
            }

            if (m_TerrainEntityToSlot.TryGetValue(idKey, out int tSlot))
            {
                ref TrackedTerrain removedTerrain = ref m_Terrains[tSlot];
                EmitInvalidation(removedTerrain.PreviousBounds, invalidateStatic: true, invalidateDynamic: true);
                m_TerrainEntityToSlot.Remove(idKey);
                m_PendingRemovedExternalIds.Add(idKey);

                int last = --m_TerrainCount;
                if (tSlot != last)
                {
                    m_Terrains[tSlot] = m_Terrains[last];
                    m_TerrainEntityToSlot[m_Terrains[tSlot].EntityIdKey] = tSlot;
                }
                m_Terrains[last] = default;
                m_EntryListsDirty = true;
            }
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
            if (!fullResync && !m_HasDirtyExternalSources && m_PendingRemovedExternalIds.Count == 0)
                return;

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

            if (fullResync || m_HasDirtyExternalSources)
            {
                for (int i = 0; i < m_CasterCount; i++)
                {
                    ref TrackedCaster c = ref m_Casters[i];
                    if (!fullResync && !c.InvalidatedThisFrame)
                        continue;
                    c.InvalidatedThisFrame = false;

                    uint layerMask = (uint)c.Layer < 32u ? (1u << c.Layer) : 0u;
                    bool unbounded = !c.IsRigidConservative && !c.IsDeformable;
                    primitiveScene.UpsertExternalShadowInvalidationSource(
                        c.EntityIdKey,
                        in c.CurrentBounds,
                        layerMask,
                        isStatic: c.IsStaticLayer,
                        isDeformable: c.IsDeformable,
                        isUnbounded: unbounded,
                        active: true);
                }

                for (int i = 0; i < m_TerrainCount; i++)
                {
                    ref TrackedTerrain t = ref m_Terrains[i];
                    if (!fullResync && !t.InvalidatedThisFrame)
                        continue;
                    t.InvalidatedThisFrame = false;

                    uint layerMask = (uint)t.Layer < 32u ? (1u << t.Layer) : 0u;
                    primitiveScene.UpsertExternalShadowInvalidationSource(
                        t.EntityIdKey,
                        in t.CurrentBounds,
                        layerMask,
                        isStatic: true,
                        isDeformable: false,
                        isUnbounded: false,
                        active: true);
                }

                m_HasDirtyExternalSources = false;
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
            if (entry.Renderer is not MeshRenderer mr)
            {
                mesh = null;
                cullMode = 2;
                customMaterial = null;
                customPassIndex = -1;
                return false;
            }

            Matrix4x4 l2w = mr.localToWorldMatrix;
            return TryClassifyCustomMaterialIndirectInternal(
                in entry,
                mr,
                hasPropertyBlock: mr.HasPropertyBlock(),
                isNegativeDeterminant: Matrix3x3Determinant(in l2w) < 0.0f,
                out mesh,
                out cullMode,
                out customMaterial,
                out customPassIndex);
        }

        private static bool TryClassifyCustomMaterialIndirectInternal(
            in VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry entry,
            MeshRenderer mr,
            bool hasPropertyBlock,
            bool isNegativeDeterminant,
            out Mesh mesh,
            out int cullMode,
            out Material customMaterial,
            out int customPassIndex)
        {
            mesh = null;
            cullMode = 2;
            customMaterial = null;
            customPassIndex = -1;

            if (entry.PageCasterPassIndex < 0 || mr == null)
                return false;

            Material mat = entry.Material;
            if (mat == null)
                return false;

            // Renderers with MaterialPropertyBlock overrides stay on the DrawRenderer fallback path.
            if (hasPropertyBlock)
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

            if (!entry.MaterialDoubleSided && isNegativeDeterminant)
                return false;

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

        private static float Matrix3x3Determinant(in float4x4 m)
        {
            return m.c0.x * (m.c1.y * m.c2.z - m.c2.y * m.c1.z)
                - m.c1.x * (m.c0.y * m.c2.z - m.c2.y * m.c0.z)
                + m.c2.x * (m.c0.y * m.c1.z - m.c1.y * m.c0.z);
        }

        internal static bool TryClassifyRigidOpaqueIndirect(
            in VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry entry,
            bool isRigidConservative,
            out Mesh mesh,
            out int cullMode)
        {
            if (!isRigidConservative || entry.Renderer is not MeshRenderer mr)
            {
                mesh = null;
                cullMode = 2;
                return false;
            }

            Matrix4x4 l2w = mr.localToWorldMatrix;
            return TryClassifyRigidOpaqueIndirectInternal(
                in entry,
                mr,
                isRigidConservative,
                isNegativeDeterminant: Matrix3x3Determinant(in l2w) < 0.0f,
                out mesh,
                out cullMode);
        }

        private static bool TryClassifyRigidOpaqueIndirectInternal(
            in VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry entry,
            MeshRenderer mr,
            bool isRigidConservative,
            bool isNegativeDeterminant,
            out Mesh mesh,
            out int cullMode)
        {
            mesh = null;
            cullMode = 2; // Cull Back

            if (!isRigidConservative || mr == null)
                return false;

            Material mat = entry.Material;
            if (mat == null || entry.ShadowCasterPassIndex < 0)
                return false;

            Mesh candidateMesh = entry.SharedMesh;
            if (candidateMesh == null && (!mr.TryGetComponent(out MeshFilter mf) || (candidateMesh = mf.sharedMesh) == null))
                return false;

            if (entry.SubmeshIndex < 0 || entry.SubmeshIndex >= candidateMesh.subMeshCount
                || candidateMesh.GetIndexCount(entry.SubmeshIndex) == 0u)
            {
                return false;
            }

            // Transparent materials (e.g. SheerFabric IGN dithered shadow, Glass) and alpha-clipped
            // materials remain on the Phase 2 DrawRenderer path so their custom ShadowCaster runs verbatim.
            if (mat.renderQueue > (int)RenderQueue.GeometryLast)
                return false;
            if (!VirtualShadowMapUnityCasterCompatibility.IsMaterialRenderTypeOpaque(mat))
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
            if (resolvedCull != 0 && isNegativeDeterminant)
                resolvedCull = resolvedCull == 2 ? 1 : 2;

            mesh = candidateMesh;
            cullMode = resolvedCull;
            return true;
        }

        private void RebuildLayerEntryArrays(SceneWorld world)
        {
            using (s_RebuildEntriesMarker.Auto())
            {
                m_StaticEntryCount = 0;
                m_DynamicEntryCount = 0;
                m_StaticFallbackEntryCount = 0;
                m_DynamicFallbackEntryCount = 0;
                m_StaticIndirectLayer.Clear();
                m_DynamicIndirectLayer.Clear();

                for (int i = 0; i < m_CasterCount; i++)
                {
                    ref TrackedCaster c = ref m_Casters[i];
                    c.DynamicIndirectStart = -1;
                    c.DynamicIndirectCount = 0;
                    if (c.EntryCount <= 0 || c.EntryStart < 0 || c.EntryStart + c.EntryCount > m_AllEntryCount)
                        continue;

                    SceneWorldTransform ecsWt = default;
                    SceneLocalBounds ecsLb = default;
                    SceneWorldBounds ecsWb = default;
                    bool hasEcsComponents = world != null
                        && world.TryGetEntityByUnityId(c.UnityEntityId, out SceneEntity entity)
                        && world.TryGetComponent(entity, out ecsWt)
                        && world.TryGetComponent(entity, out ecsLb)
                        && world.TryGetComponent(entity, out ecsWb);

                    bool isNegativeDet = hasEcsComponents
                        ? Matrix3x3Determinant(in ecsWt.LocalToWorld) < 0.0f
                        : (c.Renderer != null && Matrix3x3Determinant(c.Renderer.localToWorldMatrix) < 0.0f);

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
                            var mr = entry.Renderer as MeshRenderer;
                            if (TryClassifyRigidOpaqueIndirectInternal(in entry, mr, c.IsRigidConservative, isNegativeDet, out Mesh mesh, out int cullMode))
                            {
                                if (hasEcsComponents)
                                    m_StaticIndirectLayer.AddInstanceFromEcs(c.UnityEntityId, entry.Renderer, in ecsWt, in ecsLb, in ecsWb, mesh, entry.SubmeshIndex, cullMode, entry.Layer);
                                else
                                    m_StaticIndirectLayer.AddInstance(entry.Renderer, mesh, entry.SubmeshIndex, cullMode, entry.Layer);
                            }
                            else if (TryClassifyCustomMaterialIndirectInternal(
                                         in entry, mr, c.HasPropertyBlock, isNegativeDet,
                                         out Mesh customMesh, out int customCull,
                                         out Material customMat, out int customPass))
                            {
                                if (hasEcsComponents)
                                    m_StaticIndirectLayer.AddInstanceFromEcs(c.UnityEntityId, entry.Renderer, in ecsWt, in ecsLb, in ecsWb, customMesh, entry.SubmeshIndex, customCull, entry.Layer, customMat, customPass, entry.WpoPadding);
                                else
                                    m_StaticIndirectLayer.AddInstance(entry.Renderer, customMesh, entry.SubmeshIndex, customCull, entry.Layer, customMat, customPass, entry.WpoPadding);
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

                        int dynIndirectStart = m_DynamicIndirectLayer.InstanceCount;
                        for (int e = 0; e < c.EntryCount; e++)
                        {
                            ref readonly var entry = ref m_AllEntries[c.EntryStart + e];
                            var mr = entry.Renderer as MeshRenderer;
                            if (TryClassifyRigidOpaqueIndirectInternal(in entry, mr, c.IsRigidConservative, isNegativeDet, out Mesh mesh, out int cullMode))
                            {
                                if (hasEcsComponents)
                                    m_DynamicIndirectLayer.AddInstanceFromEcs(c.UnityEntityId, entry.Renderer, in ecsWt, in ecsLb, in ecsWb, mesh, entry.SubmeshIndex, cullMode, entry.Layer);
                                else
                                    m_DynamicIndirectLayer.AddInstance(entry.Renderer, mesh, entry.SubmeshIndex, cullMode, entry.Layer);
                            }
                            else if (TryClassifyCustomMaterialIndirectInternal(
                                         in entry, mr, c.HasPropertyBlock, isNegativeDet,
                                         out Mesh customMesh, out int customCull,
                                         out Material customMat, out int customPass))
                            {
                                if (hasEcsComponents)
                                    m_DynamicIndirectLayer.AddInstanceFromEcs(c.UnityEntityId, entry.Renderer, in ecsWt, in ecsLb, in ecsWb, customMesh, entry.SubmeshIndex, customCull, entry.Layer, customMat, customPass, entry.WpoPadding);
                                else
                                    m_DynamicIndirectLayer.AddInstance(entry.Renderer, customMesh, entry.SubmeshIndex, customCull, entry.Layer, customMat, customPass, entry.WpoPadding);
                            }
                            else
                            {
                                if (m_DynamicFallbackEntryCount >= m_DynamicFallbackEntries.Length)
                                    Array.Resize(ref m_DynamicFallbackEntries, Mathf.NextPowerOfTwo(m_DynamicFallbackEntryCount + 1));
                                m_DynamicFallbackEntries[m_DynamicFallbackEntryCount++] = entry;
                            }
                        }

                        int dynIndirectCount = m_DynamicIndirectLayer.InstanceCount - dynIndirectStart;
                        if (dynIndirectCount > 0)
                        {
                            c.DynamicIndirectStart = dynIndirectStart;
                            c.DynamicIndirectCount = dynIndirectCount;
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
        }

        private void RebuildPersistentDeformableBounds()
        {
            m_PersistentDeformableDynamicBounds.Clear();
            m_PersistentDeformableLocalBounds.Clear();
            float dynamicFlagBits = math.asfloat(LocalInvalidationDynamicBit);
            for (int i = 0; i < m_CasterCount; i++)
            {
                ref TrackedCaster c = ref m_Casters[i];
                if (!c.IsDeformable)
                {
                    c.PersistentDeformableSlot = -1;
                    continue;
                }

                Bounds b = c.CurrentBounds;
                if (b.extents.sqrMagnitude <= 1e-10f)
                {
                    c.PersistentDeformableSlot = -1;
                    continue;
                }

                int slot = m_PersistentDeformableDynamicBounds.Length;
                c.PersistentDeformableSlot = slot;
                var item = new VividStaticShadowInvalidationBounds
                {
                    BoundsMin = new float4(b.min, 0.0f),
                    BoundsMax = new float4(b.max, 0.0f),
                };
                m_PersistentDeformableDynamicBounds.Add(item);

                item.BoundsMin.w = dynamicFlagBits;
                m_PersistentDeformableLocalBounds.Add(item);
            }
            m_CombinedDynamicInvalidationDirty = true;
            m_CombinedLocalInvalidationDirty = true;
            BumpPersistentDeformableBoundsRevision();
        }

        private void UpdatePersistentDeformableSlotInPlace(ref TrackedCaster caster, in Bounds newBounds)
        {
            int slot = caster.PersistentDeformableSlot;
            if (m_PersistentDeformableBoundsDirty
                || slot < 0
                || !m_PersistentDeformableDynamicBounds.IsCreated
                || slot >= m_PersistentDeformableDynamicBounds.Length
                || newBounds.extents.sqrMagnitude <= 1e-10f)
            {
                m_PersistentDeformableBoundsDirty = true;
                return;
            }

            var item = new VividStaticShadowInvalidationBounds
            {
                BoundsMin = new float4(newBounds.min, 0.0f),
                BoundsMax = new float4(newBounds.max, 0.0f),
            };
            m_PersistentDeformableDynamicBounds[slot] = item;

            item.BoundsMin.w = math.asfloat(LocalInvalidationDynamicBit);
            m_PersistentDeformableLocalBounds[slot] = item;
            m_CombinedDynamicInvalidationDirty = true;
            m_CombinedLocalInvalidationDirty = true;
            BumpPersistentDeformableBoundsRevision();
        }

        private void BumpPersistentDeformableBoundsRevision()
        {
            unchecked
            {
                m_PersistentDeformableBoundsRevision++;
                if (m_PersistentDeformableBoundsRevision == 0u)
                    m_PersistentDeformableBoundsRevision = 1u;
            }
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
            {
                m_DeltaDynamicInvalidationBounds.Add(item);
                m_CombinedDynamicInvalidationDirty = true;
            }

            uint flags = (invalidateStatic ? LocalInvalidationStaticBit : 0u)
                | (invalidateDynamic ? LocalInvalidationDynamicBit : 0u);
            if (flags != 0u)
            {
                item.BoundsMin.w = math.asfloat(flags);
                m_DeltaLocalInvalidationBounds.Add(item);
                m_CombinedLocalInvalidationDirty = true;
            }
        }

        public void Dispose()
        {
            if (m_StaticInvalidationBounds.IsCreated) m_StaticInvalidationBounds.Dispose();
            if (m_DeltaDynamicInvalidationBounds.IsCreated) m_DeltaDynamicInvalidationBounds.Dispose();
            if (m_DeltaLocalInvalidationBounds.IsCreated) m_DeltaLocalInvalidationBounds.Dispose();
            if (m_PersistentDeformableDynamicBounds.IsCreated) m_PersistentDeformableDynamicBounds.Dispose();
            if (m_PersistentDeformableLocalBounds.IsCreated) m_PersistentDeformableLocalBounds.Dispose();
            if (m_CombinedDynamicInvalidationBounds.IsCreated) m_CombinedDynamicInvalidationBounds.Dispose();
            if (m_CombinedLocalInvalidationBounds.IsCreated) m_CombinedLocalInvalidationBounds.Dispose();
            m_StaticIndirectLayer.Dispose();
            m_DynamicIndirectLayer.Dispose();
            if (m_TerrainChunkUnitMesh != null)
            {
                CoreUtils.Destroy(m_TerrainChunkUnitMesh);
                m_TerrainChunkUnitMesh = null;
            }
            m_EntityToSlot.Clear();
            m_TerrainEntityToSlot.Clear();
            m_PendingRemovedExternalIds.Clear();
            if (m_CasterCount > 0)
                Array.Clear(m_Casters, 0, m_CasterCount);
            if (m_TerrainCount > 0)
                Array.Clear(m_Terrains, 0, m_TerrainCount);
            m_TerrainCount = 0;
            m_LastSyncedPrimitiveScene = null;
            m_LastSyncedPrimitiveSceneToken = 0u;
            m_HasDirtyExternalSources = false;
            m_PersistentDeformableBoundsDirty = true;
            m_PersistentDeformableBoundsRevision = 1u;
            m_CombinedDynamicInvalidationDirty = false;
            m_CombinedLocalInvalidationDirty = false;
            m_CasterCount = 0;
            m_AllEntryCount = 0;
            m_StaticEntryCount = 0;
            m_DynamicEntryCount = 0;
            m_StaticFallbackEntryCount = 0;
            m_DynamicFallbackEntryCount = 0;
            m_CameraStateCount = 0;
            m_SyncedWorldId = 0;
            m_LastConsumedDomainEpoch = 0u;
            m_LastConsumedDomainRevision = 0u;
            m_LastSyncedValidationRevision = uint.MaxValue;
        }
    }
}
