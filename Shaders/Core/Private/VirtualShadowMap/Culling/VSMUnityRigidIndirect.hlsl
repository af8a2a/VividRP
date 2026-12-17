#ifndef VIVIDRP_VSM_UNITY_RIGID_INDIRECT_INCLUDED
#define VIVIDRP_VSM_UNITY_RIGID_INDIRECT_INCLUDED

// Phase 3: GPU multi-view page-level culling and 4x4 windowed indirect draw
// generation for opaque rigid Unity MeshRenderers across BOTH Directional Clipmaps
// and Local VSMs (Point / Spot / Rect / Tube).

struct VSMUnityRigidInstanceData
{
    float4x4 objectToWorld;          // offset 0  (64B)
    float4 localBoundsCenterAndLayer;// offset 64 (16B): xyz = centerOS, asuint(w) = 1u << layer
    float4 localBoundsExtentAndBatch;// offset 80 (16B): xyz = extentOS, asuint(w) = batchIndex
    float4 worldSphere;              // offset 96 (16B): xyz = centerWS, w = radiusWS
};

struct VSMUnityRigidBatchMeshInfo
{
    uint indexCountPerInstance;
    uint startIndexLocation;
    int baseVertexLocation;
    uint reserved;
};

int _VSMUnityRigidIsLocal;
int _VSMUnityRigidCombinedLayers;
uint _VSMUnityRigidLayerMask;
uint _VSMUnityRigidStaticInstanceCount;
uint _VSMUnityRigidStaticBatchCount;
uint _VSMUnityRigidInstanceCount;
uint _VSMUnityRigidBatchCount;
uint _VSMUnityRigidMaxJobs;
uint _VSMUnityRigidMaxPageRequests;
uint _VSMUnityRigidCameraCullingMask;

#define VIVID_VSM_UNITY_RIGID_VIEW_LAYER_BIT 0x80000000u

StructuredBuffer<VSMUnityRigidInstanceData> _VSMUnityRigidInstances;
StructuredBuffer<VSMUnityRigidBatchMeshInfo> _VSMUnityRigidBatchMeshInfos;
StructuredBuffer<VividVSMActiveView> _VSMUnityRigidActiveViews;
StructuredBuffer<uint2> _VSMUnityRigidJobs;
StructuredBuffer<uint> _VSMUnityRigidBatchWindowCounts;
StructuredBuffer<uint2> _VSMUnityRigidBatchOffsets;

RWStructuredBuffer<VividVSMActiveView> _VSMUnityRigidActiveViewsRW;
RWByteAddressBuffer _VSMUnityRigidCullDispatchArgsRW;
RWByteAddressBuffer _VSMUnityRigidEmitDispatchArgsRW;
RWStructuredBuffer<uint> _VSMUnityRigidBatchWindowCountsRW;
RWStructuredBuffer<uint2> _VSMUnityRigidJobsRW;
RWByteAddressBuffer _VSMUnityRigidIndirectArgsRW;
RWStructuredBuffer<uint2> _VSMUnityRigidBatchOffsetsRW;
RWStructuredBuffer<uint4> _VSMUnityRigidPageRequestsRW;

uint VividVSMEncodeUnityRigidViewExtent(uint vsmId, uint mipPages, uint2 extent)
{
    return (vsmId & 0xFFFFu)
        | ((mipPages & 0xFFu) << 16u)
        | (((clamp(extent.x, 1u, 16u) - 1u) & 0xFu) << 24u)
        | (((clamp(extent.y, 1u, 16u) - 1u) & 0xFu) << 28u);
}

uint DecodeUnityRigidViewLayer(VividVSMActiveView view)
{
    return _VSMUnityRigidCombinedLayers != 0
        ? ((view.mipLevel & VIVID_VSM_UNITY_RIGID_VIEW_LAYER_BIT) != 0u ? 1u : 0u)
        : (uint)_VSMPrototypeCasterLayer;
}

