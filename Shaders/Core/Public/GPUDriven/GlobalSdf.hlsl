#ifndef VIVID_GLOBAL_SDF_INCLUDED
#define VIVID_GLOBAL_SDF_INCLUDED

#include "MeshSdfTrace.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"

static const int VividGlobalSdfResolution = 128;
static const uint VividGlobalSdfLevelCount = 3u;
static const float VividGlobalSdfBand = 8.0;
static const uint VividGlobalSdfBrickShift = 3u;
static const uint VividGlobalSdfBrickSize = 1u << VividGlobalSdfBrickShift;
static const uint VividGlobalSdfStoredBrickSize = VividGlobalSdfBrickSize + 1u;
static const uint VividGlobalSdfBrickResolution = uint(VividGlobalSdfResolution) >> VividGlobalSdfBrickShift;
static const uint VividGlobalSdfPagesPerSlice = VividGlobalSdfBrickResolution * VividGlobalSdfBrickResolution;
static const uint VividGlobalSdfPagesPerLevel = VividGlobalSdfPagesPerSlice * VividGlobalSdfBrickResolution;
static const int VividGlobalSdfThinBrickSize = 8;
static const int VividGlobalSdfThinBrickResolution = VividGlobalSdfResolution / VividGlobalSdfThinBrickSize + 1;
static const uint VividGlobalSdfThinBrickWords =
    (VividGlobalSdfThinBrickResolution * VividGlobalSdfThinBrickResolution * VividGlobalSdfThinBrickResolution + 31) / 32;

// UE stores the coarse distance field at one-quarter resolution. Vivid stores
// the decoded distances in fine-voxel units rather than encoding them in UNORM.
static const uint VividGlobalSdfMipFactor = 4u;
static const uint VividGlobalSdfMipResolution = uint(VividGlobalSdfResolution) / VividGlobalSdfMipFactor;
static const float VividGlobalSdfMipTransition = 4.0f;
static const float VividGlobalSdfMipBand = VividGlobalSdfMipFactor * VividGlobalSdfMipTransition;

Texture3D<float> _GlobalSdfMip;
uint _GlobalSdfUseMipTrace;
Texture3D<float> _GlobalSdfNear;
Texture3D<float> _GlobalSdfMiddle;
Texture3D<float> _GlobalSdfFar;
StructuredBuffer<uint> _GlobalSdfThinBricks;
StructuredBuffer<uint> _GlobalSdfPages;
float4 _GlobalSdfLevels[VividGlobalSdfLevelCount];
float4 _GlobalSdfScroll[VividGlobalSdfLevelCount];
uint _GlobalSdfLayerMask;

struct VividGlobalSdfHit
{
    float distance;
    float3 normalWS;
    uint level;
    float expandSurfaceAmount;
};

uint VividGlobalSdfPage(uint3 physical, uint level)
{
    uint3 brick = physical >> VividGlobalSdfBrickShift;
    return _GlobalSdfPages[level * VividGlobalSdfPagesPerLevel
        + brick.x + VividGlobalSdfBrickResolution * brick.y + VividGlobalSdfPagesPerSlice * brick.z];
}

uint3 VividGlobalSdfAtlasCell(uint slot, uint3 physical)
{
    uint3 tile = uint3(slot & (VividGlobalSdfBrickResolution - 1u),
        (slot >> 4u) & (VividGlobalSdfBrickResolution - 1u),
        slot >> 8u);
    return tile * VividGlobalSdfStoredBrickSize + (physical & (VividGlobalSdfBrickSize - 1u));
}

float VividGlobalSdfSampleAtlas(Texture3D<float> atlas, float3 cell, uint level, float emptyDistance = VividGlobalSdfBand)
{
    uint3 physical = uint3(cell) & (uint(VividGlobalSdfResolution) - 1u);
    uint page = VividGlobalSdfPage(physical, level);
    if (page == 0u)
        return emptyDistance;
    uint3 size;
    atlas.GetDimensions(size.x, size.y, size.z);
    float3 atlasCell = float3(VividGlobalSdfAtlasCell(page - 1u, physical)) + frac(cell);
    return atlas.SampleLevel(sampler_LinearClamp, (atlasCell + 0.5f) * rcp(float3(size)), 0.0f);
}

