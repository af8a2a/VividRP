// GPU-only production feedback, independent of resident-page pressure.
// [0]: vertices/page EMA bits, effective page budget, recovery age, target vertices.
// [1]: current static/dynamic submitted vertices (float bits), selected pages, completion frame + 1.
// [2]: last completed sample consumed by the controller, for diagnostics.
// [3]: selected static/dynamic pool pages, configured page cap, reserved.
RWStructuredBuffer<uint4> _VSMProductionFeedbackRW;
int _VSMRasterVertexBudget;
int _VSMProductionReset;
uint _VSMProductionDrawMask;
int _VSMProductionAccumulate;

[numthreads(1, 1, 1)]
void VSMUpdateProductionBudget(uint3 id : SV_DispatchThreadID)
{
    uint cap = _VSMPageUpdateBudget > 0
        ? min((uint)_VSMPageUpdateBudget, (uint)_VSMPrototypePhysicalPageCapacity)
        : (uint)_VSMPrototypePhysicalPageCapacity;
    uint target = (uint)max(_VSMRasterVertexBudget, 0);
    uint4 state = _VSMProductionFeedbackRW[0];
    uint4 sample = _VSMProductionFeedbackRW[1];
    bool valid = _VSMProductionReset == 0 && state.w == target
        && _VSMProductionFeedbackRW[3].z == cap
        && sample.w != 0u && sample.w == (uint)_VSMPrototypeFeedbackFrameIndex;
    if (!valid || target == 0u || _VSMPageUpdateBudget <= 0)
        state = uint4(0u, cap, 0u, target);
    else if (sample.z != 0u)
    {
        float measured = (asfloat(sample.x) + asfloat(sample.y)) / (float)sample.z;
        float history = asfloat(state.x);
        if (isfinite(measured) && measured >= 0.0)
        {
            // Follow expensive work immediately; smooth decreases. Empty cache-hit
            // frames never count as free production or cause a recovery burst.
            float cost = history > 0.0 ? max(measured, lerp(history, measured, 0.125)) : measured;
            state.x = asuint(cost);
            state.y = clamp(state.y, 1u, cap);
            float predicted = cost * (float)state.y;
            if (predicted > (float)target * 1.1)
            {
                state.y = clamp((uint)((float)target / max(cost, 1.0)), 1u, cap);
                state.z = 0u;
            }
            else if (predicted < (float)target * 0.75 && state.y < cap)
            {
                if (++state.z >= 8u)
                {
                    uint affordable = cost > 0.0 ? (uint)min((float)cap, (float)target / cost) : cap;
                    state.y = min(min(cap, affordable), state.y + max(1u, state.y / 16u));
                    state.z = 0u;
                }
            }
            else state.z = 0u;
        }
    }
    _VSMProductionFeedbackRW[0] = state;
    _VSMProductionFeedbackRW[2] = valid ? sample : 0u;
    _VSMProductionFeedbackRW[1] = 0u; // An interrupted frame must not become a sample.
    _VSMProductionFeedbackRW[3] = uint4(0u, 0u, cap, 0u);
}

[numthreads(1, 1, 1)]
void VSMCaptureProductionWork(uint3 id : SV_DispatchThreadID)
{
    float vertices = 0.0;
    for (uint draw = 0u; draw < VIVIDRENDERERLISTID_COUNT * 2u; draw++)
    {
        if ((_VSMProductionDrawMask & (1u << draw)) == 0u) continue;
        uint2 args = _VSMPrototypeMeshletPageIndirectArgs.Load2(draw * 16u);
        // Convert before multiplying: large Pmax fan-out can overflow uint32.
        vertices += (float)args.x * (float)args.y;
    }
    if (_VSMProductionAccumulate != 0)
        vertices += asfloat(_VSMProductionFeedbackRW[1][(uint)_VSMPrototypeCasterLayer]);
    _VSMProductionFeedbackRW[1][(uint)_VSMPrototypeCasterLayer] = asuint(vertices);
}

[numthreads(1, 1, 1)]
void VSMCompleteProductionFeedback(uint3 id : SV_DispatchThreadID)
{
    // Only issued after both pools and Finalize; shared page args were captured
    // separately before the next caster layer reused them.
    _VSMProductionFeedbackRW[1].w = (uint)_VSMPrototypeFeedbackFrameIndex + 1u;
}

// 1 keeps the qualified per-page path; larger values enable experimental windows.
int _VSMRasterWindowPages;
// 0 (default): VSMPrototypeResetReceiverFeedback resets PagePressure to 0 (matches unit tests / cold cameras).
// 1: preserves this camera's own converged PagePressure across multi-camera switches while still clearing shared Metadata.z.
int _VSMPreservePagePressureOnReset;
#include "../Culling/VSMPageCulling.hlsl"
#include "../Culling/VSMHZB.hlsl"
#include "../Cache/VSMCacheInvalidation.hlsl"
#if defined(VIVID_VSM_COMPACT_VIEWS)
#include "../Culling/VSMViewCompaction.hlsl"
RWStructuredBuffer<uint> _VSMPageCullDispatchArgsRW;
#endif

uint GetVSMSourceDrawArgsIndex(
    uint cascadeIndex,
    uint rendererListIndex)
{
    return cascadeIndex * VIVIDRENDERERLISTID_COUNT
        + rendererListIndex;
}

uint GetVSMPageDrawArgsAddress(uint rendererListIndex)
{
    return GetIndirectDrawArgsByteAddress(rendererListIndex);
}

bool IsVSMCasterPageRelevant(uint virtualPageIndex)
{
    if (virtualPageIndex >= (uint)_VSMPrototypePageTableEntryCount
        || !VividVSMPageTableIsRenderable(_VSMPrototypePageTable[virtualPageIndex]))
    {
        return false;
    }

    const uint flags = _VSMPrototypePageMetadata[virtualPageIndex].x;
    if ((flags & kVSMPageAllocated) == 0u || (flags & kVSMPageDeferred) != 0u)
        return false;

    return (flags & (_VSMPrototypeCasterLayer == 0 ? kVSMPageDirty : kVSMPageDynamicDirty)) != 0u;
}

[numthreads(64, 1, 1)]
void VSMClearPageCullHierarchy(uint3 id : SV_DispatchThreadID)
{
    uint count = (uint)_VSMProjectionCount * VividVSMHierarchyNodesPerLevel((uint)_VSMPrototypePagesPerAxis);
    if (id.x < count) _VSMPageCullHierarchyRW[id.x] = 0u;
    if (id.x < (uint)_VSMProjectionCount * 2u)
        _VSMUncachedPageRectBoundsRW[id.x] = uint4(_VSMPrototypePagesPerAxis, _VSMPrototypePagesPerAxis, 0u, 0u);
}

// Run after invalidation and budget selection. Each physical owner contributes
// only its allocated flag and its selected (non-deferred) production work.
// All levels are atomically built in one dispatch, after the separate clear.
[numthreads(64, 1, 1)]
void VSMBuildPageCullHierarchy(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)_VSMPrototypePhysicalPageCapacity) return;
    uint owner = _VSMPrototypePhysicalPageOwners[id.x];
    if (owner == 0u || owner > (uint)_VSMPrototypePageTableEntryCount) return;
    uint page = owner - 1u;
    uint4 metadata = _VSMPrototypePageMetadata[page];
    uint entry = _VSMPrototypePageTable[page];
    if (!VividVSMPageTableIsNative(entry)
        || VividVSMPageTableSlot(entry, (uint)_VSMPrototypePhysicalPagesPerRow) != id.x || metadata.y != id.x + 1u
        || (metadata.x & kVSMPageAllocated) == 0u) return;
    uint flags = kVSMPageAllocated;
    if ((metadata.x & kVSMPageDeferred) == 0u)
        flags |= metadata.x & (kVSMPageDirty | kVSMPageDynamicDirty);
    uint2 mask = 0u;
    if ((flags & kVSMPageDynamicDirty) != 0u)
        mask = _VSMReceiverMaskEnabled != 0 ? _VSMPageReceiverMasks[page] : 0xffffffffu;
    uint axis = (uint)_VSMPrototypePagesPerAxis;
    uint level = page / (axis * axis);
    uint2 coord = uint2(page % axis, (page / axis) % axis);
    // UE GenerateHierarchicalPageFlags also reduces UncachedPageRectBounds.
    // Keep layers separate and use only this frame's budget-selected work.
    for (uint layer = 0u; layer < 2u; layer++)
    {
        uint dirtyFlag = layer == 0u ? kVSMPageDirty : kVSMPageDynamicDirty;
        if ((flags & dirtyFlag) == 0u) continue;
        uint boundsIndex = level * 2u + layer;
        InterlockedMin(_VSMUncachedPageRectBoundsRW[boundsIndex].x, coord.x);
        InterlockedMin(_VSMUncachedPageRectBoundsRW[boundsIndex].y, coord.y);
        InterlockedMax(_VSMUncachedPageRectBoundsRW[boundsIndex].z, coord.x);
        InterlockedMax(_VSMUncachedPageRectBoundsRW[boundsIndex].w, coord.y);
    }
    uint hierarchyAxis = VividVSMHierarchyAxis(axis);
    for (uint mip = 0u; (hierarchyAxis >> mip) > 0u; mip++)
    {
        uint address = VividVSMHierarchyAddress(level, coord, mip, axis);
        // Only the thread that first adds a bit must carry it to ancestors.
        // Keep flags and mask deltas independent: unchanged flags do not imply
        // unchanged receiver coverage. The clear/build dispatch boundary and
        // monotonic atomic ORs guarantee that another writer carries old bits.
        uint previous;
        if (flags != 0u)
        {
            InterlockedOr(_VSMPageCullHierarchyRW[address].x, flags, previous);
            flags &= ~previous;
        }
        if (mask.x != 0u)
        {
            InterlockedOr(_VSMPageCullHierarchyRW[address].y, mask.x, previous);
            mask.x &= ~previous;
        }
        if (mask.y != 0u)
        {
            InterlockedOr(_VSMPageCullHierarchyRW[address].z, mask.y, previous);
            mask.y &= ~previous;
        }
        if ((flags | mask.x | mask.y) == 0u || (hierarchyAxis >> mip) == 1u) break;
        // Reduction distributes over OR, so only newly inserted mask bits need
        // to be reduced into this child's quadrant of the parent.
        if (any(mask != 0u)) mask = VividVSMReduceReceiverMask(mask, coord & 1u);
        coord >>= 1u;
    }
}

// Intersect before H-mip selection and page enumeration, like UE's
// VirtualShadowMapClipScreenRect. Preserve the original sub-page footprint.
bool ClipVSMCasterToUncachedPages(uint level, inout uint2 minPage, inout uint2 maxPage,
    inout uint2 minTexel, inout uint2 maxTexel)
{
    if (_VSMUncachedPageRectBoundsEnabled == 0) return true;
    uint4 bounds = _VSMUncachedPageRectBounds[level * 2u + (uint)_VSMPrototypeCasterLayer];
    return VividVSMClipCasterRect(bounds, (uint)_VSMPrototypePageSize,
        minPage, maxPage, minTexel, maxTexel);
}

// At most four H-mip nodes for a rectangle. Positive results are conservative;
// the existing per-page checks still decide which records to submit.
bool VSMCasterHierarchyOverlaps(uint level, uint2 low, uint2 high)
{
    if (_VSMPageCullHierarchyEnabled == 0) return true;
    return VividVSMHierarchyOverlaps(level, (uint)_VSMPrototypePagesPerAxis,
        (uint)_VSMPrototypePageSize, _VSMPrototypeCasterLayer == 0 ? kVSMPageDirty : kVSMPageDynamicDirty,
        _VSMPrototypeCasterLayer != 0 && _VSMReceiverMaskEnabled != 0, low, high);
}

RWStructuredBuffer<uint> _VSMRasterClusterCountsRW;

void RecordVSMRasterClusters(uint draw, uint level, uint count)
{
#if defined(VIVID_VSM_CLUSTER_FEEDBACK)
    if (count != 0u)
        InterlockedAdd(_VSMRasterClusterCountsRW[draw * VIVID_VSM_RASTER_MAX_LEVELS + level], count);
#endif
}

void AppendVSMPageMeshletRequest(
    uint rendererListIndex,
    VividMeshletRenderRequestPacked sourceRequest,
    uint virtualPageIndex,
    uint cascadeIndex)
{
    const uint drawArgsAddress = GetVSMPageDrawArgsAddress(
        rendererListIndex);
    uint localRequestIndex;
    _VSMPrototypeMeshletPageIndirectArgs.InterlockedAdd(
        drawArgsAddress + VIVID_INDIRECT_DRAW_ARGS_INSTANCE_COUNT_OFFSET,
        1u,
        localRequestIndex);
    const uint startInstance = _VSMPrototypeMeshletPageIndirectArgs.Load(
        drawArgsAddress + VIVID_INDIRECT_DRAW_ARGS_START_INSTANCE_OFFSET);
    _VSMPrototypeMeshletPageRequests[startInstance + localRequestIndex] =
        uint4(
            sourceRequest.InstanceID_LOD,
            sourceRequest.MeshletID,
            virtualPageIndex,
            cascadeIndex);
    uint axis = (uint)_VSMPrototypePagesPerAxis;
    RecordVSMRasterClusters(rendererListIndex, virtualPageIndex / (axis * axis), 1u);
}

void AppendVSMLargePageMeshletRequest(uint rendererListIndex,
    VividMeshletRenderRequestPacked sourceRequest, uint level, uint2 minPage, uint2 maxPage, uint clusters)
{
    uint fanout = _VSMPrototypeMeshletRasterPages[0];
    if (fanout == 0u) return;
    uint draw = rendererListIndex + VIVIDRENDERERLISTID_COUNT;
    uint address = GetVSMPageDrawArgsAddress(draw);
    uint firstInstance;
    _VSMPrototypeMeshletPageIndirectArgs.InterlockedAdd(
        address + VIVID_INDIRECT_DRAW_ARGS_INSTANCE_COUNT_OFFSET, fanout, firstInstance);
    uint end = _VSMPrototypeMeshletPageIndirectArgs.Load(address + VIVID_INDIRECT_DRAW_ARGS_START_INSTANCE_OFFSET);
    uint axis = (uint)_VSMPrototypePagesPerAxis;
    _VSMPrototypeMeshletPageRequests[end - 1u - firstInstance / fanout] = uint4(
        sourceRequest.InstanceID_LOD, sourceRequest.MeshletID,
        level * axis * axis + minPage.y * axis + minPage.x,
        level * axis * axis + maxPage.y * axis + maxPage.x);
    // One logical HW cluster per nonempty raster window, as EmitVisibleCluster.
    // The compatibility fanout also submits unrelated windows and padded lanes.
    RecordVSMRasterClusters(draw, level, clusters);
}

// Choose the first relevant page as the unique owner of a fixed-grid window.
// The compact overflow list is bounded by physical page capacity, independent
// of the source meshlet count. Diagnostic mode retains individual pages.
bool GetVSMRasterListPage(uint owner, out uint rasterPage)
{
    rasterPage = 0u;
    if (owner == 0u || !IsVSMCasterPageRelevant(owner - 1u)) return false;
    uint page = owner - 1u;
    rasterPage = page;
    if (_VSMRasterWindowPages <= 1) return true;
    uint axis = (uint)_VSMPrototypePagesPerAxis;
    uint basePage = page / (axis * axis) * axis * axis;
    uint2 coord = uint2(page % axis, (page / axis) % axis);
    uint2 low = coord / VIVID_VSM_RASTER_WINDOW_PAGES * VIVID_VSM_RASTER_WINDOW_PAGES;
    uint2 high = min(low + VIVID_VSM_RASTER_WINDOW_PAGES, axis);
    for (uint y = low.y; y < high.y; y++)
        for (uint x = low.x; x < high.x; x++)
        {
            uint candidate = basePage + y * axis + x;
            if (candidate == page)
            {
                rasterPage = basePage + low.y * axis + low.x;
                return true;
            }
            if (IsVSMCasterPageRelevant(candidate)) return false;
        }
    return false;
}

