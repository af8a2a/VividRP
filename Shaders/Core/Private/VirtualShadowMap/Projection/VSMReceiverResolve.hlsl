// UE NormalBias=0.5 / 1000; ScreenRayLength=0.015. CPU folds in camera FOV.
// x: normal scale, y/z: screen length = eye depth * y + z, w: orthographic.
float4 _VSMReceiverOffsetParameters;
float4 _VSMReceiverViewForward;
float4x4 _VSMReceiverViewProjection;

float VSMReceiverNormalBiasLength(float3 viewVector, float eyeDepth)
{
    float distance = _VSMReceiverOffsetParameters.w != 0
        ? dot(viewVector, viewVector) / max(eyeDepth, 1e-8) : length(viewVector);
    // UE's minimum 0.02 cm expressed in Unity metres.
    return max(0.0002, _VSMReceiverOffsetParameters.x * distance);
}

float2 ComputeUEVSMDepthSlopeUV(VividVSMProjection projection, float3 normal)
{
    float3 x = projection.worldToShadow[0].xyz;
    float3 y = projection.worldToShadow[1].xyz;
    float3 z = projection.worldToShadow[2].xyz;
    // Inverse transpose of the orthogonal directional shadow projection.
    float3 plane = float3(dot(normal, x) / dot(x, x), dot(normal, y) / dot(y, y),
        dot(normal, z) / dot(z, z));
    float denominator = plane.z < 0 ? min(plane.z, -1e-20) : max(plane.z, 1e-20);
    return -plane.xy / denominator;
}

float LoadVSMReceiverScreenDepth(float2 uv)
{
    int2 size = int2(_CSMOutputWidth, _CSMOutputHeight);
    return _DepthTexture.Load(int3(clamp((int2)floor(uv * size), 0, size - 1), 0));
}

float VSMReceiverScreenRayCast(float3 position, float3 direction, float rayLength, float noise)
{
    float4 startClip = mul(_VSMReceiverViewProjection, float4(position, 1));
    float4 endClip = startClip + mul(_VSMReceiverViewProjection, float4(direction * rayLength, 0));
    float3 start = startClip.xyz / startClip.w;
    float3 step = endClip.xyz / endClip.w - start;
    start.xy = start.xy * 0.5 + 0.5;
    step.xy *= 0.5;
#if UNITY_UV_STARTS_AT_TOP
    start.y = 1.0 - start.y;
    step.y = -step.y;
#endif
    float startDepth = LoadVSMReceiverScreenDepth(start.xy);
    float time = (noise - 0.5) * 0.25 + 0.25;
    [unroll] for (uint i = 0; i < 4u; i++)
    {
        float3 sample = start + step * time;
        float depth = LoadVSMReceiverScreenDepth(sample.xy);
#if UNITY_REVERSED_Z
        bool behind = sample.z < depth;
#else
        bool behind = sample.z > depth;
#endif
        if (depth != startDepth && behind)
            return rayLength * max(0.0, time - 1.5 * 0.25);
        time += 0.25;
    }
    return rayLength;
}