float VividGlobalSdfSampleFine(float3 grid, uint level, float emptyDistance)
{
    float3 cell = grid + _GlobalSdfScroll[level].xyz;
    if (level == 0u)
        return VividGlobalSdfSampleAtlas(_GlobalSdfNear, cell, level, emptyDistance);
    if (level == 1u)
        return VividGlobalSdfSampleAtlas(_GlobalSdfMiddle, cell, level, emptyDistance);
    return VividGlobalSdfSampleAtlas(_GlobalSdfFar, cell, level, emptyDistance);
}

float VividGlobalSdfSampleLevel(float3 positionWS, uint level)
{
    level = min(level, VividGlobalSdfLevelCount - 1u);
    float4 layout = _GlobalSdfLevels[level];
    float3 grid = clamp((positionWS - layout.xyz) / layout.w, 0.0, VividGlobalSdfResolution - 1.0);
    return VividGlobalSdfSampleFine(grid, level, VividGlobalSdfBand) * layout.w;
}

float VividGlobalSdfSampleTraceDistance(float3 positionWS, uint level, bool useMip)
{
    float4 layout = _GlobalSdfLevels[level];
    float3 grid = clamp((positionWS - layout.xyz) * rcp(layout.w), 0.0f, VividGlobalSdfResolution - 1.0f);
    if (!useMip)
        return VividGlobalSdfSampleFine(grid, level, VividGlobalSdfBand) * layout.w;

    static const float3 kInvMipDimensions = float3(
        1.0f / float(VividGlobalSdfMipResolution),
        1.0f / float(VividGlobalSdfMipResolution),
        1.0f / float(VividGlobalSdfMipResolution * VividGlobalSdfLevelCount));
    float3 texel = clamp((grid + 0.5f) * (1.0f / float(VividGlobalSdfMipFactor)), 0.5f, VividGlobalSdfMipResolution - 0.5f);
    texel.z += level * VividGlobalSdfMipResolution;
    float3 uv = texel * kInvMipDimensions;
    float distance = _GlobalSdfMip.SampleLevel(sampler_LinearClamp, uv, 0.0f);
    if (distance < VividGlobalSdfMipTransition)
        distance = VividGlobalSdfSampleFine(grid, level, distance);
    return distance * layout.w;
}

bool VividGlobalSdfTrySample(float3 positionWS, out float distance, out uint level)
{
    level = VividGlobalSdfLevelCount;
    [unroll]
    for (uint i = 0u; i < VividGlobalSdfLevelCount; i++)
    {
        float4 layout = _GlobalSdfLevels[i];
        float3 grid = (positionWS - layout.xyz) / layout.w;
        if (level == VividGlobalSdfLevelCount && all(grid >= 1.0) && all(grid <= VividGlobalSdfResolution - 2.0))
            level = i;
    }
    bool valid = level < VividGlobalSdfLevelCount;
    distance = valid ? VividGlobalSdfSampleLevel(positionWS, level) : 0.0;
    return valid;
}

void VividGlobalSdfThinBrickBit(int3 brick, uint level, out uint word, out uint bit)
{
    const uint size = uint(VividGlobalSdfThinBrickResolution);
    uint3 slot = uint3(abs(brick)) % size;
    slot.x = brick.x < 0 && slot.x != 0u ? size - slot.x : slot.x;
    slot.y = brick.y < 0 && slot.y != 0u ? size - slot.y : slot.y;
    slot.z = brick.z < 0 && slot.z != 0u ? size - slot.z : slot.z;
    uint index = slot.x + size * (slot.y + size * slot.z);
    word = level * VividGlobalSdfThinBrickWords + (index >> 5);
    bit = 1u << (index & 31u);
}

bool VividGlobalSdfHasThinBrick(int3 brick, uint level)
{
    uint word, bit;
    VividGlobalSdfThinBrickBit(brick, level, word, bit);
    return (_GlobalSdfThinBricks[word] & bit) != 0u;
}

