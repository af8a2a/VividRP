#ifndef VIVIDRP_MICROCYLINDER_CLOSURE_INCLUDED
#define VIVIDRP_MICROCYLINDER_CLOSURE_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSubstrateBuffer.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividMicrocylinderBSDF.hlsl"

// UNorm16 pairs keep angular resolution uniform and avoid truncating eta to half.
uint VividMicrocylinderPackPair(float x, float y)
{
    return VividSubstratePackUNorm(x, 0xFFFFu) | (VividSubstratePackUNorm(y, 0xFFFFu) << 16u);
}

float2 VividMicrocylinderUnpackPair(uint bits)
{
    return float2(bits & 0xFFFFu, bits >> 16u) / 65535.0f;
}

// The nested skin always has weight 1 and repeats the pixel feature mask.
// In this dedicated mode only, reuse both redundant bytes for the U halo.
// A legacy weight byte (255) never overlaps a nonzero halo (1..200).
static const uint VIVID_MICROCYLINDER_HALO_MASK =
    (VIVID_SUBSTRATE_CLOSURE_FEATURES_MASK << VIVID_SUBSTRATE_CLOSURE_FEATURES_SHIFT)
    | (VIVID_SUBSTRATE_CLOSURE_WEIGHT_MASK << VIVID_SUBSTRATE_CLOSURE_WEIGHT_SHIFT);

uint VividMicrocylinderPackHalo(uint skinWord, float2 halo)
{
    uint weight = (uint)round(clamp(halo.y, 0.0f, 0.5f) * 400.0f);
    if (weight == 0u)
        return skinWord;
    uint width = (uint)round(clamp(degrees(halo.x), 1.0f, 24.0f) * 8.0f);
    return (skinWord & ~VIVID_MICROCYLINDER_HALO_MASK)
        | (width << VIVID_SUBSTRATE_CLOSURE_FEATURES_SHIFT)
        | (weight << VIVID_SUBSTRATE_CLOSURE_WEIGHT_SHIFT);
}

float2 VividMicrocylinderUnpackHalo(inout uint skinWord, uint featureMask)
{
    uint weight = (skinWord >> VIVID_SUBSTRATE_CLOSURE_WEIGHT_SHIFT) & VIVID_SUBSTRATE_CLOSURE_WEIGHT_MASK;
    if (weight == VIVID_SUBSTRATE_CLOSURE_WEIGHT_MASK)
        return 0.0f;
    uint width = (skinWord >> VIVID_SUBSTRATE_CLOSURE_FEATURES_SHIFT) & VIVID_SUBSTRATE_CLOSURE_FEATURES_MASK;
    skinWord = (skinWord & ~VIVID_MICROCYLINDER_HALO_MASK)
        | (featureMask << VIVID_SUBSTRATE_CLOSURE_FEATURES_SHIFT)
        | (VIVID_SUBSTRATE_CLOSURE_WEIGHT_MASK << VIVID_SUBSTRATE_CLOSURE_WEIGHT_SHIFT);
    return float2(radians(width * 0.125f), weight / 400.0f);
}

// Optional material adaptation before evaluating Eq. 2. The original yarn
// widths and the paper BSDF stay independent of the geometry estimator.
struct VividMicrocylinderCurvature
{
    float maxWidth; // U surface width in radians. Zero disables adaptation.
    float start;    // Longitudinal curvature in inverse metres.
    float full;
};

// Three points on the normal section along V, expressed relative to the centre.
// 1 / circumradius = 4 * triangle area / product of the three side lengths.
float VividMicrocylinderSectionCurvature(float2 a, float2 b)
{
    float lenSq = dot(a, a) * dot(b, b) * dot(a - b, a - b);
    if (lenSq <= 1e-30f)
        return 0.0f;
    return 2.0f * abs(a.x * b.y - b.x * a.y) * rsqrt(lenSq);
}

// RMS of three overlapping sections with a 1:2:1 kernel. A single symmetric
// arc would read flat where two opposite curvatures meet at an inflection.
float VividMicrocylinderBendCurvature(float2 a, float2 b, float2 c, float2 d, float4 confidence)
{
    float left = min(confidence.x, confidence.y) * VividMicrocylinderSectionCurvature(a - b, -b);
    float centre = min(confidence.y, confidence.z) * VividMicrocylinderSectionCurvature(b, c);
    float right = min(confidence.z, confidence.w) * VividMicrocylinderSectionCurvature(-c, d - c);
    return sqrt(0.25f * (left * left + 2.0f * centre * centre + right * right));
}

