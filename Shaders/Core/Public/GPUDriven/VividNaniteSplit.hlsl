#ifndef VIVIDRP_NANITE_SPLIT_INCLUDED
#define VIVIDRP_NANITE_SPLIT_INCLUDED

// Verbatim port of Unreal Engine 5.7.4 NaniteSplit.usf + WorkDistribution.ush
// adapted to VividRP's GPUDriven VisibleMeshletRenderRequests & PrimitiveScene buffers.

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GPUDriven/VividNaniteTessellation.hlsl"

#define VIVID_NANITE_SPLIT_GROUP_SIZE 32u

StructuredBuffer<VividMeshletVertex> _SharedVertexBuffer;
RWByteAddressBuffer _SplitWorkQueueData;
ByteAddressBuffer _CurrentSplitWorkQueueData;
RWByteAddressBuffer _NextSplitWorkQueueData;
RWStructuredBuffer<VividWorkQueueState> _SplitWorkQueueState;
StructuredBuffer<VividWorkQueueState> _SplitWorkQueueStateSRV;
RWStructuredBuffer<uint> _PatchSplitArgs0;
RWStructuredBuffer<uint> _PatchSplitArgs1;
StructuredBuffer<uint> _CurrentPatchSplitArgs;
RWStructuredBuffer<uint> _NextPatchSplitArgs;
RWStructuredBuffer<VividVisiblePatch> _RWVisiblePatches;
RWStructuredBuffer<uint> _RWVisiblePatchesArgs;

StructuredBuffer<VividMeshletRenderRequestPacked> _TessSourceMeshletRequests;
ByteAddressBuffer _TessSourceIndirectDrawArgs;

float4x4 _TessViewMatrix;
float4 _TessFrustumPlanes[6];
float4 _TessParams; // x = LODScale, y = NearPlane, z = InvDiceRate, w = isOrtho (1/0)
uint _TessMaxCandidatePatches;
uint _TessMaxVisiblePatches;
uint _TessSplitLevel;
uint _TessMaxSplitLevels;
uint _TessSourceRasterBinBase;
uint _TessSourceRasterBinCount;

// Verbatim UE PR #10648 (WorkDistribution.ush::MyFindNthSetBit)
uint VividFindNthSetBit(const uint mask, const int index)
{
    const int last = (int)countbits(mask) - index - 1;

    uint p = 16u;
    p = (int)countbits(mask >> p) <= last ? (p - 8u) : (p + 8u);
    p = (int)countbits(mask >> p) <= last ? (p - 4u) : (p + 4u);
    p = (int)countbits(mask >> p) <= last ? (p - 2u) : (p + 2u);
    p = (int)countbits(mask >> p) <= last ? (p - 1u) : (p + 1u);
    p = (int)countbits(mask >> p) == last ? (p - 1u) : p;
    return p;
}

uint VividPullTessIndex(const VividDecodedMeshlet meshlet, const uint indexID)
{
    const uint absoluteIndexID = meshlet.TriangleOffset + indexID;
    const uint packedIndices = _SharedIndexBuffer.Load((absoluteIndexID / 4u) * 4u);
    const uint shiftAmount = (absoluteIndexID % 4u) * 8u;
    return (packedIndices >> shiftAmount) & 0xFFu;
}

uint VividSplitQueueAdd()
{
    uint writeOffset;
    InterlockedAdd(_SplitWorkQueueState[0].WriteOffset, 1u, writeOffset);
    InterlockedAdd(_SplitWorkQueueState[0].TaskCount, 1);
    return writeOffset;
}

bool VividTessFrustumVisible(
    const float3 boundsMinOS,
    const float3 boundsMaxOS,
    const float4x4 objectToWorld)
{
    const VividInstanceCullBounds bounds = VividBuildInstanceCullBounds(boundsMinOS, boundsMaxOS, objectToWorld);
    return VividInstanceFrustumVisible(bounds, _TessFrustumPlanes);
}

void VividEmitVisiblePatch(const uint4 encoded, const uint pattern)
{
    uint visOffset;
    InterlockedAdd(_RWVisiblePatchesArgs[3], 1u, visOffset);
    if (visOffset < _TessMaxVisiblePatches)
    {
        VividVisiblePatch visiblePatch;
        visiblePatch.Encoded = encoded;
        visiblePatch.Pattern = pattern;
        _RWVisiblePatches[visOffset] = visiblePatch;
    }
}

