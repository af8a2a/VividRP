#ifndef VIVID_SDF_DIFFUSE_DIRECTIONAL_CACHE_INCLUDED
#define VIVID_SDF_DIFFUSE_DIRECTIONAL_CACHE_INCLUDED

// Four azimuth sectors and two radial bands have equal mass under the
// cosine hemisphere PDF. Bins are local to the probe's geometric frame.
static const uint DirectionalBinCount = 8u;

uint _SdfDirectionalCacheEnabled;
uint _SdfDirectionalGuideEnabled;
uint _SdfHasProbeDirectionNoise;

// YZ holds the previous tile plus one. In the original guide X is the bin,
// and W selects the full bin, an azimuth half (-1/-2), or a merged bin (+1).
// Hierarchical rays pack the octahedral rectangle in X and its guide source in W.
Texture2D<float4> _SdfDirectionalGuide;
Texture2D<float2> _SdfProbeDirectionNoise;

uint2 DirectionalGrid()
{
    return ProbeGridSize(uint2(_SdfDiffuseScreenSize.xy));
}

uint2 DirectionalAddress(uint2 tile, uint bin)
{
    return ProbeTraceAddress(tile, bin);
}

uint2 DirectionalMetadataOffset(uint2 grid)
{
    return uint2(0u, ProbeAtlasHeight(grid) * (_SdfScreenProbeFullSphere != 0u ? 8u : 1u));
}

float4 PackDirectionalHitPlane(float3 normal, uint instanceIndex)
{
    // Two finite half payloads preserve 26 instance bits exactly. Unknown or
    // larger identities use the conservative range tier. Scene revision invalidates indices.
    if (instanceIndex >= 0x4000000u || dot(normal, normal) < 0.5)
        return 0.0;
    uint2 words = uint2(instanceIndex & 8191u, instanceIndex >> 13u) + 0x400u;
    return float4(VividEncodeSurfaceSummaryNormal(normal), f16tof32(words));
}

bool SameDirectionalHitPlane(float4 a, float4 b)
{
    return a.w > 0.0 && b.w > 0.0 && all(a.zw == b.zw);
}

float PackDirectionalHistoryAge(float age, float stale)
{
    uint mass = uint(round(clamp(age, 0.0, 8.0) * 32.0));
    uint undrawn = uint(round(clamp(stale, 0.0, 8.0)));
    return f16tof32(0x400u + mass + (undrawn << 9u));
}

float2 UnpackDirectionalHistoryAge(float packed)
{
    uint bits = f32tof16(packed);
    if (bits < 0x400u || bits >= 0x2400u)
        return 0.0;
    uint payload = bits - 0x400u;
    return float2(float(payload & 511u) / 32.0, float((payload >> 9u) & 15u));
}

float3 DirectionalBinDirection(uint bin, float2 sampleUv, float3x3 basis)
{
    float u = (float(bin >> 2u) + sampleUv.x) * 0.5;
    float phi = (float(bin & 3u) + sampleUv.y) * (0.25 * TWO_PI);
    float s, c;
    sincos(phi, s, c);
    return mul(float3(sqrt(u) * c, sqrt(u) * s, sqrt(1.0 - u)), basis);
}

uint DirectionalBin(float3 direction, float3x3 basis)
{
    float3 local = mul(basis, direction);
    uint sector = local.y >= 0.0 ? (local.x >= 0.0 ? 0u : 1u) : (local.x < 0.0 ? 2u : 3u);
    return sector + (local.z * local.z < 0.5 ? 4u : 0u);
}

float DirectionalRandom(uint value)
{
    return float(HashProbe(value) >> 8u) * (1.0 / 16777216.0);
}

uint _SdfDirectionalHasMotion;

bool GetDirectionalHistoryUV(uint2 tile, float3 position, out float2 uv)
{
    if (_SdfDirectionalHasMotion != 0u)
    {
        uint2 pixel;
        if (LoadProbeReceiverPixel(tile, uint2(_SdfDiffuseScreenSize.xy), pixel))
        {
            float4 packed = _SdfScreenMotion.Load(int3(pixel, 0));
            if (!PixelSetAsNoMotionVectors(packed) && all(isfinite(packed.xy)))
            {
                float2 motion;
                DecodeMotionVector(packed, motion);
                uv = (float2(pixel) + 0.5) * _SdfDiffuseScreenSize.zw + _SdfScreenJitterDelta - motion;
                return all(uv >= 0.0) && all(uv < 1.0);
            }
        }
    }

    float4 clip = mul(_SdfDiffusePreviousVP, float4(position, 1.0));
    uv = 0.0;
    if (clip.w <= 0.0)
        return false;
    uv = ScreenUv(clip);
    return all(uv >= 0.0) && all(uv < 1.0);
}

