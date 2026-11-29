using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.VirtualShadowMap
{
    // Phase 1 & 2: Zero-GC CPU frustum-culled Unity MeshRenderer/SkinnedMeshRenderer rasterizer
    // with Static (Slice 1) / Dynamic (Slice 0) layer separation for both Local VSMs and Directional Clipmaps.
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
        private static readonly int ProjectionIndexId = Shader.PropertyToID("_VSMProjectionIndex");
        private static readonly int ShadowBiasId = Shader.PropertyToID("_ShadowBias");
        private static readonly GlobalKeyword CasterKeyword = GlobalKeyword.Create(
            VirtualShadowMapUnityCasterCompatibility.CasterKeywordName);
        private static readonly ProfilingSampler LocalUnityRasterSampler = new("VSM.LocalUnityRaster");
        private static readonly ProfilingSampler DirUnityRasterSampler = new("VSM.DirectionalUnityRaster");

        private readonly Vector4[] m_FrustumPlanes = new Vector4[6];
        private int[] m_VisibleIndices = new int[64];

        internal int LastStaticDrawCalls { get; private set; }
        internal int LastDynamicDrawCalls { get; private set; }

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

        private int CollectVisibleDirectionalEntries(
            in Matrix4x4 worldToClip,
            VirtualShadowMapUnityCasterCompatibility.UnityLocalCasterEntry[] entries,
            int entryCount,
            int cameraCullingMask)
        {
            if (entries == null || entryCount <= 0)
                return 0;

            ExtractReverseZFrustumPlanes(in worldToClip, m_FrustumPlanes);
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

                Bounds b = renderer.bounds;
                if (!IntersectsFrustumPlanes(m_FrustumPlanes, b.center, b.extents.magnitude))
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
            VirtualShadowMapUnityCasterScene unityScene,
            RTHandle localPhysicalPagePool,
            GraphicsBuffer localPageTable,
            GraphicsBuffer localPageMetadata,
            RTHandle unityRasterDepth,
            int cameraCullingMask,
            bool drawStaticLayer,
            bool fallbackOnly = false)
        {
            LastStaticDrawCalls = 0;
            LastDynamicDrawCalls = 0;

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
            bool runDynamic = dynamicCount > 0;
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
                        unityRasterDepth, pageSize, maxTileSize, uvStartsAtTop, cameraCullingMask,
                        ref stateBound);
                }

                if (runDynamic)
                {
                    LastDynamicDrawCalls = RecordLocalUnityLayer(
                        cmd, registry, startVsmId, projCount,
                        dynamicEntries, dynamicCount,
                        casterLayer: 1, localPhysicalPagePool, localPageTable, localPageMetadata,
                        unityRasterDepth, pageSize, maxTileSize, uvStartsAtTop, cameraCullingMask,
                        ref stateBound);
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
            RTHandle unityRasterDepth,
            int pageSize,
            int maxTileSize,
            bool uvStartsAtTop,
            int cameraCullingMask,
            ref bool stateBound)
        {
            int drawCalls = 0;
            bool layerBound = false;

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
                    cmd.SetGlobalInt(UnityRasterEnabledId, 1);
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
            bool fallbackOnly = false)
        {
            LastStaticDrawCalls = 0;
            LastDynamicDrawCalls = 0;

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
            bool runDynamic = dynamicCount > 0;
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
                        casterLayer: 0, physicalPagePool, unityRasterDepth, shadowBias,
                        resolution, tileSize, tilesPerAxis, uvStartsAtTop, cameraCullingMask, ref stateBound);
                }

                if (runDynamic)
                {
                    LastDynamicDrawCalls = RecordDirectionalUnityLayer(
                        cmd, projections, dynamicEntries, dynamicCount,
                        casterLayer: 1, physicalPagePool, unityRasterDepth, shadowBias,
                        resolution, tileSize, tilesPerAxis, uvStartsAtTop, cameraCullingMask, ref stateBound);
                }

                if (stateBound)
                {
                    cmd.DisableKeyword(CasterKeyword);
                    cmd.SetGlobalInt(UnityRasterEnabledId, 0);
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
            RTHandle unityRasterDepth,
            Vector4 shadowBias,
            int resolution,
            int tileSize,
            int tilesPerAxis,
            bool uvStartsAtTop,
            int cameraCullingMask,
            ref bool stateBound)
        {
            int drawCalls = 0;
            bool layerBound = false;
            int projCount = projections.Count;

            for (int projectionIndex = 0; projectionIndex < projCount; projectionIndex++)
            {
                Matrix4x4 worldToClip = projections.GetWorldToClip(projectionIndex);
                int visibleCount = CollectVisibleDirectionalEntries(in worldToClip, entries, entryCount, cameraCullingMask);
                if (visibleCount == 0)
                    continue;

                if (!stateBound)
                {
                    cmd.SetGlobalInt(UnityPagesPerAxisId, 0);
                    cmd.SetGlobalInt(UnityRasterEnabledId, 1);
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
                for (int tx = 0; tx < tilesPerAxis; tx++)
                {
                    int originX = tx * tileSize;
                    int originY = ty * tileSize;
                    CoreUtils.SetRenderTarget(cmd, unityRasterDepth, ClearFlag.Depth);
                    cmd.SetViewport(new Rect(0, 0, tileSize, tileSize));
                    cmd.SetGlobalMatrix(RasterViewProjectionId,
                        projections.GetRasterMatrix(projectionIndex, resolution, tileSize, originX, originY, uvStartsAtTop));
                    cmd.SetGlobalVector(RasterOriginId, new Vector4(originX, originY, 0, 0));
                    cmd.SetRandomWriteTarget(0, physicalPagePool);
                    for (int v = 0; v < visibleCount; v++)
                    {
                        ref readonly var entry = ref entries[m_VisibleIndices[v]];
                        cmd.DrawRenderer(entry.Renderer, entry.Material, entry.SubmeshIndex, entry.ShadowCasterPassIndex);
                        drawCalls++;
                    }
                    cmd.ClearRandomWriteTargets();
                }
            }

            return drawCalls;
        }
    }
}