// Reset queue state, visible patch args, and ping-pong split args before seeding bins.
[numthreads(VIVID_TESSELLATION_MAX_PATCH_SPLIT_LEVELS + 1u, 1, 1)]
void CSResetTessellationQueues(const uint3 dispatchThreadID : SV_DispatchThreadID)
{
    const uint level = dispatchThreadID.x;
    const uint offset = level * VIVID_PATCH_SPLIT_ARG_COUNT;
    _PatchSplitArgs0[offset + 0u] = 0u;
    _PatchSplitArgs0[offset + 1u] = 1u;
    _PatchSplitArgs0[offset + 2u] = 1u;
    _PatchSplitArgs0[offset + 3u] = 0u;
    _PatchSplitArgs0[offset + 4u] = 0u;
    _PatchSplitArgs0[offset + 5u] = 0u;
    _PatchSplitArgs0[offset + 6u] = 0u;
    _PatchSplitArgs0[offset + 7u] = 0u;

    _PatchSplitArgs1[offset + 0u] = 0u;
    _PatchSplitArgs1[offset + 1u] = 1u;
    _PatchSplitArgs1[offset + 2u] = 1u;
    _PatchSplitArgs1[offset + 3u] = 0u;
    _PatchSplitArgs1[offset + 4u] = 0u;
    _PatchSplitArgs1[offset + 5u] = 0u;
    _PatchSplitArgs1[offset + 6u] = 0u;
    _PatchSplitArgs1[offset + 7u] = 0u;

    if (level == 0u)
    {
        _SplitWorkQueueState[0].ReadOffset = 0u;
        _SplitWorkQueueState[0].WriteOffset = 0u;
        _SplitWorkQueueState[0].TaskCount = 0;

        [unroll]
        for (uint i = 0u; i < 8u; ++i)
            _RWVisiblePatchesArgs[i] = (i == 1u || i == 2u) ? 1u : 0u;
    }
}

// Builds indirect dispatch args for seeding triangles from a specific programmable raster bin.
// Stored at _PatchSplitArgs1[0..4]: (meshletCount, 1, 1, meshletCount, startInstance).
[numthreads(1, 1, 1)]
void CSPrepareTessSeedArgs(const uint3 dispatchThreadID : SV_DispatchThreadID)
{
    if (dispatchThreadID.x != 0u)
        return;

    const uint binIndex = _TessSourceRasterBinBase;
    const uint4 drawArgs = _TessSourceIndirectDrawArgs.Load4(binIndex * VIVID_INDIRECT_DRAW_ARGS_STRIDE);
    const uint meshletCount = drawArgs.y;
    const uint startInstance = drawArgs.w;

    _PatchSplitArgs1[0u] = meshletCount;
    _PatchSplitArgs1[1u] = 1u;
    _PatchSplitArgs1[2u] = 1u;
    _PatchSplitArgs1[3u] = meshletCount;
    _PatchSplitArgs1[4u] = startInstance;
}