uint DecodeUnityRigidViewMip(VividVSMActiveView view)
{
    return view.mipLevel & ~VIVID_VSM_UNITY_RIGID_VIEW_LAYER_BIT;
}

bool IsVSMUnityRigidPageRelevant(uint virtualPageIndex, uint layer)
{
    if (virtualPageIndex >= (uint)_VSMPrototypePageTableEntryCount
        || !VividVSMPageTableIsRenderable(_VSMPrototypePageTable[virtualPageIndex]))
    {
        return false;
    }

    const uint flags = _VSMPrototypePageMetadata[virtualPageIndex].x;
    if ((flags & kVSMPageAllocated) == 0u || (flags & kVSMPageDeferred) != 0u)
        return false;

    return (flags & (layer == 0u ? kVSMPageDirty : kVSMPageDynamicDirty)) != 0u;
}

bool VSMUnityRigidOverlapsReceiverMask(uint page, uint2 coord, uint2 low, uint2 high, uint layer)
{
    return _VSMReceiverMaskEnabled == 0 || layer == 0u
        || VividVSMReceiverMaskOverlapsRect(_VSMPageReceiverMasks[page], coord, low, high,
            (uint)_VSMPrototypePageSize);
}

uint CompactUnityRigidViewsForLayer(uint layer, bool encodeLayerBit, uint pageSize, uint maxViews, inout uint activeCount)
{
    uint added = 0u;
    uint layerTag = (encodeLayerBit && layer != 0u) ? VIVID_VSM_UNITY_RIGID_VIEW_LAYER_BIT : 0u;
    if (_VSMUnityRigidIsLocal == 0)
    {
        uint axis = (uint)max(_VSMPrototypePagesPerAxis, 1);
        uint virtRes = axis * pageSize;
        [loop]
        for (uint vsmId = 0u; vsmId < (uint)_VSMProjectionCount; vsmId++)
        {
            uint4 bounds = _VSMUncachedPageRectBounds[vsmId * 2u + layer];
            if (all(bounds.xy <= bounds.zw) && activeCount < maxViews)
            {
                VividVSMActiveView view;
                view.vsmId = vsmId;
                view.mipLevel = layerTag;
                view.virtualResolution = virtRes;
                view.boundRectIndex = vsmId;
                _VSMUnityRigidActiveViewsRW[activeCount++] = view;
                added++;
            }
        }
    }
    else
    {
        uint startVsm = (uint)max(_VSMCompactStartVSMId, 0);
        [loop]
        for (uint vsmId = startVsm; vsmId < (uint)_VSMProjectionCount; vsmId++)
        {
            VividVSMProjection proj = _VSMProjections[vsmId];
            if ((proj.meta.y & VIVID_VSM_PROJ_FLAG_UNREFERENCED) != 0u)
                continue;
            bool isSingle = VividVSMProjectionIsSinglePage(proj);
            uint minMip = isSingle ? 0u : proj.meta.z;
            uint maxMips = isSingle ? 1u : max(proj.addressing.w, 1u);
            [loop]
            for (uint mip = minMip; mip < maxMips; mip++)
            {
                uint boundRectIndex = proj.extended.y + mip;
                if (boundRectIndex >= (uint)_VSMUnifiedTotalBoundRects)
                    break;
                uint4 bounds = _VSMUncachedPageRectBounds[boundRectIndex * 2u + layer];
                if (all(bounds.xy <= bounds.zw) && activeCount < maxViews)
                {
                    uint mipPages = isSingle ? 1u : VividVSMMipPagesPerAxis(proj.addressing.z, mip);
                    VividVSMActiveView view;
                    view.vsmId = vsmId;
                    view.mipLevel = mip | layerTag;
                    view.virtualResolution = mipPages * pageSize;
                    view.boundRectIndex = boundRectIndex;
                    _VSMUnityRigidActiveViewsRW[activeCount++] = view;
                    added++;
                }
            }
        }
    }
    return added;
}