// Large records retain one fixed instance stride so their record address is
// arithmetic. Use the largest per-clipmap page count, not the sum across all
// clipmaps; each record only visits its own level's list and skips padding.
groupshared uint g_VSMRasterPageCount;
groupshared uint g_VSMRasterLevelCounts[VIVID_VSM_RASTER_MAX_LEVELS];
groupshared uint g_VSMRasterLevelOffsets[VIVID_VSM_RASTER_MAX_LEVELS];

void RunVSMPrepareMeshletPageRequests(uint groupIndex)
{
#if defined(VIVID_VSM_COMPACT_VIEWS)
    if (groupIndex == 0u)
    {
        uint activeCount = VividVSMActiveViewCount();
        uint offset = (uint)_VSMPrototypeCasterLayer * 3u;
        _VSMPageCullDispatchArgsRW[offset] = activeCount == 0u ? 0u : ((uint)_VSMPrototypeSourceRequestsPerCascadeCapacity + 63u) / 64u;
        _VSMPageCullDispatchArgsRW[offset + 1u] = activeCount;
        _VSMPageCullDispatchArgsRW[offset + 2u] = VIVIDRENDERERLISTID_COUNT;
    }
#endif
    if (groupIndex == 0u) g_VSMRasterPageCount = 0u;
    if (groupIndex < VIVID_VSM_RASTER_MAX_LEVELS) g_VSMRasterLevelCounts[groupIndex] = 0u;
    GroupMemoryBarrierWithGroupSync();
    uint pagesPerLevel = (uint)(_VSMPrototypePagesPerAxis * _VSMPrototypePagesPerAxis);
    for (uint slot = groupIndex; slot < (uint)_VSMPrototypePhysicalPageCapacity; slot += 64u)
    {
        uint owner = _VSMPrototypePhysicalPageOwners[slot];
        uint rasterPage;
        if (GetVSMRasterListPage(owner, rasterPage))
        {
            uint level = rasterPage / pagesPerLevel;
            InterlockedAdd(g_VSMRasterLevelCounts[level], 1u);
        }
    }
    GroupMemoryBarrierWithGroupSync();
    if (groupIndex == 0u)
    {
        uint offset = VIVID_VSM_RASTER_PAGE_HEADER_SIZE;
        for (uint level = 0u; level < VIVID_VSM_RASTER_MAX_LEVELS; level++)
        {
            uint count = g_VSMRasterLevelCounts[level];
            g_VSMRasterPageCount = max(g_VSMRasterPageCount, count);
            g_VSMRasterLevelOffsets[level] = offset;
            _VSMPrototypeMeshletRasterPages[1u + level] = count;
            _VSMPrototypeMeshletRasterPages[1u + VIVID_VSM_RASTER_MAX_LEVELS + level] = offset;
            offset += count;
            g_VSMRasterLevelCounts[level] = 0u;
        }
        _VSMPrototypeMeshletRasterPages[0] = g_VSMRasterPageCount;
    }
    GroupMemoryBarrierWithGroupSync();
    for (uint slot = groupIndex; slot < (uint)_VSMPrototypePhysicalPageCapacity; slot += 64u)
    {
        uint owner = _VSMPrototypePhysicalPageOwners[slot];
        uint rasterPage;
        if (GetVSMRasterListPage(owner, rasterPage))
        {
            uint level = rasterPage / pagesPerLevel;
            uint index;
            InterlockedAdd(g_VSMRasterLevelCounts[level], 1u, index);
            index += g_VSMRasterLevelOffsets[level];
            _VSMPrototypeMeshletRasterPages[index] = rasterPage;
        }
    }
    GroupMemoryBarrierWithGroupSync();
    if (groupIndex != 0u) return;

    uint outputStartInstance = 0u;
    for (uint rendererListIndex = 0u;
         rendererListIndex < VIVIDRENDERERLISTID_COUNT;
         rendererListIndex++)
    {
        uint sourceRequestCount = 0u;
        for (uint cascadeIndex = 0u;
             cascadeIndex < (uint)_VSMProjectionCount;
             cascadeIndex++)
        {
            const uint sourceArgsIndex = GetVSMSourceDrawArgsIndex(
                cascadeIndex,
                rendererListIndex);
            const uint sourceArgsAddress = GetIndirectDrawArgsByteAddress(
                sourceArgsIndex);
            sourceRequestCount += _VSMPrototypeSourceMeshletIndirectArgs.Load(
                sourceArgsAddress
                    + VIVID_INDIRECT_DRAW_ARGS_INSTANCE_COUNT_OFFSET);
        }

        const uint outputArgsAddress = GetVSMPageDrawArgsAddress(
            rendererListIndex);
        _VSMPrototypeMeshletPageIndirectArgs.Store4(
            outputArgsAddress,
            uint4(
                VIVID_MAX_MESHLET_INDICES,
                0u,
                0u,
                outputStartInstance));
        outputStartInstance += sourceRequestCount
            * kVSMMaxPagesPerMeshletRequest;
        // Small requests grow from the front; large records grow from the back.
        // A source emits either <= 4 single-page/window records or one large record, never both.
        _VSMPrototypeMeshletPageIndirectArgs.Store4(
            GetVSMPageDrawArgsAddress(rendererListIndex + VIVIDRENDERERLISTID_COUNT),
            uint4(VIVID_MAX_MESHLET_INDICES, 0u, 0u, outputStartInstance));
    }
}

bool GetVSMPageRange(
    VividMeshletRenderRequestPacked sourceRequest,
    uint cascadeIndex,
    out uint2 minPage,
    out uint2 maxPage,
    out uint2 minVirtualTexel,
    out uint2 maxVirtualTexel)
{
    minPage = 0u;
    maxPage = 0u;
    minVirtualTexel = maxVirtualTexel = 0u;
    if (sourceRequest.InstanceID_LOD >= _InstanceDataCount
        || sourceRequest.MeshletID >= _MeshletCount)
    {
        return false;
    }

    float4x4 objectToWorldMatrix;
    float wpoPadWS;
    if (!TryPullInstanceBoundsTransform(
            sourceRequest.InstanceID_LOD,
            objectToWorldMatrix,
            wpoPadWS))
    {
        return false;
    }
    const VividDecodedMeshlet meshlet = PullMeshletData(
        sourceRequest.MeshletID);
    float4 sphereWS = TransformSphere(
        meshlet.BoundingSphere,
        objectToWorldMatrix);
    sphereWS.w += wpoPadWS;
    const uint pagesPerAxis = (uint)max(_VSMPrototypePagesPerAxis, 1);
    const uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
#if defined(VIVID_VSM_AFFINE_BOUNDS)
    VividVSMLocalBounds bounds = VividVSMLoadMeshletBounds(sourceRequest.MeshletID, meshlet.BoundingSphere);
    const float4x4 worldToShadow = _VSMProjections[cascadeIndex].worldToShadow;
    if (!VividVSMProjectLocalBoundsWpo(bounds.center, bounds.extent, bounds.radius, bounds.sphere,
            mul(worldToShadow, objectToWorldMatrix), worldToShadow, wpoPadWS,
            (uint)max(_VSMPrototypeVirtualResolution, 1), minVirtualTexel, maxVirtualTexel)) return false;
#else
    if (!VividVSMProjectCasterSphere(sphereWS, _VSMProjections[cascadeIndex].worldToShadow,
            (uint)max(_VSMPrototypeVirtualResolution, 1), minVirtualTexel, maxVirtualTexel)) return false;
#endif
    minPage = min(minVirtualTexel / pageSize, pagesPerAxis - 1u);
    maxPage = min(maxVirtualTexel / pageSize, pagesPerAxis - 1u);
    return all(maxPage >= minPage);
}

bool VSMCasterOverlapsReceiverMask(uint page, uint2 coord, uint2 low, uint2 high)
{
    return _VSMReceiverMaskEnabled == 0 || _VSMPrototypeCasterLayer == 0
        || VividVSMReceiverMaskOverlapsRect(_VSMPageReceiverMasks[page], coord, low, high,
            (uint)_VSMPrototypePageSize);
}

// Stage at most four nonempty windows locally. Overflow falls back as a whole
// source request: never leave a partial front submission that Finalize could
// mistake for complete page contents. Front and back still share 4 slots/source.
bool TryAppendVSMPageWindows(uint rendererListIndex, VividMeshletRenderRequestPacked sourceRequest,
    uint level, uint2 minPage, uint2 maxPage, uint2 minTexel, uint2 maxTexel, out uint clusterCount)
{
    clusterCount = 0u;
    uint2 windows[kVSMMaxPagesPerMeshletRequest]; // origin page, encoded level/extent
    uint count = 0u;
    uint axis = (uint)_VSMPrototypePagesPerAxis;
    [loop] for (uint y = minPage.y; y <= maxPage.y; y += VIVID_VSM_RASTER_WINDOW_PAGES)
    {
        [loop] for (uint x = minPage.x; x <= maxPage.x; x += VIVID_VSM_RASTER_WINDOW_PAGES)
        {
            uint2 low = uint2(x, y);
            uint2 high = min(low + VIVID_VSM_RASTER_WINDOW_PAGES - 1u, maxPage);
            bool nonempty = false;
            uint2 clippedLow = high, clippedHigh = low;
            [loop] for (uint py = low.y; py <= high.y; py++)
            {
                [loop] for (uint px = low.x; px <= high.x; px++)
                {
                    uint page = level * axis * axis + py * axis + px;
                    if (IsVSMCasterPageRelevant(page)
                        && VSMCasterOverlapsReceiverMask(page, uint2(px, py), minTexel, maxTexel))
                    {
                        nonempty = true;
                        clippedLow = min(clippedLow, uint2(px, py));
                        clippedHigh = max(clippedHigh, uint2(px, py));
                    }
                }
            }
            if (!nonempty) continue;
#if !defined(VIVID_VSM_CLUSTER_FEEDBACK)
            if (count == kVSMMaxPagesPerMeshletRequest) return false;
#endif
            if (count < kVSMMaxPagesPerMeshletRequest)
                windows[count] = uint2(level * axis * axis + clippedLow.y * axis + clippedLow.x,
                    VividVSMEncodePageWindow(level, clippedHigh - clippedLow + 1u));
            count++;
        }
    }
    clusterCount = count;
    if (count > kVSMMaxPagesPerMeshletRequest) return false;
    for (uint i = 0u; i < count; i++)
        AppendVSMPageMeshletRequest(rendererListIndex, sourceRequest, windows[i].x, windows[i].y);
    return true;
}

void ProcessVSMPageMeshlet(VividMeshletRenderRequestPacked sourceRequest,
    uint cascadeIndex, uint rendererListIndex, bool post)
{
    uint2 minPage;
    uint2 maxPage;
    uint2 minTexel, maxTexel;
    if (!GetVSMPageRange(
            sourceRequest,
            cascadeIndex,
            minPage,
            maxPage, minTexel, maxTexel))
    {
        return;
    }

    if (!ClipVSMCasterToUncachedPages(cascadeIndex, minPage, maxPage, minTexel, maxTexel)) return;
    if (!VSMCasterHierarchyOverlaps(cascadeIndex, minTexel, maxTexel)) return;

#if defined(VIVID_VSM_SHADOW_HZB)
    if (VSMHZBOccluded(sourceRequest, cascadeIndex, !post))
    {
        if (!post)
        {
            uint index;
            _VSMHZBDeferredArgs.InterlockedAdd(12u, 1u, index);
            _VSMHZBDeferred[index] = uint4(sourceRequest.InstanceID_LOD, sourceRequest.MeshletID,
                cascadeIndex, rendererListIndex);
            _VSMHZBDeferredArgs.InterlockedMax(0u, (index + 64u) / 64u);
        }
        return;
    }
    if (post) _VSMHZBDeferredArgs.InterlockedAdd(16u, 1u);
#endif
    const uint pagesPerAxis = (uint)max(_VSMPrototypePagesPerAxis, 1);
    const uint pagesPerCascade = pagesPerAxis * pagesPerAxis;
    const uint coveredPageCount = (maxPage.x - minPage.x + 1u)
        * (maxPage.y - minPage.y + 1u);
    // Match NaniteClusterCulling: all sizes use 4x4 windows, clipped to
    // renderable pages. A source is staged completely before any append.
    // Explicit branch: HLSL logical operators do not short-circuit UAV writes.
    [branch] if (_VSMRasterWindowPages > 1)
    {
        uint clusters;
        if (TryAppendVSMPageWindows(rendererListIndex, sourceRequest, cascadeIndex,
                minPage, maxPage, minTexel, maxTexel, clusters)) return;
        // A failed staged append already found more than four nonempty windows.
        AppendVSMLargePageMeshletRequest(rendererListIndex, sourceRequest, cascadeIndex, minPage, maxPage, clusters);
        return;
    }
    if (coveredPageCount > kVSMMaxPagesPerMeshletRequest)
    {
        uint clusters = 0u;
        for (uint pageY = minPage.y; pageY <= maxPage.y; pageY++)
        {
            for (uint pageX = minPage.x; pageX <= maxPage.x; pageX++)
            {
                const uint virtualPageIndex = cascadeIndex
                        * pagesPerCascade
                    + pageY * pagesPerAxis
                    + pageX;
                if (!IsVSMCasterPageRelevant(virtualPageIndex)
                    || !VSMCasterOverlapsReceiverMask(virtualPageIndex, uint2(pageX, pageY), minTexel, maxTexel))
                    continue;

                clusters++;
#if !defined(VIVID_VSM_CLUSTER_FEEDBACK)
                AppendVSMLargePageMeshletRequest(rendererListIndex, sourceRequest, cascadeIndex, minPage, maxPage, clusters);
                return;
#endif
            }
        }
        if (clusters != 0u)
            AppendVSMLargePageMeshletRequest(rendererListIndex, sourceRequest, cascadeIndex, minPage, maxPage, clusters);
        return;
    }

    for (uint pageY = minPage.y; pageY <= maxPage.y; pageY++)
    {
        for (uint pageX = minPage.x; pageX <= maxPage.x; pageX++)
        {
            const uint virtualPageIndex = cascadeIndex * pagesPerCascade
                + pageY * pagesPerAxis
                + pageX;
            if (!IsVSMCasterPageRelevant(virtualPageIndex)
                || !VSMCasterOverlapsReceiverMask(virtualPageIndex, uint2(pageX, pageY), minTexel, maxTexel))
                continue;

            AppendVSMPageMeshletRequest(
                rendererListIndex,
                sourceRequest,
                virtualPageIndex,
                cascadeIndex);
        }
    }
}