float4 BuildVSMReceiverBias(VividVSMProjection projection, float3 normalWS)
{
    float3 rowX = projection.worldToShadow[0].xyz;
    float3 rowY = projection.worldToShadow[1].xyz;
    float3 rowZ = projection.worldToShadow[2].xyz;
    float depthScale = length(rowZ);
    float3 axisZ = rowZ / max(depthScale, 1e-8);
    float nZ = dot(normalWS, axisZ);
    float texelDepth = projection.parameters.x * depthScale;
    float2 nXY = float2(dot(normalWS, rowX / max(length(rowX), 1e-8)),
        dot(normalWS, rowY / max(length(rowY), 1e-8)));
    float denominator = nZ < 0.0 ? min(nZ, -1e-3) : max(nZ, 1e-3);
    // Each tap already follows the receiver plane. Bias only the slope left
    // uncorrected by the grazing clamp; adding the full slope again detaches
    // contact shadows by several texels, increasingly at coarser levels.
    float2 planeSlope = -nXY / denominator;
    float2 correctedSlope = clamp(planeSlope, -4.0, 4.0);
    float2 gradient = correctedSlope * texelDepth;
    float2 residualSlope = abs(planeSlope - correctedSlope);
    float slope = min(max(residualSlope.x, residualSlope.y) * _VSMReceiverParameters.z,
        4.0) * texelDepth;
    float constant = max(_VSMReceiverParameters.y * texelDepth,
        _VSMReceiverParameters.y > 0.0 ? 1.0 / 8388608.0 : 0.0);
    float comparisonBias = constant + slope;
#if !UNITY_REVERSED_Z
    comparisonBias = -comparisonBias;
#endif
    float normalOffset = projection.parameters.x * projection.parameters.y
        * sqrt(saturate(1.0 - nZ * nZ));
    return float4(gradient, comparisonBias, normalOffset);
}

// Prepared for one selected level (or one hard/PCF fallback candidate).
struct VSMReceiverProjection
{
    VividVSMProjection projection;
    float4 bias;
    float3 coord;
};

VSMReceiverProjection PrepareVSMReceiverProjection(float3 positionWS, float3 normal, int index)
{
    VSMReceiverProjection result;
    result.projection = _VSMProjections[index];
    result.bias = BuildVSMReceiverBias(result.projection, normal);
    float3 biasedPosition = positionWS + normal * result.bias.w;
    result.coord = mul(result.projection.worldToShadow, float4(biasedPosition, 1.0)).xyz;
    return result;
}

float VSMAreaWeight(float offsetFromCenter)
{
    // Overlap of a unit texel cell with a receiver-centered, two-texel-wide box.
    // The three axis weights sum to two at every sub-texel phase.
    return saturate(1.5 - abs(offsetFromCenter));
}

uint VSMStochasticHash(uint value)
{
    value ^= value >> 16;
    value *= 0x7feb352du;
    value ^= value >> 15;
    value *= 0x846ca68bu;
    return value ^ (value >> 16);
}

uint GetVSMStochasticSeed(uint2 pixel, uint frameIndex)
{
    return VSMStochasticHash(pixel.x ^ VSMStochasticHash(pixel.y + 0x9e3779b9u)
        ^ VSMStochasticHash(frameIndex + 0x68bc21ebu));
}

float2 VSMStochasticDiskSample(uint seed, uint sampleIndex)
{
    // Three equal-area radial bands by three angular sectors: nine strata.
    // Hash jitter is deterministic for a pixel/frame, not a blue-noise sequence.
    uint random = VSMStochasticHash(seed + sampleIndex * 0x9e3779b9u);
    float2 jitter = float2(random >> 8, VSMStochasticHash(random + 0x68bc21ebu) >> 8)
        * (1.0 / 16777216.0);
    float radius = sqrt(((float)(sampleIndex / 3u) + jitter.x) * (1.0 / 3.0));
    float angle = ((float)(sampleIndex % 3u) + jitter.y) * (kPCSSTwoPi / 3.0);
    float sine, cosine;
    sincos(angle, sine, cosine);
    return radius * float2(cosine, sine);
}

int2 GetVSMStochasticTexelOffset(float2 centerOffset, float2 sampleOffset)
{
    // Keep the unit-radius support when a sum just below 2 rounds up to 2.
    // This bounds the sample offset, never clamps a virtual map or page edge.
    return clamp(int2(floor(centerOffset + 0.5 + sampleOffset)), -1, 1);
}

