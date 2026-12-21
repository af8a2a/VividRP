// VirtualShadowMapPhysicalPageManagement.usf / NaniteHZBCull.ush semantics:
// reversed-Z farthest reduction, half-resolution mip 0, seven mips per page.
Texture2DArray<float> _VSMHZB;
RWTexture2DArray<float> _VSMHZBOut0, _VSMHZBOut1, _VSMHZBOut2, _VSMHZBOut3;
RWTexture2DArray<float> _VSMHZBOut4, _VSMHZBOut5, _VSMHZBOut6;
StructuredBuffer<uint> _VSMHZBPreviousTable;
RWStructuredBuffer<uint> _VSMHZBPreviousTableRW;
StructuredBuffer<uint> _VSMHZBOwnersRead;
StructuredBuffer<uint4> _VSMHZBMetadataRead;
StructuredBuffer<VividVSMProjection> _VSMHZBPreviousProjections;
RWStructuredBuffer<VividVSMProjection> _VSMHZBPreviousProjectionsRW;
RWStructuredBuffer<uint4> _VSMHZBDeferred;
// Dispatch xyz, deferred count, recovered count. A source emits at most once.
RWByteAddressBuffer _VSMHZBDeferredArgs;
int _VSMHZBEnabled, _VSMHZBHistoryValid, _VSMHZBBuildLayer, _VSMHZBFullStatic, _VSMHZBFullFinal;

ByteAddressBuffer _VSMHZBPageWorkArgs;
RWByteAddressBuffer _VSMHZBBuildArgs;
StructuredBuffer<uint> _VSMHZBActivePages;
RWStructuredBuffer<uint> _VSMHZBActivePagesRW;
groupshared float g_VSMHZBDepth[256];
groupshared uint g_VSMHZBActiveCount;

bool VSMHZBSlotNeedsBuild(uint slot, out uint2 page, out uint dirtyFlags, out bool buildStatic, out bool buildFinal)
{
    uint row = (uint)max(_VSMPrototypePhysicalPagesPerRow, 1);
    page = uint2(slot % row, slot / row);
    dirtyFlags = 0u;
    buildStatic = false;
    buildFinal = false;
    if (slot >= (uint)_VSMPrototypePhysicalPageCapacity) return false;
    uint owner = _VSMHZBOwnersRead[slot];
    if (owner == 0u) return false;
    uint4 metadata = _VSMHZBMetadataRead[owner - 1u];
    if ((metadata.x & kVSMPageDeferred) != 0u) return false;
    // Before FinalizeDirtyPages dirty bits live in metadata.x; after FinalizeDirtyPages
    // completed redrawn bits are preserved in metadata.w.
    dirtyFlags = metadata.x | metadata.w;
    buildStatic = (_VSMHZBBuildLayer == 1 || _VSMHZBBuildLayer == 2)
        && (_VSMHZBFullStatic != 0 || (dirtyFlags & kVSMPageDirty) != 0u);
    buildFinal = (_VSMHZBBuildLayer == 0 || _VSMHZBBuildLayer == 2)
        && (_VSMHZBFullFinal != 0 || (dirtyFlags & (kVSMPageDirty | kVSMPageDynamicDirty)) != 0u);
    return buildStatic || buildFinal;
}

// Compact only physical pages that actually need HZB rebuild for the requested slice(s).
// On static-cached frames with no dynamic GPU-driven meshlets, this emits 0 active pages so
// VSMBuildShadowHZB & VSMBuildShadowHZBTop dispatch (0, 1, 1) with zero wasted VRAM traffic.
[numthreads(64, 1, 1)]
void VSMPrepareShadowHZB(uint lane : SV_GroupIndex)
{
    if (lane == 0u) g_VSMHZBActiveCount = 0u;
    GroupMemoryBarrierWithGroupSync();

    uint capacity = (uint)max(_VSMPrototypePhysicalPageCapacity, 0);
    bool scanAll = ((_VSMHZBBuildLayer == 1 || _VSMHZBBuildLayer == 2) && _VSMHZBFullStatic != 0)
        || ((_VSMHZBBuildLayer == 0 || _VSMHZBBuildLayer == 2) && _VSMHZBFullFinal != 0);
    uint srcCount = scanAll ? capacity : min(_VSMHZBPageWorkArgs.Load(12u), capacity);
    uint alignedCount = (srcCount + 63u) & ~63u;

    for (uint i = lane; i < alignedCount; i += 64u)
    {
        bool active = false;
        uint slot = 0u;
        if (i < srcCount)
        {
            slot = scanAll ? i : _VSMPageWorkList[capacity + i];
            uint2 unusedPage;
            uint unusedDirty;
            bool buildStatic, buildFinal;
            active = VSMHZBSlotNeedsBuild(slot, unusedPage, unusedDirty, buildStatic, buildFinal);
        }
        uint waveCount = WaveActiveCountBits(active);
        if (waveCount != 0u)
        {
            uint baseIdx = 0u;
            if (WaveIsFirstLane())
                InterlockedAdd(g_VSMHZBActiveCount, waveCount, baseIdx);
            baseIdx = WaveReadLaneFirst(baseIdx);
            uint rank = WavePrefixCountBits(active);
            if (active && baseIdx + rank < capacity)
                _VSMHZBActivePagesRW[baseIdx + rank] = slot;
        }
    }
    GroupMemoryBarrierWithGroupSync();

    if (lane == 0u)
    {
        uint pages = min(g_VSMHZBActiveCount, capacity);
        _VSMHZBBuildArgs.Store3(0u, uint3(pages * 16u, 1u, 1u));
        _VSMHZBBuildArgs.Store3(12u, uint3(pages, 1u, 1u));
    }
}