// Stage 1: Compact dirty (VSMId, Mip) views for active caster layer(s) and reset counters/args.
// Dispatch: (1, 1, 1)
[numthreads(1, 1, 1)]
void VSMUnityRigidPrepareCS(uint3 id : SV_DispatchThreadID)
{
    uint activeCount = 0u;
    uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
    uint maxViews = (uint)max(_VSMUnifiedMaxActiveViews, 1);
    uint maxLayerInstances = 0u;

    if (_VSMUnityRigidCombinedLayers == 0)
    {
        CompactUnityRigidViewsForLayer((uint)_VSMPrototypeCasterLayer, false, pageSize, maxViews, activeCount);
        if (activeCount > 0u)
            maxLayerInstances = _VSMUnityRigidInstanceCount;
    }
    else
    {
        uint layerMask = _VSMUnityRigidLayerMask != 0u ? _VSMUnityRigidLayerMask : 3u;
        uint staticInstCount = _VSMUnityRigidStaticInstanceCount;
        uint dynamicInstCount = _VSMUnityRigidInstanceCount > staticInstCount
            ? (_VSMUnityRigidInstanceCount - staticInstCount) : 0u;
        uint staticBatchCount = _VSMUnityRigidStaticBatchCount;
        uint dynamicBatchCount = _VSMUnityRigidBatchCount > staticBatchCount
            ? (_VSMUnityRigidBatchCount - staticBatchCount) : 0u;

        if ((layerMask & 1u) != 0u && staticInstCount > 0u && staticBatchCount > 0u)
        {
            uint staticViews = CompactUnityRigidViewsForLayer(0u, true, pageSize, maxViews, activeCount);
            if (staticViews > 0u)
                maxLayerInstances = max(maxLayerInstances, staticInstCount);
        }
        if ((layerMask & 2u) != 0u && dynamicInstCount > 0u && dynamicBatchCount > 0u)
        {
            uint dynamicViews = CompactUnityRigidViewsForLayer(1u, true, pageSize, maxViews, activeCount);
            if (dynamicViews > 0u)
                maxLayerInstances = max(maxLayerInstances, dynamicInstCount);
        }
    }

    uint instGroups = (activeCount > 0u && maxLayerInstances > 0u)
        ? (maxLayerInstances + 63u) / 64u : 0u;
    _VSMUnityRigidCullDispatchArgsRW.Store4(0u, uint4(instGroups, activeCount, 1u, activeCount));
    _VSMUnityRigidEmitDispatchArgsRW.Store4(0u, uint4(0u, 1u, 1u, 0u));

    [loop]
    for (uint b = 0u; b < _VSMUnityRigidBatchCount; b++)
    {
        _VSMUnityRigidBatchWindowCountsRW[b] = 0u;
        VSMUnityRigidBatchMeshInfo info = _VSMUnityRigidBatchMeshInfos[b];
        uint byteOffset = b * 20u;
        _VSMUnityRigidIndirectArgsRW.Store4(
            byteOffset,
            uint4(info.indexCountPerInstance, 0u, info.startIndexLocation, asuint(info.baseVertexLocation)));
        _VSMUnityRigidIndirectArgsRW.Store(byteOffset + 16u, 0u);
    }
}