void RunVSMCullMeshletsToPages(uint3 dispatchThreadID)
{
    const uint localRequestIndex = dispatchThreadID.x;
#if defined(VIVID_VSM_COMPACT_VIEWS)
    uint cascadeIndex;
    if (!VividVSMResolveActiveView(dispatchThreadID.y, cascadeIndex)) return;
#else
    const uint cascadeIndex = dispatchThreadID.y;
#endif
    const uint rendererListIndex = dispatchThreadID.z;
    if (localRequestIndex
            >= (uint)_VSMPrototypeSourceRequestsPerCascadeCapacity
        || cascadeIndex >= (uint)_VSMProjectionCount
        || rendererListIndex >= VIVIDRENDERERLISTID_COUNT)
    {
        return;
    }

    const uint sourceArgsIndex = GetVSMSourceDrawArgsIndex(
        cascadeIndex,
        rendererListIndex);
    const uint sourceArgsAddress = GetIndirectDrawArgsByteAddress(
        sourceArgsIndex);
    const uint sourceRequestCount =
        _VSMPrototypeSourceMeshletIndirectArgs.Load(
            sourceArgsAddress
                + VIVID_INDIRECT_DRAW_ARGS_INSTANCE_COUNT_OFFSET);
    if (localRequestIndex >= sourceRequestCount)
        return;

    const uint sourceStartInstance =
        _VSMPrototypeSourceMeshletIndirectArgs.Load(
            sourceArgsAddress
                + VIVID_INDIRECT_DRAW_ARGS_START_INSTANCE_OFFSET);
    const VividMeshletRenderRequestPacked sourceRequest =
        _VSMPrototypeSourceMeshletRequests[
            sourceStartInstance + localRequestIndex];

    ProcessVSMPageMeshlet(sourceRequest, cascadeIndex, rendererListIndex, false);
}

#if defined(VIVID_VSM_SHADOW_HZB)
[numthreads(64, 1, 1)]
void VSMPostCullMeshletsToPagesHZB(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= _VSMHZBDeferredArgs.Load(12u)) return;
    uint4 item = _VSMHZBDeferred[id.x];
    VividMeshletRenderRequestPacked request;
    request.InstanceID_LOD = item.x;
    request.MeshletID = item.y;
    ProcessVSMPageMeshlet(request, item.z, item.w, true);
}
#endif

void UpdateVSMPagePressure(bool reset)
{
#if defined(VIVID_VSM_UE_ALLOCATION)
    // UE CacheManager: signed available-list underflow includes failed requests.
    // GPU feedback is consumed on the next render instead of CPU readback latency.
    uint4 state = _VSMPagePressureRW[0];
    uint4 detail = _VSMPagePressureRW[1];
    float previous = asfloat(state.x), bias = previous;
    uint frame = (uint)_VSMPrototypeFeedbackFrameIndex;
    if (reset || _VSMReceiverQuality.x < 1.5 || detail.w != asuint(_VSMReceiverQuality.y))
    {
        state = 0u; detail = 0u; bias = 0.0;
    }
    else
    {
        float allocation = (float)state.z / max((float)_VSMPrototypePhysicalPageCapacity, 1.0);
        float target = max(0.0, previous + log2(max(allocation / 0.85, 1e-20)));
        if (allocation > 0.85)
        {
            state.y = frame;
            bias = lerp(bias, target, 0.5);
        }
        else if (frame - state.y > 10u) bias = lerp(bias, target, 0.1);
    }
    state.x = asuint(clamp(bias, 0.0, 2.0));
    detail.zw = uint2(asuint(previous), asuint(_VSMReceiverQuality.y));
    _VSMPagePressureRW[0] = state;
    _VSMPagePressureRW[1] = detail;
    _VSMPagePressureRW[2] = 0u;
#else
    uint4 state = _VSMPagePressureRW[0];
    uint4 detail = _VSMPagePressureRW[1];
    uint4 recovery = _VSMPagePressureRW[2];
    float previous = asfloat(state.x);
    float bias = previous;
    uint age = state.y;
    // A new producer, changed target, disabled policy or recreated pool starts
    // with no inherited demand. Never feed retained cache occupancy into control.
    if (reset || _VSMReceiverQuality.x < 1.5 || detail.w != asuint(_VSMReceiverQuality.y))
    {
        state = 0u;
        detail = 0u;
        recovery = 0u;
        bias = 0;
        age = 0u;
    }
    else if (state.z > 0u)
    {
        float pressure = (float)state.z / max((float)_VSMPrototypePhysicalPageCapacity, 1.0);
        if (state.w > 0u || pressure > 0.95)
        {
            float priorBias = asfloat(detail.z);
            if (bias < priorBias && recovery.w > 0u)
            {
                // A finer-level probe crossed a discrete page-demand step.
                // Restore the last feasible choice and remember its demand ratio.
                recovery.xyz = uint3(detail.z, recovery.w, state.z);
                bias = priorBias;
            }
            else
                bias += clamp(0.5 * log2(max(pressure / 0.85, 1.0)), 1.0 / 32.0, 1.0 / 8.0);
            age = 0u;
        }
        else if (pressure < 0.85)
        {
            bool atBoundary = recovery.z > 0u && bias <= asfloat(recovery.x);
            float predictedDemand = (float)recovery.z * state.z / max((float)recovery.y, 1.0);
            if (atBoundary && predictedDemand > 0.90 * _VSMPrototypePhysicalPageCapacity)
                age = 0u;
            else
            {
                if (atBoundary) recovery.xyz = 0u;
                age = min(age + 1u, 60u);
                if (age == 60u)
                    bias = max(bias - 1.0 / 64.0, recovery.z > 0u ? asfloat(recovery.x) : 0.0);
            }
        }
        else age = 0u;
    }
    else age = 0u; // No receivers is not evidence that finer demand fits.
    state.xy = uint2(asuint(clamp(bias, 0.0, max((float)_VSMProjectionCount - 1.0, 0.0))), age);
    detail.zw = uint2(asuint(previous), asuint(_VSMReceiverQuality.y));
    recovery.w = state.z;
    _VSMPagePressureRW[0] = state;
    _VSMPagePressureRW[1] = detail;
    _VSMPagePressureRW[2] = recovery;
#endif
}

[numthreads(64, 1, 1)]
void VSMPrototypeClearReceiverRequests(uint3 id : SV_DispatchThreadID)
{
    if (id.x == 0u) UpdateVSMPagePressure(false);
    if (id.x < (uint)_VSMPrototypePageTableEntryCount)
    {
        _VSMPageRequestFlags[id.x] = 0u;
        if (_VSMReceiverMaskEnabled != 0) _VSMPageReceiverMasks[id.x] = 0u;
    }
}

[numthreads(64, 1, 1)]
void VSMPrototypeResetReceiverFeedback(uint3 dispatchThreadID : SV_DispatchThreadID)
{
    if (dispatchThreadID.x == 0u) UpdateVSMPagePressure(_VSMPreservePagePressureOnReset == 0);
    uint virtualPageIndex = dispatchThreadID.x;
    if (virtualPageIndex >= (uint)_VSMPrototypePageTableEntryCount)
        return;

    _VSMPageRequestFlags[virtualPageIndex] = 0u;
    if (_VSMReceiverMaskEnabled != 0) _VSMPageReceiverMasks[virtualPageIndex] = 0u;
    // A different camera's same-frame requests must not survive as either
    // receiver demand or eviction protection. Keep depth/cache ownership intact.
    _VSMPrototypePageMetadata[virtualPageIndex].z = 0u;
}

// Update cached virtual addresses in physical-slot order, matching UE's
// UpdatePhysicalPageAddresses. Depth texels never move. Preserve all metadata
// (including dirty/deferred flags, request age and debug state) for retained pages.
[numthreads(64, 1, 1)]
void VSMUpdatePhysicalPageAddresses(uint3 id : SV_DispatchThreadID)
{
    uint slot = id.x;
    if (slot >= (uint)_VSMPrototypePhysicalPageCapacity) return;
    uint owner = _VSMPrototypePhysicalPageOwners[slot];
    uint nextOwner = 0u;
    uint4 metadata = 0u;
    if (owner != 0u)
    {
        uint source = owner - 1u;
        uint axis = (uint)_VSMPrototypePagesPerAxis;
        uint perLevel = axis * axis;
        uint level = source / perLevel;
        uint page = source % perLevel;
        int4 remap = _VSMProjectionRemap[level];
        // A different clipmap may have scrolled. Unchanged levels keep their
        // native mappings and metadata without a clear/scatter round trip.
        if (all(remap.xyz == 0)) return;
        // CPU delta is current origin minus previous origin, so an old page's
        // address moves by -delta (the inverse of the former destination gather).
        int2 destXY = int2(page % axis, page / axis) - remap.xy;
        if (remap.z == 0 && all(destXY >= 0) && all(destXY < (int)axis))
        {
            nextOwner = level * perLevel + (uint)destXY.y * axis + (uint)destXY.x + 1u;
            metadata = _VSMPrototypePageMetadata[source];
        }
        // Owners are unique. Clear only this slot's source AFTER reading it;
        // destination scatter is a separate dispatch, so translations cannot
        // overwrite another slot's unread metadata. Aliases are never owners.
        _VSMPrototypeWritablePageTable[source] = 0u;
        _VSMPrototypePageMetadata[source] = 0u;
    }
    _VSMRemapPageMetadata[slot] = metadata;
    _VSMPrototypePhysicalPageOwners[slot] = nextOwner;
}

[numthreads(64, 1, 1)]
void VSMClearVirtualPageMappings(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)_VSMPrototypePageTableEntryCount) return;
    // Unmapped pages have no persistent cache state. Current receiver demand
    // is generated after layout recording, independently of previous requests.
    _VSMPrototypeWritablePageTable[id.x] = 0u;
    _VSMPrototypePageMetadata[id.x] = 0u;
}

[numthreads(64, 1, 1)]
void VSMRemapPages(uint3 id : SV_DispatchThreadID)
{
    uint slot = id.x;
    if (slot >= (uint)_VSMPrototypePhysicalPageCapacity) return;
    uint owner = _VSMPrototypePhysicalPageOwners[slot];
    if (owner == 0u) return;
    uint axis = (uint)_VSMPrototypePagesPerAxis;
    uint level = (owner - 1u) / (axis * axis);
    if (all(_VSMProjectionRemap[level].xyz == 0)) return;
    // Translation is one-to-one within each level; retained owners cannot collide.
    _VSMPrototypeWritablePageTable[owner - 1u] = VividVSMEncodeNativePage(slot, (uint)_VSMPrototypePhysicalPagesPerRow, true);
    _VSMPrototypePageMetadata[owner - 1u] = _VSMRemapPageMetadata[slot];
}

// Each word has one writer. Dispatch across the complete table rather than
// making one group process every virtual page before serial allocation.
#if defined(VIVID_VSM_ALLOCATION_SUMMARY_WRITE)
// requested, essential, primary, missing; one entry per prepare group
RWStructuredBuffer<uint4> _VSMAllocationSummary;
groupshared uint4 g_VSMPrepareSummary[64];
#elif defined(VIVID_VSM_ALLOCATION_SUMMARY)
StructuredBuffer<uint4> _VSMAllocationSummary;
#endif

void RunVSMPrepareAllocation(uint3 dispatchThreadID)
{
    uint pageCount = (uint)_VSMPrototypePageTableEntryCount;
    uint levelCount = (uint)max(_VSMProjectionCount, 1);
    uint pagesPerLevel = pageCount / levelCount;
    uint wordCount = (pageCount + 31u) / 32u;
#if defined(VIVID_VSM_ALLOCATION_SUMMARY_WRITE)
    uint4 summary = 0u;
#endif
    // Consume this camera's freshly marked demand once per virtual page. Marking
    // never touches resident metadata; this unique writer stamps LRU age before
    // the allocator builds its victim order. Requests remain intact for work/debug.
    if (dispatchThreadID.x < wordCount)
    {
        uint word = dispatchThreadID.x;
        uint requests = 0u;
        for (uint bit = 0u; bit < 32u && word * 32u + bit < pageCount; bit++)
        {
            uint index = word * 32u + bit;
            uint page = (levelCount - 1u - index / pagesPerLevel) * pagesPerLevel + index % pagesPerLevel;
            uint4 metadata = _VSMPrototypePageMetadata[page];
            uint flags = _VSMPageRequestFlags[page];
            metadata.w = metadata.x;
            if ((flags & kVSMPageRequested) != 0u)
            {
                metadata.z = (uint)_VSMPrototypeFeedbackFrameIndex;
                requests |= 1u << bit;
#if defined(VIVID_VSM_ALLOCATION_SUMMARY_WRITE)
                summary += uint4(1u, VSMPageRequestPriority(flags) < 3u ? 1u : 0u,
                    (flags & kVSMPagePrimaryRequested) != 0u ? 1u : 0u,
                    (metadata.x & kVSMPageAllocated) == 0u ? 1u : 0u);
#endif
                // Static pages remain complete. Dynamic cache reuse requires
                // every currently requested cell to have completed production.
                if (_VSMReceiverMaskEnabled != 0 && (metadata.x & kVSMPageAllocated) != 0u)
                {
                    bool covered = metadata.y > 0u && metadata.y <= (uint)_VSMPrototypePhysicalPageCapacity;
                    if (covered) covered = VividVSMReceiverMaskContains(
                        _VSMPhysicalReceiverMasks[metadata.y - 1u], _VSMPageReceiverMasks[page]);
                    if (!covered) metadata.x = (metadata.x | kVSMPageDynamicDirty) & ~kVSMPageCached;
                }
            }
            _VSMPrototypePageMetadata[page] = metadata;
        }
        _VSMAllocationRequests[word] = requests;
    }
#if defined(VIVID_VSM_ALLOCATION_SUMMARY_WRITE)
    // Padded lanes still participate; every entry is overwritten this frame.
    uint lane = dispatchThreadID.x & 63u;
    g_VSMPrepareSummary[lane] = summary;
    GroupMemoryBarrierWithGroupSync();
    for (uint stride = 32u; stride > 0u; stride >>= 1u)
    {
        if (lane < stride) g_VSMPrepareSummary[lane] += g_VSMPrepareSummary[lane + stride];
        GroupMemoryBarrierWithGroupSync();
    }
    if (lane == 0u) _VSMAllocationSummary[dispatchThreadID.x / 64u] = g_VSMPrepareSummary[0];
#endif
}

[numthreads(64, 1, 1)]
void VSMPrototypePrepareAllocation(uint3 id : SV_DispatchThreadID) { RunVSMPrepareAllocation(id); }
#if defined(VIVID_VSM_ALLOCATION_SUMMARY_WRITE)
[numthreads(64, 1, 1)]
void VSMPrepareAllocationCached(uint3 id : SV_DispatchThreadID) { RunVSMPrepareAllocation(id); }
#endif

// Free slots first, then lower-value demand, oldest age and physical slot.
// This is the original victim order, sorted once instead of scanning the pool
// on every miss. New allocations are protected by coarse-to-fine role order.
groupshared uint4 g_VSMAllocationSlots[1024];
bool VSMAllocationKeyLess(uint4 a, uint4 b)
{
    return a.x < b.x || (a.x == b.x && (a.y < b.y || (a.y == b.y && a.z < b.z)));
}

// One group preserves allocation order while parallelizing request gathering and
// page writes. A batch contains only one role/level: none of its existing owners
// can be a victim, so its page writes cannot race another lane's eviction.
groupshared uint g_VSMRequestPrefix[64];
groupshared uint g_VSMRequestPages[2048];
groupshared uint g_VSMMissingRequest[64];
groupshared uint g_VSMAssignedSlot[64];
groupshared uint g_VSMSlotCursor;
groupshared uint4 g_VSMAllocationCounts[64];
groupshared uint4 g_VSMAllocationPressure[64];