bool VividGlobalSdfSegmentHasThinShell(float3 origin, float3 direction, float start, float end, uint level)
{
    float brickSize = VividGlobalSdfThinBrickSize * _GlobalSdfLevels[level].w;
    float3 gridPosition = (origin + start * direction) / brickSize;
    int3 brick = int3(floor(gridPosition));
    int3 step = int3(sign(direction));
    float3 face = float3(brick + max(step, 0));
    float3 inverseDirection = rcp(direction);
    float3 boundary = (face - gridPosition) * brickSize * inverseDirection;
    float3 delta = abs(brickSize * inverseDirection);
    boundary.x = step.x == 0 ? FLT_MAX : max(0.0, boundary.x);
    boundary.y = step.y == 0 ? FLT_MAX : max(0.0, boundary.y);
    boundary.z = step.z == 0 ? FLT_MAX : max(0.0, boundary.z);

    // The segment is clipped to a level and therefore crosses at most one ring extent per axis.
    [loop]
    for (int i = 0; i < 3 * VividGlobalSdfThinBrickResolution; i++)
    {
        if (VividGlobalSdfHasThinBrick(brick, level))
            return true;
        float next = min(boundary.x, min(boundary.y, boundary.z));
        if (next > end - start)
            break;
        if (boundary.x == next) { brick.x += step.x; boundary.x += delta.x; }
        if (boundary.y == next) { brick.y += step.y; boundary.y += delta.y; }
        if (boundary.z == next) { brick.z += step.z; boundary.z += delta.z; }
    }
    return false;
}

float3 VividGlobalSdfNormal(float3 positionWS, uint level)
{
    float h = 0.5f * _GlobalSdfLevels[level].w;
    const float3 k0 = float3( 1.0f, -1.0f, -1.0f);
    const float3 k1 = float3(-1.0f, -1.0f,  1.0f);
    const float3 k2 = float3(-1.0f,  1.0f, -1.0f);
    const float3 k3 = float3( 1.0f,  1.0f,  1.0f);
    return SafeNormalize(
        k0 * VividGlobalSdfSampleLevel(positionWS + k0 * h, level) +
        k1 * VividGlobalSdfSampleLevel(positionWS + k1 * h, level) +
        k2 * VividGlobalSdfSampleLevel(positionWS + k2 * h, level) +
        k3 * VividGlobalSdfSampleLevel(positionWS + k3 * h, level));
}