float VividMicrocylinderSurfaceWidth(float baseWidth, VividMicrocylinderCurvature curve, float curvature)
{
    if (curve.maxWidth <= baseWidth || curve.full <= curve.start || curvature <= curve.start)
        return baseWidth;
    float weight = smoothstep(curve.start, curve.full, curvature);
    return sqrt(lerp(baseWidth * baseWidth, curve.maxWidth * curve.maxWidth, weight));
}

// Dedicated single closure. The nested opaque core only describes the skin
// beneath the open weave. Inline Burley words share the Eye offset, slices 7-8.
void VividWriteSubstrateMicrocylinder(RWTexture2DArray<uint> buffer, uint2 pixelCoord,
    VividOpenPBRV2Inputs skin, VividMicrocylinderCloth cloth, VividMicrocylinderCurvature curve)
{
    VividSubstratePixelHeader header;
    header.mode = VIVID_SUBSTRATE_MODE_MICROCYLINDER;
    header.closureCount = 1u;
    header.topologyOp = VIVID_SUBSTRATE_TOPOLOGY_NONE;
    header.featureMask = skin.subsurfaceWeight > 1e-4f ? VIVID_SUBSTRATE_FEATURE_SUBSURFACE : 0u;
    header.payloadUintCount = VIVID_SUBSTRATE_MICROCYLINDER_PAYLOAD_UINT_COUNT;
    header.flags = 0u; // Decal resolve cannot rewrite the two thread distributions.
    header.abiVersion = VIVID_SUBSTRATE_ABI_VERSION;

    // Reuse descriptor bits 28..31 (quarter degrees) and dye alpha (two
    // 4-bit thresholds). Preserve the exact legacy words when disabled.
    uint width = (uint)round(clamp(degrees(curve.maxWidth) * 4.0f, 0.0f, 15.0f));
    uint onset = (uint)round(clamp(curve.start, 0.0f, 15.0f));
    uint full = (uint)round(clamp(curve.full * 0.5f, 0.0f, 15.0f));
    if (radians(width * 0.25f) <= cloth.yarnU.gammaS || 2u * full <= onset)
        width = 0u;
    uint limits = width != 0u ? (onset | (full << 4u)) : 255u;
    uint descriptor = (VIVID_SUBSTRATE_CLOSURE_TYPE_MICROCYLINDER << VIVID_SUBSTRATE_CLOSURE_TYPE_SHIFT)
        | (VividSubstratePackUNorm(cloth.yarnU.kd, 0xFFFu) << 4u)
        | (VividSubstratePackUNorm(cloth.yarnV.kd, 0xFFFu) << 16u)
        | (width << 28u);
    uint w0, w1, w2, w3, w4, sss0, sss1;
    VividPackSubstrateOpenPBRCoreWords(skin.core, 1.0f, header.featureMask,
        VIVID_SUBSTRATE_SSS_EXT_UINTS, w0, w1, w2, w3, w4);
    VividSubstratePackSubsurfaceExtWords(skin.subsurfaceColor, skin.subsurfaceWeight,
        skin.subsurfaceMfpMeters, skin.subsurfaceTransmissionScale, sss0, sss1);

    buffer[uint3(pixelCoord, 0u)] = VividPackSubstratePixelHeader(header);
    buffer[uint3(pixelCoord, 1u)] = descriptor;
    buffer[uint3(pixelCoord, 2u)] = VividMicrocylinderPackHalo(w0, cloth.haloU);
    buffer[uint3(pixelCoord, 3u)] = w1;
    buffer[uint3(pixelCoord, 4u)] = w2;
    buffer[uint3(pixelCoord, 5u)] = w3;
    buffer[uint3(pixelCoord, 6u)] = w4;
    buffer[uint3(pixelCoord, 7u)] = sss0;
    buffer[uint3(pixelCoord, 8u)] = sss1;
    buffer[uint3(pixelCoord, 9u)] = VividSubstratePackNormalOct16x2(cloth.tangentWS);
    buffer[uint3(pixelCoord, 10u)] = VividMicrocylinderPackPair(cloth.yarnU.gammaS / PI, cloth.yarnU.gammaV / PI);
    buffer[uint3(pixelCoord, 11u)] = VividMicrocylinderPackPair(cloth.yarnV.gammaS / PI, cloth.yarnV.gammaV / PI);
    buffer[uint3(pixelCoord, 12u)] = VividMicrocylinderPackPair((cloth.eta - 1.0f) / 1.5f, cloth.correlationWidth / HALF_PI);
    buffer[uint3(pixelCoord, 13u)] = VividSubstratePackRGBA8(float4(LinearToSRGB(saturate(cloth.albedo)), 0.0f))
        | (limits << 24u);
    buffer[uint3(pixelCoord, 14u)] = VividMicrocylinderPackPair(cloth.yarnU.bend / HALF_PI, cloth.yarnV.bend / HALF_PI);
    buffer[uint3(pixelCoord, 15u)] = VividMicrocylinderPackPair(cloth.coverage, cloth.shareU);
}