bool DirectionalUsesFrozenProposals()
{
    return (_SdfGatherHistoryDiagnostics & 8388608u) != 0u;
}

uint DirectionalProposalFrame(uint2 tile)
{
    return _SdfDiffuseFrame + (HashProbe(tile.x + tile.y * 65537u) & 31u);
}

float2 DirectionalTemporalSample(uint2 tile, uint ray, uint seed)
{
    // Keep independent per-frame sampling by default. Correlated temporal
    // samples remain an Editor experiment until regional energy is validated.
    if ((_SdfGatherHistoryDiagnostics & 262144u) == 0u && !DirectionalUsesFrozenProposals())
    {
        uint sampleSeed = seed ^ (0xb5297a4du * (ray + 1u));
        return float2(DirectionalRandom(sampleSeed), DirectionalRandom(sampleSeed ^ 0x68e31da4u));
    }

    // A digitally shifted 2D Sobol net stratifies both dimensions over time.
    // Scramble each probe/ray independently, while sharing the sequence between
    // screen and SDF tracing. The blocked experiment renews its digital shift
    // after each fixed-proposal net, so it never repeats a short frame cycle.
    uint temporalFrame = DirectionalUsesFrozenProposals() ? DirectionalProposalFrame(tile) & 31u : _SdfDiffuseFrame;
    uint index = temporalFrame ^ (temporalFrame >> 1u);
    uint second = index;
    second ^= (second & 0xaaaaaaaau) >> 1u;
    second ^= (second & 0xccccccccu) >> 2u;
    second ^= (second & 0xf0f0f0f0u) >> 4u;
    second ^= (second & 0xff00ff00u) >> 8u;
    second ^= (second & 0xffff0000u) >> 16u;
    uint scramble = HashProbe(tile.x + tile.y * 65537u) ^ (0xb5297a4du * (ray + 1u));
    if (DirectionalUsesFrozenProposals())
        scramble ^= HashProbe((DirectionalProposalFrame(tile) >> 5u) ^ 0x27d4eb2du);
    uint2 sample = uint2(reversebits(index), reversebits(second))
        ^ uint2(HashProbe(scramble), HashProbe(scramble ^ 0x68e31da4u));
    return float2(sample >> 8u) * (1.0 / 16777216.0);
}

float3x3 DiffuseProbeFrame(float3 normal)
{
    // The guide, tracing, and cache must use the same frame at basis seams.
    return GetLocalFrame(_SdfDirectionalCacheEnabled != 0u ? UnpackProbeNormal(PackProbeNormal(normal)) : normal);
}

float3 DirectionalOctDirection(float2 uv, float3x3 basis)
{
    // The square quadrants unfold the four upper octahedron faces. The
    // concentric disk warp makes area in this chart equal cosine mass.
    float2 p = 2.0 * uv - 1.0;
    bool horizontal = abs(p.x) > abs(p.y);
    float r = horizontal ? p.x : p.y;
    float slope = r == 0.0 ? 0.0 : (horizontal ? p.y : p.x) / r;
    float phi = (TWO_PI / 8.0) * (horizontal ? slope : 2.0 - slope);
    float s, c;
    sincos(phi, s, c);
    return mul(float3(r * c, r * s, sqrt(saturate(1.0 - r * r))), basis);
}

static const uint DirectionalOctSize = 4u;
#define DirectionalGatherBinCount (_SdfScreenProbeFullSphere != 0u ? 64u : 16u)

uint ProbeSphereBin(float3 direction)
{
    uint2 cell = min(uint2(ProbeSphereUV(direction) * 8.0), 7u);
    return cell.x + cell.y * 8u;
}
static const int DirectionalOctScreen = -3;
static const int DirectionalOctWorld = -4;

uint2 DirectionalGatherAddress(uint2 tile, uint bin)
{
    return _SdfScreenProbeFullSphere != 0u ? ProbeTraceAddress(tile, bin) : uint2(tile.x * 16u + bin, tile.y);
}