void RunVSMAllocation(uint3 dispatchThreadID)
{
    uint lane = dispatchThreadID.x;
    uint capacity = (uint)_VSMPrototypePhysicalPageCapacity;
#if defined(VIVID_VSM_ALLOCATION_SUMMARY)
    uint4 summary = 0u;
    uint summaryCount = ((uint)_VSMPrototypePageTableEntryCount + 2047u) / 2048u;
    for (uint group = lane; group < summaryCount; group += 64u) summary += _VSMAllocationSummary[group];
    g_VSMAllocationPressure[lane] = summary;
    GroupMemoryBarrierWithGroupSync();
    for (uint stride = 32u; stride > 0u; stride >>= 1u)
    {
        if (lane < stride) g_VSMAllocationPressure[lane] += g_VSMAllocationPressure[lane + stride];
        GroupMemoryBarrierWithGroupSync();
    }
    summary = g_VSMAllocationPressure[0];
    if (summary.w == 0u)
    {
        // No slot can be evicted or assigned when every request is resident.
        // Prepare has already stamped age/debug state and validated receiver masks.
        uint residentCount = 0u;
        for (uint slot = lane; slot < capacity; slot += 64u)
            residentCount += _VSMPrototypePhysicalPageOwners[slot] != 0u ? 1u : 0u;
        g_VSMAllocationCounts[lane] = uint4(residentCount, 0u, 0u, 0u);
        GroupMemoryBarrierWithGroupSync();
        for (uint stride = 32u; stride > 0u; stride >>= 1u)
        {
            if (lane < stride) g_VSMAllocationCounts[lane] += g_VSMAllocationCounts[lane + stride];
            GroupMemoryBarrierWithGroupSync();
        }
        if (lane == 0u)
        {
            _VSMPrototypeAllocatorCounters[0] = g_VSMAllocationCounts[0].x;
            _VSMPrototypeAllocatorCounters[1] = summary.x;
            _VSMPrototypeAllocatorCounters[2] = 0u;
            _VSMPrototypeAllocatorCounters[3] = 0u;
            uint4 pressure = _VSMPagePressureRW[0]; pressure.zw = uint2(summary.y, 0u);
            _VSMPagePressureRW[0] = pressure;
            uint4 detail = _VSMPagePressureRW[1]; detail.xy = summary.zz;
            _VSMPagePressureRW[1] = detail;
        }
        return;
    }
    // Misses may evict finer/lower-priority requests, making them missing later.
    // Keep the complete ordered request walk in that case, not just initial misses.
#endif
    uint sortCount = 1u;
    while (sortCount < capacity) sortCount <<= 1u;
    uint4 counts = 0u; // allocated, requested, newly allocated, overflow
    uint4 pressureCounts = 0u; // essential demand/misses, primary demand/resident
    for (uint slot = lane; slot < sortCount; slot += 64u)
    {
        uint4 key = uint4(0xffffffffu, 0u, slot, 0u);
        if (slot < capacity)
        {
            uint owner = _VSMPrototypePhysicalPageOwners[slot];
            key = uint4(0u, 0u, slot, owner);
            if (owner != 0u)
            {
                counts.x++;
                uint4 metadata = _VSMPrototypePageMetadata[owner - 1u];
                uint flags = _VSMPageRequestFlags[owner - 1u];
                bool current = (flags & kVSMPageRequested) != 0u;
                key.xy = uint2(current ? 5u - VSMPageRequestPriority(flags) : 1u, metadata.z);
            }
        }
        g_VSMAllocationSlots[slot] = key;
    }
    if (lane == 0u) g_VSMSlotCursor = 0u;
    GroupMemoryBarrierWithGroupSync();
    for (uint width = 2u; width <= sortCount; width <<= 1u)
    {
        for (uint distance = width >> 1u; distance > 0u; distance >>= 1u)
        {
            for (uint slot = lane; slot < sortCount; slot += 64u)
            {
                uint partner = slot ^ distance;
                if (partner > slot)
                {
                    uint4 a = g_VSMAllocationSlots[slot], b = g_VSMAllocationSlots[partner];
                    if (((slot & width) == 0u) ? VSMAllocationKeyLess(b, a) : VSMAllocationKeyLess(a, b))
                    {
                        g_VSMAllocationSlots[slot] = b;
                        g_VSMAllocationSlots[partner] = a;
                    }
                }
            }
            GroupMemoryBarrierWithGroupSync();
        }
    }

    uint pageCount = (uint)_VSMPrototypePageTableEntryCount;
    uint levelCount = (uint)max(_VSMProjectionCount, 1);
    uint pagesPerLevel = pageCount / levelCount;
    for (uint phase = 0u; phase < 4u; phase++)
    for (uint orderedLevel = 0u; orderedLevel < levelCount; orderedLevel++)
    {
        uint level = levelCount - 1u - orderedLevel;
        uint levelStart = orderedLevel * pagesPerLevel;
        uint levelEnd = levelStart + pagesPerLevel;
        uint firstWord = levelStart / 32u;
        uint endWord = (levelEnd + 31u) / 32u;
        for (uint first = firstWord; first < endWord; first += 64u)
        {
            uint word = first + lane;
            uint requests = word < endWord ? _VSMAllocationRequests[word] : 0u;
            uint matching = 0u;
            while (requests != 0u)
            {
                uint bit = (uint)firstbitlow(requests);
                requests &= requests - 1u;
                uint index = word * 32u + bit;
                // A word may span levels in small diagnostic layouts.
                if (index < levelStart || index >= levelEnd) continue;
                uint page = level * pagesPerLevel + index - levelStart;
                uint flags = _VSMPageRequestFlags[page];
                if ((flags & kVSMPageRequested) != 0u && VSMPageRequestPriority(flags) == phase)
                    matching |= 1u << bit;
            }

            // Stable inclusive scan: word order then ascending bit order is the
            // original coarse-to-fine request order, independent of wave size.
            uint count = countbits(matching);
            g_VSMRequestPrefix[lane] = count;
            GroupMemoryBarrierWithGroupSync();
            for (uint offset = 1u; offset < 64u; offset <<= 1u)
            {
                uint add = lane >= offset ? g_VSMRequestPrefix[lane - offset] : 0u;
                GroupMemoryBarrierWithGroupSync();
                g_VSMRequestPrefix[lane] += add;
                GroupMemoryBarrierWithGroupSync();
            }
            uint output = g_VSMRequestPrefix[lane] - count;
            uint batchCount = g_VSMRequestPrefix[63];
            while (matching != 0u)
            {
                uint bit = (uint)firstbitlow(matching);
                matching &= matching - 1u;
                g_VSMRequestPages[output++] = level * pagesPerLevel + word * 32u + bit - levelStart;
            }
            GroupMemoryBarrierWithGroupSync();

            for (uint batch = 0u; batch < batchCount; batch += 64u)
            {
                bool active = batch + lane < batchCount;
                uint page = active ? g_VSMRequestPages[batch + lane] : 0u;
                uint4 metadata = 0u;
                if (active) metadata = _VSMPrototypePageMetadata[page];
                g_VSMMissingRequest[lane] = active && (metadata.x & kVSMPageAllocated) == 0u ? 1u : 0u;
                g_VSMAssignedSlot[lane] = capacity;
                GroupMemoryBarrierWithGroupSync();
                if (lane == 0u)
                {
                    // Only matching remains ordered. The cursor consumes at
                    // most capacity candidates in the entire dispatch.
                    for (uint request = 0u; request < min(64u, batchCount - batch)
                            && g_VSMSlotCursor < capacity; request++)
                    {
                        if (g_VSMMissingRequest[request] == 0u) continue;
                        while (g_VSMSlotCursor < capacity)
                        {
                            uint sortedSlot = g_VSMSlotCursor++;
                            uint4 candidate = g_VSMAllocationSlots[sortedSlot];
                            if (candidate.w != 0u)
                            {
                                uint priority = 5u - candidate.x;
                                uint ownerLevel = (candidate.w - 1u) / pagesPerLevel;
                                if (priority < phase || (priority == phase && ownerLevel >= level)) continue;
                            }
                            g_VSMAssignedSlot[request] = sortedSlot;
                            break;
                        }
                    }
                }
                GroupMemoryBarrierWithGroupSync();
                if (active)
                {
                    counts.y++;
                    if (phase < 3u) pressureCounts.x++;
                    bool primary = (_VSMPageRequestFlags[page] & kVSMPagePrimaryRequested) != 0u;
                    if (primary) pressureCounts.z++;
                    if (g_VSMMissingRequest[lane] != 0u)
                    {
                        uint sortedSlot = g_VSMAssignedSlot[lane];
                        if (sortedSlot < capacity)
                        {
                            uint4 candidate = g_VSMAllocationSlots[sortedSlot];
                            if (candidate.w != 0u)
                            {
                                uint evicted = candidate.w - 1u;
                                uint4 evictedMetadata = _VSMPrototypePageMetadata[evicted];
                                evictedMetadata.x = 0u;
                                evictedMetadata.y = 0u;
                                evictedMetadata.w = kVSMPageDebugEvicted;
                                _VSMPrototypePageMetadata[evicted] = evictedMetadata;
                                _VSMPrototypeWritablePageTable[evicted] = 0u;
                            }
                            else counts.x++;
                            uint encoded = candidate.z + 1u;
                            metadata.x = (metadata.x | kVSMPageAllocated | kVSMPageDirty
                                | kVSMPageDynamicDirty | kVSMPageStatic | kVSMPageDynamic) & ~kVSMPageCached;
                            metadata.y = encoded;
                            metadata.w = metadata.x;
                            _VSMPrototypeWritablePageTable[page] = VividVSMEncodeNativePage(candidate.z, (uint)_VSMPrototypePhysicalPagesPerRow, true);
                            _VSMPrototypePhysicalPageOwners[candidate.z] = page + 1u;
                            if (_VSMReceiverMaskEnabled != 0) _VSMPhysicalReceiverMasks[candidate.z] = 0u;
                            counts.z++;
                        }
                        else
                        {
                            counts.w++;
                            if (phase < 3u) pressureCounts.y++;
                            metadata.w |= kVSMPageDebugOverflow;
                        }
                    }
                    if (primary && (metadata.x & kVSMPageAllocated) != 0u) pressureCounts.w++;
                    _VSMPrototypePageMetadata[page] = metadata;
                }
                // Later roles/levels must see evictions before loading metadata.
                AllMemoryBarrierWithGroupSync();
            }
        }
    }
    g_VSMAllocationCounts[lane] = counts;
    g_VSMAllocationPressure[lane] = pressureCounts;
    GroupMemoryBarrierWithGroupSync();
    for (uint stride = 32u; stride > 0u; stride >>= 1u)
    {
        if (lane < stride)
        {
            g_VSMAllocationCounts[lane] += g_VSMAllocationCounts[lane + stride];
            g_VSMAllocationPressure[lane] += g_VSMAllocationPressure[lane + stride];
        }
        GroupMemoryBarrierWithGroupSync();
    }
    if (lane == 0u)
    {
        counts = g_VSMAllocationCounts[0];
        for (uint i = 0u; i < 4u; i++) _VSMPrototypeAllocatorCounters[i] = counts[i];
        uint4 pressure = _VSMPagePressureRW[0];
        pressure.zw = g_VSMAllocationPressure[0].xy;
        _VSMPagePressureRW[0] = pressure;
        uint4 detail = _VSMPagePressureRW[1];
        detail.xy = g_VSMAllocationPressure[0].zw;
        _VSMPagePressureRW[1] = detail;
    }
}

[numthreads(64, 1, 1)]
void VSMPrototypeAllocatePages(uint3 id : SV_DispatchThreadID) { RunVSMAllocation(id); }

#if defined(VIVID_VSM_ALLOCATION_SUMMARY)
[numthreads(64, 1, 1)]
void VSMAllocatePagesCached(uint3 id : SV_DispatchThreadID) { RunVSMAllocation(id); }
#endif

[numthreads(64, 1, 1)]
void VSMPrototypeMarkAllAllocatedPagesDirty(
    uint3 dispatchThreadID : SV_DispatchThreadID)
{
    uint virtualPageIndex = dispatchThreadID.x;
    if (virtualPageIndex >= (uint)_VSMPrototypePageTableEntryCount)
        return;

    uint4 metadata = _VSMPrototypePageMetadata[virtualPageIndex];
    if ((metadata.x & kVSMPageAllocated) == 0u)
        return;

    metadata.x = (metadata.x | kVSMPageDirty) & ~kVSMPageCached;
    _VSMPrototypePageMetadata[virtualPageIndex] = metadata;
}

[numthreads(64, 1, 1)]
void VSMPrototypeMarkDynamicPagesDirty(uint3 id : SV_DispatchThreadID)
{
    if (id.x < (uint)_VSMPrototypePageTableEntryCount
        && (_VSMPrototypePageMetadata[id.x].x & kVSMPageAllocated) != 0u)
        _VSMPrototypePageMetadata[id.x].x |= kVSMPageDynamicDirty;
}

void InvalidateVSMPageBounds(uint3 boundsID, uint dirtyMask, uint lane, uint stride)
{
    const uint boundsIndex = boundsID.x;
    const uint cascadeIndex = boundsID.y;
    if (boundsIndex >= (uint)_VSMPrototypeStaticInvalidationBoundsCount
        || cascadeIndex >= (uint)_VSMProjectionCount)
    {
        return;
    }

    const VSMPrototypeStaticInvalidationBounds invalidation =
        _VSMPrototypeStaticInvalidationBounds[boundsIndex];
    float2 minimumUV = float2(FLT_MAX, FLT_MAX);
    float2 maximumUV = float2(-FLT_MAX, -FLT_MAX);
    [unroll]
    for (uint cornerIndex = 0u; cornerIndex < 8u; cornerIndex++)
    {
        const float3 cornerWS = float3(
            (cornerIndex & 1u) != 0u
                ? invalidation.BoundsMax.x
                : invalidation.BoundsMin.x,
            (cornerIndex & 2u) != 0u
                ? invalidation.BoundsMax.y
                : invalidation.BoundsMin.y,
            (cornerIndex & 4u) != 0u
                ? invalidation.BoundsMax.z
                : invalidation.BoundsMin.z);
        const float4 cornerShadow = mul(
            _VSMProjections[cascadeIndex].worldToShadow,
            float4(cornerWS, 1.0));
        const float inverseW = rcp(max(abs(cornerShadow.w), 1e-6));
        const float2 cornerUV = cornerShadow.xy * inverseW;
        minimumUV = min(minimumUV, cornerUV);
        maximumUV = max(maximumUV, cornerUV);
    }

    if (!all(isfinite(minimumUV))
        || !all(isfinite(maximumUV))
        || any(maximumUV < 0.0)
        || any(minimumUV > 1.0))
    {
        return;
    }

    const uint virtualResolution = (uint)max(
        _VSMPrototypeVirtualResolution,
        1);
    const uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
    const uint pagesPerAxis = (uint)max(_VSMPrototypePagesPerAxis, 1);
    const uint2 minimumVirtualTexel = VividVSMUVToVirtualTexel(
        minimumUV, virtualResolution);
    const uint2 maximumVirtualTexel = VividVSMUVToVirtualTexel(
        maximumUV, virtualResolution);
    const uint2 minimumPage = min(
        minimumVirtualTexel / pageSize,
        pagesPerAxis - 1u);
    const uint2 maximumPage = min(
        maximumVirtualTexel / pageSize,
        pagesPerAxis - 1u);
    const uint pagesPerCascade = pagesPerAxis * pagesPerAxis;
    const uint width = maximumPage.x - minimumPage.x + 1u;
    const uint pageCount = width * (maximumPage.y - minimumPage.y + 1u);
    for (uint page = lane; page < pageCount; page += stride)
    {
        const uint pageX = minimumPage.x + page % width;
        const uint pageY = minimumPage.y + page / width;
        const uint virtualPageIndex = cascadeIndex * pagesPerCascade
            + pageY * pagesPerAxis
            + pageX;
        if (virtualPageIndex >= (uint)_VSMPrototypePageTableEntryCount)
            continue;

        const uint flags =
            _VSMPrototypePageMetadata[virtualPageIndex].x;
        if ((flags & kVSMPageAllocated) == 0u)
            continue;

        uint originalFlags;
        InterlockedOr(
            _VSMPrototypePageMetadata[virtualPageIndex].x,
            dirtyMask,
            originalFlags);
        if (dirtyMask == kVSMPageDirty)
        {
            InterlockedAnd(
                _VSMPrototypePageMetadata[virtualPageIndex].x,
                ~kVSMPageCached,
                originalFlags);
        }
    }
}