bool HasVSMStochasticFootprint(float2 shadowUV, int index)
{
    int2 minTexel, maxTexel;
    if (!VividVSMTryOffsetVirtualTexel(shadowUV, int2(-1, -1),
            (uint)_VSMPrototypeVirtualResolution, minTexel)
        || !VividVSMTryOffsetVirtualTexel(shadowUV, int2(1, 1),
            (uint)_VSMPrototypeVirtualResolution, maxTexel))
    {
#if defined(VIVID_VSM_RECEIVER_DEBUG)
        g_VSMDebugMissing |= 8u;
#endif
        return false;
    }

    // Validate the union of all phases before sampling. Radius <= one texel
    // stays inside the existing feedback halo, spanning at most four pages.
    int2 minPage = minTexel / _VSMPrototypePageSize;
    int2 maxPage = maxTexel / _VSMPrototypePageSize;
    for (int y = minPage.y; y <= maxPage.y; y++)
    {
        for (int x = minPage.x; x <= maxPage.x; x++)
        {
            int2 physicalTexel;
            if (!TryResolveVSMPhysicalTexel(int2(x, y) * _VSMPrototypePageSize,
                    index, physicalTexel))
                return false;
        }
    }
    return true;
}

bool TryFilterVSMProjection(float3 coord, float4 bias, int index, uint2 pixel, out float shadow)
{
    shadow = 1.0;
    float2 centerOffset = frac(coord.xy * (float)_VSMPrototypeVirtualResolution) - 0.5;
    if (_VSMReceiverParameters.x < 0.5)
    {
        // A point lookup still samples the texel center, not the receiver UV.
        // Correct that sub-texel displacement on sloped planes in Hard mode too.
        float depth = saturate(coord.z + bias.z - dot(bias.xy, centerOffset));
        return TrySampleVSMVirtualTap(coord.xy, int2(0, 0), depth, index, shadow);
    }

    if (_VSMReceiverParameters.w >= 0.5)
    {
        if (!HasVSMStochasticFootprint(coord.xy, index))
            return false;
        uint seed = GetVSMStochasticSeed(pixel, (uint)_CSMFrameIndex);
        float stochasticSum = 0.0;
        [unroll]
        for (uint sampleIndex = 0u; sampleIndex < 9u; sampleIndex++)
        {
            float2 sampleOffset = VSMStochasticDiskSample(seed, sampleIndex);
            int2 texelOffset = GetVSMStochasticTexelOffset(centerOffset, sampleOffset);
            // Depth follows the actual integer texel center relative to the
            // ORIGINAL receiver, not the random continuous sample position.
            float2 tapOffset = float2(texelOffset) - centerOffset;
            float depth = saturate(coord.z + bias.z + dot(bias.xy, tapOffset));
            float tapShadow;
            if (!TrySampleVSMVirtualTap(coord.xy, texelOffset, depth, index, tapShadow))
                return false;
            stochasticSum += tapShadow;
        }
        shadow = stochasticSum * (1.0 / 9.0);
        return true;
    }

    float sum = 0.0;
    float weightSum = 0.0;
    [unroll]
    for (int y = -1; y <= 1; y++)
    {
        [unroll]
        for (int x = -1; x <= 1; x++)
        {
            float2 tapOffset = float2(x, y) - centerOffset;
            float weight = VSMAreaWeight(tapOffset.x) * VSMAreaWeight(tapOffset.y);
            if (weight <= 0.0)
                continue;
            // Compare at the tap's receiver-plane depth, not at the center's
            // depth. The full positive-weight footprint must be available;
            // partial kernels are not brightened or renormalized around holes.
            float tapShadow;
            float depth = saturate(coord.z + bias.z + dot(bias.xy, tapOffset));
            if (!TrySampleVSMVirtualTap(coord.xy, int2(x, y), depth, index, tapShadow))
                return false;
            sum += weight * tapShadow;
            weightSum += weight;
        }
    }
    shadow = sum / weightSum;
    return true;
}

bool TryFilterVSMProjection(float3 coord, float4 bias, int index, out float shadow)
{
    return TryFilterVSMProjection(coord, bias, index, uint2(0, 0), shadow);
}