void VSMHZBStore(uint mip, uint3 pos, float depth)
{
    switch (mip)
    {
    case 0: _VSMHZBOut0[pos] = depth; break;
    case 1: _VSMHZBOut1[pos] = depth; break;
    case 2: _VSMHZBOut2[pos] = depth; break;
    case 3: _VSMHZBOut3[pos] = depth; break;
    default: _VSMHZBOut4[pos] = depth; break;
    }
}

// UE BuildHZBPerPageCS: sixteen 32x32 source tiles per physical page.
// Each 16x16 group produces mips 64, 32, 16, 8, 4, using 1 KiB LDS.
[numthreads(16, 16, 1)]
void VSMBuildShadowHZB(uint3 group : SV_GroupID, uint lane : SV_GroupIndex)
{
    uint slot = _VSMHZBActivePages[group.x / 16u];
    uint2 page;
    uint dirtyFlags;
    bool buildStatic, buildFinal;
    if (!VSMHZBSlotNeedsBuild(slot, page, dirtyFlags, buildStatic, buildFinal)) return;

    uint tile = group.x % 16u;
    uint2 origin = page * 128u + uint2(tile & 3u, tile >> 2u) * 32u;
    // ReductionCommon.ush: reverse Morton bits so every reduction reads
    // contiguous LDS banks and the surviving lanes stay together.
    uint2 pixel = 0u;
    [unroll] for (uint bit = 0u; bit < 4u; bit++)
        pixel |= uint2((lane >> (2u * bit)) & 1u, (lane >> (2u * bit + 1u)) & 1u) << (3u - bit);
    uint2 source = origin + pixel * 2u;

    // Static-cached pages already initialized Slice 0 (Final) from Slice 1 (Static) in ClearPhysicalPages,
    // so when only Slice 0 needs HZB rebuild we avoid reading Slice 1 altogether (-50% VRAM read bandwidth).
    bool needStaticRead = buildStatic || (dirtyFlags & kVSMPageDirty) != 0u;
    float4 staticDepth = 0.0f.xxxx;
    if (needStaticRead)
    {
        staticDepth.x = asfloat(_VSMPhysicalPagePool.Load(int4(source, 1, 0)));
        staticDepth.y = asfloat(_VSMPhysicalPagePool.Load(int4(source + uint2(1, 0), 1, 0)));
        staticDepth.z = asfloat(_VSMPhysicalPagePool.Load(int4(source + uint2(0, 1), 1, 0)));
        staticDepth.w = asfloat(_VSMPhysicalPagePool.Load(int4(source + uint2(1, 1), 1, 0)));
    }
    // Static first, retaining four depths for the pointwise dynamic merge when needed.
    for (int slice = 1; slice >= 0; slice--)
    {
        if (slice == 1 ? !buildStatic : !buildFinal) continue;
        float4 values = staticDepth;
        if (slice == 0)
        {
            float4 finalDepth;
            finalDepth.x = asfloat(_VSMPhysicalPagePool.Load(int4(source, 0, 0)));
            finalDepth.y = asfloat(_VSMPhysicalPagePool.Load(int4(source + uint2(1, 0), 0, 0)));
            finalDepth.z = asfloat(_VSMPhysicalPagePool.Load(int4(source + uint2(0, 1), 0, 0)));
            finalDepth.w = asfloat(_VSMPhysicalPagePool.Load(int4(source + uint2(1, 1), 0, 0)));
            values = needStaticRead ? max(staticDepth, finalDepth) : finalDepth;
        }
        float depth = min(min(values.x, values.y), min(values.z, values.w));
        g_VSMHZBDepth[lane] = depth;
        uint2 output = source >> 1u;
        _VSMHZBOut0[uint3(output, slice)] = depth;
        uint lanes = WaveGetLaneCount();
        [unroll] for (uint mip = 1u; mip < 5u; mip++)
        {
            uint dim = 16u >> mip, bank = dim * dim;
            if ((bank << 2u) > lanes) GroupMemoryBarrierWithGroupSync();
            if (lane < bank)
            {
                depth = min(min(depth, g_VSMHZBDepth[lane + bank]),
                    min(g_VSMHZBDepth[lane + 2u * bank], g_VSMHZBDepth[lane + 3u * bank]));
                output >>= 1u;
                VSMHZBStore(mip, uint3(output, slice), depth);
                g_VSMHZBDepth[lane] = depth;
            }
        }
    }
}

