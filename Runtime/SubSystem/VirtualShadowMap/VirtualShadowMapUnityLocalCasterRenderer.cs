using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.VirtualShadowMap
{
    // Phase 1 & 2: Zero-GC CPU frustum-culled, per-tile AABB-binned Unity MeshRenderer/SkinnedMeshRenderer
    // rasterizer with empty-tile skipping, coarse sub-texel culling, and per-tile GPU Instancing
    // (CommandBuffer.DrawMeshInstanced) for instancing-enabled fallback materials (e.g. FoliageSlab).
    // Supports Static (Slice 1) / Dynamic (Slice 0) layer separation for both Local VSMs and Directional Clipmaps.
    internal sealed class VirtualShadowMapUnityLocalCasterRenderer
    {
        internal const float SubTexelCullThreshold = 1.0f;
        private const float TileGuardTexels = 1.0f;
        private const int MaxInstancesPerDraw = 1023;

        private static readonly int PageTableId = Shader.PropertyToID("_VSMPrototypePageTable");
        private static readonly int PageMetadataId = Shader.PropertyToID("_VSMPrototypePageMetadata");
        private static readonly int PageSizeId = Shader.PropertyToID("_VSMPrototypePageSize");
        private static readonly int CasterLayerId = Shader.PropertyToID("_VSMPrototypeCasterLayer");
        private static readonly int UnityRasterEnabledId = Shader.PropertyToID("_VSMUnityRasterEnabled");
        private static readonly int RasterViewProjectionId = Shader.PropertyToID("_VSMRasterViewProjection");
        private static readonly int RasterOriginId = Shader.PropertyToID("_VSMRasterOrigin");
        private static readonly int UnityPageTableBaseId = Shader.PropertyToID("_VSMUnityPageTableBase");
        private static readonly int UnityPagesPerAxisId = Shader.PropertyToID("_VSMUnityPagesPerAxis");
        private static readonly int UnityVirtualResolutionId = Shader.PropertyToID("_VSMUnityVirtualResolution");
        private static readonly int ProjectionIndexId = Shader.PropertyToID("_VSMProjectionIndex");
        private static readonly int ShadowBiasId = Shader.PropertyToID("_ShadowBias");
        private static readonly int UncachedPageRectBoundsId = Shader.PropertyToID("_VSMUncachedPageRectBounds");
        private static readonly int UncachedPageRectBoundsEnabledId = Shader.PropertyToID("_VSMUncachedPageRectBoundsEnabled");
        private static readonly GlobalKeyword CasterKeyword = GlobalKeyword.Create(
            VirtualShadowMapUnityCasterCompatibility.CasterKeywordName);
        private static readonly ProfilingSampler LocalUnityRasterSampler = new("VSM.LocalUnityRaster");
        private static readonly ProfilingSampler DirUnityRasterSampler = new("VSM.DirectionalUnityRaster");

        private readonly struct InstancedBatchKey : IEquatable<InstancedBatchKey>
        {
            public readonly ulong MeshId;
            public readonly ulong MaterialId;
            public readonly int SubmeshIndex;
            public readonly int ShadowCasterPassIndex;

            public InstancedBatchKey(ulong meshId, ulong materialId, int submeshIndex, int shadowCasterPassIndex)
            {
                MeshId = meshId;
                MaterialId = materialId;
                SubmeshIndex = submeshIndex;
                ShadowCasterPassIndex = shadowCasterPassIndex;
            }

            public bool Equals(InstancedBatchKey other)
                => MeshId == other.MeshId
                && MaterialId == other.MaterialId
                && SubmeshIndex == other.SubmeshIndex
                && ShadowCasterPassIndex == other.ShadowCasterPassIndex;

            public override bool Equals(object obj) => obj is InstancedBatchKey other && Equals(other);

            public override int GetHashCode()
                => HashCode.Combine(MeshId, MaterialId, SubmeshIndex, ShadowCasterPassIndex);
        }

        private struct InstancedBatchDesc
        {
            public Mesh Mesh;
            public Material Material;
            public int SubmeshIndex;
            public int ShadowCasterPassIndex;
            public int TileHeadPreparedIdx;
            public int TileInstanceCount;
        }

        private struct PreparedCaster
        {
            public int EntryIndex;
            public int BatchGroupId;
            public Vector3 BoundsCenter;
            public Vector3 BoundsExtents;
            public Matrix4x4 LocalToWorld;
        }

        private struct LocalVisibleCaster
        {
            public int PreparedIdx;
            public float MinX;
            public float MaxX;
            public float MinY;
            public float MaxY;
            public bool SpansFullMap;
        }

        private readonly Vector4[] m_FrustumPlanes = new Vector4[6];
        private int[] m_VisibleIndices = new int[64];

        // Reusable zero-GC scratch storage for per-layer preparation, tile binning, and GPU instancing.
        private PreparedCaster[] m_PreparedCasters = new PreparedCaster[64];
        private VividFurShellRenderer.PreparedCommandDraw[] m_PreparedFurCasters = new VividFurShellRenderer.PreparedCommandDraw[8];
        private int m_PreparedFurCasterCount;
        private int[] m_PerTileNextInGroup = new int[64];
        private LocalVisibleCaster[] m_LocalVisible = new LocalVisibleCaster[64];
        private InstancedBatchDesc[] m_BatchGroups = new InstancedBatchDesc[16];
        private readonly Dictionary<InstancedBatchKey, int> m_BatchKeyToGroup = new(16);
        private int[] m_TouchedGroups = new int[16];
        private readonly Matrix4x4[] m_InstanceMatrices = new Matrix4x4[MaxInstancesPerDraw];

        private int[] m_TileHead = new int[64];
        private int[] m_TileCounts = new int[64];
        private int[] m_TileNodePreparedIdx = new int[256];
        private int[] m_TileNodeNext = new int[256];

        internal int LastStaticDrawCalls { get; private set; }
        internal int LastDynamicDrawCalls { get; private set; }
        internal int LastInstancedDrawCalls { get; private set; }
        internal int LastInstancedInstances { get; private set; }
        internal int LastFallbackRendererDrawCalls { get; private set; }
        internal int LastRenderedTileCount { get; private set; }
        internal int LastSkippedEmptyTileCount { get; private set; }
        internal int LastSubTexelCulledCount { get; private set; }

        // Extracts 6 inward-facing Reverse-Z GPU clip-space planes (DX12/Vulkan: x,y in [-w,w], z in [0,w]).
        internal static void ExtractReverseZFrustumPlanes(in Matrix4x4 worldToClip, Vector4[] planes)
        {
            Vector4 r0 = worldToClip.GetRow(0);
            Vector4 r1 = worldToClip.GetRow(1);
            Vector4 r2 = worldToClip.GetRow(2);
            Vector4 r3 = worldToClip.GetRow(3);

            planes[0] = r3 + r0; // Left:   x + w >= 0
            planes[1] = r3 - r0; // Right:  w - x >= 0
            planes[2] = r3 + r1; // Bottom: y + w >= 0
            planes[3] = r3 - r1; // Top:    w - y >= 0
            planes[4] = r2;      // Far:    z >= 0 (Reverse-Z)
            planes[5] = r3 - r2; // Near:   w - z >= 0 (Reverse-Z)
        }

        // Conservative sphere vs SelectionSphere + Rect front-hemisphere + 6-plane Reverse-Z frustum test.
        internal static bool IntersectsLocalProjection(
            in VirtualShadowMapProjection proj,
            Vector4[] planes,
            Bounds bounds)
        {
            Vector3 center = bounds.center;
            float radius = bounds.extents.magnitude;

            Vector3 lightPos = new Vector3(proj.SelectionSphere.x, proj.SelectionSphere.y, proj.SelectionSphere.z);
            float range = proj.SelectionSphere.w;
            if (range <= 0.0f)
                return false;

            Vector3 toCenter = center - lightPos;
            float maxDist = range + radius;
            if (toCenter.sqrMagnitude > maxDist * maxDist)
                return false;

            VividVSMLightType lightType = (VividVSMLightType)proj.Meta.x;
            if (lightType == VividVSMLightType.Rect)
            {
                Vector3 forward = new Vector3(proj.LightDirectionAndSpot.x, proj.LightDirectionAndSpot.y, proj.LightDirectionAndSpot.z);
                if (Vector3.Dot(toCenter, forward) + radius < 0.0f)
                    return false;
            }

            return IntersectsFrustumPlanes(planes, center, radius);
        }

        internal static bool IntersectsFrustumPlanes(Vector4[] planes, Vector3 center, float radius)
        {
            for (int p = 0; p < 6; p++)
            {
                Vector4 plane = planes[p];
                float lenSq = plane.x * plane.x + plane.y * plane.y + plane.z * plane.z;
                if (lenSq <= 1e-12f)
                    continue;
                float dist = plane.x * center.x + plane.y * center.y + plane.z * center.z + plane.w;
                if (dist < 0.0f && dist * dist > radius * radius * lenSq)
                    return false;
            }
            return true;
        }

        // Exact orthographic AABB projection into VirtualShadowMapProjectionSet.RasterTransform tile indices,
        // with Reverse-Z / directional pancake Z-culling and coarse sub-texel culling.
        internal static bool TryProjectOrthoBoundsToTileRect(
            in Matrix4x4 worldToClip,
            Vector3 center,
            Vector3 extents,
            int resolution,
            int tileSize,
            int tilesPerAxis,
            bool uvStartsAtTop,
            bool pancakeClamp,
            bool reversedZ,
            float minTexelSize,
            out int tx0,
            out int tx1,
            out int ty0,
            out int ty1,
            out bool culledSubTexel)
        {
            tx0 = tx1 = ty0 = ty1 = 0;
            culledSubTexel = false;
            if (resolution <= 0 || tileSize <= 0 || tilesPerAxis <= 0)
                return false;

            float cx = worldToClip.m00 * center.x + worldToClip.m01 * center.y + worldToClip.m02 * center.z + worldToClip.m03;
            float cy = worldToClip.m10 * center.x + worldToClip.m11 * center.y + worldToClip.m12 * center.z + worldToClip.m13;
            float cz = worldToClip.m20 * center.x + worldToClip.m21 * center.y + worldToClip.m22 * center.z + worldToClip.m23;

            float rx = Mathf.Abs(worldToClip.m00) * extents.x
                     + Mathf.Abs(worldToClip.m01) * extents.y
                     + Mathf.Abs(worldToClip.m02) * extents.z;
            float ry = Mathf.Abs(worldToClip.m10) * extents.x
                     + Mathf.Abs(worldToClip.m11) * extents.y
                     + Mathf.Abs(worldToClip.m12) * extents.z;
            float rz = Mathf.Abs(worldToClip.m20) * extents.x
                     + Mathf.Abs(worldToClip.m21) * extents.y
                     + Mathf.Abs(worldToClip.m22) * extents.z;

            float minX = cx - rx;
            float maxX = cx + rx;
            if (maxX < -1.0f || minX > 1.0f)
                return false;

            float minY = cy - ry;
            float maxY = cy + ry;
            if (maxY < -1.0f || minY > 1.0f)
                return false;

            float minZ = cz - rz;
            float maxZ = cz + rz;
            if (reversedZ)
            {
                // Reverse-Z: far = 0, near = 1. When directional pancake clamping is active,
                // casters in front of near (z > 1) are clamped onto z = 1 and still cast shadows.
                if (maxZ < 0.0f)
                    return false;
                if (!pancakeClamp && minZ > 1.0f)
                    return false;
            }
            else
            {
                if (minZ > 1.0f)
                    return false;
                if (!pancakeClamp && maxZ < -1.0f)
                    return false;
            }

            // Projected full AABB span in virtual texels: (2 * rx) * 0.5 * resolution = rx * resolution.
            if (minTexelSize > 0.0f)
            {
                float maxTexelSpan = (rx > ry ? rx : ry) * resolution;
                if (maxTexelSpan < minTexelSize)
                {
                    culledSubTexel = true;
                    return false;
                }
            }

            return TryNdcRectToTileRect(
                minX, maxX, minY, maxY,
                resolution, tileSize, tilesPerAxis, uvStartsAtTop,
                out tx0, out tx1, out ty0, out ty1);
        }

        // Exact 8-corner homogeneous perspective AABB projection to clip-space NDC.
        // Conservatively marks spansFullMap=true when any AABB corner crosses w <= 0 near the light eye.
        internal static bool TryProjectPerspectiveBoundsToNdc(
            in Matrix4x4 worldToClip,
            Vector3 center,
            Vector3 extents,
            bool reversedZ,
            out float minX,
            out float maxX,
            out float minY,
            out float maxY,
            out bool spansFullMap)
        {
            minX = float.PositiveInfinity;
            maxX = float.NegativeInfinity;
            minY = float.PositiveInfinity;
            maxY = float.NegativeInfinity;
            spansFullMap = false;

            Vector3 bMin = center - extents;
            Vector3 size = extents * 2.0f;

            Vector4 c000 = new Vector4(
                worldToClip.m00 * bMin.x + worldToClip.m01 * bMin.y + worldToClip.m02 * bMin.z + worldToClip.m03,
                worldToClip.m10 * bMin.x + worldToClip.m11 * bMin.y + worldToClip.m12 * bMin.z + worldToClip.m13,
                worldToClip.m20 * bMin.x + worldToClip.m21 * bMin.y + worldToClip.m22 * bMin.z + worldToClip.m23,
                worldToClip.m30 * bMin.x + worldToClip.m31 * bMin.y + worldToClip.m32 * bMin.z + worldToClip.m33);

            Vector4 dx = new Vector4(worldToClip.m00 * size.x, worldToClip.m10 * size.x, worldToClip.m20 * size.x, worldToClip.m30 * size.x);
            Vector4 dy = new Vector4(worldToClip.m01 * size.y, worldToClip.m11 * size.y, worldToClip.m21 * size.y, worldToClip.m31 * size.y);
            Vector4 dz = new Vector4(worldToClip.m02 * size.z, worldToClip.m12 * size.z, worldToClip.m22 * size.z, worldToClip.m32 * size.z);

            int allOut = 0x3F;
            bool anyBehindOrNearEye = false;
            bool allBehindEye = true;

            for (int corner = 0; corner < 8; corner++)
            {
                Vector4 p = c000;
                if ((corner & 1) != 0) p += dx;
                if ((corner & 2) != 0) p += dy;
                if ((corner & 4) != 0) p += dz;

                int outCode = 0;
                if (p.x < -p.w) outCode |= 1;
                if (p.x >  p.w) outCode |= 2;
                if (p.y < -p.w) outCode |= 4;
                if (p.y >  p.w) outCode |= 8;
                if (reversedZ)
                {
                    if (p.z < 0.0f) outCode |= 16;
                    if (p.z > p.w)  outCode |= 32;
                }
                else
                {
                    if (p.z < -p.w) outCode |= 16;
                    if (p.z >  p.w) outCode |= 32;
                }
                allOut &= outCode;

                if (p.w <= 1e-4f)
                {
                    anyBehindOrNearEye = true;
                }
                else
                {
                    allBehindEye = false;
                    float invW = 1.0f / p.w;
                    float nx = p.x * invW;
                    float ny = p.y * invW;
                    if (nx < minX) minX = nx;
                    if (nx > maxX) maxX = nx;
                    if (ny < minY) minY = ny;
                    if (ny > maxY) maxY = ny;
                }
            }

            if (allOut != 0 || allBehindEye)
                return false;

            if (anyBehindOrNearEye)
            {
                minX = -1.0f;
                maxX = 1.0f;
                minY = -1.0f;
                maxY = 1.0f;
                spansFullMap = true;
                return true;
            }

            return maxX >= -1.0f && minX <= 1.0f && maxY >= -1.0f && minY <= 1.0f;
        }

        // Maps an NDC rectangle [minX, maxX] x [minY, maxY] to inclusive tile indices matching
        // VirtualShadowMapProjectionSet.RasterTransform(resolution, tileSize, originX, originY, uvStartsAtTop).
        internal static bool TryNdcRectToTileRect(
            float minX,
            float maxX,
            float minY,
            float maxY,
            int resolution,
            int tileSize,
            int tilesPerAxis,
            bool uvStartsAtTop,
            out int tx0,
            out int tx1,
            out int ty0,
            out int ty1)
        {
            tx0 = tx1 = ty0 = ty1 = 0;
            if (resolution <= 0 || tileSize <= 0 || tilesPerAxis <= 0)
                return false;

            float halfRes = resolution * 0.5f;
            float pxMin = (minX + 1.0f) * halfRes;
            float pxMax = (maxX + 1.0f) * halfRes;

            float pyMin, pyMax;
            if (uvStartsAtTop)
            {
                // RasterTransform(..., uvStartsAtTop: true) negates m13 so tile originY maps to
                // py = 0.5 * (1 - ny) * resolution in [originY, originY + tileSize].
                pyMin = (1.0f - maxY) * halfRes;
                pyMax = (1.0f - minY) * halfRes;
            }
            else
            {
                pyMin = (minY + 1.0f) * halfRes;
                pyMax = (maxY + 1.0f) * halfRes;
            }

            if (pxMax < -TileGuardTexels || pxMin > resolution + TileGuardTexels
                || pyMax < -TileGuardTexels || pyMin > resolution + TileGuardTexels)
            {
                return false;
            }

            int maxTile = tilesPerAxis - 1;
            float invTileSize = 1.0f / tileSize;
            tx0 = Mathf.Clamp(Mathf.FloorToInt((pxMin - TileGuardTexels) * invTileSize), 0, maxTile);
            tx1 = Mathf.Clamp(Mathf.FloorToInt((pxMax + TileGuardTexels) * invTileSize), 0, maxTile);
            ty0 = Mathf.Clamp(Mathf.FloorToInt((pyMin - TileGuardTexels) * invTileSize), 0, maxTile);
            ty1 = Mathf.Clamp(Mathf.FloorToInt((pyMax + TileGuardTexels) * invTileSize), 0, maxTile);
            return tx0 <= tx1 && ty0 <= ty1;
        }

        internal int CollectVisibleEntries(
            in VirtualShadowMapProjection proj,
            VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] entries,
            int entryCount,
            int cameraCullingMask)
        {
            if (entries == null || entryCount <= 0)
                return 0;

            ExtractReverseZFrustumPlanes(in proj.WorldToClip, m_FrustumPlanes);
            int visibleCount = 0;
            for (int i = 0; i < entryCount; i++)
            {
                ref readonly var entry = ref entries[i];
                Renderer renderer = entry.Renderer;
                if (renderer == null || !renderer.enabled || renderer.forceRenderingOff
                    || entry.Material == null || entry.ShadowCasterPassIndex < 0)
                {
                    continue;
                }
                if ((cameraCullingMask & (1 << entry.Layer)) == 0)
                    continue;

                Bounds bounds = renderer.bounds;
                if (entry.WpoPadding > 0.0f)
                    bounds.Expand(entry.WpoPadding * 2.0f);
                if (!IntersectsLocalProjection(in proj, m_FrustumPlanes, bounds))
                    continue;

                if (visibleCount >= m_VisibleIndices.Length)
                    Array.Resize(ref m_VisibleIndices, Mathf.NextPowerOfTwo(visibleCount + 1));
                m_VisibleIndices[visibleCount++] = i;
            }
            return visibleCount;
        }

        private static float Matrix3x3Determinant(in Matrix4x4 m)
        {
            return m.m00 * (m.m11 * m.m22 - m.m12 * m.m21)
                - m.m01 * (m.m10 * m.m22 - m.m12 * m.m20)
                + m.m02 * (m.m10 * m.m21 - m.m11 * m.m20);
        }

        private void ResetFrameTelemetry()
        {
            LastStaticDrawCalls = 0;
            LastDynamicDrawCalls = 0;
            LastInstancedDrawCalls = 0;
            LastInstancedInstances = 0;
            LastFallbackRendererDrawCalls = 0;
            LastRenderedTileCount = 0;
            LastSkippedEmptyTileCount = 0;
            LastSubTexelCulledCount = 0;
        }

        private void EnsureTileCapacity(int tileCount)
        {
            if (m_TileHead.Length < tileCount)
            {
                int newLen = Mathf.NextPowerOfTwo(tileCount);
                m_TileHead = new int[newLen];
                m_TileCounts = new int[newLen];
            }
            for (int t = 0; t < tileCount; t++)
            {
                m_TileHead[t] = -1;
                m_TileCounts[t] = 0;
            }
        }

        private void PushTileNode(int tileIndex, int preparedIdx, ref int tileNodeCount)
        {
            if (tileNodeCount >= m_TileNodePreparedIdx.Length)
            {
                int newLen = Mathf.NextPowerOfTwo(tileNodeCount + 1);
                Array.Resize(ref m_TileNodePreparedIdx, newLen);
                Array.Resize(ref m_TileNodeNext, newLen);
            }
            int node = tileNodeCount++;
            m_TileNodePreparedIdx[node] = preparedIdx;
            m_TileNodeNext[node] = m_TileHead[tileIndex];
            m_TileHead[tileIndex] = node;
            m_TileCounts[tileIndex]++;
        }

        // Single per-layer pass over entries: resolves world bounds (WPO-expanded), layer combined AABB,
        // localToWorld matrices, and (Mesh, Submesh, Material, Pass) instancing groups once for all projections.
        private int PrepareLayerCasters(
            VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] entries,
            int entryCount,
            int cameraCullingMask,
            out Bounds layerBounds,
            out int batchGroupCount,
            bool includeFurCasters = false,
            Vector3 lodCameraPosWS = default,
            bool hasLodCamera = false,
            int frameCount = 0)
        {
            layerBounds = default;
            batchGroupCount = 0;
            m_BatchKeyToGroup.Clear();
            m_PreparedFurCasterCount = 0;

            bool hasUnityEntries = entries != null && entryCount > 0;
            bool hasFurCandidates = includeFurCasters && VividFurShellRenderUtility.HasActiveRenderers;
            if (!hasUnityEntries && !hasFurCandidates)
                return 0;

            bool supportsGpuInstancing = SystemInfo.supportsInstancing;
            int preparedCount = 0;
            Vector3 layerMin = new Vector3(float.PositiveInfinity, float.PositiveInfinity, float.PositiveInfinity);
            Vector3 layerMax = new Vector3(float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity);

            if (hasUnityEntries)
            for (int i = 0; i < entryCount; i++)
            {
                ref readonly var entry = ref entries[i];
                Renderer renderer = entry.Renderer;
                Material material = entry.Material;
                if (renderer == null || !renderer.enabled || renderer.forceRenderingOff
                    || material == null || entry.ShadowCasterPassIndex < 0)
                {
                    continue;
                }
                if ((cameraCullingMask & (1 << entry.Layer)) == 0)
                    continue;

                Bounds bounds = renderer.bounds;
                Vector3 extents = bounds.extents;
                if (entry.WpoPadding > 0.0f)
                {
                    float pad = entry.WpoPadding;
                    extents.x += pad;
                    extents.y += pad;
                    extents.z += pad;
                }
                Vector3 center = bounds.center;

                Vector3 bMin = center - extents;
                Vector3 bMax = center + extents;
                if (bMin.x < layerMin.x) layerMin.x = bMin.x;
                if (bMin.y < layerMin.y) layerMin.y = bMin.y;
                if (bMin.z < layerMin.z) layerMin.z = bMin.z;
                if (bMax.x > layerMax.x) layerMax.x = bMax.x;
                if (bMax.y > layerMax.y) layerMax.y = bMax.y;
                if (bMax.z > layerMax.z) layerMax.z = bMax.z;

                int groupId = -1;
                Matrix4x4 localToWorld = default;
                Mesh sharedMesh = entry.SharedMesh;
                if (supportsGpuInstancing
                    && entry.SupportsInstancing
                    && sharedMesh != null
                    && entry.SubmeshIndex >= 0
                    && entry.SubmeshIndex < sharedMesh.subMeshCount
                    && material.enableInstancing
                    && !renderer.HasPropertyBlock()
                    && (renderer.shadowCastingMode != ShadowCastingMode.TwoSided || entry.MaterialDoubleSided))
                {
                    localToWorld = renderer.localToWorldMatrix;
                    // Single-sided mirrored transforms need winding flip; keep them on DrawRenderer.
                    if (entry.MaterialDoubleSided || Matrix3x3Determinant(in localToWorld) >= 0.0f)
                    {
                        var key = new InstancedBatchKey(
                            EntityId.ToULong(sharedMesh.GetEntityId()),
                            EntityId.ToULong(material.GetEntityId()),
                            entry.SubmeshIndex,
                            entry.ShadowCasterPassIndex);
                        if (!m_BatchKeyToGroup.TryGetValue(key, out groupId))
                        {
                            groupId = batchGroupCount++;
                            if (batchGroupCount > m_BatchGroups.Length)
                                Array.Resize(ref m_BatchGroups, Mathf.NextPowerOfTwo(batchGroupCount));
                            m_BatchGroups[groupId] = new InstancedBatchDesc
                            {
                                Mesh = sharedMesh,
                                Material = material,
                                SubmeshIndex = entry.SubmeshIndex,
                                ShadowCasterPassIndex = entry.ShadowCasterPassIndex,
                                TileHeadPreparedIdx = -1,
                                TileInstanceCount = 0,
                            };
                            m_BatchKeyToGroup.Add(key, groupId);
                        }
                    }
                }

                if (preparedCount >= m_PreparedCasters.Length)
                {
                    int newLen = Mathf.NextPowerOfTwo(preparedCount + 1);
                    Array.Resize(ref m_PreparedCasters, newLen);
                    Array.Resize(ref m_PerTileNextInGroup, newLen);
                }

                m_PreparedCasters[preparedCount++] = new PreparedCaster
                {
                    EntryIndex = i,
                    BatchGroupId = groupId,
                    BoundsCenter = center,
                    BoundsExtents = extents,
                    LocalToWorld = localToWorld,
                };
            }

            if (hasFurCandidates)
            {
                IReadOnlyList<VividFurShellRenderer> furRenderers = VividFurShellRenderer.ActiveRenderers;
                int furCount = furRenderers.Count;
                for (int i = 0; i < furCount; i++)
                {
                    VividFurShellRenderer furRenderer = furRenderers[i];
                    if (furRenderer == null)
                        continue;

                    if (!furRenderer.TryPrepareShadowCaster(
                            cameraCullingMask,
                            lodCameraPosWS,
                            hasLodCamera,
                            frameCount,
                            out VividFurShellRenderer.PreparedCommandDraw furDraw))
                    {
                        continue;
                    }

                    int furIdx = m_PreparedFurCasterCount++;
                    if (furIdx >= m_PreparedFurCasters.Length)
                        Array.Resize(ref m_PreparedFurCasters, Mathf.NextPowerOfTwo(furIdx + 1));
                    m_PreparedFurCasters[furIdx] = furDraw;

                    Vector3 center = furDraw.WorldBounds.center;
                    Vector3 extents = furDraw.WorldBounds.extents;
                    Vector3 bMin = center - extents;
                    Vector3 bMax = center + extents;
                    if (bMin.x < layerMin.x) layerMin.x = bMin.x;
                    if (bMin.y < layerMin.y) layerMin.y = bMin.y;
                    if (bMin.z < layerMin.z) layerMin.z = bMin.z;
                    if (bMax.x > layerMax.x) layerMax.x = bMax.x;
                    if (bMax.y > layerMax.y) layerMax.y = bMax.y;
                    if (bMax.z > layerMax.z) layerMax.z = bMax.z;

                    if (preparedCount >= m_PreparedCasters.Length)
                    {
                        int newLen = Mathf.NextPowerOfTwo(preparedCount + 1);
                        Array.Resize(ref m_PreparedCasters, newLen);
                        Array.Resize(ref m_PerTileNextInGroup, newLen);
                    }

                    m_PreparedCasters[preparedCount++] = new PreparedCaster
                    {
                        EntryIndex = -(furIdx + 1),
                        BatchGroupId = -1,
                        BoundsCenter = center,
                        BoundsExtents = extents,
                        LocalToWorld = default,
                    };
                }
            }

            if (preparedCount > 0)
                layerBounds.SetMinMax(layerMin, layerMax);

            return preparedCount;
        }

        private void ClearPreparedBatchReferences(int batchGroupCount)
        {
            if (batchGroupCount > 0)
                Array.Clear(m_BatchGroups, 0, batchGroupCount);
            if (m_PreparedFurCasterCount > 0)
            {
                Array.Clear(m_PreparedFurCasters, 0, m_PreparedFurCasterCount);
                m_PreparedFurCasterCount = 0;
            }
            m_BatchKeyToGroup.Clear();
        }

        private void SubmitTileBatches(
            CommandBuffer cmd,
            VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] entries,
            int tileIndex,
            ref int drawCalls,
            ref int instancedDrawCalls,
            ref int instancedInstances,
            ref int fallbackRendererDrawCalls)
        {
            int touchedGroupCount = 0;

            for (int node = m_TileHead[tileIndex]; node >= 0; node = m_TileNodeNext[node])
            {
                int pIdx = m_TileNodePreparedIdx[node];
                int groupId = m_PreparedCasters[pIdx].BatchGroupId;
                if (groupId < 0)
                {
                    int entryIndex = m_PreparedCasters[pIdx].EntryIndex;
                    if (entryIndex < 0)
                    {
                        ref readonly var fur = ref m_PreparedFurCasters[-(entryIndex + 1)];
                        cmd.DrawMeshInstanced(
                            fur.Mesh,
                            fur.SubMeshIndex,
                            fur.Material,
                            fur.PassIndex,
                            fur.Matrices,
                            fur.ShellCount,
                            fur.PropertyBlock);
                        drawCalls++;
                        instancedDrawCalls++;
                        instancedInstances += fur.ShellCount;
                    }
                    else
                    {
                        ref readonly var entry = ref entries[entryIndex];
                        cmd.DrawRenderer(entry.Renderer, entry.Material, entry.SubmeshIndex, entry.ShadowCasterPassIndex);
                        drawCalls++;
                        fallbackRendererDrawCalls++;
                    }
                }
                else
                {
                    ref InstancedBatchDesc grp = ref m_BatchGroups[groupId];
                    if (grp.TileInstanceCount == 0)
                    {
                        if (touchedGroupCount >= m_TouchedGroups.Length)
                            Array.Resize(ref m_TouchedGroups, Mathf.NextPowerOfTwo(touchedGroupCount + 1));
                        m_TouchedGroups[touchedGroupCount++] = groupId;
                    }
                    m_PerTileNextInGroup[pIdx] = grp.TileHeadPreparedIdx;
                    grp.TileHeadPreparedIdx = pIdx;
                    grp.TileInstanceCount++;
                }
            }

            for (int g = 0; g < touchedGroupCount; g++)
            {
                ref InstancedBatchDesc grp = ref m_BatchGroups[m_TouchedGroups[g]];
                int cur = grp.TileHeadPreparedIdx;
                while (cur >= 0)
                {
                    int batchCount = 0;
                    while (cur >= 0 && batchCount < MaxInstancesPerDraw)
                    {
                        m_InstanceMatrices[batchCount++] = m_PreparedCasters[cur].LocalToWorld;
                        cur = m_PerTileNextInGroup[cur];
                    }
                    cmd.DrawMeshInstanced(
                        grp.Mesh,
                        grp.SubmeshIndex,
                        grp.Material,
                        grp.ShadowCasterPassIndex,
                        m_InstanceMatrices,
                        batchCount);
                    drawCalls++;
                    instancedDrawCalls++;
                    instancedInstances += batchCount;
                }
                grp.TileHeadPreparedIdx = -1;
                grp.TileInstanceCount = 0;
            }
        }

        internal int RecordLocalUnityRaster(
            CommandBuffer cmd,
            VirtualShadowMapRegistry registry,
            VirtualShadowMapUnityCasterScene unityScene,
            RTHandle localPhysicalPagePool,
            GraphicsBuffer localPageTable,
            GraphicsBuffer localPageMetadata,
            RTHandle unityRasterDepth,
            int cameraCullingMask,
            bool drawStaticLayer,
            bool fallbackOnly = false,
            GraphicsBuffer uncachedPageRectBounds = null,
            bool includeFurCasters = false,
            Vector3 lodCameraPosWS = default,
            bool hasLodCamera = false,
            int frameCount = 0)
        {
            ResetFrameTelemetry();

            if (cmd == null || registry == null || unityScene == null
                || localPhysicalPagePool == null || localPageTable == null || localPageMetadata == null
                || unityRasterDepth == null || unityRasterDepth.rt == null)
            {
                return 0;
            }

            var staticEntries = fallbackOnly ? unityScene.StaticFallbackEntries : unityScene.StaticEntries;
            int staticCount = fallbackOnly ? unityScene.StaticFallbackEntryCount : unityScene.StaticEntryCount;
            var dynamicEntries = fallbackOnly ? unityScene.DynamicFallbackEntries : unityScene.DynamicEntries;
            int dynamicCount = fallbackOnly ? unityScene.DynamicFallbackEntryCount : unityScene.DynamicEntryCount;

            bool runStatic = drawStaticLayer && staticCount > 0;
            bool runDynamic = dynamicCount > 0 || (includeFurCasters && VividFurShellRenderUtility.HasActiveRenderers);
            if (!runStatic && !runDynamic)
                return 0;

            int startVsmId = registry.DirectionalCount;
            int projCount = registry.ProjectionCount;
            if (startVsmId >= projCount)
                return 0;

            int pageSize = VirtualShadowMapPrototypeRuntime.PageSize;
            int maxTileSize = unityRasterDepth.rt.width;
            bool uvStartsAtTop = SystemInfo.graphicsUVStartsAtTop;
            bool stateBound = false;

            using (new ProfilingScope(cmd, LocalUnityRasterSampler))
            {
                if (runStatic)
                {
                    LastStaticDrawCalls = RecordLocalUnityLayer(
                        cmd, registry, startVsmId, projCount,
                        staticEntries, staticCount,
                        casterLayer: 0, localPhysicalPagePool, localPageTable, localPageMetadata,
                        uncachedPageRectBounds, unityRasterDepth, pageSize, maxTileSize, uvStartsAtTop,
                        cameraCullingMask, ref stateBound);
                }

                if (runDynamic)
                {
                    LastDynamicDrawCalls = RecordLocalUnityLayer(
                        cmd, registry, startVsmId, projCount,
                        dynamicEntries, dynamicCount,
                        casterLayer: 1, localPhysicalPagePool, localPageTable, localPageMetadata,
                        uncachedPageRectBounds, unityRasterDepth, pageSize, maxTileSize, uvStartsAtTop,
                        cameraCullingMask, ref stateBound,
                        includeFurCasters, lodCameraPosWS, hasLodCamera, frameCount);
                }

                if (stateBound)
                {
                    cmd.DisableKeyword(CasterKeyword);
                    cmd.SetGlobalInt(UnityRasterEnabledId, 0);
                    cmd.SetGlobalInt(UncachedPageRectBoundsEnabledId, 0);
                    cmd.SetGlobalInt(UnityPageTableBaseId, 0);
                    cmd.SetGlobalInt(UnityPagesPerAxisId, 0);
                    cmd.SetGlobalInt(UnityVirtualResolutionId, 0);
                }
            }

            return LastStaticDrawCalls + LastDynamicDrawCalls;
        }

        private int RecordLocalUnityLayer(
            CommandBuffer cmd,
            VirtualShadowMapRegistry registry,
            int startVsmId,
            int projCount,
            VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] entries,
            int entryCount,
            int casterLayer,
            RTHandle localPhysicalPagePool,
            GraphicsBuffer localPageTable,
            GraphicsBuffer localPageMetadata,
            GraphicsBuffer uncachedPageRectBounds,
            RTHandle unityRasterDepth,
            int pageSize,
            int maxTileSize,
            bool uvStartsAtTop,
            int cameraCullingMask,
            ref bool stateBound,
            bool includeFurCasters = false,
            Vector3 lodCameraPosWS = default,
            bool hasLodCamera = false,
            int frameCount = 0)
        {
            int preparedCount = PrepareLayerCasters(
                entries, entryCount, cameraCullingMask,
                out Bounds layerBounds, out int batchGroupCount,
                includeFurCasters, lodCameraPosWS, hasLodCamera, frameCount);
            if (preparedCount == 0)
                return 0;

            int drawCalls = 0;
            int instancedDrawCalls = 0;
            int instancedInstances = 0;
            int fallbackRendererDrawCalls = 0;
            int renderedTiles = 0;
            int skippedEmptyTiles = 0;
            int subTexelCulled = 0;
            bool layerBound = false;
            bool reversedZ = SystemInfo.usesReversedZBuffer;

            try
            {
                for (int vsmId = startVsmId; vsmId < projCount; vsmId++)
                {
                    ref readonly VirtualShadowMapProjection proj = ref registry.Projections[vsmId];
                    if ((proj.Meta.y & (uint)VividVSMProjectionFlags.Unreferenced) != 0u)
                        continue;

                    ExtractReverseZFrustumPlanes(in proj.WorldToClip, m_FrustumPlanes);
                    if (!IntersectsLocalProjection(in proj, m_FrustumPlanes, layerBounds))
                        continue;

                    // Project each visible caster once per local VSM; reuse its tight NDC rect across all mip levels.
                    int localVisibleCount = 0;
                    for (int pIdx = 0; pIdx < preparedCount; pIdx++)
                    {
                        ref readonly PreparedCaster pc = ref m_PreparedCasters[pIdx];
                        Bounds casterBounds = new Bounds(pc.BoundsCenter, pc.BoundsExtents * 2.0f);
                        if (!IntersectsLocalProjection(in proj, m_FrustumPlanes, casterBounds))
                            continue;

                        if (!TryProjectPerspectiveBoundsToNdc(
                                in proj.WorldToClip,
                                pc.BoundsCenter,
                                pc.BoundsExtents,
                                reversedZ,
                                out float minX,
                                out float maxX,
                                out float minY,
                                out float maxY,
                                out bool spansFullMap))
                        {
                            continue;
                        }

                        if (localVisibleCount >= m_LocalVisible.Length)
                            Array.Resize(ref m_LocalVisible, Mathf.NextPowerOfTwo(localVisibleCount + 1));

                        m_LocalVisible[localVisibleCount++] = new LocalVisibleCaster
                        {
                            PreparedIdx = pIdx,
                            MinX = minX,
                            MaxX = maxX,
                            MinY = minY,
                            MaxY = maxY,
                            SpansFullMap = spansFullMap,
                        };
                    }

                    if (localVisibleCount == 0)
                        continue;

                    bool isSinglePage = (proj.Meta.y & (uint)VividVSMProjectionFlags.SinglePage) != 0u;
                    int basePagesPerAxis = Mathf.Max(1, (int)proj.Addressing.z);
                    int mipCount = isSinglePage ? 1 : Mathf.Max(1, (int)proj.Addressing.w);
                    int basePageOffset = (int)proj.Addressing.x;

                    for (int mip = 0; mip < mipCount; mip++)
                    {
                        int mipPagesPerAxis = isSinglePage ? 1 : Mathf.Max(1, basePagesPerAxis >> mip);
                        int mipRes = mipPagesPerAxis * pageSize;
                        int tileSize = Mathf.Min(mipRes, maxTileSize);
                        int tilesPerAxis = CoreUtils.DivRoundUp(mipRes, tileSize);
                        int tileCount = tilesPerAxis * tilesPerAxis;
                        EnsureTileCapacity(tileCount);

                        int tileNodeCount = 0;
                        float halfMipRes = mipRes * 0.5f;

                        for (int lvIdx = 0; lvIdx < localVisibleCount; lvIdx++)
                        {
                            ref readonly LocalVisibleCaster lv = ref m_LocalVisible[lvIdx];
                            int tx0, tx1, ty0, ty1;
                            if (lv.SpansFullMap)
                            {
                                tx0 = 0;
                                tx1 = tilesPerAxis - 1;
                                ty0 = 0;
                                ty1 = tilesPerAxis - 1;
                            }
                            else
                            {
                                float spanX = (lv.MaxX - lv.MinX) * halfMipRes;
                                float spanY = (lv.MaxY - lv.MinY) * halfMipRes;
                                if ((spanX > spanY ? spanX : spanY) < SubTexelCullThreshold)
                                {
                                    subTexelCulled++;
                                    continue;
                                }

                                if (!TryNdcRectToTileRect(
                                        lv.MinX, lv.MaxX, lv.MinY, lv.MaxY,
                                        mipRes, tileSize, tilesPerAxis, uvStartsAtTop,
                                        out tx0, out tx1, out ty0, out ty1))
                                {
                                    continue;
                                }
                            }

                            for (int ty = ty0; ty <= ty1; ty++)
                            {
                                int rowBase = ty * tilesPerAxis;
                                for (int tx = tx0; tx <= tx1; tx++)
                                    PushTileNode(rowBase + tx, lv.PreparedIdx, ref tileNodeCount);
                            }
                        }

                        if (tileNodeCount == 0)
                        {
                            skippedEmptyTiles += tileCount;
                            continue;
                        }

                        if (!stateBound)
                        {
                            cmd.SetGlobalBuffer(PageTableId, localPageTable);
                            cmd.SetGlobalBuffer(PageMetadataId, localPageMetadata);
                            cmd.SetGlobalInt(PageSizeId, pageSize);
                            cmd.SetGlobalInt(UnityRasterEnabledId, 1);
                            if (uncachedPageRectBounds != null)
                            {
                                cmd.SetGlobalBuffer(UncachedPageRectBoundsId, uncachedPageRectBounds);
                                cmd.SetGlobalInt(UncachedPageRectBoundsEnabledId, 1);
                            }
                            else
                            {
                                cmd.SetGlobalInt(UncachedPageRectBoundsEnabledId, 0);
                            }
                            // Perspective local lights must not apply directional orthographic pancake clamping (z = 0).
                            cmd.SetGlobalVector(ShadowBiasId, Vector4.zero);
                            cmd.EnableKeyword(CasterKeyword);
                            stateBound = true;
                        }
                        if (!layerBound)
                        {
                            cmd.SetGlobalInt(CasterLayerId, casterLayer);
                            layerBound = true;
                        }

                        int mipPageTableBase = basePageOffset
                            + (isSinglePage ? 0 : VirtualShadowMapAddressing.CalculateMipEntryOffset(basePagesPerAxis, mip));
                        cmd.SetGlobalInt(UnityPageTableBaseId, mipPageTableBase);
                        cmd.SetGlobalInt(UnityPagesPerAxisId, mipPagesPerAxis);
                        cmd.SetGlobalInt(UnityVirtualResolutionId, mipRes);

                        for (int ty = 0; ty < tilesPerAxis; ty++)
                        {
                            int rowBase = ty * tilesPerAxis;
                            int originY = ty * tileSize;
                            for (int tx = 0; tx < tilesPerAxis; tx++)
                            {
                                int tileIdx = rowBase + tx;
                                if (m_TileCounts[tileIdx] == 0)
                                {
                                    skippedEmptyTiles++;
                                    continue;
                                }

                                renderedTiles++;
                                int originX = tx * tileSize;
                                CoreUtils.SetRenderTarget(cmd, unityRasterDepth, ClearFlag.Depth);
                                cmd.SetViewport(new Rect(0, 0, tileSize, tileSize));
                                cmd.SetGlobalMatrix(RasterViewProjectionId,
                                    VirtualShadowMapProjectionSet.RasterTransform(mipRes, tileSize, originX, originY, uvStartsAtTop)
                                    * proj.WorldToClip);
                                cmd.SetGlobalVector(RasterOriginId,
                                    new Vector4(originX, originY, tileSize, (int)proj.Extended.y + mip));
                                cmd.SetRandomWriteTarget(0, localPhysicalPagePool);
                                SubmitTileBatches(
                                    cmd, entries, tileIdx,
                                    ref drawCalls, ref instancedDrawCalls, ref instancedInstances, ref fallbackRendererDrawCalls);
                                cmd.ClearRandomWriteTargets();
                            }
                        }
                    }
                }
            }
            finally
            {
                ClearPreparedBatchReferences(batchGroupCount);
            }

            LastInstancedDrawCalls += instancedDrawCalls;
            LastInstancedInstances += instancedInstances;
            LastFallbackRendererDrawCalls += fallbackRendererDrawCalls;
            LastRenderedTileCount += renderedTiles;
            LastSkippedEmptyTileCount += skippedEmptyTiles;
            LastSubTexelCulledCount += subTexelCulled;
            return drawCalls;
        }

        internal int RecordDirectionalUnityRaster(
            CommandBuffer cmd,
            VirtualShadowMapProjectionSet projections,
            VirtualShadowMapUnityCasterScene unityScene,
            RTHandle physicalPagePool,
            RTHandle unityRasterDepth,
            Vector4 shadowBias,
            int cameraCullingMask,
            bool drawStaticLayer,
            bool fallbackOnly = false,
            GraphicsBuffer uncachedPageRectBounds = null,
            bool includeFurCasters = false,
            Vector3 lodCameraPosWS = default,
            bool hasLodCamera = false,
            int frameCount = 0)
        {
            ResetFrameTelemetry();

            if (cmd == null || projections == null || unityScene == null
                || physicalPagePool == null || unityRasterDepth == null || unityRasterDepth.rt == null)
            {
                return 0;
            }

            var staticEntries = fallbackOnly ? unityScene.StaticFallbackEntries : unityScene.StaticEntries;
            int staticCount = fallbackOnly ? unityScene.StaticFallbackEntryCount : unityScene.StaticEntryCount;
            var dynamicEntries = fallbackOnly ? unityScene.DynamicFallbackEntries : unityScene.DynamicEntries;
            int dynamicCount = fallbackOnly ? unityScene.DynamicFallbackEntryCount : unityScene.DynamicEntryCount;

            bool runStatic = drawStaticLayer && staticCount > 0;
            bool runDynamic = dynamicCount > 0 || (includeFurCasters && VividFurShellRenderUtility.HasActiveRenderers);
            if (!runStatic && !runDynamic)
                return 0;

            int resolution = VirtualShadowMapPrototypeRuntime.VirtualResolution;
            int tileSize = unityRasterDepth.rt.width;
            int tilesPerAxis = CoreUtils.DivRoundUp(resolution, tileSize);
            bool uvStartsAtTop = SystemInfo.graphicsUVStartsAtTop;
            bool stateBound = false;

            using (new ProfilingScope(cmd, DirUnityRasterSampler))
            {
                if (runStatic)
                {
                    LastStaticDrawCalls = RecordDirectionalUnityLayer(
                        cmd, projections, staticEntries, staticCount,
                        casterLayer: 0, physicalPagePool, uncachedPageRectBounds, unityRasterDepth, shadowBias,
                        resolution, tileSize, tilesPerAxis, uvStartsAtTop, cameraCullingMask, ref stateBound);
                }

                if (runDynamic)
                {
                    LastDynamicDrawCalls = RecordDirectionalUnityLayer(
                        cmd, projections, dynamicEntries, dynamicCount,
                        casterLayer: 1, physicalPagePool, uncachedPageRectBounds, unityRasterDepth, shadowBias,
                        resolution, tileSize, tilesPerAxis, uvStartsAtTop, cameraCullingMask, ref stateBound,
                        includeFurCasters, lodCameraPosWS, hasLodCamera, frameCount);
                }

                if (stateBound)
                {
                    cmd.DisableKeyword(CasterKeyword);
                    cmd.SetGlobalInt(UnityRasterEnabledId, 0);
                    cmd.SetGlobalInt(UncachedPageRectBoundsEnabledId, 0);
                }
            }

            return LastStaticDrawCalls + LastDynamicDrawCalls;
        }

        private int RecordDirectionalUnityLayer(
            CommandBuffer cmd,
            VirtualShadowMapProjectionSet projections,
            VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] entries,
            int entryCount,
            int casterLayer,
            RTHandle physicalPagePool,
            GraphicsBuffer uncachedPageRectBounds,
            RTHandle unityRasterDepth,
            Vector4 shadowBias,
            int resolution,
            int tileSize,
            int tilesPerAxis,
            bool uvStartsAtTop,
            int cameraCullingMask,
            ref bool stateBound,
            bool includeFurCasters = false,
            Vector3 lodCameraPosWS = default,
            bool hasLodCamera = false,
            int frameCount = 0)
        {
            int preparedCount = PrepareLayerCasters(
                entries, entryCount, cameraCullingMask,
                out Bounds layerBounds, out int batchGroupCount,
                includeFurCasters, lodCameraPosWS, hasLodCamera, frameCount);
            if (preparedCount == 0)
                return 0;

            int drawCalls = 0;
            int instancedDrawCalls = 0;
            int instancedInstances = 0;
            int fallbackRendererDrawCalls = 0;
            int renderedTiles = 0;
            int skippedEmptyTiles = 0;
            int subTexelCulled = 0;
            bool layerBound = false;
            int projCount = projections.Count;
            int tileCount = tilesPerAxis * tilesPerAxis;
            bool pancakeClamp = Mathf.RoundToInt(shadowBias.z) == 1;
            bool reversedZ = SystemInfo.usesReversedZBuffer;

            try
            {
                for (int projectionIndex = 0; projectionIndex < projCount; projectionIndex++)
                {
                    Matrix4x4 worldToClip = projections.GetWorldToClip(projectionIndex);

                    // O(1) layer-level frustum rejection before iterating individual casters.
                    if (!TryProjectOrthoBoundsToTileRect(
                            in worldToClip,
                            layerBounds.center,
                            layerBounds.extents,
                            resolution,
                            tileSize,
                            tilesPerAxis,
                            uvStartsAtTop,
                            pancakeClamp,
                            reversedZ,
                            0.0f,
                            out _, out _, out _, out _, out _))
                    {
                        skippedEmptyTiles += tileCount;
                        continue;
                    }

                    EnsureTileCapacity(tileCount);
                    int tileNodeCount = 0;

                    for (int pIdx = 0; pIdx < preparedCount; pIdx++)
                    {
                        ref readonly PreparedCaster pc = ref m_PreparedCasters[pIdx];
                        if (!TryProjectOrthoBoundsToTileRect(
                                in worldToClip,
                                pc.BoundsCenter,
                                pc.BoundsExtents,
                                resolution,
                                tileSize,
                                tilesPerAxis,
                                uvStartsAtTop,
                                pancakeClamp,
                                reversedZ,
                                SubTexelCullThreshold,
                                out int tx0,
                                out int tx1,
                                out int ty0,
                                out int ty1,
                                out bool culledSubTexel))
                        {
                            if (culledSubTexel)
                                subTexelCulled++;
                            continue;
                        }

                        for (int ty = ty0; ty <= ty1; ty++)
                        {
                            int rowBase = ty * tilesPerAxis;
                            for (int tx = tx0; tx <= tx1; tx++)
                                PushTileNode(rowBase + tx, pIdx, ref tileNodeCount);
                        }
                    }

                    if (tileNodeCount == 0)
                    {
                        skippedEmptyTiles += tileCount;
                        continue;
                    }

                    if (!stateBound)
                    {
                        cmd.SetGlobalInt(UnityPagesPerAxisId, 0);
                        cmd.SetGlobalInt(UnityRasterEnabledId, 1);
                        if (uncachedPageRectBounds != null)
                        {
                            cmd.SetGlobalBuffer(UncachedPageRectBoundsId, uncachedPageRectBounds);
                            cmd.SetGlobalInt(UncachedPageRectBoundsEnabledId, 1);
                        }
                        else
                        {
                            cmd.SetGlobalInt(UncachedPageRectBoundsEnabledId, 0);
                        }
                        cmd.SetGlobalVector(ShadowBiasId, shadowBias);
                        cmd.EnableKeyword(CasterKeyword);
                        stateBound = true;
                    }
                    if (!layerBound)
                    {
                        cmd.SetGlobalInt(CasterLayerId, casterLayer);
                        layerBound = true;
                    }

                    cmd.SetGlobalInt(ProjectionIndexId, projectionIndex);
                    for (int ty = 0; ty < tilesPerAxis; ty++)
                    {
                        int rowBase = ty * tilesPerAxis;
                        int originY = ty * tileSize;
                        for (int tx = 0; tx < tilesPerAxis; tx++)
                        {
                            int tileIdx = rowBase + tx;
                            if (m_TileCounts[tileIdx] == 0)
                            {
                                skippedEmptyTiles++;
                                continue;
                            }

                            renderedTiles++;
                            int originX = tx * tileSize;
                            CoreUtils.SetRenderTarget(cmd, unityRasterDepth, ClearFlag.Depth);
                            cmd.SetViewport(new Rect(0, 0, tileSize, tileSize));
                            cmd.SetGlobalMatrix(RasterViewProjectionId,
                                projections.GetRasterMatrix(projectionIndex, resolution, tileSize, originX, originY, uvStartsAtTop));
                            cmd.SetGlobalVector(RasterOriginId, new Vector4(originX, originY, tileSize, projectionIndex));
                            cmd.SetRandomWriteTarget(0, physicalPagePool);
                            SubmitTileBatches(
                                cmd, entries, tileIdx,
                                ref drawCalls, ref instancedDrawCalls, ref instancedInstances, ref fallbackRendererDrawCalls);
                            cmd.ClearRandomWriteTargets();
                        }
                    }
                }
            }
            finally
            {
                ClearPreparedBatchReferences(batchGroupCount);
            }

            LastInstancedDrawCalls += instancedDrawCalls;
            LastInstancedInstances += instancedInstances;
            LastFallbackRendererDrawCalls += fallbackRendererDrawCalls;
            LastRenderedTileCount += renderedTiles;
            LastSkippedEmptyTileCount += skippedEmptyTiles;
            LastSubTexelCulledCount += subTexelCulled;
            return drawCalls;
        }
    }
}