[numthreads(1, 1, 1)]
void VSMPrototypeInvalidateStaticPages(uint3 id : SV_DispatchThreadID)
{
    InvalidateVSMPageBounds(id, kVSMPageDirty, 0u, 1u);
}

[numthreads(64, 1, 1)]
void VSMPrototypeInvalidateDynamicPages(uint3 id : SV_GroupID, uint lane : SV_GroupIndex)
{
    // One group per bounds/projection; distribute its page rectangle across lanes.
    InvalidateVSMPageBounds(id, kVSMPageDynamicDirty, lane, 64u);
}

groupshared uint g_VSMClearPageCount;
groupshared uint g_VSMOccupancyPageCount;
groupshared uint g_VSMCoarseRequestCount;
groupshared uint g_VSMCoarseUnavailableCount;
groupshared uint g_VSMEssentialPageCount;
groupshared uint g_VSMFallbackPageCount;

// Build after allocation/remap and all invalidation, before either pool is
// cleared. Owners and dirty bits remain stable until occupancy is reduced.
// Two capacity-sized ranges: selected dirty pages, then pages safe to scan.
// Deferred pages retain dirty bits and all previous texels; receivers reject them.
void RunVSMBuildPageWorkLists(uint lane)
{
    if (lane == 0u)
    {
        g_VSMClearPageCount = 0u;
        g_VSMOccupancyPageCount = 0u;
        g_VSMCoarseRequestCount = 0u;
        g_VSMCoarseUnavailableCount = 0u;
        g_VSMEssentialPageCount = 0u;
        g_VSMFallbackPageCount = 0u;
    }
    GroupMemoryBarrierWithGroupSync();
    uint capacity = (uint)_VSMPrototypePhysicalPageCapacity;
    uint budget = _VSMPageUpdateBudget > 0 ? min((uint)_VSMPageUpdateBudget, capacity) : capacity;
#if defined(VIVID_VSM_PRODUCTION_FEEDBACK)
    if (_VSMPageUpdateBudget > 0 && _VSMRasterVertexBudget > 0)
        budget = clamp(_VSMProductionFeedbackRW[0].y, 1u, budget);
#endif
    uint levelCount = (uint)max(_VSMProjectionCount, 1);
    uint pagesPerLevel = max((uint)_VSMPrototypePageTableEntryCount / levelCount, 1u);
    uint sortCount = 1u;
    while (sortCount < capacity) sortCount <<= 1u;
    // A request/allocation is not a usable fallback. Require the entire current
    // terminal footprint to be readable before spending the budget on detail.
    // Scan virtual requests, including pages that failed physical allocation.
    if (_VSMPageUpdateBudget > 0)
    {
        uint coarseStart = (levelCount - 1u) * pagesPerLevel;
        uint requestedCount = 0u, unavailableCount = 0u;
        for (uint offset = lane; offset < pagesPerLevel; offset += 64u)
        {
            uint page = coarseStart + offset;
            uint request = _VSMPageRequestFlags[page];
            if ((request & (kVSMPageRequested | kVSMPageCoarseRequested))
                != (kVSMPageRequested | kVSMPageCoarseRequested)) continue;
            requestedCount++;
            uint4 metadata = _VSMPrototypePageMetadata[page];
            uint encoded = _VSMPrototypeWritablePageTable[page];
            uint slot = VividVSMPageTableSlot(encoded, (uint)_VSMPrototypePhysicalPagesPerRow);
            bool ready = VividVSMPageTableIsNative(encoded) && slot < capacity && metadata.y == slot + 1u
                && (metadata.x & (kVSMPageAllocated | kVSMPageDirty | kVSMPageDynamicDirty | kVSMPageDeferred)) == kVSMPageAllocated;
            if (ready) ready = _VSMPrototypePhysicalPageOwners[slot] == page + 1u;
            if (!ready) unavailableCount++;
        }
        InterlockedAdd(g_VSMCoarseRequestCount, requestedCount);
        InterlockedAdd(g_VSMCoarseUnavailableCount, unavailableCount);
    }
    GroupMemoryBarrierWithGroupSync();
    bool coarseReady = g_VSMCoarseRequestCount != 0u && g_VSMCoarseUnavailableCount == 0u;
    // Reserve a small share every eighth frame for the remaining parent chain,
    // even under continuous primary/nearest-parent invalidation.
    bool refineParents = ((uint)_VSMPrototypeFeedbackFrameIndex & 7u) == 0u;
    // Reuse the allocation kernel's shared scratch (kernels execute separately).
    // Only current demand consumes a finite update budget. Unlimited mode keeps
    // the original all-dirty-page behavior, including unrequested cached pages.
    uint essentialCount = 0u, fallbackCount = 0u;
    for (uint slot = lane; slot < sortCount; slot += 64u)
    {
        uint4 key = uint4(0xffffffffu, 0u, slot, 0u);
        if (slot < capacity)
        {
            uint owner = _VSMPrototypePhysicalPageOwners[slot];
            key.w = owner;
            if (owner != 0u)
            {
                uint4 metadata = _VSMPrototypePageMetadata[owner - 1u];
                bool dirty = (metadata.x & (kVSMPageDirty | kVSMPageDynamicDirty)) != 0u;
                uint request = _VSMPageRequestFlags[owner - 1u];
                bool requested = (request & kVSMPageRequested) != 0u;
                if (dirty && (requested || _VSMPageUpdateBudget <= 0))
                {
                    key.x = _VSMPageUpdateBudget > 0 ? levelCount - 1u - (owner - 1u) / pagesPerLevel : 0u;
                    if (coarseReady)
                    {
                        // Primary includes SMRT continuation. Coarse-to-fine
                        // within a class completes dependencies before origins.
                        bool parent = (request & kVSMPageParentRequested) != 0u;
                        bool essential = (request & (kVSMPagePrimaryRequested | kVSMPageTransitionRequested)) != 0u || parent;
                        essentialCount += essential ? 1u : 0u;
                        fallbackCount += essential ? 0u : 1u;
                        // Ordinary turns refine coarse-to-fine. Maintenance
                        // treats fallback levels equally to avoid starvation.
                        key.x = essential ? key.x : levelCount + (refineParents ? 0u : key.x);
                    }
                }
                // Rotate equal-level priority; physical ownership is re-read every
                // frame, so eviction/remap never leaves a stale queued slot behind.
                uint rotation = (uint)_VSMPrototypeFeedbackFrameIndex;
                // Advance by one per refinement turn, not eight physical slots;
                // otherwise power-of-two pools can repeatedly select a subset.
                if (coarseReady && refineParents) rotation >>= 3u;
                key.y = (slot + rotation % capacity) % capacity;
            }
        }
        g_VSMAllocationSlots[slot] = key;
    }
    if (coarseReady)
    {
        InterlockedAdd(g_VSMEssentialPageCount, essentialCount);
        InterlockedAdd(g_VSMFallbackPageCount, fallbackCount);
    }
    GroupMemoryBarrierWithGroupSync();
    for (uint width = 2u; width <= sortCount; width <<= 1u)
    for (uint distance = width >> 1u; distance > 0u; distance >>= 1u)
    {
        for (uint slot = lane; slot < sortCount; slot += 64u)
        {
            uint partner = slot ^ distance;
            if (partner > slot)
            {
                uint4 a = g_VSMAllocationSlots[slot], b = g_VSMAllocationSlots[partner];
                if (((slot & width) == 0u) ? VSMAllocationKeyLess(b, a) : VSMAllocationKeyLess(a, b))
                {
                    g_VSMAllocationSlots[slot] = b;
                    g_VSMAllocationSlots[partner] = a;
                }
            }
        }
        GroupMemoryBarrierWithGroupSync();
    }
    uint essentialBudget = budget;
    if (coarseReady)
    {
        uint reserve = refineParents ? min(g_VSMFallbackPageCount, max(budget / 8u, 1u)) : 0u;
        essentialBudget = min(g_VSMEssentialPageCount, budget - reserve);
    }
#if defined(VIVID_VSM_PRODUCTION_FEEDBACK)
    uint staticPages = 0u, dynamicPages = 0u;
#endif
    for (uint rank = lane; rank < sortCount; rank += 64u)
    {
        uint4 key = g_VSMAllocationSlots[rank];
        uint slot = key.z, owner = key.w;
        if (slot >= capacity || owner == 0u) continue;
        uint flags = _VSMPrototypePageMetadata[owner - 1u].x & ~kVSMPageDeferred;
        // UE: changing the static cache invalidates final depth as well. Without
        // clearing/re-rendering it, removed static occluders remain in max(static,dynamic).
        if ((flags & kVSMPageDirty) != 0u) flags |= kVSMPageDynamicDirty;
        bool dirty = (flags & (kVSMPageDirty | kVSMPageDynamicDirty)) != 0u;
        bool selected = dirty && rank < budget && key.x != 0xffffffffu;
        if (coarseReady)
            selected = dirty && key.x != 0xffffffffu
                && (rank < essentialBudget || (rank >= g_VSMEssentialPageCount
                    && rank - g_VSMEssentialPageCount < budget - essentialBudget));
        if (dirty && !selected) flags |= kVSMPageDeferred;
        _VSMPrototypePageMetadata[owner - 1u].x = flags;
        _VSMPrototypeWritablePageTable[owner - 1u] = dirty && !selected ? 0u
            : VividVSMEncodeNativePage(slot, (uint)_VSMPrototypePhysicalPagesPerRow, selected);
        uint index;
        if (selected)
        {
#if defined(VIVID_VSM_PRODUCTION_FEEDBACK)
            staticPages += (flags & kVSMPageDirty) != 0u ? 1u : 0u;
            dynamicPages += (flags & kVSMPageDynamicDirty) != 0u ? 1u : 0u;
#endif
            InterlockedAdd(g_VSMClearPageCount, 1u, index);
            _VSMPageWorkListRW[index] = slot;
        }
        uint known = kVSMPageStaticOccupancyKnown | kVSMPageDynamicOccupancyKnown;
        if (selected || (!dirty && ((flags & known) != known || _VSMPageOccupancySkipDisabled != 0)))
        {
            InterlockedAdd(g_VSMOccupancyPageCount, 1u, index);
            _VSMPageWorkListRW[capacity + index] = slot;
        }
    }
    GroupMemoryBarrierWithGroupSync();
    if (lane == 0u)
    {
#if defined(VIVID_VSM_PRODUCTION_FEEDBACK)
        _VSMProductionFeedbackRW[1].z = g_VSMClearPageCount;
#endif
        uint tiles = ((uint)_VSMPrototypePageSize + 7u) / 8u;
        // Always overwrite all arguments, including zero-work frames.
        _VSMPageWorkDispatchArgsRW.Store3(0u, uint3(tiles, tiles, g_VSMClearPageCount));
        _VSMPageWorkDispatchArgsRW.Store3(12u, uint3(g_VSMOccupancyPageCount, 1u, 1u));
        _VSMPageWorkDispatchArgsRW.Store3(24u, uint3((g_VSMClearPageCount + 63u) / 64u, 1u, 1u));
    }
#if defined(VIVID_VSM_PRODUCTION_FEEDBACK)
    if (staticPages != 0u) InterlockedAdd(_VSMProductionFeedbackRW[3].x, staticPages);
    if (dynamicPages != 0u) InterlockedAdd(_VSMProductionFeedbackRW[3].y, dynamicPages);
#endif
}

[numthreads(64, 1, 1)]
void VSMBuildPageWorkLists(uint lane : SV_GroupIndex) { RunVSMBuildPageWorkLists(lane); }
#if defined(VIVID_VSM_PRODUCTION_FEEDBACK)
[numthreads(64, 1, 1)]
void VSMBuildPageWorkListsFeedback(uint lane : SV_GroupIndex) { RunVSMBuildPageWorkLists(lane); }
#endif

// Returns clear mode for a physical page slot:
//   0 = skip (unowned, clean, deferred, or static-cached with both slices proven empty -> 0 reads, 0 writes)
//   1 = staticUncached (zero both Static and Final slices -> 0 reads)
//   2 = staticCached & staticKnownEmpty (zero Final slice only -> 0 Static reads)
//   3 = staticCached & staticNonEmpty (copy Static slice -> Final slice)
uint ResolveVSMClearMode(uint physicalPageIndex, out uint2 physicalPageOrigin)
{
    physicalPageOrigin = 0u.xx;
    if (physicalPageIndex >= (uint)_VSMPrototypePhysicalPageCapacity)
        return 0u;

    uint encodedVirtualPage = _VSMPrototypePhysicalPageOwners[physicalPageIndex];
    if (encodedVirtualPage == 0u)
        return 0u;

    uint virtualPageIndex = encodedVirtualPage - 1u;
    uint flags = _VSMPrototypePageMetadata[virtualPageIndex].x;
    if ((flags & (kVSMPageDirty | kVSMPageDynamicDirty)) == 0u || (flags & kVSMPageDeferred) != 0u)
        return 0u;

    uint row = (uint)max(_VSMPrototypePhysicalPagesPerRow, 1);
    physicalPageOrigin = uint2(physicalPageIndex % row, physicalPageIndex / row) * (uint)_VSMPrototypePageSize;

    bool staticUncached = (flags & kVSMPageDirty) != 0u;
    if (staticUncached)
        return 1u;

    if (_VSMPageOccupancySkipDisabled == 0)
    {
        bool staticKnownEmpty = (flags & (kVSMPageStaticOccupancyKnown | kVSMPageStaticEmpty))
            == (kVSMPageStaticOccupancyKnown | kVSMPageStaticEmpty);
        if (staticKnownEmpty)
        {
            bool finalKnownEmpty = (flags & (kVSMPageDynamicOccupancyKnown | kVSMPageDynamicEmpty))
                == (kVSMPageDynamicOccupancyKnown | kVSMPageDynamicEmpty);
            // Both Static and Final slices are already proven all-zero from the previous frame.
            return finalKnownEmpty ? 0u : 2u;
        }
    }
    return 3u;
}

groupshared uint g_VSMClearMode;
groupshared uint2 g_VSMClearOrigin;

void ClearVSMPhysicalPageGroup(uint physicalPageIndex, uint2 texel, uint lane)
{
    if (lane == 0u)
        g_VSMClearMode = ResolveVSMClearMode(physicalPageIndex, g_VSMClearOrigin);
    GroupMemoryBarrierWithGroupSync();

    uint mode = g_VSMClearMode;
    if (mode == 0u || texel.x >= (uint)_VSMPrototypePageSize || texel.y >= (uint)_VSMPrototypePageSize)
        return;

    uint2 physicalTexel = g_VSMClearOrigin + texel;
    if (mode == 1u)
    {
        _VSMPhysicalPagePoolRW[uint3(physicalTexel, VIVID_VSM_STATIC_DEPTH_SLICE)] = 0u;
        _VSMPhysicalPagePoolRW[uint3(physicalTexel, VIVID_VSM_FINAL_DEPTH_SLICE)] = 0u;
    }
    else if (mode == 2u)
    {
        _VSMPhysicalPagePoolRW[uint3(physicalTexel, VIVID_VSM_FINAL_DEPTH_SLICE)] = 0u;
    }
    else
    {
        // Static-cached non-empty pages initialize final depth from static, then raster dynamic.
        _VSMPhysicalPagePoolRW[uint3(physicalTexel, VIVID_VSM_FINAL_DEPTH_SLICE)] =
            _VSMPhysicalPagePoolRW[uint3(physicalTexel, VIVID_VSM_STATIC_DEPTH_SLICE)];
    }
}