bool TryProjectUnityRigidInstanceToView(
    VSMUnityRigidInstanceData inst,
    VividVSMActiveView view,
    uint layer,
    uint globalBatchIdx,
    out VividVSMProjection proj,
    out uint mipBase,
    out uint mipPages,
    out uint2 minPage,
    out uint2 maxPage,
    out uint2 minTexel,
    out uint2 maxTexel)
{
    proj = (VividVSMProjection)0;
    mipBase = 0u;
    mipPages = 1u;
    minPage = 0u;
    maxPage = 0u;
    minTexel = 0u;
    maxTexel = 0u;

    uint layerMaskBit = asuint(inst.localBoundsCenterAndLayer.w);
    if ((layerMaskBit & _VSMUnityRigidCameraCullingMask) == 0u)
        return false;

    if (view.vsmId >= (uint)_VSMProjectionCount)
        return false;
    proj = _VSMProjections[view.vsmId];

    if (_VSMUnityRigidIsLocal != 0 && !VividVSMProjectionIsDirectional(proj)
        && !VividVSMInstanceIntersectsLocalLight(proj, inst.worldSphere))
    {
        return false;
    }

    float wpoPadWS = globalBatchIdx < _VSMUnityRigidBatchCount
        ? max(asfloat(_VSMUnityRigidBatchMeshInfos[globalBatchIdx].reserved), 0.0)
        : 0.0;

    float4x4 localToShadow = mul(proj.worldToShadow, inst.objectToWorld);
    uint2 lowTexel, highTexel;
    if (!VividVSMProjectCasterBoundsUnified(
            proj,
            inst.localBoundsCenterAndLayer.xyz,
            inst.localBoundsExtentAndBatch.xyz,
            0.0,
            false,
            localToShadow,
            wpoPadWS,
            view.virtualResolution,
            lowTexel,
            highTexel))
    {
        return false;
    }

    uint pageSize = (uint)max(_VSMPrototypePageSize, 1);
    mipPages = max(view.virtualResolution / pageSize, 1u);
    minPage = min(lowTexel / pageSize, mipPages - 1u);
    maxPage = min(highTexel / pageSize, mipPages - 1u);

    uint4 bounds = _VSMUncachedPageRectBounds[view.boundRectIndex * 2u + layer];
    if (!VividVSMClipCasterRect(bounds, pageSize, minPage, maxPage, lowTexel, highTexel))
        return false;

    uint dirtyFlag = layer == 0u ? kVSMPageDirty : kVSMPageDynamicDirty;
    bool useReceiverMask = layer != 0u && _VSMReceiverMaskEnabled != 0;
    if (_VSMUnityRigidIsLocal == 0)
    {
        if (_VSMPageCullHierarchyEnabled != 0
            && !VividVSMHierarchyOverlaps(view.vsmId, mipPages, pageSize, dirtyFlag, useReceiverMask, lowTexel, highTexel))
        {
            return false;
        }
        mipBase = view.vsmId * mipPages * mipPages;
    }
    else
    {
        uint viewMip = DecodeUnityRigidViewMip(view);
        if (!VividVSMHierarchyOverlapsUnified(proj, viewMip, dirtyFlag, useReceiverMask, lowTexel, highTexel))
            return false;
        mipBase = VividVSMCalcProjectionPageIndex(proj, viewMip, 0u);
    }

    minTexel = lowTexel;
    maxTexel = highTexel;
    return true;
}