float3 DirectionalGatherDirection(uint bin, float3x3 basis)
{
    if (_SdfScreenProbeFullSphere != 0u)
        return ProbeSphereDirection((float2(bin & 7u, bin >> 3u) + 0.5) / 8.0);
    return DirectionalOctDirection((float2(bin % DirectionalOctSize, bin / DirectionalOctSize) + 0.5)
        / DirectionalOctSize, basis);
}

uint DirectionalGatherBin(float3 direction, float3x3 basis)
{
    if (_SdfScreenProbeFullSphere != 0u)
        return ProbeSphereBin(direction);
    // Invert the concentric disk warp used by DirectionalOctDirection.
    float2 p = mul(basis, direction).xy;
    float radius = length(p);
    if (radius < 1e-5)
        return DirectionalOctSize * (DirectionalOctSize / 2u) + DirectionalOctSize / 2u;
    bool horizontal = abs(p.x) > abs(p.y);
    float dominant = horizontal ? p.x : p.y;
    float secondary = horizontal ? p.y : p.x;
    float signDominant = dominant >= 0.0 ? 1.0 : -1.0;
    float a = radius * signDominant;
    float b = a * atan2(secondary * signDominant, abs(dominant)) * (8.0 / TWO_PI);
    float2 uv = 0.5 + 0.5 * (horizontal ? float2(a, b) : float2(b, a));
    uint2 cell = min(uint2(saturate(uv) * DirectionalOctSize), DirectionalOctSize - 1u);
    return cell.x + cell.y * DirectionalOctSize;
}

uint4 UnpackDirectionalOctRect(uint code)
{
    return uint4(code & 3u, (code >> 2u) & 3u, 1u << ((code >> 4u) & 1u), 1u << ((code >> 5u) & 1u));
}

uint3 ProbeDirectionBlueNoiseCoord(uint2 coordinate, uint frameIndex)
{
    uint3 wrapped = uint3(coordinate, frameIndex) & uint3(127u, 127u, 63u);
    return uint3(wrapped.x, 8191u - (wrapped.z * 128u + wrapped.y), 0u);
}

uint2 GetScreenProbeTileCoord(uint2 tile)
{
    uint2 grid = DirectionalGrid();
    uint2 owner = tile;
    if (_SdfDiffuseAdaptiveProbes != 0u && tile.y >= grid.y)
    {
        uint2 pixel;
        CompactReceiver(tile, grid, owner, pixel);
    }
    return owner;
}

float2 GetScreenProbeTexelCenter(uint2 tile, uint seed)
{
    if (_SdfHasProbeDirectionNoise != 0u)
        return _SdfProbeDirectionNoise.Load(ProbeDirectionBlueNoiseCoord(GetScreenProbeTileCoord(tile), _SdfDiffuseFrame & 63u));
    return clamp(DirectionalTemporalSample(tile, 0u, seed), 1e-5, 1.0 - 1e-5);
}

// Multi-level Screen Probe ray code stored as an exact FP16 integer in [0, 2047]:
//   [0,    63]   -> Level 0 (8x8,   1x):  bin = code,           subIndex = 0,              invPdf = 1.0
//   [64,   319]  -> Level 1 (16x16, 4x):  bin = (code-64)&63,   subIndex = (code-64)>>6,   invPdf = 0.25
//   [320,  1343] -> Level 2 (32x32, 16x): bin = (code-320)&63,  subIndex = (code-320)>>6,  invPdf = 0.0625
//   2046         -> Temporally deferred active bin (skipped in tracing, reconstructed from temporal/spatial history)
//   2047         -> Culled ray (backfacing/unused, skipped in tracing and compositing)
static const uint SphereRayLevel1Base = 64u;
static const uint SphereRayLevel2Base = 320u;
static const uint SphereRayDeferred = 2046u;
static const uint SphereRayCulled = 2047u;

uint PackSphereLevel2Sub(uint level1Child, uint level2Child)
{
    uint subX = ((level1Child & 1u) << 1u) | (level2Child & 1u);
    uint subY = ((level1Child >> 1u) << 1u) | (level2Child >> 1u);
    return subX | (subY << 2u);
}

uint PackSphereRayCode(uint bin, uint level, uint subIndex)
{
    bin &= 63u;
    if (level == 0u)
        return bin;
    if (level == 1u)
        return SphereRayLevel1Base + (((subIndex & 3u) << 6u) | bin);
    return SphereRayLevel2Base + (((subIndex & 15u) << 6u) | bin);
}