[numthreads(8, 8, 1)]
void VSMPrototypeClearPhysicalPages(uint3 id : SV_DispatchThreadID, uint lane : SV_GroupIndex)
{
    ClearVSMPhysicalPageGroup(id.z, id.xy, lane);
}

[numthreads(8, 8, 1)]
void VSMClearPhysicalPagesIndirect(uint3 id : SV_DispatchThreadID, uint lane : SV_GroupIndex)
{
    ClearVSMPhysicalPageGroup(_VSMPageWorkList[id.z], id.xy, lane);
}

groupshared uint g_VSMClearCompactCount;

// Compact non-empty clear work (mode != 0) into the scratch merge work list before rasterization,
// packing the clear mode into bits [24..25] so VSMClearPhysicalPagesFastIndirect avoids launching
// threadgroups for already-empty static-cached pages and reads zero metadata/owner buffers.
[numthreads(64, 1, 1)]
void VSMSelectClearPages(uint lane : SV_GroupIndex)
{
    if (lane == 0u) g_VSMClearCompactCount = 0u;
    GroupMemoryBarrierWithGroupSync();

    uint capacity = (uint)max(_VSMPrototypePhysicalPageCapacity, 0);
    uint srcCount = min(_VSMPageWorkDispatchArgs.Load(8u), capacity);
    uint alignedCount = (srcCount + 63u) & ~63u;
    for (uint i = lane; i < alignedCount; i += 64u)
    {
        uint slot = 0u;
        uint mode = 0u;
        if (i < srcCount)
        {
            slot = _VSMPageWorkList[i];
            uint2 unusedOrigin;
            mode = ResolveVSMClearMode(slot, unusedOrigin);
        }
        bool active = mode != 0u;
        uint waveCount = WaveActiveCountBits(active);
        if (waveCount != 0u)
        {
            uint baseIdx = 0u;
            if (WaveIsFirstLane())
                InterlockedAdd(g_VSMClearCompactCount, waveCount, baseIdx);
            baseIdx = WaveReadLaneFirst(baseIdx);
            uint rank = WavePrefixCountBits(active);
            if (active && baseIdx + rank < capacity)
                _VSMMergePageWorkListRW[baseIdx + rank] = (slot & 0x00ffffffu) | (mode << 24u);
        }
    }
    GroupMemoryBarrierWithGroupSync();

    if (lane == 0u)
    {
        uint tiles = ((uint)_VSMPrototypePageSize + 31u) / 32u;
        uint activePages = min(g_VSMClearCompactCount, capacity);
        _VSMMergePageDispatchArgsRW.Store3(0u, uint3(tiles, tiles, activePages));
    }
}

// 16x16 threads x 2x2 coalesced texels = 32x32 tile per group (4x4 groups/page vs 16x16),
// 100% contiguous 64-byte warp loads/stores and zero barriers.
[numthreads(16, 16, 1)]
void VSMClearPhysicalPagesFastIndirect(uint3 group : SV_GroupID, uint2 lane : SV_GroupThreadID)
{
    uint packed = _VSMMergePageWorkList[group.z];
    uint slot = packed & 0x00ffffffu;
    uint mode = packed >> 24u;
    uint size = (uint)_VSMPrototypePageSize;
    uint row = (uint)max(_VSMPrototypePhysicalPagesPerRow, 1);
    uint2 origin = uint2(slot % row, slot / row) * size;
    uint2 base = group.xy * 32u + lane;

    if (mode == 1u)
    {
        [unroll] for (uint y = 0u; y < 2u; y++)
            [unroll] for (uint x = 0u; x < 2u; x++)
            {
                uint2 texel = base + uint2(x * 16u, y * 16u);
                if (all(texel < size))
                {
                    uint2 p = origin + texel;
                    _VSMPhysicalPagePoolRW[uint3(p, VIVID_VSM_STATIC_DEPTH_SLICE)] = 0u;
                    _VSMPhysicalPagePoolRW[uint3(p, VIVID_VSM_FINAL_DEPTH_SLICE)] = 0u;
                }
            }
    }
    else if (mode == 2u)
    {
        [unroll] for (uint y = 0u; y < 2u; y++)
            [unroll] for (uint x = 0u; x < 2u; x++)
            {
                uint2 texel = base + uint2(x * 16u, y * 16u);
                if (all(texel < size))
                    _VSMPhysicalPagePoolRW[uint3(origin + texel, VIVID_VSM_FINAL_DEPTH_SLICE)] = 0u;
            }
    }
    else if (mode == 3u)
    {
        [unroll] for (uint y = 0u; y < 2u; y++)
            [unroll] for (uint x = 0u; x < 2u; x++)
            {
                uint2 texel = base + uint2(x * 16u, y * 16u);
                if (all(texel < size))
                {
                    uint2 p = origin + texel;
                    _VSMPhysicalPagePoolRW[uint3(p, VIVID_VSM_FINAL_DEPTH_SLICE)] =
                        _VSMPhysicalPagePoolRW[uint3(p, VIVID_VSM_STATIC_DEPTH_SLICE)];
                }
            }
    }
}

// Publish only pages completed by this frame's depth-production work list.
// Mapping removal belongs to eviction/remap/work selection; propagation replaces
// old coarse aliases itself. Cached and unowned virtual pages need no finalization.
[numthreads(64, 1, 1)]
void VSMPrototypeFinalizeDirtyPages(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= _VSMPageWorkDispatchArgs.Load(8u)) return;
    uint slot = _VSMPageWorkList[id.x];
    if (slot >= (uint)_VSMPrototypePhysicalPageCapacity) return;
    uint owner = _VSMPrototypePhysicalPageOwners[slot];
    if (owner == 0u || owner > (uint)_VSMPrototypePageTableEntryCount) return;
    uint page = owner - 1u;
    uint4 metadata = _VSMPrototypePageMetadata[page];
    uint redrawn = metadata.x & (kVSMPageDirty | kVSMPageDynamicDirty);
    if (metadata.y != slot + 1u || redrawn == 0u
        || (metadata.x & (kVSMPageAllocated | kVSMPageDeferred)) != kVSMPageAllocated) return;
    if (_VSMReceiverMaskEnabled != 0 && (redrawn & kVSMPageDynamicDirty) != 0u)
        _VSMPhysicalReceiverMasks[slot] = _VSMDynamicCasterSkipMode == 0
            ? _VSMPageReceiverMasks[page]
            : uint2(0xffffffffu, 0xffffffffu);
    metadata.x = (metadata.x | kVSMPageCached) & ~(kVSMPageDirty | kVSMPageDynamicDirty);
    metadata.w = (metadata.w | redrawn) & ~(kVSMPageCached | kVSMPageDeferred);
    _VSMPrototypePageMetadata[page] = metadata;
    _VSMPrototypeWritablePageTable[page] = VividVSMEncodeNativePage(
        slot, (uint)_VSMPrototypePhysicalPagesPerRow, false);
}

groupshared uint g_VSMPageNonempty;

// Run after raster and static merge, before publishing completed pages.
// Occupancy describes the static cache and the final single-depth slices.
void ReduceVSMPageOccupancy(uint physicalPageIndex, uint lane)
{
    if (physicalPageIndex >= (uint)_VSMPrototypePhysicalPageCapacity) return;
    uint owner = _VSMPrototypePhysicalPageOwners[physicalPageIndex];
    if (owner == 0u) return;
    uint page = owner - 1u;
    uint flags = _VSMPrototypePageMetadata[page].x;
    if ((flags & kVSMPageDeferred) != 0u) return;
    // Baseline diagnostics must not warm either depth pool. Drop the cached
    // proof so re-enabling the optimization rescans retained static storage.
    if (_VSMPageOccupancySkipDisabled != 0)
    {
        if (lane == 0u) _VSMPrototypePageMetadata[page].x = flags
            & ~(kVSMPageStaticEmpty | kVSMPageDynamicEmpty | kVSMPageStaticOccupancyKnown | kVSMPageDynamicOccupancyKnown);
        return;
    }
    bool scanStatic = (flags & kVSMPageDirty) != 0u
        || (flags & kVSMPageStaticOccupancyKnown) == 0u;
    bool scanDynamic = (flags & kVSMPageDynamicDirty) != 0u
        || (flags & kVSMPageDynamicOccupancyKnown) == 0u;
    if (!scanStatic && !scanDynamic) return;
    uint size = (uint)_VSMPrototypePageSize;
    uint row = (uint)_VSMPrototypePhysicalPagesPerRow;
    uint2 origin = uint2(physicalPageIndex % row, physicalPageIndex / row) * size;
    if (lane == 0u) g_VSMPageNonempty = 0u;
    GroupMemoryBarrierWithGroupSync();
    uint totalTexels = size * size;
    uint neededMask = (scanStatic ? 1u : 0u) | (scanDynamic ? 2u : 0u);
    uint nonempty = 0u;
    uint stepCount = (totalTexels + 255u) / 256u;
    for (uint step = 0u; step < stepCount; step++)
    {
        uint texel = step * 256u + lane;
        if (texel < totalTexels)
        {
            int2 coord = int2(origin + uint2(texel % size, texel / size));
            if (scanStatic && (nonempty & 1u) == 0u
                && _VSMPhysicalPagePool.Load(int4(coord, VIVID_VSM_STATIC_DEPTH_SLICE, 0)) != 0u) nonempty |= 1u;
            if (scanDynamic && (nonempty & 2u) == 0u
                && _VSMPhysicalPagePool.Load(int4(coord, VIVID_VSM_FINAL_DEPTH_SLICE, 0)) != 0u) nonempty |= 2u;
        }
        // Periodically publish wave hits and exit all 256 threads uniformly once satisfied.
        if ((step & 3u) == 3u && step + 1u < stepCount)
        {
            uint waveMask = WaveActiveBitOr(nonempty);
            if (WaveIsFirstLane() && waveMask != 0u)
                InterlockedOr(g_VSMPageNonempty, waveMask);
            GroupMemoryBarrierWithGroupSync();
            uint knownNonempty = g_VSMPageNonempty;
            if ((knownNonempty & neededMask) == neededMask)
                break;
            nonempty |= knownNonempty;
        }
    }
    uint finalWaveMask = WaveActiveBitOr(nonempty);
    if (WaveIsFirstLane() && finalWaveMask != 0u)
        InterlockedOr(g_VSMPageNonempty, finalWaveMask);
    GroupMemoryBarrierWithGroupSync();
    if (lane != 0u) return;
    if (scanStatic)
        flags = (flags & ~kVSMPageStaticEmpty) | kVSMPageStaticOccupancyKnown
            | ((g_VSMPageNonempty & 1u) == 0u ? kVSMPageStaticEmpty : 0u);
    if (scanDynamic)
        flags = (flags & ~kVSMPageDynamicEmpty) | kVSMPageDynamicOccupancyKnown
            | ((g_VSMPageNonempty & 2u) == 0u ? kVSMPageDynamicEmpty : 0u);
    _VSMPrototypePageMetadata[page].x = flags;
}

[numthreads(256, 1, 1)]
void VSMPrototypeReducePageOccupancy(uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
    ReduceVSMPageOccupancy(group.x, lane);
}

[numthreads(256, 1, 1)]
void VSMReducePageOccupancyIndirect(uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
    ReduceVSMPageOccupancy(_VSMPageWorkList[(uint)_VSMPrototypePhysicalPageCapacity + group.x], lane);
}


[numthreads(64, 1, 1)]
void VSMPrototypePrepareMeshletPageRequests(uint index : SV_GroupIndex) { RunVSMPrepareMeshletPageRequests(index); }
[numthreads(64, 1, 1)]
void VSMPrototypeCullMeshletsToPages(uint3 id : SV_DispatchThreadID) { RunVSMCullMeshletsToPages(id); }
#if defined(VIVID_VSM_COMPACT_VIEWS)
[numthreads(64, 1, 1)]
void VSMPrepareMeshletPageRequestsCompacted(uint index : SV_GroupIndex) { RunVSMPrepareMeshletPageRequests(index); }
[numthreads(64, 1, 1)]
void VSMCullMeshletsToPagesCompacted(uint3 id : SV_DispatchThreadID) { RunVSMCullMeshletsToPages(id); }
#endif

#if defined(VIVID_VSM_AFFINE_BOUNDS)
[numthreads(64, 1, 1)]
void VSMCullMeshletsToPagesAffine(uint3 id : SV_DispatchThreadID) { RunVSMCullMeshletsToPages(id); }
#if defined(VIVID_VSM_GEOMETRY_BOUNDS)
[numthreads(64, 1, 1)]
void VSMCullMeshletsToPagesGeometryBounds(uint3 id : SV_DispatchThreadID) { RunVSMCullMeshletsToPages(id); }
#endif
#endif

// One uint per virtual page: bits denote possible absolute clipmap levels.
// This never changes raster ownership or aliases the real page table.
// Bounded-domain hint only. The consumer returns Unknown outside this domain.
// 16*FLT_EPSILON covers the two affine dot products, their relative transform,
// and bias addition; the 2x bias bound also covers normalized-normal roundoff.
static const float kVSMHintWorldLimit = 65536.0;
static const float kVSMHintRoundoff = 0.0000019073486328125;

uint BuildVSMPossibleMappedLevels(uint sourceLevel, uint2 sourcePage)
{
    if (_VSMProjectionCount > VIVID_VSM_RASTER_MAX_LEVELS || _VSMPrototypePagesPerAxis <= 0) return 0xffffffffu;
    VividVSMProjection source = _VSMProjections[sourceLevel];
    float2 lowUV = float2(sourcePage) / _VSMPrototypePagesPerAxis;
    float2 highUV = float2(sourcePage + 1u) / _VSMPrototypePagesPerAxis;
    uint result = 0u;
    for (uint level = sourceLevel; level < (uint)_VSMProjectionCount; level++)
    {
        VividVSMProjection target = _VSMProjections[level];
        float scale = exp2((float)sourceLevel - (float)level);
        // Arbitrary/non-clipmap projections remain on the original path.
        if (any(target.worldToShadow[0].xyz != source.worldToShadow[0].xyz * scale)
            || any(target.worldToShadow[1].xyz != source.worldToShadow[1].xyz * scale))
        { result |= 1u << level; continue; }
        float2 sourceTranslation = float2(source.worldToShadow._m03, source.worldToShadow._m13);
        float2 targetTranslation = float2(target.worldToShadow._m03, target.worldToShadow._m13);
        float2 sourceMagnitude = float2(dot(abs(source.worldToShadow[0].xyz), 1.0.xxx),
            dot(abs(source.worldToShadow[1].xyz), 1.0.xxx));
        float2 targetMagnitude = float2(dot(abs(target.worldToShadow[0].xyz), 1.0.xxx),
            dot(abs(target.worldToShadow[1].xyz), 1.0.xxx));
        float biasWorld = 2.0 * abs(target.parameters.x * target.parameters.y);
        float2 margin = biasWorld * targetMagnitude + kVSMHintRoundoff *
            ((sourceMagnitude * scale + targetMagnitude) * kVSMHintWorldLimit
                + abs(sourceTranslation) * scale + abs(targetTranslation)
                + biasWorld * targetMagnitude + 1.0);
        float2 low = (lowUV - sourceTranslation) * scale + targetTranslation - margin;
        float2 high = (highUV - sourceTranslation) * scale + targetTranslation + margin;
        if (!all(isfinite(low)) || !all(isfinite(high)))
        { result |= 1u << level; continue; }
        // Clamp floats before conversion. Including the closed upper boundary
        // deliberately keeps an extra page rather than risking a false negative.
        if (any(high < 0.0) || any(low > 1.0)) continue;
        int2 lowPage = int2(floor(saturate(low) * _VSMPrototypePagesPerAxis));
        int2 highPage = min(int2(floor(saturate(high) * _VSMPrototypePagesPerAxis)), _VSMPrototypePagesPerAxis - 1);
        if (any(highPage - lowPage > 3))
        { result |= 1u << level; continue; }
        bool possible = false;
        for (int y = lowPage.y; y <= highPage.y && !possible; y++)
            for (int x = lowPage.x; x <= highPage.x; x++)
            {
                uint page = (level * (uint)_VSMPrototypePagesPerAxis + (uint)y)
                    * (uint)_VSMPrototypePagesPerAxis + (uint)x;
                uint encoded = _VSMPrototypePageTable[page];
                uint4 metadata = _VSMPrototypePageMetadata[page];
                // Match TryResolveVSMPhysicalTexelInternal exactly. Empty,
                // completed pages count as ready; receiver masks are NOT implied.
                if (VividVSMPageTableIsNative(encoded)
                    && metadata.y == VividVSMPageTableSlot(encoded, (uint)_VSMPrototypePhysicalPagesPerRow) + 1u
                    && (metadata.x & (kVSMPageAllocated | kVSMPageDirty | kVSMPageDynamicDirty)) == kVSMPageAllocated)
                { possible = true; break; }
            }
        if (possible) result |= 1u << level;
    }
    return result;
}