void VividWriteSubstrateMicrocylinder(RWTexture2DArray<uint> buffer, uint2 pixelCoord,
    VividOpenPBRV2Inputs skin, VividMicrocylinderCloth cloth)
{
    VividWriteSubstrateMicrocylinder(buffer, pixelCoord, skin, cloth, (VividMicrocylinderCurvature)0);
}

bool VividTryLoadSubstrateMicrocylinder(Texture2DArray<uint> buffer, uint2 pixelCoord,
    VividSubstratePixelHeader header, out VividOpenPBROpaqueInputs skin, out VividMicrocylinderCloth cloth,
    out VividMicrocylinderCurvature curve)
{
    skin = (VividOpenPBROpaqueInputs)0;
    cloth = (VividMicrocylinderCloth)0;
    curve = (VividMicrocylinderCurvature)0;
    if (!VividIsSubstrateHeaderValid(header) || header.mode != VIVID_SUBSTRATE_MODE_MICROCYLINDER
        || header.closureCount != 1u || header.payloadUintCount != VIVID_SUBSTRATE_MICROCYLINDER_PAYLOAD_UINT_COUNT)
        return false;

    uint descriptor = buffer.Load(int4(pixelCoord, 1, 0));
    if (((descriptor >> VIVID_SUBSTRATE_CLOSURE_TYPE_SHIFT) & VIVID_SUBSTRATE_CLOSURE_TYPE_MASK)
        != VIVID_SUBSTRATE_CLOSURE_TYPE_MICROCYLINDER)
        return false;

    uint skinWord = buffer.Load(int4(pixelCoord, 2, 0));
    cloth.haloU = VividMicrocylinderUnpackHalo(skinWord, header.featureMask);
    VividSubstrateOpenPBRClosureHeader skinHeader;
    if (!VividTryUnpackSubstrateOpenPBRCoreWords(skinWord,
        buffer.Load(int4(pixelCoord, 3, 0)), buffer.Load(int4(pixelCoord, 4, 0)),
        buffer.Load(int4(pixelCoord, 5, 0)), buffer.Load(int4(pixelCoord, 6, 0)), skinHeader, skin))
        return false;

    float2 u = VividMicrocylinderUnpackPair(buffer.Load(int4(pixelCoord, 10, 0))) * PI;
    float2 v = VividMicrocylinderUnpackPair(buffer.Load(int4(pixelCoord, 11, 0))) * PI;
    float2 optical = VividMicrocylinderUnpackPair(buffer.Load(int4(pixelCoord, 12, 0)));
    float2 bends = VividMicrocylinderUnpackPair(buffer.Load(int4(pixelCoord, 14, 0))) * HALF_PI;
    float2 area = VividMicrocylinderUnpackPair(buffer.Load(int4(pixelCoord, 15, 0)));
    cloth.tangentWS = VividSubstrateUnpackNormalOct16x2(buffer.Load(int4(pixelCoord, 9, 0)));
    uint dye = buffer.Load(int4(pixelCoord, 13, 0));
    cloth.albedo = saturate(SRGBToLinear(VividSubstrateUnpackRGBA8(dye).rgb));
    curve.maxWidth = radians((descriptor >> 28u) * 0.25f);
    curve.start = float((dye >> 24u) & 15u);
    curve.full = (dye >> 28u) * 2.0f;
    cloth.eta = 1.0f + 1.5f * optical.x;
    cloth.correlationWidth = HALF_PI * optical.y;
    cloth.coverage = area.x;
    cloth.shareU = area.y;
    cloth.yarnU.kd = VividSubstrateUnpackUNorm((descriptor >> 4u) & 0xFFFu, 0xFFFu);
    cloth.yarnV.kd = VividSubstrateUnpackUNorm((descriptor >> 16u) & 0xFFFu, 0xFFFu);
    cloth.yarnU.gammaS = u.x;
    cloth.yarnU.gammaV = u.y;
    cloth.yarnV.gammaS = v.x;
    cloth.yarnV.gammaV = v.y;
    cloth.yarnU.bend = bends.x;
    cloth.yarnV.bend = bends.y;
    return all(u > 0.0f) && all(v > 0.0f) && cloth.eta > 1.0f && cloth.correlationWidth > 0.0f;
}

bool VividTryLoadSubstrateMicrocylinder(Texture2DArray<uint> buffer, uint2 pixelCoord,
    VividSubstratePixelHeader header, out VividOpenPBROpaqueInputs skin, out VividMicrocylinderCloth cloth)
{
    VividMicrocylinderCurvature unused;
    return VividTryLoadSubstrateMicrocylinder(buffer, pixelCoord, header, skin, cloth, unused);
}

#endif