float VSMTransitionWeight(float edge, float border)
{
    if (border <= 0.0)
        return 0.0;
    float t = saturate((edge - (0.5 - border)) / border);
    return t * t * (3.0 - 2.0 * t);
}

#include "../SMRT/VSMSMRT.hlsl"

// Reproject the original world receiver (including THIS level's normal bias)
// at every fallback level. Reusing a fine UV/depth or shifting a physical texel
// would sample unrelated data after clipmap scrolling.
bool TryEvaluateVSMProjection(VSMReceiverProjection prepared, int index,
    bool sampleDepth, uint2 pixel, bool smrt,
    inout VSMSMRTReceiverSamples samples, out float shadow)
{
    shadow = 1.0;
    if (!sampleDepth) return false;
    VSM_COST_ADD(1, smrt ? 1u : 0u);
    VSM_COST_ADD(29, smrt ? 0u : 1u);
#if defined(VIVID_VSM_RECEIVER_DEBUG)
    g_VSMDebugWork.z++;
#endif
    VividVSMProjection projection = prepared.projection;
    float4 bias = prepared.bias;
    float3 coord = prepared.coord;
    if (!all(coord >= 0.0) || !all(coord <= 1.0))
    {
#if defined(VIVID_VSM_RECEIVER_DEBUG)
        g_VSMDebugMissing |= 8u;
#endif
        return false;
    }
    if (_VSMPrototypeEnabled == 0) return false;
    // HLSL conditional expressions may evaluate both operands and overwrite the
    // shared out parameter. Keep the two filters behind an actual branch.
    [branch]
    if (smrt) return TryFilterVSMSMRT(coord, bias, index, pixel,
        GetVSMSMRTProjection(index), samples, shadow);
    return TryFilterVSMProjection(coord, bias, index, pixel, shadow);
}

#include "VSMReceiverQuality.hlsl"
#include "../Paging/VSMPageMarking.hlsl"

// UE SampleVirtualShadowMapDirectional: one mapped point comparison, including
// its coarse page and optimal slope bias. No PCF footprint or receiver-mask gate.
float SampleUEVSMDirectional(float3 positionWS, float3 normalWS, int index, float rayStartOffset, out bool unavailable)
{
    VividVSMProjection source = _VSMProjections[index];
    float3 coord = mul(source.worldToShadow, float4(positionWS, 1)).xyz;
    int level; int2 physical; float2 mappedUV;
    unavailable = !ResolveVSMSMRTMappedTexel(coord.xy, index, level, physical, mappedUV);
#if defined(VIVID_VSM_RECEIVER_DEBUG)
    g_VSMDebugWork.xz++;
    if (unavailable) g_VSMDebugMissing |= 1u;
#endif
    if (unavailable) return 1.0;
    VividVSMProjection destination = _VSMProjections[level];
    float3 x = destination.worldToShadow[0].xyz;
    float3 y = destination.worldToShadow[1].xyz;
    float3 z = destination.worldToShadow[2].xyz;
    float3 plane = float3(dot(normalWS, x) / dot(x, x),
        dot(normalWS, y) / dot(y, y), dot(normalWS, z) / dot(z, z));
    float denominator = plane.z < 0 ? min(plane.z, -1e-8) : max(plane.z, 1e-8);
    float2 slopeUV = -plane.xy / denominator;
    // The mapped texel was clamped to the integer coarse page. Recover that
    // exact local center instead of re-rounding the floating address.
    uint axis = (uint)_VSMPrototypePagesPerAxis;
    int2 page = (int2)(coord.xy * axis);
    if (level != index)
        page = (page + _VSMClipmapPageOffsets[index * _VSMProjectionCount + level]) >> (level - index);
    int2 texel = page * _VSMPrototypePageSize + physical % _VSMPrototypePageSize;
    float2 offsetUV = (float2(texel) + 0.5) / _VSMPrototypeVirtualResolution - mappedUV;
    // UE's 100 cm clamp is one metre in Vivid world units. Independent clipmap
    // Z ranges require the actual depth ratio, rather than exp2(LODOffset).
    float destinationScale = length(z), sourceScale = length(source.worldToShadow[2].xyz);
    float depthScale = destinationScale / sourceScale;
    float slopeBias = min(2.0 * max(0.0, dot(slopeUV, offsetUV)), destinationScale) / depthScale;
    VSM_COST_ADD(17, 1u);
    float depth = asfloat(_VSMPhysicalPagePool.Load(int4(physical, VIVID_VSM_FINAL_DEPTH_SLICE, 0)));
    depth = (depth - destination.worldToShadow._m23) / depthScale + source.worldToShadow._m23;
#if defined(VIVID_VSM_RECEIVER_DEBUG)
    g_VSMDebugLevels.y = level;
    g_VSMDebugWork.y++;
#endif
    return depth - slopeBias - max(rayStartOffset, 0.0) * sourceScale > coord.z ? 0.0 : 1.0;
}

