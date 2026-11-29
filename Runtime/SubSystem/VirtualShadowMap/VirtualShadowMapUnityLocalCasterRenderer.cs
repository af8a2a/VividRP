using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.VirtualShadowMap
{
    // Phase 1: Zero-GC CPU frustum-culled Unity MeshRenderer/SkinnedMeshRenderer rasterizer
    // for local VSM projections (Point, Spot, LTC Rectangle/Tube AreaLight, Full & Single-Page).
    internal sealed class VirtualShadowMapUnityLocalCasterRenderer
    {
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
        private static readonly int ShadowBiasId = Shader.PropertyToID("_ShadowBias");
        private static readonly GlobalKeyword CasterKeyword = GlobalKeyword.Create(
            VirtualShadowMapUnityCasterCompatibility.CasterKeywordName);
        private static readonly ProfilingSampler LocalUnityRasterSampler = new("VSM.LocalUnityRaster");

        private readonly Vector4[] m_FrustumPlanes = new Vector4[6];
        private int[] m_VisibleIndices = new int[64];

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

            for (int p = 0; p < 6; p++)
            {
                Vector4 plane = planes[p];
                float lenSq = plane.x * plane.x + plane.y * plane.y + plane.z * plane.z;
                if (lenSq <= 1e-12f)
                    continue;
                float dist = plane.x * center.x + plane.y * center.y + plane.z * center.z + plane.w;
                if (dist * dist > radius * radius * lenSq && dist < 0.0f)
                    return false;
            }

            return true;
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

                if (!IntersectsLocalProjection(in proj, m_FrustumPlanes, renderer.bounds))
                    continue;

                if (visibleCount >= m_VisibleIndices.Length)
                    Array.Resize(ref m_VisibleIndices, Mathf.NextPowerOfTwo(visibleCount + 1));
                m_VisibleIndices[visibleCount++] = i;
            }
            return visibleCount;
        }

        internal int RecordLocalUnityRaster(
            CommandBuffer cmd,
            VirtualShadowMapRegistry registry,
            RTHandle localPhysicalPagePool,
            GraphicsBuffer localPageTable,
            GraphicsBuffer localPageMetadata,
            RTHandle unityRasterDepth,
            int cameraCullingMask)
        {
            int entryCount = VirtualShadowMapUnityCasterCompatibility.ActiveCompatibleLocalCasterCount;
            if (cmd == null || registry == null || entryCount <= 0
                || localPhysicalPagePool == null || localPageTable == null || localPageMetadata == null
                || unityRasterDepth == null || unityRasterDepth.rt == null)
            {
                return 0;
            }

            int startVsmId = registry.DirectionalCount;
            int projCount = registry.ProjectionCount;
            if (startVsmId >= projCount)
                return 0;

            var entries = VirtualShadowMapUnityCasterCompatibility.ActiveCompatibleLocalCasters;
            int pageSize = VirtualShadowMapPrototypeRuntime.PageSize;
            int maxTileSize = unityRasterDepth.rt.width;
            bool uvStartsAtTop = SystemInfo.graphicsUVStartsAtTop;
            bool stateBound = false;
            int drawCalls = 0;

            using (new ProfilingScope(cmd, LocalUnityRasterSampler))
            {
                for (int vsmId = startVsmId; vsmId < projCount; vsmId++)
                {
                    ref readonly VirtualShadowMapProjection proj = ref registry.Projections[vsmId];
                    if ((proj.Meta.y & (uint)VividVSMProjectionFlags.Unreferenced) != 0u)
                        continue;

                    int visibleCount = CollectVisibleEntries(in proj, entries, entryCount, cameraCullingMask);
                    if (visibleCount == 0)
                        continue;

                    if (!stateBound)
                    {
                        cmd.SetGlobalBuffer(PageTableId, localPageTable);
                        cmd.SetGlobalBuffer(PageMetadataId, localPageMetadata);
                        cmd.SetGlobalInt(PageSizeId, pageSize);
                        cmd.SetGlobalInt(CasterLayerId, 1);
                        cmd.SetGlobalInt(UnityRasterEnabledId, 1);
                        // Perspective local lights must not apply directional orthographic pancake clamping (z = 0).
                        cmd.SetGlobalVector(ShadowBiasId, Vector4.zero);
                        cmd.EnableKeyword(CasterKeyword);
                        stateBound = true;
                    }

                    bool isSinglePage = (proj.Meta.y & (uint)VividVSMProjectionFlags.SinglePage) != 0u;
                    int basePagesPerAxis = Mathf.Max(1, (int)proj.Addressing.z);
                    int mipCount = isSinglePage ? 1 : Mathf.Max(1, (int)proj.Addressing.w);
                    int basePageOffset = (int)proj.Addressing.x;

                    for (int mip = 0; mip < mipCount; mip++)
                    {
                        int mipPagesPerAxis = isSinglePage ? 1 : Mathf.Max(1, basePagesPerAxis >> mip);
                        int mipRes = mipPagesPerAxis * pageSize;
                        int mipPageTableBase = basePageOffset
                            + (isSinglePage ? 0 : VirtualShadowMapAddressing.CalculateMipEntryOffset(basePagesPerAxis, mip));

                        cmd.SetGlobalInt(UnityPageTableBaseId, mipPageTableBase);
                        cmd.SetGlobalInt(UnityPagesPerAxisId, mipPagesPerAxis);
                        cmd.SetGlobalInt(UnityVirtualResolutionId, mipRes);

                        int tileSize = Mathf.Min(mipRes, maxTileSize);
                        int tilesPerAxis = CoreUtils.DivRoundUp(mipRes, tileSize);

                        for (int ty = 0; ty < tilesPerAxis; ty++)
                        for (int tx = 0; tx < tilesPerAxis; tx++)
                        {
                            int originX = tx * tileSize;
                            int originY = ty * tileSize;
                            CoreUtils.SetRenderTarget(cmd, unityRasterDepth, ClearFlag.Depth);
                            cmd.SetViewport(new Rect(0, 0, tileSize, tileSize));
                            cmd.SetGlobalMatrix(RasterViewProjectionId,
                                VirtualShadowMapProjectionSet.RasterTransform(mipRes, tileSize, originX, originY, uvStartsAtTop)
                                * proj.WorldToClip);
                            cmd.SetGlobalVector(RasterOriginId, new Vector4(originX, originY, 0, 0));
                            cmd.SetRandomWriteTarget(0, localPhysicalPagePool);
                            for (int v = 0; v < visibleCount; v++)
                            {
                                ref readonly var entry = ref entries[m_VisibleIndices[v]];
                                cmd.DrawRenderer(entry.Renderer, entry.Material, entry.SubmeshIndex, entry.ShadowCasterPassIndex);
                                drawCalls++;
                            }
                            cmd.ClearRandomWriteTargets();
                        }
                    }
                }

                if (stateBound)
                {
                    cmd.DisableKeyword(CasterKeyword);
                    cmd.SetGlobalInt(UnityRasterEnabledId, 0);
                    cmd.SetGlobalInt(UnityPageTableBaseId, 0);
                    cmd.SetGlobalInt(UnityPagesPerAxisId, 0);
                    cmd.SetGlobalInt(UnityVirtualResolutionId, 0);
                }
            }

            return drawCalls;
        }
    }
}