bool UnpackSphereRayCode(uint code, out uint bin, out uint level, out uint subIndex)
{
    if (code >= SphereRayDeferred)
    {
        bin = 0u;
        level = 0u;
        subIndex = 0u;
        return false;
    }
    if (code < SphereRayLevel1Base)
    {
        bin = code;
        level = 0u;
        subIndex = 0u;
        return true;
    }
    if (code < SphereRayLevel2Base)
    {
        uint idx = code - SphereRayLevel1Base;
        bin = idx & 63u;
        level = 1u;
        subIndex = idx >> 6u;
        return true;
    }
    uint idx = code - SphereRayLevel2Base;
    bin = idx & 63u;
    level = 2u;
    subIndex = idx >> 6u;
    return true;
}

bool IsSphereRayCulled(uint2 tile, uint ray)
{
    if (_SdfScreenProbeFullSphere == 0u || _SdfDirectionalGuideEnabled == 0u)
        return false;
    uint code = uint(round(_SdfDirectionalGuide.Load(int3(ProbeTraceAddress(tile, ray), 0)).x));
    return code >= SphereRayDeferred;
}

float2 SphereRayTexel(uint2 tile, uint ray, uint seed, out uint bin, out float inverseRelativePdf)
{
    uint code = _SdfDirectionalGuideEnabled != 0u
        ? uint(round(_SdfDirectionalGuide.Load(int3(ProbeTraceAddress(tile, ray), 0)).x)) : ray;
    uint level, subIndex;
    if (!UnpackSphereRayCode(code, bin, level, subIndex))
    {
        inverseRelativePdf = 0.0;
        return 0.0;
    }
    float2 offset = GetScreenProbeTexelCenter(tile, seed);
    if (level == 1u)
    {
        offset = 0.5 * (offset + float2(subIndex & 1u, subIndex >> 1u));
        inverseRelativePdf = 0.25;
    }
    else if (level == 2u)
    {
        offset = 0.25 * (offset + float2(subIndex & 3u, subIndex >> 2u));
        inverseRelativePdf = 0.0625;
    }
    else
    {
        inverseRelativePdf = 1.0;
    }
    return float2(bin & 7u, bin >> 3u) + offset;
}

float3 SampleDiffuseProbeRay(uint2 tile, uint ray, uint seed, float3x3 basis, out uint bin, out float inverseRelativePdf)
{
    bin = ray;
    inverseRelativePdf = 1.0;
    if (_SdfDirectionalCacheEnabled == 0u)
        return ProbeRayDirection(ray, seed, basis);

    if (_SdfScreenProbeFullSphere != 0u)
        return ProbeSphereDirection(SphereRayTexel(tile, ray, seed, bin, inverseRelativePdf) / 8.0);

    float2 sampleUv = DirectionalTemporalSample(tile, ray, seed);
    if (_SdfDirectionalGuideEnabled != 0u)
    {
        // One draw per disjoint stratum. Its inverse relative PDF is eight
        // times its cosine mass. Screen and SDF tracing share these descriptors.
        float4 stratum = _SdfDirectionalGuide.Load(int3(DirectionalAddress(tile, ray), 0));
        bin = uint(stratum.x);
        int subdivision = int(stratum.w);
        if (subdivision <= DirectionalOctScreen)
        {
            uint4 rect = UnpackDirectionalOctRect(bin);
            float2 uv = (float2(rect.xy) + float2(rect.zw) * clamp(sampleUv, 1e-5, 1.0 - 1e-5)) / DirectionalOctSize;
            float3 direction = DirectionalOctDirection(uv, basis);
            bin = DirectionalBin(direction, basis);
            inverseRelativePdf = 0.5 * float(rect.z * rect.w);
            return direction;
        }
        if (subdivision < 0)
        {
            sampleUv.y = 0.5 * (sampleUv.y + float(-subdivision - 1));
            inverseRelativePdf = 0.5;
        }
        else if (subdivision > 0)
        {
            if (sampleUv.x >= 0.5)
                bin = uint(subdivision - 1);
            sampleUv.x = frac(2.0 * sampleUv.x);
            inverseRelativePdf = 2.0;
        }
    }
    return DirectionalBinDirection(bin, clamp(sampleUv, 1e-5, 1.0 - 1e-5), basis);
}

#endif