float SampleUEVSMDirectional(float3 positionWS, float3 normalWS, int index, out bool unavailable)
{
    return SampleUEVSMDirectional(positionWS, normalWS, index, 0.0, unavailable);
}

// Receiver-plane slope-compensated 3x3 area-weighted PCF for non-SMRT directional VSM.
// Resolves each tap through ResolveVSMSMRTMappedTexel so page borders and coarse parent
// pages remain hole-free without requiring a native-only halo.
// On grazing receivers (small |N.L|), shadow-map texels stretch along the surface and a
// 3x3 receiver-plane footprint extrapolates past nearby step/cornice overhangs; smoothly
// collapse neighbor tap weights back to the single-tap UE lookup at grazing angles.
float SampleUEVSMDirectionalPCF(float3 positionWS, float3 normalWS, int index, float rayStartOffset, out bool unavailable)
{
    VividVSMProjection source = _VSMProjections[index];
    float sourceScale = length(source.worldToShadow[2].xyz);
    float3 lightDir = source.worldToShadow[2].xyz / max(sourceScale, 1e-8);
    float pcfWeight = smoothstep(0.25, 0.55, abs(dot(normalWS, lightDir)));
    if (pcfWeight <= 0.0)
        return SampleUEVSMDirectional(positionWS, normalWS, index, rayStartOffset, unavailable);

    float3 coord = mul(source.worldToShadow, float4(positionWS, 1)).xyz;
    int centerLevel; int2 centerPhysical; float2 centerMappedUV;
    unavailable = !ResolveVSMSMRTMappedTexel(coord.xy, index, centerLevel, centerPhysical, centerMappedUV);
#if defined(VIVID_VSM_RECEIVER_DEBUG)
    g_VSMDebugWork.xz++;
    if (unavailable) g_VSMDebugMissing |= 1u;
#endif
    if (unavailable) return 1.0;

    float rayBias = max(rayStartOffset, 0.0) * sourceScale;
    float invRes = rcp((float)_VSMPrototypeVirtualResolution);
    uint axis = (uint)_VSMPrototypePagesPerAxis;
    float2 centerOffset = frac(centerMappedUV * (float)_VSMPrototypeVirtualResolution) - 0.5;

    VividVSMProjection centerDest = _VSMProjections[centerLevel];
    float2 centerSlopeUV = ComputeUEVSMDepthSlopeUV(centerDest, normalWS);
    float centerDestScale = length(centerDest.worldToShadow[2].xyz);
    float centerDepthScale = centerDestScale / sourceScale;

    float sum = 0.0;
    float weightSum = 0.0;
    [unroll]
    for (int y = -1; y <= 1; y++)
    {
        [unroll]
        for (int x = -1; x <= 1; x++)
        {
            bool isCenter = (x == 0 && y == 0);
            float2 tapOffset = float2(x, y) - centerOffset;
            float weight = VSMAreaWeight(tapOffset.x) * VSMAreaWeight(tapOffset.y);
            if (!isCenter) weight *= pcfWeight;
            if (weight <= 0.0)
                continue;

            float2 tapUV = centerMappedUV + float2(x, y) * invRes;
            int tapLevel = centerLevel;
            int2 tapPhysical = centerPhysical;
            float2 tapMappedUV = centerMappedUV;
            if (!isCenter && !ResolveVSMSMRTMappedTexel(tapUV, centerLevel, tapLevel, tapPhysical, tapMappedUV))
                continue;

            VividVSMProjection tapDest = centerDest;
            if (tapLevel != centerLevel) tapDest = _VSMProjections[tapLevel];
            float2 slopeUV = tapLevel == centerLevel
                ? centerSlopeUV
                : ComputeUEVSMDepthSlopeUV(tapDest, normalWS);
            float tapDestScale = tapLevel == centerLevel ? centerDestScale : length(tapDest.worldToShadow[2].xyz);
            float tapDepthScale = tapLevel == centerLevel ? centerDepthScale : (tapDestScale / sourceScale);

            int2 page = (int2)(tapUV * axis);
            float2 receiverUVInTap = centerMappedUV;
            if (tapLevel != centerLevel)
            {
                int2 delta = _VSMClipmapPageOffsets[centerLevel * _VSMProjectionCount + tapLevel];
                uint shift = (uint)(tapLevel - centerLevel);
                page = (page + delta) >> shift;
                float scale = rcp(float(1u << shift));
                receiverUVInTap = centerMappedUV * scale + float2(delta) * (scale / axis);
            }
            int2 texel = page * _VSMPrototypePageSize + tapPhysical % _VSMPrototypePageSize;
            float2 offsetUV = (float2(texel) + 0.5) * invRes - receiverUVInTap;
            // Center tap matches UE single-tap optimal slope bias verbatim.
            // Neighbor taps use exact 1x receiver-plane depth (positionWS already carries
            // VSMReceiverNormalBiasLength), preventing step/overhang light leaking.
            float rawSlopeBias = (isCenter ? 2.0 : 1.0) * max(0.0, dot(slopeUV, offsetUV));
            float slopeBias = min(rawSlopeBias, tapDestScale) / tapDepthScale;

            VSM_COST_ADD(17, 1u);
            float depth = asfloat(_VSMPhysicalPagePool.Load(int4(tapPhysical, VIVID_VSM_FINAL_DEPTH_SLICE, 0)));
            depth = (depth - tapDest.worldToShadow._m23) / tapDepthScale + source.worldToShadow._m23;
            float lit = depth - slopeBias - rayBias > coord.z ? 0.0 : 1.0;
            sum += weight * lit;
            weightSum += weight;
#if defined(VIVID_VSM_RECEIVER_DEBUG)
            g_VSMDebugWork.y++;
#endif
        }
    }
#if defined(VIVID_VSM_RECEIVER_DEBUG)
    g_VSMDebugLevels.y = centerLevel;
#endif
    if (weightSum <= 0.0)
    {
        unavailable = true;
        return 1.0;
    }
    return sum / weightSum;
}