// Seeds base triangles from a visible tessellation raster bin into VisiblePatches (small)
// or SplitWorkQueue (large triangles needing recursive PatchSplit).
[numthreads(64, 1, 1)]
void CSSeedClusterPatches(const uint3 groupID : SV_GroupID, const uint3 groupThreadID : SV_GroupThreadID)
{
    const uint meshletCount = _CurrentPatchSplitArgs[3u];
    const uint startInstance = _CurrentPatchSplitArgs[4u];
    if (groupID.x >= meshletCount)
        return;

    const uint visibleRequestIndex = startInstance + groupID.x;
    const VividMeshletRenderRequestPacked request = _TessSourceMeshletRequests[visibleRequestIndex];
    if (request.MeshletID >= _MeshletCount)
        return;

    const VividDecodedMeshlet meshlet = PullMeshletData(request.MeshletID);
    const VividInstanceMeshletCullData instanceData = PullInstanceMeshletCullData(request.InstanceID_LOD);
    const VividMeshletPositionQuant posQuant = _SharedMeshletPositionQuantBuffer[request.MeshletID];

    const float lodScale = _TessParams.x;
    const float nearPlane = max(_TessParams.y, 1e-4f);
    const float invDiceRate = _TessParams.z;
    const bool bOrtho = _TessParams.w > 0.5f;

    for (uint triIndex = groupThreadID.x; triIndex < meshlet.TriangleCount; triIndex += 64u)
    {
        const uint i0 = VividPullTessIndex(meshlet, triIndex * 3u + 0u);
        const uint i1 = VividPullTessIndex(meshlet, triIndex * 3u + 1u);
        const uint i2 = VividPullTessIndex(meshlet, triIndex * 3u + 2u);

        const float3 posOS0 = DecodeVividMeshletQuantizedPosition(_SharedVertexPositionBuffer[meshlet.VertexOffset + i0], posQuant);
        const float3 posOS1 = DecodeVividMeshletQuantizedPosition(_SharedVertexPositionBuffer[meshlet.VertexOffset + i1], posQuant);
        const float3 posOS2 = DecodeVividMeshletQuantizedPosition(_SharedVertexPositionBuffer[meshlet.VertexOffset + i2], posQuant);

        float3 pointView[3];
        pointView[0] = mul(_TessViewMatrix, float4(TransformPosition(instanceData.ObjectToWorldMatrix, posOS0), 1.0f)).xyz;
        pointView[1] = mul(_TessViewMatrix, float4(TransformPosition(instanceData.ObjectToWorldMatrix, posOS1), 1.0f)).xyz;
        pointView[2] = mul(_TessViewMatrix, float4(TransformPosition(instanceData.ObjectToWorldMatrix, posOS2), 1.0f)).xyz;

        const float3 tessFactors = VividGetTessFactors(pointView, lodScale, nearPlane, bOrtho, invDiceRate, 0.0f);
        const float maxTess = max(tessFactors.x, max(tessFactors.y, tessFactors.z));

        uint4 encoded;
        encoded.x = (visibleRequestIndex << 7u) | (triIndex & 0x7Fu);
        encoded.y = VIVID_BARYCENTRIC_MAX;
        encoded.z = VIVID_BARYCENTRIC_MAX << 16u;
        encoded.w = 0u;

        if (maxTess <= (float)VIVID_TESSELLATION_TABLE_SIZE)
        {
            VividTessellatedPatch patch;
            patch.Init(tessFactors, encoded.yzw, false);
            VividEmitVisiblePatch(encoded, patch.GetPattern());
        }
        else
        {
            // Push root triangle patch into SplitWorkQueue so CSPatchSplit subdivides & culls it.
            const uint writeOffset = VividSplitQueueAdd();
            if (writeOffset < _TessMaxCandidatePatches)
            {
                _SplitWorkQueueData.Store4(writeOffset * 16u, encoded);
            }
        }
    }
}

// Verbatim UE 5.7.4 NaniteSplit.usf::InitPatchSplitArgs
[numthreads(VIVID_TESSELLATION_MAX_PATCH_SPLIT_LEVELS, 1, 1)]
void CSInitPatchSplitArgs(const uint3 groupID : SV_GroupID, const uint3 groupThreadID : SV_GroupThreadID)
{
    const uint groupIndex = groupThreadID.x;
    const uint offset = groupIndex * VIVID_PATCH_SPLIT_ARG_COUNT;
    if (groupID.x == 0u)
    {
        uint numGroups = 0u;
        uint numPatches = 0u;
        if (groupIndex == 0u)
        {
            numPatches = min(_SplitWorkQueueStateSRV[0].WriteOffset, _TessMaxCandidatePatches);
            numGroups = (numPatches + VIVID_NANITE_SPLIT_GROUP_SIZE - 1u) / VIVID_NANITE_SPLIT_GROUP_SIZE;
        }

        _PatchSplitArgs0[offset + 0u] = numGroups;
        _PatchSplitArgs0[offset + 1u] = 1u;
        _PatchSplitArgs0[offset + 2u] = 1u;
        _PatchSplitArgs0[offset + 3u] = numPatches;
        _PatchSplitArgs0[offset + 4u] = 0u;
    }
    else
    {
        _PatchSplitArgs1[offset + 0u] = 0u;
        _PatchSplitArgs1[offset + 1u] = 1u;
        _PatchSplitArgs1[offset + 2u] = 1u;
        _PatchSplitArgs1[offset + 3u] = 0u;
        _PatchSplitArgs1[offset + 4u] = 0u;
    }
}