// UE BuildHZBPerPageTopCS: one 2x2 group per page produces mips 2 and 1.
[numthreads(2, 2, 1)]
void VSMBuildShadowHZBTop(uint3 group : SV_GroupID, uint3 tid : SV_GroupThreadID)
{
    uint slot = _VSMHZBActivePages[group.x];
    uint2 page;
    uint dirtyFlags;
    bool buildStatic, buildFinal;
    if (!VSMHZBSlotNeedsBuild(slot, page, dirtyFlags, buildStatic, buildFinal)) return;
    uint2 source = page * 4u + tid.xy * 2u;
    for (uint slice = 0u; slice < 2u; slice++)
    {
        if (slice == 1u ? !buildStatic : !buildFinal) continue;
        float depth = min(min(_VSMHZB.Load(int4(source, slice, 4)),
            _VSMHZB.Load(int4(source + uint2(1, 0), slice, 4))),
            min(_VSMHZB.Load(int4(source + uint2(0, 1), slice, 4)),
                _VSMHZB.Load(int4(source + uint2(1, 1), slice, 4))));
        g_VSMHZBDepth[tid.y * 2u + tid.x] = depth;
        _VSMHZBOut5[uint3(page * 2u + tid.xy, slice)] = depth;
        GroupMemoryBarrierWithGroupSync();
        if (all(tid.xy == 0u))
            _VSMHZBOut6[uint3(page, slice)] = min(min(g_VSMHZBDepth[0], g_VSMHZBDepth[1]),
                min(g_VSMHZBDepth[2], g_VSMHZBDepth[3]));
        GroupMemoryBarrierWithGroupSync();
    }
}

[numthreads(64, 1, 1)]
void VSMSnapshotShadowHZB(uint3 id : SV_DispatchThreadID)
{
    if (id.x < (uint)_VSMProjectionCount)
        _VSMHZBPreviousProjectionsRW[id.x] = _VSMProjections[id.x];
    if (id.x >= (uint)_VSMPrototypePageTableEntryCount) return;
    uint flags = _VSMPrototypePageMetadata[id.x].x;
    bool complete = (flags & kVSMPageAllocated) != 0u
        && (flags & (kVSMPageDirty | kVSMPageDynamicDirty | kVSMPageDeferred)) == 0u;
    uint entry = _VSMPrototypePageTable[id.x];
    _VSMHZBPreviousTableRW[id.x] = complete && VividVSMPageTableIsNative(entry) ? entry : 0u;
}

[numthreads(1, 1, 1)]
void VSMResetHZBDeferred(uint3 id : SV_DispatchThreadID)
{
    _VSMHZBDeferredArgs.Store4(0u, uint4(0u, 1u, 1u, 0u));
    _VSMHZBDeferredArgs.Store(16u, 0u);
}

[numthreads(64, 1, 1)]
void VSMResetHZBPostDraws(uint3 id : SV_DispatchThreadID)
{
    if (id.x < 2u * VIVIDRENDERERLISTID_COUNT)
        _VSMPrototypeMeshletPageIndirectArgs.Store(GetIndirectDrawArgsByteAddress(id.x)
            + VIVID_INDIRECT_DRAW_ARGS_INSTANCE_COUNT_OFFSET, 0u);
}