// directionWS is normalized. Distances are in world units.
bool VividTraceGlobalSdf(float3 originWS, float3 directionWS, float minDistance, float maxDistance,
    out VividGlobalSdfHit hit, bool computeNormal = true, bool traceThinShells = true, int maxSteps = 256)
{
    hit = (VividGlobalSdfHit)0;
    float3 entry = FLT_MAX;
    float3 exit = 0.0;
    float3 invDir = VividMeshSdfSafeInvDir(directionWS);
    float3 negOriginInvDir = -originWS * invDir;
    [unroll]
    for (uint i = 0u; i < VividGlobalSdfLevelCount; i++)
    {
        float4 layout = _GlobalSdfLevels[i];
        float a = minDistance;
        float b = maxDistance;
        if (!VividMeshSdfClipRayFast(invDir, negOriginInvDir, layout.xyz + layout.w,
            layout.xyz + (VividGlobalSdfResolution - 2.0) * layout.w, a, b))
        {
            a = FLT_MAX;
            b = 0.0;
        }
        entry[i] = a;
        exit[i] = b;
    }

    bool useMip = _GlobalSdfUseMipTrace != 0u;
    float t = entry.z;
    float startT = t;
    bool exitingStart = computeNormal;
    float previousT = t;
    float previousDistance = 0.0;
    uint previousLevel = VividGlobalSdfLevelCount;
    VividGlobalSdfHit thinHit = (VividGlobalSdfHit)0;
    thinHit.distance = FLT_MAX;
    [loop]
    for (int step = 0; step < maxSteps && t < exit.z; step++)
    {
        uint level = 2u;
        if (t >= entry.x && t < exit.x)
            level = 0u;
        else if (t >= entry.y && t < exit.y)
            level = 1u;

        float voxel = _GlobalSdfLevels[level].w;
        float tolerance = 0.18 * voxel;
        float3 position = originWS + t * directionWS;
        float distance = VividGlobalSdfSampleTraceDistance(position, level, useMip);
        float expandSurfaceDistance = 0.5f * voxel; // UE ClipmapVoxelExtent.
        float expandSurfaceAmount = expandSurfaceDistance * saturate(t / (2.0f * expandSurfaceDistance));
        if (exitingStart)
        {
            float hitThreshold = useMip ? expandSurfaceAmount : tolerance;
            if (distance < hitThreshold)
            {
                float3 startNormal = VividGlobalSdfNormal(position, level);
                if (dot(startNormal, directionWS) > 0.1f && (t - startT) < 2.5f * voxel)
                {
                    float nextT = min(t + max(0.5f * voxel, abs(distance)), exit.z);
                    if (nextT > t)
                    {
                        previousT = t;
                        previousDistance = distance;
                        previousLevel = VividGlobalSdfLevelCount;
                        t = nextT;
                        continue;
                    }
                }
                exitingStart = false;
            }
            else
            {
                exitingStart = false;
            }
        }
        bool crossed = previousLevel == level && (distance < 0.0) != (previousDistance < 0.0);
        if (useMip ? distance < expandSurfaceAmount : crossed || abs(distance) <= tolerance)
        {
            if (useMip)
            {
                // The detail trace owns the prefix before this clipmap interval.
                t = max(t + distance - expandSurfaceAmount, entry[level]);
            }
            else if (crossed)
            {
                float a = previousT;
                float b = t;
                [unroll]
                for (int refine = 0; refine < 5; refine++)
                {
                    float middle = 0.5 * (a + b);
                    float middleDistance = VividGlobalSdfSampleLevel(originWS + middle * directionWS, level);
                    if ((middleDistance < 0.0) == (previousDistance < 0.0))
                        a = middle;
                    else
                        b = middle;
                }
                t = 0.5 * (a + b);
            }
            if (thinHit.distance <= t)
                hit = thinHit;
            else
            {
                hit.distance = t;
                hit.level = level;
                hit.expandSurfaceAmount = useMip ? expandSurfaceAmount : 0.0f;
                if (computeNormal)
                    hit.normalWS = VividGlobalSdfNormal(originWS + t * directionWS, level);
            }
            return true;
        }

        if (thinHit.distance <= t)
        {
            hit = thinHit;
            return true;
        }

        // A ray only uses this level up to its exit or the next finer entry.
        float segmentEnd = exit[level];
        if (level > 0u && entry.x > t)
            segmentEnd = min(segmentEnd, entry.x);
        if (level > 1u && entry.y > t)
            segmentEnd = min(segmentEnd, entry.y);

        if (!useMip && traceThinShells && level != previousLevel && VividGlobalSdfSegmentHasThinShell(originWS, directionWS, t, segmentEnd, level))
        {
            VividMeshSdfHit meshHit;
            if (VividTraceMeshSdfSceneFiltered(originWS, directionWS, t, segmentEnd,
                _GlobalSdfLayerMask, voxel, meshHit))
            {
                thinHit.distance = meshHit.distance;
                thinHit.normalWS = meshHit.normalWS;
                thinHit.level = level;
                if (thinHit.distance <= t)
                {
                    hit = thinHit;
                    return true;
                }
            }
        }

        previousLevel = level;
        previousT = t;
        previousDistance = distance;
        float advance = useMip ? max(distance, expandSurfaceDistance) : max(tolerance, 0.65 * abs(distance));
        float next = min(t + advance, min(segmentEnd, thinHit.distance));
        if (next <= t)
            break;
        t = next;
    }
    if (thinHit.distance <= t && thinHit.distance < FLT_MAX)
    {
        hit = thinHit;
        return true;
    }
    return false;
}

#endif