// Verbatim UE 5.7.4 NaniteSplit.usf::PatchSplit + WorkDistribution.ush::DistributeWork
[numthreads(VIVID_NANITE_SPLIT_GROUP_SIZE, 1, 1)]
void CSPatchSplit(const uint3 groupID : SV_GroupID, const uint3 groupThreadID : SV_GroupThreadID)
{
    const uint groupIndex = groupThreadID.x;
    const uint level = _TessSplitLevel;
    const uint numPatches = _CurrentPatchSplitArgs[level * VIVID_PATCH_SPLIT_ARG_COUNT + 3u];
    const uint levelStartIndex = _CurrentPatchSplitArgs[level * VIVID_PATCH_SPLIT_ARG_COUNT + 4u];
    const uint levelEndIndex = min(levelStartIndex + numPatches, _TessMaxCandidatePatches);

    const uint startIndex = levelStartIndex + groupID.x * VIVID_NANITE_SPLIT_GROUP_SIZE;
    const uint clampedStartIndex = min(startIndex, levelEndIndex);
    const uint clampedEndIndex = min(startIndex + VIVID_NANITE_SPLIT_GROUP_SIZE, levelEndIndex);

    const uint batchSize = clampedEndIndex - clampedStartIndex;
    [branch]
    if (batchSize == 0u)
        return;

    VividTessellatedPatch taskPatch = (VividTessellatedPatch)0;
    uint4 taskEncoded = ~0u;
    uint numChildren = 0u;

    if (groupIndex < batchSize)
    {
        const uint queueOffset = clampedStartIndex + groupIndex;
        taskEncoded = _CurrentSplitWorkQueueData.Load4(queueOffset * 16u);
        const bool validPatch = taskEncoded.x != ~0u
            && taskEncoded.y != ~0u
            && taskEncoded.z != ~0u
            && taskEncoded.w != ~0u;

        if (validPatch)
        {
            VividSplitPatch patch;
            patch.Decode(taskEncoded);

            const VividMeshletRenderRequestPacked request = _TessSourceMeshletRequests[patch.VisibleRequestIndex];
            if (request.MeshletID < _MeshletCount)
            {
                const VividDecodedMeshlet meshlet = PullMeshletData(request.MeshletID);
                const VividInstanceMeshletCullData instanceData = PullInstanceMeshletCullData(request.InstanceID_LOD);
                const uint i0 = VividPullTessIndex(meshlet, patch.TriIndex * 3u + 0u);
                const uint i1 = VividPullTessIndex(meshlet, patch.TriIndex * 3u + 1u);
                const uint i2 = VividPullTessIndex(meshlet, patch.TriIndex * 3u + 2u);

                const VividMeshletVertex mv0 = _SharedVertexBuffer[meshlet.VertexOffset + i0];
                const VividMeshletVertex mv1 = _SharedVertexBuffer[meshlet.VertexOffset + i1];
                const VividMeshletVertex mv2 = _SharedVertexBuffer[meshlet.VertexOffset + i2];

                const float3 vp0 = DecodeVividMeshletPosition(mv0);
                const float3 vp1 = DecodeVividMeshletPosition(mv1);
                const float3 vp2 = DecodeVividMeshletPosition(mv2);
                const float3 vn0 = SafeNormalize(DecodeVividMeshletNormal(mv0));
                const float3 vn1 = SafeNormalize(DecodeVividMeshletNormal(mv1));
                const float3 vn2 = SafeNormalize(DecodeVividMeshletNormal(mv2));

                float3 boundsMin = float3(1e30f, 1e30f, 1e30f);
                float3 boundsMax = float3(-1e30f, -1e30f, -1e30f);
                float3 avgNormal = 0.0f.xxx;
                float3 pointView[3];
                float3 normalLocal[3];

                [unroll]
                for (uint c = 0u; c < 3u; ++c)
                {
                    const float3 b = patch.Barycentrics[c];
                    const float3 posOS = vp0 * b.x + vp1 * b.y + vp2 * b.z;
                    boundsMin = min(boundsMin, posOS);
                    boundsMax = max(boundsMax, posOS);

                    const float3 posWS = TransformPosition(instanceData.ObjectToWorldMatrix, posOS);
                    pointView[c] = mul(_TessViewMatrix, float4(posWS, 1.0f)).xyz;

                    normalLocal[c] = SafeNormalize(vn0 * b.x + vn1 * b.y + vn2 * b.z);
                    avgNormal += normalLocal[c];
                }
                avgNormal = SafeNormalize(avgNormal);

                const float coneCos = min(
                    dot(avgNormal, normalLocal[0]),
                    min(dot(avgNormal, normalLocal[1]), dot(avgNormal, normalLocal[2])));

                // Expand patch AABB by Nießner & Loop (2021) displacement normal cone bounds,
                // converting world-space WPO padding conservatively to object space plus a small
                // margin for TAA jitter between unjittered frustum planes and jittered rasterization.
                const float3x3 o2w3 = (float3x3)instanceData.ObjectToWorldMatrix;
                const float minAxisScale = max(
                    min(
                        length(float3(o2w3[0][0], o2w3[1][0], o2w3[2][0])),
                        min(
                            length(float3(o2w3[0][1], o2w3[1][1], o2w3[2][1])),
                            length(float3(o2w3[0][2], o2w3[1][2], o2w3[2][2])))),
                    1e-4f);
                const float dispBound = max(instanceData.WpoPaddingWS, 0.0f) / minAxisScale + 0.02f;
                VividDisplaceBounds(avgNormal, coneCos, -dispBound, dispBound, boundsMin, boundsMax);

                if (VividTessFrustumVisible(boundsMin, boundsMax, instanceData.ObjectToWorldMatrix))
                {
                    const float lodScale = _TessParams.x;
                    const float nearPlane = max(_TessParams.y, 1e-4f);
                    const float invDiceRate = _TessParams.z;
                    const bool bOrtho = _TessParams.w > 0.5f;

                    float3 tessFactors = VividGetTessFactors(pointView, lodScale, nearPlane, bOrtho, invDiceRate, 0.0f);
                    const float maxTess = max(tessFactors.x, max(tessFactors.y, tessFactors.z));
                    const bool bCanSplitMore = (level + 1u) < _TessMaxSplitLevels;
                    const bool bNeedsSplitting = bCanSplitMore && (maxTess > (float)VIVID_TESSELLATION_TABLE_SIZE);

                    if (bNeedsSplitting)
                        tessFactors = min(VividGetSplitFactors(tessFactors), 8.0f);

                    taskPatch.Init(tessFactors, taskEncoded.yzw, false);

                    if (!bNeedsSplitting)
                    {
                        VividEmitVisiblePatch(taskEncoded, taskPatch.GetPattern());
                    }
                    else
                    {
                        numChildren = taskPatch.GetNumTris();
                    }
                }
            }
        }
    }

    // Verbatim UE PR #10648 (WorkDistribution.ush::DistributeWork, USE_LDS = 0)
    // Wave-only compaction & child dispatch (0 B LDS, 0 group barriers).
    const uint laneCount = min(WaveGetLaneCount(), VIVID_NANITE_SPLIT_GROUP_SIZE);
    const uint laneIndex = WaveGetLaneIndex();

    int workHead = 0;
    int workTail = 0;
    int sourceHead = 0;

    uint workSource = laneIndex;
    uint workAccum = 0u;
    if (WaveActiveAnyTrue(numChildren != 0u))
    {
        const uint firstWorkItem = WavePrefixSum(numChildren);
        workAccum = firstWorkItem + numChildren;
        workTail = (int)WaveReadLaneAt(workAccum, laneCount - 1u);

        const bool bHasWork = numChildren != 0u;
        if (WaveActiveAnyTrue(numChildren == 0u))
        {
            const uint waveHasWorkMask = WaveActiveBallot(bHasWork).x;
            const uint activeCount = countbits(waveHasWorkMask);
            workSource = laneIndex < activeCount
                ? VividFindNthSetBit(waveHasWorkMask, (int)laneIndex)
                : 0u;
            workAccum = WaveReadLaneAt(workAccum, workSource);
            if (laneIndex >= activeCount)
                workAccum = (uint)workTail + laneCount;
        }
    }

    const uint lowerLaneMask = (1u << laneIndex) - 1u;
    while (workHead < workTail)
    {
        const uint lastItemIndex = workAccum - (uint)workHead - 1u;
        const uint workBoundaryMask = lastItemIndex < laneCount ? (1u << lastItemIndex) : 0u;
        const uint workBoundaryBits = WaveActiveBitOr(workBoundaryMask);

        const uint qIdx = min((uint)sourceHead + countbits(workBoundaryBits & lowerLaneMask), laneCount - 1u);
        const uint sourceIndex = WaveReadLaneAt(workSource, qIdx);

        const uint firstWorkItem = qIdx > 0u ? WaveReadLaneAt(workAccum, qIdx - 1u) : 0u;
        const uint localItemIndex = (uint)workHead + laneIndex - firstWorkItem;

        VividTessellatedPatch childPatch;
        childPatch.TableOffset = WaveReadLaneAt(taskPatch.TableOffset, sourceIndex);
        childPatch.Pattern_NumVerts_NumTris = WaveReadLaneAt(taskPatch.Pattern_NumVerts_NumTris, sourceIndex);
        uint4 childEncoded = WaveReadLaneAt(taskEncoded, sourceIndex);

        const bool bActive = ((int)workHead + (int)laneIndex) < workTail;
        if (bActive)
        {
            const uint4 parentEncoded = childEncoded;
            VividSplitPatch parentPatch;
            parentPatch.Decode(parentEncoded);

            const uint3 vertIndexes = childPatch.GetIndexes(localItemIndex);
            [unroll]
            for (uint i = 0u; i < 3u; ++i)
            {
                float3 b = childPatch.GetVert(vertIndexes[i]);
                b = parentPatch.TransformBarycentrics(b);
                childEncoded[i + 1u] = VividEncodeBarycentrics(b);
            }

            // Reject degenerates or identical self-re-emissions (verbatim NaniteSplit.usf:321).
            const bool isDegenerate =
                childEncoded[1] == childEncoded[2]
                || childEncoded[2] == childEncoded[3]
                || childEncoded[3] == childEncoded[1]
                || (childEncoded[1] == parentEncoded[1]
                    && childEncoded[2] == parentEncoded[2]
                    && childEncoded[3] == parentEncoded[3]);

            if (!isDegenerate)
            {
                const uint waveNumPatches = WaveActiveCountBits(true);
                const uint waveLaneOffset = WavePrefixCountBits(true);
                uint waveBaseOffset = 0u;
                if (WaveIsFirstLane())
                {
                    InterlockedAdd(_NextPatchSplitArgs[(level + 1u) * VIVID_PATCH_SPLIT_ARG_COUNT + 3u], waveNumPatches, waveBaseOffset);
                    const uint totalPatches = min(waveBaseOffset + waveNumPatches, _TessMaxCandidatePatches);
                    const uint numGroups = (totalPatches + VIVID_NANITE_SPLIT_GROUP_SIZE - 1u) / VIVID_NANITE_SPLIT_GROUP_SIZE;
                    InterlockedMax(_NextPatchSplitArgs[(level + 1u) * VIVID_PATCH_SPLIT_ARG_COUNT + 0u], numGroups);
                }

                const uint writeOffset = WaveReadLaneFirst(waveBaseOffset) + waveLaneOffset;
                if (writeOffset < _TessMaxCandidatePatches)
                {
                    _NextSplitWorkQueueData.Store4(writeOffset * 16u, childEncoded);
                }
            }
        }

        workHead += (int)laneCount;
        sourceHead += (int)countbits(workBoundaryBits);
    }
}

// Writes final DispatchIndirect args (numVisiblePatches, 1, 1) for per-material TessRaster.
[numthreads(1, 1, 1)]
void CSInitVisiblePatchesArgs(const uint3 dispatchThreadID : SV_DispatchThreadID)
{
    if (dispatchThreadID.x != 0u)
        return;

    const uint visibleCount = min(_RWVisiblePatchesArgs[3u], _TessMaxVisiblePatches);
    _RWVisiblePatchesArgs[0u] = visibleCount;
    _RWVisiblePatchesArgs[1u] = 1u;
    _RWVisiblePatchesArgs[2u] = 1u;
    _RWVisiblePatchesArgs[3u] = visibleCount;
}

#endif // VIVIDRP_NANITE_SPLIT_INCLUDED