float ResolveVSMReceiverMode(
    float3 positionWS,
    float3 normalWS,
    uint2 pixel,
    bool smrt,
    VSMReceiverShadingFlags shadingFlags,
    out bool unavailable)
{
    unavailable = false;
    if (_VSMPrototypeEnabled == 0 || _VSMProjectionCount <= 0) return 1.0;
    float3 light = normalize(_VSMProjections[0].worldToShadow[2].xyz);
    float3 normal = shadingFlags.isHair
        ? light
        : normalWS * rsqrt(max(dot(normalWS, normalWS), 1e-8));
    VSMSMRTReceiverSamples samples = (VSMSMRTReceiverSamples)0;
    // Apply the common receiver offset before GetMappedClipmap, as UE's caller
    // does (VirtualShadowMapProjection.usf:240-262). The screen ray only chooses
    // a distance; it never returns a shadow. Subsurface/thin-walled receivers
    // bypass normal bias (backlit foliage normals point away from the light) and
    // subsurface/hair receivers skip screen-space contact ray casts, retaining
    // rayStartOffset = rayLength to step past thin-surface self-shadowing.
    if (_VSMReceiverOffsetParameters.x > 0)
    {
        float eyeDepth = dot(_VSMReceiverViewForward, float4(positionWS, 1));
        float rayLength = eyeDepth * _VSMReceiverOffsetParameters.y + _VSMReceiverOffsetParameters.z;
        if (!shadingFlags.isSubsurface)
        {
            positionWS += normal * VSMReceiverNormalBiasLength(
                positionWS - _VSMProjections[0].selectionSphere.xyz, eyeDepth);
        }
        if (rayLength > 0)
        {
            if (shadingFlags.isSubsurface || shadingFlags.isHair)
            {
                samples.rayStartOffset = rayLength;
            }
            else
            {
                PrepareVSMSMRTReceiverSamples(pixel, samples);
                samples.rayStartOffset = VSMReceiverScreenRayCast(positionWS, light, rayLength, samples.stepOffset);
            }
        }
    }
    int index = SelectVSMClipmapLevel(positionWS, false);
    // UE TraceDirectional returns valid fully lit outside the allocated levels.
    if (index < 0 || _VSMPrototypeEnabled == 0) return 1.0;
    samples.viewDistance = length(positionWS - _VSMProjections[0].selectionSphere.xyz);
#if defined(VIVID_VSM_RECEIVER_DEBUG)
    g_VSMDebugLevels.x = index;
    g_VSMDebugBlend = 0;
#endif
    if (smrt)
    {
        VividVSMProjection projection = _VSMProjections[index];
        float3 coord = mul(projection.worldToShadow, float4(positionWS, 1)).xyz;
        // Keep slope unclamped until the starting mapped clipmap is known.
        // No CSM constant bias, residual-slope bias or texel-scaled normal offset.
        float4 bias = float4(ComputeUEVSMDepthSlopeUV(projection, normal)
            / _VSMPrototypeVirtualResolution, 0, 0);
        float shadow;
        VSM_COST_ADD(1, 1u);
#if defined(VIVID_VSM_RECEIVER_DEBUG)
        g_VSMDebugWork.z++;
#endif
        TryFilterVSMSMRT(coord, bias, index, pixel,
            GetVSMSMRTProjection(index), samples, shadow);
        return shadow;
    }
    if (_VSMReceiverParameters.x >= 0.5)
        return SampleUEVSMDirectionalPCF(positionWS, normal, index, samples.rayStartOffset, unavailable);
    return SampleUEVSMDirectional(positionWS, normal, index, samples.rayStartOffset, unavailable);
}