// Stage 2: Per-(instance, activeView) page-level culling & exact 4x4 window counting.
// DispatchIndirect: _VSMUnityRigidCullDispatchArgsRW (offset 0)
[numthreads(64, 1, 1)]
void VSMUnityRigidCullAndCountCS(uint3 id : SV_DispatchThreadID)
{
    VividVSMActiveView view = _VSMUnityRigidActiveViews[id.y];
    uint layer = DecodeUnityRigidViewLayer(view);

    uint layerInstOffset = 0u;
    uint layerInstCount = _VSMUnityRigidInstanceCount;
    uint layerBatchOffset = 0u;
    uint layerBatchCount = _VSMUnityRigidBatchCount;
    if (_VSMUnityRigidCombinedLayers != 0)
    {
        if (layer == 0u)
        {
            layerInstCount = _VSMUnityRigidStaticInstanceCount;
            layerBatchCount = _VSMUnityRigidStaticBatchCount;
        }
        else
        {
            layerInstOffset = _VSMUnityRigidStaticInstanceCount;
            layerInstCount = _VSMUnityRigidInstanceCount > layerInstOffset
                ? (_VSMUnityRigidInstanceCount - layerInstOffset) : 0u;
            layerBatchOffset = _VSMUnityRigidStaticBatchCount;
            layerBatchCount = _VSMUnityRigidBatchCount > layerBatchOffset
                ? (_VSMUnityRigidBatchCount - layerBatchOffset) : 0u;
        }
    }
    if (id.x >= layerInstCount)
        return;

    uint globalInstIdx = layerInstOffset + id.x;
    VSMUnityRigidInstanceData inst = _VSMUnityRigidInstances[globalInstIdx];
    uint localBatchIdx = asuint(inst.localBoundsExtentAndBatch.w);
    if (localBatchIdx >= layerBatchCount)
        return;
    uint globalBatchIdx = layerBatchOffset + localBatchIdx;

    VividVSMProjection proj;
    uint mipBase, mipPages;
    uint2 minPage, maxPage, minTexel, maxTexel;
    if (!TryProjectUnityRigidInstanceToView(inst, view, layer, globalBatchIdx, proj, mipBase, mipPages, minPage, maxPage, minTexel, maxTexel))
        return;

    uint windowSize = (uint)max(_VSMRasterWindowPages, 1);
    uint windowCount = 0u;
    [loop]
    for (uint wy = minPage.y; wy <= maxPage.y; wy += windowSize)
    [loop]
    for (uint wx = minPage.x; wx <= maxPage.x; wx += windowSize)
    {
        uint2 low = uint2(wx, wy);
        uint2 high = min(low + windowSize - 1u, maxPage);
        bool nonempty = false;
        [loop]
        for (uint py = low.y; py <= high.y && !nonempty; py++)
        [loop]
        for (uint px = low.x; px <= high.x; px++)
        {
            uint pageIdx = mipBase + py * mipPages + px;
            if (IsVSMUnityRigidPageRelevant(pageIdx, layer)
                && VSMUnityRigidOverlapsReceiverMask(pageIdx, uint2(px, py), minTexel, maxTexel, layer))
            {
                nonempty = true;
                break;
            }
        }
        if (nonempty)
            windowCount++;
    }

    if (windowCount == 0u)
        return;

    InterlockedAdd(_VSMUnityRigidBatchWindowCountsRW[globalBatchIdx], windowCount);

    uint jobIdx = 0u;
    _VSMUnityRigidEmitDispatchArgsRW.InterlockedAdd(12u, 1u, jobIdx);
    if (jobIdx < _VSMUnityRigidMaxJobs)
        _VSMUnityRigidJobsRW[jobIdx] = uint2(globalInstIdx, id.y);
}

// Stage 3: Exclusive prefix sum across batches -> per-batch request offsets & indirect emit dispatch args.
// Dispatch: (1, 1, 1)
[numthreads(1, 1, 1)]
void VSMUnityRigidPrefixSumArgsCS(uint3 id : SV_DispatchThreadID)
{
    uint jobCount = min(_VSMUnityRigidEmitDispatchArgsRW.Load(12u), _VSMUnityRigidMaxJobs);
    uint emitGroups = jobCount > 0u ? (jobCount + 63u) / 64u : 0u;
    _VSMUnityRigidEmitDispatchArgsRW.Store3(0u, uint3(emitGroups, 1u, 1u));

    uint runningOffset = 0u;
    [loop]
    for (uint b = 0u; b < _VSMUnityRigidBatchCount; b++)
    {
        uint wanted = _VSMUnityRigidBatchWindowCounts[b];
        uint remaining = runningOffset < _VSMUnityRigidMaxPageRequests
            ? (_VSMUnityRigidMaxPageRequests - runningOffset) : 0u;
        uint capacity = min(wanted, remaining);
        _VSMUnityRigidBatchOffsetsRW[b] = uint2(runningOffset, capacity);
        runningOffset += capacity;

        VSMUnityRigidBatchMeshInfo info = _VSMUnityRigidBatchMeshInfos[b];
        uint byteOffset = b * 20u;
        // StartInstanceLocation stays 0 for cross-API SV_InstanceID determinism;
        // vertex shader offsets by _VSMUnityRigidBatchOffsets[batchIndex].x.
        _VSMUnityRigidIndirectArgsRW.Store4(
            byteOffset,
            uint4(info.indexCountPerInstance, 0u, info.startIndexLocation, asuint(info.baseVertexLocation)));
        _VSMUnityRigidIndirectArgsRW.Store(byteOffset + 16u, 0u);
    }
}