#if defined(VIVID_VSM_SHADOW_HZB)
// Nanite GetScreenRect(..., 4) + VirtualShadowMapPageOverlap.ush.
// Missing previous pages are only a MAIN-pass guess; the POST pass tests the
// current dirty pages and recovers the candidate before those pages are finalized.
bool VSMHZBRectOccluded(float2 low, float2 high, float depth, uint level, bool previous,
    bool maskToRenderedPages = false)
{
    uint resolution = (uint)_VSMPrototypeVirtualResolution;
    int2 pixelLow = clamp((int2)(saturate(low) * resolution + 0.5), 0, (int)resolution - 1);
    int2 pixelHigh = min((int2)(saturate(high) * resolution - 0.5), (int)resolution - 1);
    if (any(pixelHigh < pixelLow)) return true; // No pixel center can be rasterized.
    uint2 baseLow = (uint2)pixelLow >> 1u, baseHigh = (uint2)pixelHigh >> 1u;
    uint2 delta = baseHigh - baseLow;
    int2 mipXY = firstbithigh(delta);
    int mip = max(max(mipXY.x, mipXY.y) - 1, 0);
    mip += any((baseHigh >> mip) - (baseLow >> mip) > 3u) ? 1 : 0;
    // Cluster path: don't clamp a large rectangle down to the page level.
    // UE's instance/node traversal has a separate clamped-page variant.
    if (mip > 4) return false;
    uint2 first = baseLow >> mip, last = baseHigh >> mip;
    uint size = 64u >> mip, axis = (uint)_VSMPrototypePagesPerAxis;
    uint2 firstPage = first / size, lastPage = last / size;
    for (uint py = firstPage.y; py <= lastPage.y; py++)
    for (uint px = firstPage.x; px <= lastPage.x; px++)
    {
        uint index = level * axis * axis + py * axis + px;
        uint encoded;
        if (previous) encoded = _VSMHZBPreviousTable[index];
        else
        {
            uint flags = _VSMPrototypePageMetadata[index].x;
            uint dirty = _VSMPrototypeCasterLayer == 0 ? kVSMPageDirty : kVSMPageDynamicDirty;
            if (maskToRenderedPages && ((flags & dirty) == 0u || (flags & kVSMPageDeferred) != 0u)) continue;
            if ((flags & kVSMPageAllocated) == 0u || (flags & kVSMPageDeferred) != 0u) return false;
            encoded = _VSMPrototypePageTable[index];
        }
        if (!VividVSMPageTableIsNative(encoded)
            || VividVSMPageTableSlot(encoded, (uint)_VSMPrototypePhysicalPagesPerRow) >= (uint)_VSMPrototypePhysicalPageCapacity)
        {
            if (maskToRenderedPages) continue;
            return false;
        }
        uint2 pageOrigin = uint2(px, py) * size;
        uint2 cellLow = max(first, pageOrigin) - pageOrigin;
        uint2 cellHigh = min(last, pageOrigin + size - 1u) - pageOrigin;
        uint2 physical = VividVSMPageTableAddress(encoded) * size;
        uint slice = _VSMPrototypeCasterLayer == 0 ? 1u : 0u;
        float furthest = 1.0;
        for (uint y = cellLow.y; y <= cellHigh.y; y++)
        for (uint x = cellLow.x; x <= cellHigh.x; x++)
            furthest = min(furthest, _VSMHZB.Load(int4(physical + uint2(x, y), slice, mip)));
        if (depth >= furthest) return false;
    }
    return true;
}

bool VSMHZBOccluded(VividMeshletRenderRequestPacked request, uint level, bool previous)
{
    if (_VSMHZBEnabled == 0 || (previous && _VSMHZBHistoryValid == 0)) return false;
    float4x4 objectToWorldMatrix;
    float wpoPadWS;
    if (!TryPullInstanceBoundsTransform(request.InstanceID_LOD, objectToWorldMatrix, wpoPadWS))
        return false;
    VividDecodedMeshlet meshlet = PullMeshletData(request.MeshletID);
    VividVSMLocalBounds bounds = VividVSMLoadMeshletBounds(request.MeshletID, meshlet.BoundingSphere);
    float4x4 projection = previous ? _VSMHZBPreviousProjections[level].worldToShadow
        : _VSMProjections[level].worldToShadow;
    float4x4 transform = mul(projection, objectToWorldMatrix);
    float4 center = mul(transform, float4(bounds.center, 1.0));
    float3 support = bounds.sphere ? bounds.radius * float3(length(transform[0].xyz),
        length(transform[1].xyz), length(transform[2].xyz)) : float3(
        dot(abs(transform[0].xyz), bounds.extent), dot(abs(transform[1].xyz), bounds.extent),
        dot(abs(transform[2].xyz), bounds.extent));
    if (wpoPadWS > 0.0)
    {
        support += wpoPadWS * float3(
            length(projection[0].xyz),
            length(projection[1].xyz),
            length(projection[2].xyz));
    }
    float3 magnitude = float3(dot(abs(transform[0].xyz), abs(bounds.center)) + abs(transform[0].w),
        dot(abs(transform[1].xyz), abs(bounds.center)) + abs(transform[1].w),
        dot(abs(transform[2].xyz), abs(bounds.center)) + abs(transform[2].w)) + support;
    support += 1e-6 * magnitude + 1e-7;
    if (!all(isfinite(center)) || !all(isfinite(support)) || center.w <= 0.0
        || any(transform[3].xyz != 0.0)) return false;
    float3 low = (center.xyz - support) / center.w, high = (center.xyz + support) / center.w;
    if (high.z >= 1.0 || high.z <= 0.0) return false;
    return VSMHZBRectOccluded(low.xy, high.xy, high.z, level, previous, true);
}
#endif