float ResolveVSMReceiverMode(float3 positionWS, float3 normalWS, uint2 pixel, bool smrt, out bool unavailable)
{
    VSMReceiverShadingFlags defaultFlags = (VSMReceiverShadingFlags)0;
    return ResolveVSMReceiverMode(positionWS, normalWS, pixel, smrt, defaultFlags, unavailable);
}

float ResolveVSMReceiver(float3 positionWS, float3 normalWS, uint2 pixel, VSMReceiverShadingFlags shadingFlags)
{
    bool smrt = UseVSMSMRT();
    bool unavailable;
    float shadow = ResolveVSMReceiverMode(positionWS, normalWS, pixel, smrt, shadingFlags, unavailable);
    VSM_COST_ADD(24, unavailable ? 1u : 0u);
    return shadow;
}

float ResolveVSMReceiver(float3 positionWS, float3 normalWS, uint2 pixel)
{
    VSMReceiverShadingFlags defaultFlags = (VSMReceiverShadingFlags)0;
    return ResolveVSMReceiver(positionWS, normalWS, pixel, defaultFlags);
}

float ResolveVSMReceiver(float3 positionWS, float3 normalWS)
{
    return ResolveVSMReceiver(positionWS, normalWS, uint2(0, 0));
}

// Dedicated full-screen VSM path. The caller selects this entry only when VSM
// supplies the output; request-only rendering keeps the generic CSM entry.
void ResolveVSMScreenPixel(uint3 id)
{
    id.xy = VSMMortonPixel(id.xy);
    // Every lane must reach the projection-cache barrier, including edge/sky lanes.
    InitializeVSMSMRTProjections((id.x & 7u) + ((id.y & 7u) << 3u));
    if (id.x >= (uint)_CSMOutputWidth || id.y >= (uint)_CSMOutputHeight) return;
    float depth = _DepthTexture.Load(int3(id.xy, 0));
    float shadow = 1.0;
    if (!IsSkyPixel(depth))
    {
        float3 position = ReconstructWorldPosition(id.xy, depth);
        bool isForwardOnlyReceiver = false;
        float3 normal = LoadVSMReceiverNormalWS(id.xy, depth, position, isForwardOnlyReceiver);
        VSMReceiverShadingFlags shadingFlags = LoadVSMReceiverShadingFlags(id.xy);
        // Single UE trace; page misses are handled inside each ray sample.
        shadow = ResolveVSMReceiver(position, normal, id.xy, shadingFlags);
    }
    _DirectionalShadowTexture[id.xy] = shadow;
}