[numthreads(64, 1, 1)]
void VSMBuildAvailableLevelHints(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)_VSMPrototypePageTableEntryCount) return;
    if (_VSMPrototypePagesPerAxis <= 0)
    {
        _VSMPossibleMappedLevelsRW[id.x] = 0xffffffffu;
        return;
    }
    uint axis = (uint)_VSMPrototypePagesPerAxis;
    uint level = id.x / (axis * axis);
    uint local = id.x % (axis * axis);
    _VSMPossibleMappedLevelsRW[id.x] = BuildVSMPossibleMappedLevels(level, uint2(local % axis, local / axis));
}

// UE SelectPagesToMergeCS / MergeStaticPhysicalPagesIndirectCS. Reset even on
// zero-work frames so no stale indirect dispatch or list entry can survive.
[numthreads(1, 1, 1)]
void VSMResetMergePages(uint3 id : SV_DispatchThreadID)
{
    uint tiles = ((uint)_VSMPrototypePageSize + 31u) / 32u;
    _VSMMergePageDispatchArgsRW.Store3(0u, uint3(tiles, tiles, 0u));
}

[numthreads(64, 1, 1)]
void VSMSelectMergePages(uint3 id : SV_DispatchThreadID)
{
    uint slot = id.x;
    if (slot >= (uint)_VSMPrototypePhysicalPageCapacity) return;
    uint owner = _VSMPrototypePhysicalPageOwners[slot];
    if (owner == 0u) return;
    uint flags = _VSMPrototypePageMetadata[owner - 1u].x;
    if ((flags & (kVSMPageAllocated | kVSMPageDirty | kVSMPageDeferred)) != (kVSMPageAllocated | kVSMPageDirty)) return;
    uint count = WaveActiveCountBits(true), prefix = WavePrefixCountBits(true), baseIndex = 0u;
    if (WaveIsFirstLane()) _VSMMergePageDispatchArgsRW.InterlockedAdd(8u, count, baseIndex);
    _VSMMergePageWorkListRW[WaveReadLaneFirst(baseIndex) + prefix] = slot;
}

void MergeVSMPhysicalPixel(uint2 pixel)
{
    _VSMPhysicalPagePoolRW[uint3(pixel, VIVID_VSM_FINAL_DEPTH_SLICE)] = max(
        _VSMPhysicalPagePoolRW[uint3(pixel, VIVID_VSM_FINAL_DEPTH_SLICE)],
        _VSMPhysicalPagePoolRW[uint3(pixel, VIVID_VSM_STATIC_DEPTH_SLICE)]);
}

[numthreads(16, 16, 1)]
void VSMMergeStaticPhysicalPagesIndirect(uint3 group : SV_GroupID, uint2 lane : SV_GroupThreadID)
{
    uint slot = _VSMMergePageWorkList[group.z];
    if (slot >= (uint)_VSMPrototypePhysicalPageCapacity) return;
    uint owner = _VSMPrototypePhysicalPageOwners[slot];
    if (owner == 0u) return;
    uint flags = _VSMPrototypePageMetadata[owner - 1u].x;
    if ((flags & (kVSMPageAllocated | kVSMPageDirty | kVSMPageDeferred)) != (kVSMPageAllocated | kVSMPageDirty)) return;
    uint size = (uint)_VSMPrototypePageSize, row = (uint)_VSMPrototypePhysicalPagesPerRow;
    uint2 origin = uint2(slot % row, slot / row) * size;
    uint2 base = group.xy * 32u + lane * 2u;
    [unroll] for (uint y = 0u; y < 2u; y++)
        [unroll] for (uint x = 0u; x < 2u; x++)
        {
            uint2 texel = base + uint2(x, y);
            if (all(texel < size)) MergeVSMPhysicalPixel(origin + texel);
        }
}

// UE directional PropagateMappedMips, in the authoritative packed page table.
// Only native mappings are sources. Other threads write aliases (LOD > 0), so
// no lane can mistake a concurrent propagation result for native residency.
[numthreads(64, 1, 1)]
void VSMPropagateMappedClipmaps(uint3 id : SV_DispatchThreadID)
{
    if (id.x >= (uint)_VSMPrototypePageTableEntryCount) return;
    uint existing = _VSMPrototypeWritablePageTable[id.x];
    if (VividVSMPageTableIsNative(existing)) return;
    uint axis = (uint)_VSMPrototypePagesPerAxis;
    uint perLevel = axis * axis;
    uint source = id.x / perLevel, local = id.x % perLevel;
    uint projCount = (uint)_VSMProjectionCount;
    uint result = 0u;
    if (source + 1u < projCount)
    {
        int2 basePage = int2(local % axis, local / axis);
        [loop]
        for (uint level = source + 1u; level < projCount; level++)
        {
            uint offset = level - source;
            int2 delta = _VSMClipmapPageOffsets[source * projCount + level];
            int2 page = (basePage + delta) >> offset;
            if (any(page < 0) || any(page >= (int)axis)) continue;
            uint address = (level * axis + (uint)page.y) * axis + (uint)page.x;
            uint entry;
            if (WaveActiveAllEqual(address))
            {
                uint firstEntry = 0u;
                if (WaveIsFirstLane())
                    firstEntry = _VSMPrototypeWritablePageTable[address];
                entry = WaveReadLaneFirst(firstEntry);
            }
            else
            {
                entry = _VSMPrototypeWritablePageTable[address];
            }
            if (!VividVSMPageTableIsNative(entry)) continue;
            result = VividVSMEncodePageTable(VividVSMPageTableAddress(entry), offset);
            break;
        }
    }
    if (result != existing)
        _VSMPrototypeWritablePageTable[id.x] = result;
}

// UE physical page lists: previous LRU, AVAILABLE, REQUESTED, EMPTY, then
// counters. REQUESTED + remaining AVAILABLE becomes next frame's LRU.
RWStructuredBuffer<uint> _VSMPhysicalPageLists;
groupshared uint g_VSMListPrefix[1024];

[numthreads(1, 1, 1)]
void VSMResetPhysicalPageListsUE(uint3 id : SV_DispatchThreadID)
{
    uint counter = 4u * (uint)_VSMPrototypePhysicalPageCapacity;
    for (uint i = 0u; i < 4u; i++)
    {
        _VSMPhysicalPageLists[counter + i] = 0u;
        _VSMPrototypeAllocatorCounters[i] = 0u;
    }
    _VSMPagePressureRW[0].zw = 0u;
    _VSMPagePressureRW[1].xy = 0u;
}

// Wave aggregated append. Requested and empty pages may be unordered; only
// retained, unrequested pages must preserve their previous LRU order.
void VSMPushPhysicalPageList(uint segment, uint counter, uint slot)
{
    uint offset = 0u;
    uint count = WaveActiveCountBits(true);
    uint rank = WavePrefixCountBits(true);
    if (WaveIsFirstLane())
        InterlockedAdd(_VSMPhysicalPageLists[counter], count, offset);
    offset = WaveReadLaneFirst(offset);
    _VSMPhysicalPageLists[segment + offset + rank] = slot;
}

[numthreads(64, 1, 1)]
void VSMUpdatePhysicalPagesUE(uint3 id : SV_DispatchThreadID)
{
    uint capacity = (uint)_VSMPrototypePhysicalPageCapacity;
    if (id.x >= capacity) return;
    uint slot = _VSMPhysicalPageLists[id.x];
    uint owner = _VSMPrototypePhysicalPageOwners[slot];
    bool requested = false;
    if (owner != 0u)
    {
        uint page = owner - 1u;
        uint4 metadata = _VSMPrototypePageMetadata[page];
        metadata.w = metadata.x;
        requested = (_VSMPageRequestFlags[page] & kVSMPageRequested) != 0u;
        // UE Cache.MaxPageAgeSinceLastRequest = 1000. Unrequested dirty pages
        // retain invalidation until requested again or reassigned.
        if (!requested && (uint)_VSMPrototypeFeedbackFrameIndex - metadata.z > 1000u)
        {
            _VSMPrototypeWritablePageTable[page] = 0u;
            _VSMPrototypePageMetadata[page] = 0u;
            _VSMPrototypePhysicalPageOwners[slot] = 0u;
            owner = 0u;
        }
        else
        {
            if (requested) metadata.z = (uint)_VSMPrototypeFeedbackFrameIndex;
            // UE receiver-masked dynamic pages are incomplete and always redraw when dynamic casters exist.
            // Mode 0 (default): active dynamic casters -> mark requested pages dynamic-dirty.
            // Mode 1 (transition): dynamic casters just disappeared -> mark all owned pages dynamic-dirty
            //   so requested pages clear now (Slice 1 -> Slice 0) and unrequested pages clear on next request.
            // Mode 2 (static-only): 0 dynamic casters steady state -> preserve cached static pages intact.
            if (_VSMReceiverMaskEnabled != 0
                && ((requested && _VSMDynamicCasterSkipMode == 0) || _VSMDynamicCasterSkipMode == 1))
                metadata.x = (metadata.x | kVSMPageDynamicDirty) & ~kVSMPageCached;
            _VSMPrototypePageMetadata[page] = metadata;
        }
    }
    if (owner != 0u) InterlockedAdd(_VSMPrototypeAllocatorCounters[0], 1u);
    if (requested) VSMPushPhysicalPageList(2u * capacity, 4u * capacity + 1u, slot);
    if (owner == 0u) VSMPushPhysicalPageList(3u * capacity, 4u * capacity + 2u, slot);
    _VSMPhysicalPageLists[id.x] = requested || owner == 0u ? 0xffffffffu : slot;
}

// UE PackAvailablePages: one large group scans uniform chunks of any pool size.
// Updating metadata is a separate, multi-group dispatch; this pass only packs
// the surviving LRU indices, without atomics that would reorder them.
[numthreads(1024, 1, 1)]
void VSMPackAvailablePagesUE(uint lane : SV_GroupIndex)
{
    uint capacity = (uint)_VSMPrototypePhysicalPageCapacity;
    uint total = 0u;
    for (uint start = 0u; start < capacity; start += 1024u)
    {
        uint index = start + lane;
        uint slot = index < capacity ? _VSMPhysicalPageLists[index] : 0xffffffffu;
        uint item = slot != 0xffffffffu ? 1u : 0u;
        g_VSMListPrefix[lane] = item;
        GroupMemoryBarrierWithGroupSync();
        for (uint step = 1u; step < 1024u; step <<= 1u)
        {
            uint add = lane >= step ? g_VSMListPrefix[lane - step] : 0u;
            GroupMemoryBarrierWithGroupSync();
            g_VSMListPrefix[lane] += add;
            GroupMemoryBarrierWithGroupSync();
        }
        if (item != 0u)
            _VSMPhysicalPageLists[capacity + total + g_VSMListPrefix[lane] - 1u] = slot;
        total += g_VSMListPrefix[1023];
        GroupMemoryBarrierWithGroupSync();
    }
    if (lane == 0u)
    {
        // Publish the final count here. The following copy pass writes the empty
        // tail before allocation, avoiding a separate count-update dispatch.
        _VSMPhysicalPageLists[4u * capacity] = total + _VSMPhysicalPageLists[4u * capacity + 2u];
    }
}

[numthreads(64, 1, 1)]
void VSMAppendEmptyPhysicalPagesUE(uint3 id : SV_DispatchThreadID)
{
    uint capacity = (uint)_VSMPrototypePhysicalPageCapacity;
    uint empty = _VSMPhysicalPageLists[4u * capacity + 2u];
    uint available = _VSMPhysicalPageLists[4u * capacity];
    // Empty entries go at the end: the allocator pops them before cached LRU.
    if (id.x < empty)
        _VSMPhysicalPageLists[capacity + available - empty + id.x] = _VSMPhysicalPageLists[3u * capacity + id.x];
}

[numthreads(64, 1, 1)]
void VSMAllocateNewPageMappingsUE(uint3 id : SV_DispatchThreadID)
{
    uint page = id.x, capacity = (uint)_VSMPrototypePhysicalPageCapacity;
    if (page >= (uint)_VSMPrototypePageTableEntryCount) return;
    uint request = _VSMPageRequestFlags[page];
    if ((request & kVSMPageRequested) == 0u) return;
    InterlockedAdd(_VSMPrototypeAllocatorCounters[1], 1u);
    InterlockedAdd(_VSMPagePressureRW[0].z, 1u);
    bool primary = (request & kVSMPagePrimaryRequested) != 0u;
    if (primary) InterlockedAdd(_VSMPagePressureRW[1].x, 1u);
    uint4 metadata = _VSMPrototypePageMetadata[page];
    if ((metadata.x & kVSMPageAllocated) == 0u)
    {
        uint previous;
        uint waveCount = WaveActiveCountBits(true);
        uint waveOffset = WavePrefixCountBits(true);
        previous = 0u;
        if (WaveIsFirstLane())
            InterlockedAdd(_VSMPhysicalPageLists[4u * capacity], 0u - waveCount, previous);
        previous = WaveReadLaneFirst(previous);
        int availableIndex = (int)previous - (int)waveOffset - 1;
        if (availableIndex >= 0)
        {
            uint slot = _VSMPhysicalPageLists[capacity + (uint)availableIndex];
            uint owner = _VSMPrototypePhysicalPageOwners[slot];
            // Victims are never requested this frame: no allocator lane can
            // concurrently read/write this old mapping as an allocation target.
            if (owner != 0u)
            {
                uint4 evicted = _VSMPrototypePageMetadata[owner - 1u];
                evicted.xy = 0u; evicted.w = kVSMPageDebugEvicted;
                _VSMPrototypePageMetadata[owner - 1u] = evicted;
                _VSMPrototypeWritablePageTable[owner - 1u] = 0u;
            }
            else InterlockedAdd(_VSMPrototypeAllocatorCounters[0], 1u);
            metadata.x = kVSMPageAllocated | kVSMPageDirty | kVSMPageDynamicDirty | kVSMPageStatic | kVSMPageDynamic;
            metadata.y = slot + 1u;
            metadata.z = (uint)_VSMPrototypeFeedbackFrameIndex;
            metadata.w = metadata.x;
            _VSMPrototypePageMetadata[page] = metadata;
            _VSMPrototypeWritablePageTable[page] = VividVSMEncodeNativePage(slot, (uint)_VSMPrototypePhysicalPagesPerRow, true);
            _VSMPrototypePhysicalPageOwners[slot] = page + 1u;
            if (_VSMReceiverMaskEnabled != 0) _VSMPhysicalReceiverMasks[slot] = 0u;
            uint offset = 0u;
            uint appendCount = WaveActiveCountBits(true);
            uint appendOffset = WavePrefixCountBits(true);
            if (WaveIsFirstLane())
                InterlockedAdd(_VSMPhysicalPageLists[4u * capacity + 1u], appendCount, offset);
            offset = WaveReadLaneFirst(offset) + appendOffset;
            _VSMPhysicalPageLists[2u * capacity + offset] = slot;
            InterlockedAdd(_VSMPrototypeAllocatorCounters[2], 1u);
        }
        else
        {
            metadata.w |= kVSMPageDebugOverflow;
            _VSMPrototypePageMetadata[page] = metadata;
            InterlockedAdd(_VSMPrototypeAllocatorCounters[3], 1u);
            InterlockedAdd(_VSMPagePressureRW[0].w, 1u);
        }
    }
    if (primary && (metadata.x & kVSMPageAllocated) != 0u)
        InterlockedAdd(_VSMPagePressureRW[1].y, 1u);
}