// Stage 4: Emit compacted 4x4 page windows for surviving (instance, activeView) jobs.
// DispatchIndirect: _VSMUnityRigidEmitDispatchArgsRW (offset 0)
[numthreads(64, 1, 1)]
void VSMUnityRigidEmitWindowsCS(uint3 id : SV_DispatchThreadID)
{
    uint jobCount = min(_VSMUnityRigidEmitDispatchArgsRW.Load(12u), _VSMUnityRigidMaxJobs);
    if (id.x >= jobCount)
        return;

    uint2 job = _VSMUnityRigidJobs[id.x];
    uint globalInstIdx = job.x;
    uint activeViewIdx = job.y;
    if (globalInstIdx >= _VSMUnityRigidInstanceCount)
        return;

    VividVSMActiveView view = _VSMUnityRigidActiveViews[activeViewIdx];
    uint layer = DecodeUnityRigidViewLayer(view);
    uint layerBatchOffset = (_VSMUnityRigidCombinedLayers != 0 && layer != 0u)
        ? _VSMUnityRigidStaticBatchCount : 0u;

    VSMUnityRigidInstanceData inst = _VSMUnityRigidInstances[globalInstIdx];
    uint globalBatchIdx = layerBatchOffset + asuint(inst.localBoundsExtentAndBatch.w);
    if (globalBatchIdx >= _VSMUnityRigidBatchCount)
        return;

    uint2 batchRange = _VSMUnityRigidBatchOffsets[globalBatchIdx];
    if (batchRange.y == 0u)
        return;

    VividVSMProjection proj;
    uint mipBase, mipPages;
    uint2 minPage, maxPage, minTexel, maxTexel;
    if (!TryProjectUnityRigidInstanceToView(inst, view, layer, globalBatchIdx, proj, mipBase, mipPages, minPage, maxPage, minTexel, maxTexel))
        return;

    uint windowSize = (uint)max(_VSMRasterWindowPages, 1);
    uint argsInstanceCountOffset = globalBatchIdx * 20u + 4u;

    [loop]
    for (uint wy = minPage.y; wy <= maxPage.y; wy += windowSize)
    [loop]
    for (uint wx = minPage.x; wx <= maxPage.x; wx += windowSize)
    {
        uint2 low = uint2(wx, wy);
        uint2 high = min(low + windowSize - 1u, maxPage);
        bool nonempty = false;
        uint2 clippedLow = high;
        uint2 clippedHigh = low;
        [loop]
        for (uint py = low.y; py <= high.y; py++)
        [loop]
        for (uint px = low.x; px <= high.x; px++)
        {
            uint pageIdx = mipBase + py * mipPages + px;
            if (IsVSMUnityRigidPageRelevant(pageIdx, layer)
                && VSMUnityRigidOverlapsReceiverMask(pageIdx, uint2(px, py), minTexel, maxTexel, layer))
            {
                nonempty = true;
                clippedLow = min(clippedLow, uint2(px, py));
                clippedHigh = max(clippedHigh, uint2(px, py));
            }
        }
        if (nonempty)
        {
            uint localSlot = 0u;
            _VSMUnityRigidIndirectArgsRW.InterlockedAdd(argsInstanceCountOffset, 1u, localSlot);
            if (localSlot < batchRange.y)
            {
                uint originPage = mipBase + clippedLow.y * mipPages + clippedLow.x;
                uint2 extent = clippedHigh - clippedLow + 1u;
                _VSMUnityRigidPageRequestsRW[batchRange.x + localSlot] = uint4(
                    globalInstIdx,
                    originPage,
                    VividVSMEncodeUnityRigidViewExtent(view.vsmId, mipPages, extent),
                    mipBase);
            }
            else
            {
                _VSMUnityRigidIndirectArgsRW.InterlockedAdd(argsInstanceCountOffset, 0xffffffffu);
            }
        }
    }
}

#endif