#if defined(VIVID_VSM_RECEIVER_DEBUG)
#include "../Debug/VSMReceiverDebug.hlsl"
#endif

#if defined(VIVID_VSM_SMRT_COST)
RWStructuredBuffer<uint4> _VSMSMRTCostOutput;
Texture2D<float> _VSMSMRTCostReference;

// Replay the production receiver function using the same inputs and raw shadow
// BEFORE denoising. No scene/history/page writes and no diagnostic wave votes.
[numthreads(8, 8, 1)]
void VSMReceiverCost(uint3 id : SV_DispatchThreadID)
{
    id.xy = VSMMortonPixel(id.xy);
    InitializeVSMSMRTProjections((id.x & 7u) + ((id.y & 7u) << 3u));
    if (id.x >= (uint)_CSMOutputWidth || id.y >= (uint)_CSMOutputHeight) return;
    [unroll] for (uint c = 0u; c < 8u; c++) g_VSMSMRTCost[c] = 0u;
    float depth = _DepthTexture.Load(int3(id.xy, 0));
    float shadow = 1.0;
    if (!IsSkyPixel(depth))
    {
        VSM_COST_ADD(0, 1u);
        float3 position = ReconstructWorldPosition(id.xy, depth);
        bool isForwardOnlyReceiver = false;
        float3 normal = LoadVSMReceiverNormalWS(id.xy, depth, position, isForwardOnlyReceiver);
        VSMReceiverShadingFlags shadingFlags = LoadVSMReceiverShadingFlags(id.xy);
        shadow = ResolveVSMReceiver(position, normal, id.xy, shadingFlags);
    }
    float reference = _VSMSMRTCostReference.Load(int3(id.xy, 0));
    // The production raw visibility target is R16_SFloat. Compare at that
    // storage precision, not an unquantized float against its half-float store.
    shadow = f16tof32(f32tof16(shadow));
    VSM_COST_ADD(30, shadow != reference ? 1u : 0u);
    VSM_COST_ADD(31, !isfinite(shadow) || !isfinite(reference) || abs(shadow - reference) > 1e-6 ? 1u : 0u);
    uint pixel = id.y * (uint)_CSMOutputWidth + id.x;
    [unroll] for (uint c = 0u; c < 8u; c++) _VSMSMRTCostOutput[pixel * 8u + c] = g_VSMSMRTCost[c];
}
#endif