[numthreads(64, 1, 1)]
void VSMAppendPhysicalPageListsUE(uint3 id : SV_DispatchThreadID)
{
    uint capacity = (uint)_VSMPrototypePhysicalPageCapacity, index = id.x;
    if (index >= capacity) return;
    uint requested = _VSMPhysicalPageLists[4u * capacity + 1u];
    _VSMPhysicalPageLists[index] = index < requested
        ? _VSMPhysicalPageLists[2u * capacity + index]
        : _VSMPhysicalPageLists[capacity + index - requested];
}

[numthreads(1, 1, 1)]
void VSMResetPageWorkListsUE(uint3 id : SV_DispatchThreadID)
{
    uint tiles = ((uint)_VSMPrototypePageSize + 7u) / 8u;
    _VSMPageWorkDispatchArgsRW.Store3(0u, uint3(tiles, tiles, 0u));
    _VSMPageWorkDispatchArgsRW.Store3(12u, uint3(0u, 1u, 1u));
    _VSMPageWorkDispatchArgsRW.Store3(24u, uint3(0u, 1u, 1u));
}

// UE SelectPagesToInitializeCS: one invocation per physical page, with indirect
// work counts built on the GPU. No single-group loop over the whole pool.
[numthreads(64, 1, 1)]
void VSMBuildPageWorkListsUE(uint3 id : SV_DispatchThreadID)
{
    uint capacity = (uint)_VSMPrototypePhysicalPageCapacity, slot = id.x;
    if (slot >= capacity) return;
    uint owner = _VSMPrototypePhysicalPageOwners[slot];
    if (owner == 0u) return;
    uint flags = _VSMPrototypePageMetadata[owner - 1u].x & ~kVSMPageDeferred;
    bool requested = (_VSMPageRequestFlags[owner - 1u] & kVSMPageRequested) != 0u;
    if ((flags & kVSMPageDirty) != 0u) flags |= kVSMPageDynamicDirty;
    bool dirty = (flags & (kVSMPageDirty | kVSMPageDynamicDirty)) != 0u;
    bool selected = requested && dirty;
    // Deferred represents UE's unreferenced invalid page here, not a quota.
    if (dirty && !requested) flags |= kVSMPageDeferred;
    _VSMPrototypePageMetadata[owner - 1u].x = flags;
    _VSMPrototypeWritablePageTable[owner - 1u] = dirty && !selected ? 0u
        : VividVSMEncodeNativePage(slot, (uint)_VSMPrototypePhysicalPagesPerRow, selected);
    if (selected)
    {
        uint index = 0u, count = WaveActiveCountBits(true), rank = WavePrefixCountBits(true);
        if (WaveIsFirstLane())
        {
            _VSMPageWorkDispatchArgsRW.InterlockedAdd(8u, count, index);
            // Count only newly crossed 64-page boundaries. Append ranges are
            // disjoint, so these increments sum to ceil(total / 64) in any order.
            uint groups = (index + count + 63u) / 64u - (index + 63u) / 64u;
            if (groups != 0u) _VSMPageWorkDispatchArgsRW.InterlockedAdd(24u, groups);
        }
        _VSMPageWorkListRW[WaveReadLaneFirst(index) + rank] = slot;
    }
    uint known = kVSMPageStaticOccupancyKnown | kVSMPageDynamicOccupancyKnown;
    if (requested && (selected || ((flags & known) != known || _VSMPageOccupancySkipDisabled != 0)))
    {
        uint index = 0u, count = WaveActiveCountBits(true), rank = WavePrefixCountBits(true);
        if (WaveIsFirstLane()) _VSMPageWorkDispatchArgsRW.InterlockedAdd(12u, count, index);
        _VSMPageWorkListRW[capacity + WaveReadLaneFirst(index) + rank] = slot;
    }
}

[numthreads(64, 1, 1)]
void VSMClearReceiverRequestsUE(uint3 id : SV_DispatchThreadID) { VSMPrototypeClearReceiverRequests(id); }
[numthreads(64, 1, 1)]
void VSMResetReceiverFeedbackUE(uint3 id : SV_DispatchThreadID) { VSMPrototypeResetReceiverFeedback(id); }

#include "../Cache/VSMPerformanceThrottle.hlsl"

#if defined(VIVID_VSM_CLUSTER_FEEDBACK)
[numthreads(64, 1, 1)]
void VSMCullMeshletsToPagesThrottle(uint3 id : SV_DispatchThreadID) { RunVSMCullMeshletsToPages(id); }
#if defined(VIVID_VSM_SHADOW_HZB)
[numthreads(64, 1, 1)]
void VSMPostCullMeshletsToPagesThrottle(uint3 id : SV_DispatchThreadID) { VSMPostCullMeshletsToPagesHZB(id); }
#endif
#endif

// Phase 0: Unified cross-frame physical page remapping for Directional + Point + Spot.
// Preserves cached depth texels across clipmap scrolling and local-light ID reordering
// while isolating per-light invalidations.
[numthreads(64, 1, 1)]
void VSMUpdatePhysicalPageAddressesUnified(uint3 id : SV_DispatchThreadID)
{
    uint slot = id.x;
    if (slot >= (uint)_VSMPrototypePhysicalPageCapacity) return;
    uint owner = _VSMPrototypePhysicalPageOwners[slot];
    uint nextOwner = 0u;
    uint2 nextDesc = 0u;
    uint4 metadata = 0u;
    if (owner != 0u)
    {
        uint source = owner - 1u;
        uint prevVsmId = 0u, mipLevel = 0u, ownerFlags = 0u;
        uint2 pageXY = 0u;
        VividVSMDecodePhysicalOwnerDesc(_VSMPhysicalPageDescriptors[slot], prevVsmId, mipLevel, pageXY, ownerFlags);
        if ((ownerFlags & VIVID_VSM_OWNER_FLAG_VALID) == 0u)
        {
            // Fallback decode for legacy directional clipmap slots without descriptors.
            uint axis = (uint)max(_VSMPrototypePagesPerAxis, 1);
            uint perLevel = axis * axis;
            prevVsmId = source / perLevel;
            uint local = source % perLevel;
            pageXY = uint2(local % axis, local / axis);
            mipLevel = 0u;
            ownerFlags = VIVID_VSM_OWNER_FLAG_VALID;
        }

        if (prevVsmId < (uint)_VSMNextMapCount)
        {
            VividVSMNextMapEntry next = _VSMNextMap[prevVsmId];
            bool valid = (next.flags & VIVID_VSM_NEXT_MAP_FLAG_VALID) != 0u
                && (next.flags & VIVID_VSM_NEXT_MAP_FLAG_INVALIDATE_ALL) == 0u
                && next.nextVsmId < (uint)_VSMProjectionCount;
            if (valid)
            {
                VividVSMProjection nextProj = _VSMProjections[next.nextVsmId];
                bool isSingle = VividVSMProjectionIsSinglePage(nextProj);
                uint targetMip = isSingle ? 0u : mipLevel;
                uint mipAxis = isSingle ? 1u : VividVSMMipPagesPerAxis(nextProj.addressing.z, targetMip);
                int2 destXY = isSingle ? int2(0, 0) : (int2(pageXY) - int2(next.pageOffsetX, next.pageOffsetY));
                bool inBounds = isSingle || (targetMip < nextProj.addressing.w
                    && all(destXY >= 0) && all(destXY < (int)mipAxis));
                if (inBounds)
                {
                    uint nextPage = VividVSMCalcProjectionPageIndex(nextProj, targetMip, (uint2)destXY);
                    uint retainedFlags = (ownerFlags | VIVID_VSM_OWNER_FLAG_VALID)
                        & ~(VIVID_VSM_OWNER_FLAG_SINGLE_PAGE | VIVID_VSM_OWNER_FLAG_REMAPPED);
                    if (isSingle) retainedFlags |= VIVID_VSM_OWNER_FLAG_SINGLE_PAGE;
                    if (nextPage == source && next.nextVsmId == prevVsmId)
                    {
                        // Mapping did not move: preserve in-place without clear/scatter round trip.
                        _VSMPhysicalPageDescriptors[slot] = VividVSMEncodePhysicalOwnerDesc(
                            next.nextVsmId, targetMip, (uint2)destXY, retainedFlags);
                        return;
                    }
                    nextOwner = nextPage + 1u;
                    metadata = _VSMPrototypePageMetadata[source];
                    nextDesc = VividVSMEncodePhysicalOwnerDesc(
                        next.nextVsmId, targetMip, (uint2)destXY, retainedFlags | VIVID_VSM_OWNER_FLAG_REMAPPED);
                }
            }
        }
        _VSMPrototypeWritablePageTable[source] = 0u;
        _VSMPrototypePageMetadata[source] = 0u;
    }
    _VSMRemapPageMetadata[slot] = metadata;
    _VSMPrototypePhysicalPageOwners[slot] = nextOwner;
    _VSMPhysicalPageDescriptors[slot] = nextDesc;
}

[numthreads(64, 1, 1)]
void VSMRemapPagesUnified(uint3 id : SV_DispatchThreadID)
{
    uint slot = id.x;
    if (slot >= (uint)_VSMPrototypePhysicalPageCapacity) return;
    uint owner = _VSMPrototypePhysicalPageOwners[slot];
    if (owner == 0u) return;
    uint vsmId = 0u, mipLevel = 0u, flags = 0u;
    uint2 pageXY = 0u;
    VividVSMDecodePhysicalOwnerDesc(_VSMPhysicalPageDescriptors[slot], vsmId, mipLevel, pageXY, flags);
    if ((flags & VIVID_VSM_OWNER_FLAG_REMAPPED) == 0u) return;
    _VSMPhysicalPageDescriptors[slot] = VividVSMEncodePhysicalOwnerDesc(
        vsmId, mipLevel, pageXY, flags & ~VIVID_VSM_OWNER_FLAG_REMAPPED);
    _VSMPrototypeWritablePageTable[owner - 1u] = VividVSMEncodeNativePage(
        slot, (uint)_VSMPrototypePhysicalPagesPerRow, true);
    _VSMPrototypePageMetadata[owner - 1u] = _VSMRemapPageMetadata[slot];
}

// Phase 0: Unified PropagateMappedMips supporting both Directional Clipmap chains
// and Point/Spot Mip chains (aligned with UE VirtualShadowMapPageManagement.usf).
// Dispatch: (DivRoundUp(maxMip0Pages, 64), _VSMProjectionCount, 1).
[numthreads(64, 1, 1)]
void VSMPropagateMappedMips(uint3 id : SV_DispatchThreadID)
{
    uint vsmId = id.y + (uint)max(_VSMPropagateStartVSMId, 0);
    if (vsmId >= (uint)_VSMProjectionCount) return;
    VividVSMProjection proj = _VSMProjections[vsmId];
    if (VividVSMProjectionIsSinglePage(proj)) return;

    if (VividVSMProjectionIsDirectional(proj))
    {
        uint axis = proj.addressing.z;
        if (id.x >= axis * axis) return;
        int2 basePage = int2(id.x % axis, id.x / axis);
        uint sourceAddr = VividVSMCalcProjectionPageIndex(proj, 0u, (uint2)basePage);
        uint existing = _VSMPrototypeWritablePageTable[sourceAddr];
        if (VividVSMPageTableIsNative(existing)) return;

        uint remaining = proj.meta.w;
        uint baseDir = proj.identityAndOrigin.x;
        uint dirLocal = vsmId - baseDir;
        uint dirTotal = dirLocal + remaining;
        uint result = 0u;
        [loop]
        for (uint offset = 1u; offset < remaining; offset++)
        {
            uint targetId = vsmId + offset;
            if (targetId >= (uint)_VSMProjectionCount) break;
            int2 delta = _VSMClipmapPageOffsets[dirLocal * dirTotal + (dirLocal + offset)];
            int2 parentPage = (basePage + delta) >> offset;
            if (any(parentPage < 0) || any(parentPage >= (int)axis)) continue;
            uint targetAddr = VividVSMCalcProjectionPageIndex(_VSMProjections[targetId], 0u, (uint2)parentPage);
            uint entry = _VSMPrototypeWritablePageTable[targetAddr];
            if (!VividVSMPageTableIsNative(entry)) continue;
            result = VividVSMEncodePageTable(VividVSMPageTableAddress(entry), offset);
            break;
        }
        if (result != existing)
            _VSMPrototypeWritablePageTable[sourceAddr] = result;
    }
    else
    {
        uint minMip = proj.meta.z;
        uint maxMips = proj.addressing.w;
        if (maxMips <= 1u || minMip >= maxMips) return;
        uint minMipAxis = VividVSMMipPagesPerAxis(proj.addressing.z, minMip);
        if (id.x >= minMipAxis * minMipAxis) return;
        uint2 minLevelPage = uint2(id.x % minMipAxis, id.x / minMipAxis);

        int mappedLevel = -1;
        uint2 mappedPhys = 0u;
        [loop]
        for (int mip = (int)maxMips - 1; mip >= (int)minMip; --mip)
        {
            uint delta = (uint)(mip - (int)minMip);
            uint2 vPage = minLevelPage >> delta;
            uint addr = VividVSMCalcProjectionPageIndex(proj, (uint)mip, vPage);
            uint entry = _VSMPrototypeWritablePageTable[addr];
            if (VividVSMPageTableIsNative(entry))
            {
                mappedLevel = mip;
                mappedPhys = VividVSMPageTableAddress(entry);
            }
            else if (all((vPage << delta) == minLevelPage))
            {
                uint desired = mappedLevel >= 0
                    ? VividVSMEncodePageTable(mappedPhys, (uint)(mappedLevel - mip))
                    : 0u;
                if (desired != entry)
                    _VSMPrototypeWritablePageTable[addr] = desired;
            }
        }
    }
}

#include "../Culling/VSMLocalCasterPipeline.hlsl"
#include "../Culling/VSMUnityRigidIndirect.hlsl"
