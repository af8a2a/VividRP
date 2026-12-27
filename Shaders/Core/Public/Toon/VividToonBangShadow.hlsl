#ifndef VIVIDRP_TOON_BANG_SHADOW_INCLUDED
#define VIVIDRP_TOON_BANG_SHADOW_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonCommon.hlsl"

// Analytic head-space face ellipsoid proxy normal from front-projected Face SDF UV.
// Standard UV1 (_FaceSDFFlipX == 0) maps u=0 -> viewer-left (+headRightWS), u=1 -> viewer-right (-headRightWS).
// Flipped UV1  (_FaceSDFFlipX > 0.5) maps u=0 -> viewer-right (-headRightWS), u=1 -> viewer-left (+headRightWS).
// Returns unit normal in head space (x = headRightWS, y = headUpWS, z = headForwardWS).
float3 VividToonComputeFaceEllipsoidNormalHS(float2 sdfUV, float flipHorizontal)
{
    float uCentered = (flipHorizontal > 0.5f) ? (sdfUV.x - 0.5f) : (0.5f - sdfUV.x);
    float xe = clamp(uCentered / 0.44f, -1.0f, 1.0f);
    float ye = clamp((sdfUV.y - 0.5f) / 0.46f, -1.0f, 1.0f);
    float ze = sqrt(max(1.0f - 0.85f * (xe * xe + ye * ye), 0.08f));
    return SafeNormalize(float3(xe, ye, ze));
}

float3 VividToonComputeFaceEllipsoidNormalHS(float2 sdfUV)
{
    return VividToonComputeFaceEllipsoidNormalHS(sdfUV, 0.0f);
}

// Smooth rational soft-knee pitch remapping for omnidirectional anime Face SDF.
// Default (pitchStrength=1, maxUpSin=1, maxDownSin=1) is exact identity Lu == lightUpRaw (full [-90, +90] deg).
// When maxUpSin < 1 or maxDownSin < 1, smoothly compresses elevation toward +/-limit with unit slope
// (f'(0) = 1, f''(0) = 0 -> C2 across the equator even for asymmetric limits) and zero slider jump as limit -> 1.
float VividToonRemapFacePitch(
    float lightUpRaw,
    float pitchStrength,
    float maxUpSin,
    float maxDownSin)
{
    float x = clamp(lightUpRaw, -1.0f, 1.0f);
    float limit = (x >= 0.0f) ? clamp(maxUpSin, 0.05f, 1.0f) : clamp(maxDownSin, 0.05f, 1.0f);
    float mapped = x;
    if (limit < 0.9999f)
    {
        float l2 = limit * limit;
        mapped = (limit * x) * rsqrt(max(l2 + (1.0f - l2) * (x * x), 1e-6f));
    }
    return clamp(mapped * saturate(pitchStrength), -1.0f, 1.0f);
}

// Standard Cigolle octahedral decode from [0, 1]^2 to unit canonical head-space bent normal (headR, headU, headF).
// Neutral fallback (0.5, 0.5) decodes to (0, 0, +1) = +headForwardWS.
float3 VividToonOctDecodeNormal(float2 encoded01)
{
    float2 p = encoded01 * 2.0f - 1.0f;
    float3 n = float3(p.x, p.y, 1.0f - abs(p.x) - abs(p.y));
    if (n.z < 0.0f)
    {
        float2 sgn = float2(n.x >= 0.0f ? 1.0f : -1.0f, n.y >= 0.0f ? 1.0f : -1.0f);
        n.xy = (1.0f - abs(n.yx)) * sgn;
    }
    return SafeNormalize(n);
}

struct VividToonFaceSDFHorizonData
{
    float  lu;
    float  cos2Raw;
    float  sin2Raw;
    float  horizLenSq;
    float  fwdDot;
    float3 lightEffHS;
    float  d0;
    float  gfl2Lit;
    float  shadowMask;
    float  softness;
    bool   isDualHemisphere;
};

// Evaluates one hemisphere of GFL2's period-2.0 wrap-around Face SDF (front A=1 / back-underside A=0).
float VividToonEvalGFL2Period2SDF(float phase, float sdfA, float sdfB, float softness)
{
    float invSoft = rcp(max(softness, 0.004f));
    float aLo = frac((phase - 0.5f * softness + 4.0f) * 0.5f) * 2.0f;
    float aHi = frac((phase + 0.5f * softness + 4.0f) * 0.5f) * 2.0f;

    float tLoA = saturate((sdfB - aLo) * invSoft);
    float tLoB = 1.0f - saturate((2.0f - aLo - sdfA) * invSoft);
    float rLo = (aLo < 1.0f) ? tLoA : tLoB;

    float tHiA = 1.0f - saturate((aHi - sdfB) * invSoft);
    return (aHi < 1.0f) ? min(tHiA, rLo) : max(tLoB, rLo);
}

// Shared horizon Face SDF evaluation used by both Phase 1 (4a-Fix3b) and Phase 2 (3e-NonNeg):
// computes physical-pole-safe pitch/light terms, wave-uniform smooth midline mirror blend (delta = 0.08),
// localized Fix 3b front/back endpoint margins, and optional GFL2 360-degree dual-hemisphere alpha mode
// (alphaMode > 0.5: A=1 front face, A=0 under-chin & behind-ear wrap-around hemisphere).
VividToonFaceSDFHorizonData VividToonEvaluateFaceSDFHorizon(
    float2 sdfUV,
    float3 lightDirWS,
    float3 headForwardWS,
    float3 headRightWS,
    float3 headUpWS,
    float softness,
    float flipHorizontal,
    float pitchStrength,
    float maxUpSin,
    float maxDownSin,
    bool hasUnflippedSample,
    float4 preSampledUnflipped,
    float alphaMode,
    TEXTURE2D_PARAM(faceSdfMap, sampler_faceSdfMap))
{
    VividToonFaceSDFHorizonData o;
    float3 L = SafeNormalize(lightDirWS);
    float lightUpRaw = dot(L, headUpWS);
    float rightDot = dot(L, headRightWS);
    float forwardDot = dot(L, headForwardWS);

    o.lu = VividToonRemapFacePitch(lightUpRaw, pitchStrength, maxUpSin, maxDownSin);
    o.cos2Raw = saturate(1.0f - lightUpRaw * lightUpRaw);
    o.sin2Raw = 1.0f - o.cos2Raw;
    o.horizLenSq = rightDot * rightDot + forwardDot * forwardDot;
    o.fwdDot = (o.horizLenSq > 1e-6f) ? clamp(forwardDot * rsqrt(o.horizLenSq), -1.0f, 1.0f) : 0.0f;

    // Preserve physical pole continuity whenever pitch is soft-clamped (|lu| < |lightUpRaw|):
    // physical sin2Raw/cos2Raw crush azimuth singularities as O(r^2) while converting any
    // pitch deficit smoothly into symmetric front-fill (+F) near the poles.
    float cosRaw = sqrt(o.cos2Raw);
    float cosEff = sqrt(saturate(1.0f - o.lu * o.lu));
    float forwardLift = max(cosEff - cosRaw, 0.0f);
    o.lightEffHS = float3(rightDot, o.lu, forwardDot + forwardLift * o.sin2Raw);

    // VividRP convention: flipHorizontal <= 0.5 flips UV when rightDot > 0; flipHorizontal > 0.5 flips when rightDot < 0.
    float signedLr = (flipHorizontal > 0.5f) ? -rightDot : rightDot;
    o.softness = max(softness, 0.004f);
    o.isDualHemisphere = (alphaMode > 0.5f);
    o.gfl2Lit = 1.0f;

    if (o.isDualHemisphere)
    {
        float4 sampleUnflipped = hasUnflippedSample
            ? preSampledUnflipped
            : SAMPLE_TEXTURE2D(faceSdfMap, sampler_faceSdfMap, sdfUV);
        float4 sampleFlipped = SAMPLE_TEXTURE2D(faceSdfMap, sampler_faceSdfMap, float2(1.0f - sdfUV.x, sdfUV.y));

        // GFL2 convention: A=1 encodes the front-face hemisphere (phase = 0.5*fwd + 1.5),
        // while A=0 encodes the under-chin / behind-ear neck skirt (phase = 0.5*fwd + 0.5, 180 deg offset).
        float frontWeight = saturate(sampleUnflipped.a);
        float rawFrontPhase = 0.5f * o.fwdDot + 1.5f;
        float rawBackPhase = 0.5f * o.fwdDot + 0.5f;
        float frontPhase = (signedLr < 0.0f) ? (2.0f - rawFrontPhase) : rawFrontPhase;
        float backPhase = (signedLr < 0.0f) ? (2.0f - rawBackPhase) : rawBackPhase;

        float frontLit = (frontWeight > 1e-4f)
            ? VividToonEvalGFL2Period2SDF(frontPhase, sampleFlipped.r, sampleUnflipped.r, o.softness)
            : 0.0f;
        float backLit = (frontWeight < 0.9999f)
            ? VividToonEvalGFL2Period2SDF(backPhase, sampleUnflipped.r, sampleFlipped.r, o.softness)
            : 0.0f;

        o.gfl2Lit = lerp(backLit, frontLit, frontWeight);
        o.shadowMask = frontWeight;
        o.d0 = (o.gfl2Lit - 0.5f) * (2.0f * o.softness);
        return o;
    }

    // Legacy / VividRP-baked mode: smooth midline mirror blend with wave-uniform fast-path
    // (delta = 0.08 avoids 2nd tap for ~95% of light angles).
    const float kMirrorBlendHalfWidth = 0.08f;

    float s0Eff;
    if (abs(signedLr) < kMirrorBlendHalfWidth)
    {
        float4 sampleUnflipped = hasUnflippedSample
            ? preSampledUnflipped
            : SAMPLE_TEXTURE2D(faceSdfMap, sampler_faceSdfMap, sdfUV);
        float4 sampleFlipped = SAMPLE_TEXTURE2D(faceSdfMap, sampler_faceSdfMap, float2(1.0f - sdfUV.x, sdfUV.y));
        float mirrorT = smoothstep(-kMirrorBlendHalfWidth, kMirrorBlendHalfWidth, signedLr);
        s0Eff = lerp(sampleUnflipped.r, sampleFlipped.r, mirrorT);
        o.shadowMask = lerp(sampleUnflipped.a, sampleFlipped.a, mirrorT);
    }
    else if (signedLr > 0.0f)
    {
        float4 sampleFlipped = SAMPLE_TEXTURE2D(faceSdfMap, sampler_faceSdfMap, float2(1.0f - sdfUV.x, sdfUV.y));
        s0Eff = sampleFlipped.r;
        o.shadowMask = sampleFlipped.a;
    }
    else
    {
        float4 sampleUnflipped = hasUnflippedSample
            ? preSampledUnflipped
            : SAMPLE_TEXTURE2D(faceSdfMap, sampler_faceSdfMap, sdfUV);
        s0Eff = sampleUnflipped.r;
        o.shadowMask = sampleUnflipped.a;
    }

    // Fix 3b: localized endpoint margin eliminates front/back lighting leaks while keeping
    // mid-azimuth thresholds [~23 deg, ~157 deg] strictly unshifted.
    float tau01 = 1.0f - saturate(o.fwdDot * 0.5f + 0.5f);
    float u = 2.0f * tau01 - 1.0f;
    float tau0 = tau01 + o.softness * sign(u) * smoothstep(0.92f, 1.0f, abs(u));
    o.d0 = s0Eff - tau0;
    return o;
}

// Evaluates omnidirectional anime Face SDF shadow (Phase 1: 4a-Fix3b — Horizon SDF + Analytic UV-Ellipsoid Proxy)
// with zero extra textures, wave-uniform smooth midline mirror blend, localized front/back endpoint margins (Fix 3b),
// and C1-continuous zenith/nadir elevation response.
// _FaceSDFMap RGBA8 UNorm layout (GFL2-compatible):
//   R = Face Shadow SDF (0 dark -> 1 lit, authored for one horizontal side and mirrored automatically)
//   G = Left-facing Nose/Lip Specular SDF  (1 on left flank -> 0 moving left-to-right, 0 outside)
//   B = Right-facing Nose/Lip Specular SDF (1 on right flank -> 0 moving right-to-left, 0 outside)
//   A = Alpha Mode 0 (Legacy/Baked): Face Shadow Mask (1 = apply Face SDF shadow, 0 = unshadowed)
//       Alpha Mode 1 (GFL2 DualHemisphere360): 1 = front hemisphere, 0 = under-chin & behind-ear wrap-around hemisphere
float VividToonEvaluateFaceSDF(
    float2 sdfUV,
    float3 lightDirWS,
    float3 headForwardWS,
    float3 headRightWS,
    float3 headUpWS,
    float softness,
    float flipHorizontal,
    float pitchStrength,
    float maxUpSin,
    float maxDownSin,
    bool hasUnflippedSample,
    float4 preSampledUnflipped,
    out float outShadowMask,
    TEXTURE2D_PARAM(faceSdfMap, sampler_faceSdfMap),
    float alphaMode = 0.0f)
{
    VividToonFaceSDFHorizonData h = VividToonEvaluateFaceSDFHorizon(
        sdfUV,
        lightDirWS,
        headForwardWS,
        headRightWS,
        headUpWS,
        softness,
        flipHorizontal,
        pitchStrength,
        maxUpSin,
        maxDownSin,
        hasUnflippedSample,
        preSampledUnflipped,
        alphaMode,
        TEXTURE2D_ARGS(faceSdfMap, sampler_faceSdfMap));
    outShadowMask = h.shadowMask;

    float3 nEllip = VividToonComputeFaceEllipsoidNormalHS(sdfUV, flipHorizontal);
    if (h.isDualHemisphere)
    {
        float poleLit = smoothstep(-h.softness, h.softness, 0.55f * dot(nEllip, h.lightEffHS));
        // Blend smoothly toward ellipsoid pole only at elevated pitch, preserving exact GFL2 360-deg chin/ear wrap at horizon.
        float pitchT = saturate(pitchStrength) * saturate(h.sin2Raw * h.shadowMask);
        return lerp(h.gfl2Lit, poleLit, pitchT);
    }

    float d = h.cos2Raw * (h.d0 + 0.28f * h.lu * nEllip.y) + h.sin2Raw * (0.55f * dot(nEllip, h.lightEffHS));
    float faceLit = smoothstep(-h.softness, h.softness, d);
    return lerp(1.0f, faceLit, saturate(h.shadowMask));
}

float VividToonEvaluateFaceSDF(
    float2 sdfUV,
    float3 lightDirWS,
    float3 headForwardWS,
    float3 headRightWS,
    float3 headUpWS,
    float softness,
    float flipHorizontal,
    float pitchStrength,
    float maxUpSin,
    float maxDownSin,
    TEXTURE2D_PARAM(faceSdfMap, sampler_faceSdfMap))
{
    float unusedShadowMask;
    return VividToonEvaluateFaceSDF(
        sdfUV,
        lightDirWS,
        headForwardWS,
        headRightWS,
        headUpWS,
        softness,
        flipHorizontal,
        pitchStrength,
        maxUpSin,
        maxDownSin,
        false,
        0.0f.xxxx,
        unusedShadowMask,
        TEXTURE2D_ARGS(faceSdfMap, sampler_faceSdfMap),
        0.0f);
}

// Evaluates Phase 2 (3e-NonNeg) omnidirectional anime Face SDF shadow using intact _FaceSDFMap + optional
// Linear Uncompressed RGBA8 _FaceSDFOmniMap (reusing sampler_FaceSDFMap, 0 extra samplers):
//   R = Top-hemisphere vertical-sweep SDF S_top_sw    (pole threshold = 0.78)
//   G = Bottom-hemisphere vertical-sweep SDF S_bot_sw (pole threshold = 0.78)
//   B/A = OctEncode(N_bentHS) in canonical head space (+headR, +headU, +headF)
// Guarantees exact 0.0 cross-hemisphere isolation, exact horizon parity at lu == 0,
// and C1 azimuth-invariant pole continuity under both unconstrained and beauty-clamped pitch settings.
float VividToonEvaluateFaceSDFOmni(
    float2 sdfUV,
    float3 lightDirWS,
    float3 headForwardWS,
    float3 headRightWS,
    float3 headUpWS,
    float softness,
    float flipHorizontal,
    float pitchStrength,
    float maxUpSin,
    float maxDownSin,
    bool hasUnflippedSample,
    float4 preSampledUnflipped,
    float4 omniSample,
    out float3 outBentNormalHS,
    out float outShadowMask,
    TEXTURE2D_PARAM(faceSdfMap, sampler_faceSdfMap),
    float alphaMode = 0.0f)
{
    VividToonFaceSDFHorizonData h = VividToonEvaluateFaceSDFHorizon(
        sdfUV,
        lightDirWS,
        headForwardWS,
        headRightWS,
        headUpWS,
        softness,
        flipHorizontal,
        pitchStrength,
        maxUpSin,
        maxDownSin,
        hasUnflippedSample,
        preSampledUnflipped,
        alphaMode,
        TEXTURE2D_ARGS(faceSdfMap, sampler_faceSdfMap));
    outShadowMask = h.shadowMask;

    float st = omniSample.r;
    float sb = omniSample.g;
    float3 nBentHS = VividToonOctDecodeNormal(omniSample.ba);
    outBentNormalHS = nBentHS;

    float dtPole = (st - 0.78f * max(h.lu, 0.0f)) * 2.0f;
    float dbPole = (sb - 0.78f * max(-h.lu, 0.0f)) * 2.0f;
    float dVert = ((h.lu >= 0.0f) ? (st - 0.78f * h.lu) : (sb + 0.78f * h.lu)) * 1.6f;
    float wFront = (h.horizLenSq > 1e-5f) ? smoothstep(0.55f, 0.98f, h.fwdDot) : 1.0f;
    float wMid = 4.0f * h.cos2Raw * h.sin2Raw;
    float dMid = lerp(0.55f * dot(nBentHS, h.lightEffHS), dVert, wFront);

    if (h.isDualHemisphere)
    {
        // In GFL2 360-deg Dual-Hemisphere mode, gfl2Lit already handles the full 360-deg chin/ear
        // transition without forcing A=0 to 1.0. Blend Omni vertical pitch response smoothly in lit
        // space scaled by pitchStrength & elevation^2 so overhead/nadir lighting remains C1-continuous
        // while keeping mid-elevation jawline transitions clean without hard black ring cuts.
        float poleLit = smoothstep(-h.softness, h.softness, (h.lu >= 0.0f) ? dtPole : dbPole);
        float midLit = smoothstep(-h.softness, h.softness, dMid);
        float baseLit = h.cos2Raw * h.gfl2Lit + h.sin2Raw * poleLit;
        float omniLit = lerp(baseLit, midLit, 0.40f * wMid);
        float pitchBlend = saturate(pitchStrength) * saturate(h.sin2Raw * 1.8f);
        return lerp(h.gfl2Lit, omniLit, pitchBlend);
    }

    float dBase = h.cos2Raw * h.d0 + h.sin2Raw * ((h.lu >= 0.0f) ? dtPole : dbPole);
    float d = lerp(dBase, dMid, 0.40f * wMid);
    float faceLit = smoothstep(-h.softness, h.softness, d);
    return lerp(1.0f, faceLit, saturate(h.shadowMask));
}

float VividToonEvaluateFaceSDFOmni(
    float2 sdfUV,
    float3 lightDirWS,
    float3 headForwardWS,
    float3 headRightWS,
    float3 headUpWS,
    float softness,
    float flipHorizontal,
    float pitchStrength,
    float maxUpSin,
    float maxDownSin,
    TEXTURE2D_PARAM(faceSdfMap, sampler_faceSdfMap),
    TEXTURE2D(faceSdfOmniMap))
{
    float4 omniSample = SAMPLE_TEXTURE2D(faceSdfOmniMap, sampler_faceSdfMap, sdfUV);
    float3 unusedBentNormalHS;
    float unusedShadowMask;
    return VividToonEvaluateFaceSDFOmni(
        sdfUV,
        lightDirWS,
        headForwardWS,
        headRightWS,
        headUpWS,
        softness,
        flipHorizontal,
        pitchStrength,
        maxUpSin,
        maxDownSin,
        false,
        0.0f.xxxx,
        omniSample,
        unusedBentNormalHS,
        unusedShadowMask,
        TEXTURE2D_ARGS(faceSdfMap, sampler_faceSdfMap));
}

// Evaluates Girls' Frontline 2 (GFL2)-style dual-channel directional SDF specular highlight
// for the nose bridge/tip and lower lip packed into _FaceSDFMap.gb (zero extra texture fetches).
// Intersecting G (left flank SDF) and B (right flank SDF) at complementary sliding thresholds
// driven by head-space azimuth of lerp(L, V, viewBlend) (0.5 = half-vector H) produces a crisp
// anime teardrop highlight on the nose and specular dot on the lower lip that glide and taper
// smoothly across camera and light rotations.
float VividToonEvaluateFaceSDFSpecular(
    float3 lightDirWS,
    float3 viewDirWS,
    float3 headForwardWS,
    float3 headRightWS,
    float3 headUpWS,
    float viewBlend,
    float shiftScale,
    float specWidth,
    float softness,
    float flipHorizontal,
    float pitchFadeStart,
    float2 faceSpecGB)
{
    // 0.0 = pure key light L, 0.5 = Blinn-Phong half-vector H, 1.0 = pure view vector V.
    float3 driveDir = SafeNormalize(lerp(lightDirWS, viewDirWS, saturate(viewBlend)));
    float dUp = dot(driveDir, headUpWS);
    float3 dHoriz = driveDir - headUpWS * dUp;
    float horizLenSq = dot(dHoriz, dHoriz);

    float hFwd = 1.0f;
    float hRight = 0.0f;
    if (horizLenSq > 1e-5f)
    {
        float3 dHorizN = dHoriz * rsqrt(horizLenSq);
        hFwd = dot(dHorizN, headForwardWS);
        hRight = dot(dHorizN, headRightWS);
    }

    // G encodes left-side SDF, B encodes right-side SDF (sampled from unflipped sdfUV).
    float specLeft = faceSpecGB.x;
    float specRight = faceSpecGB.y;

    // Standard front-projected UV1 maps u=0 -> viewer-left (+headRightWS), u=1 -> viewer-right (-headRightWS).
    // Positive hRight (light/view on viewer-left) slides the highlight left (center < 0.5 -> higher G threshold).
    float signedSlide = (flipHorizontal > 0.5f) ? hRight : -hRight;
    float center = 0.5f + signedSlide * shiftScale;

    float halfWidth = clamp(specWidth, 0.02f, 0.48f) * 0.5f;
    float s = max(softness, 0.004f);
    // Positive floor strictly above softness guarantees zero leakage outside the nose/lip mask (G==0, B==0).
    float minFloor = max(0.06f, s + 0.02f);

    float thrLeft = max((1.0f - center) - halfWidth, minFloor);
    float thrRight = max(center - halfWidth, minFloor);

    // Exact CSG intersection of the two directional SDFs: min(G - thrLeft, B - thrRight).
    float signedDist = min(specLeft - thrLeft, specRight - thrRight);
    float specMask = smoothstep(-s, s, signedDist);

    // Gracefully taper and hide the highlight when driving direction moves behind the head or near zenith/nadir.
    float frontFade = smoothstep(-0.15f, 0.30f, hFwd);
    float pitchStart = clamp(pitchFadeStart, 0.25f, 0.96f);
    float pitchFade = 1.0f - smoothstep(pitchStart, 0.985f, abs(dUp));
    return specMask * frontFade * pitchFade;
}

float VividToonEvaluateFaceSDFSpecular(
    float2 sdfUV,
    float3 lightDirWS,
    float3 viewDirWS,
    float3 headForwardWS,
    float3 headRightWS,
    float3 headUpWS,
    float viewBlend,
    float shiftScale,
    float specWidth,
    float softness,
    float flipHorizontal,
    float pitchFadeStart,
    TEXTURE2D_PARAM(faceSdfMap, sampler_faceSdfMap))
{
    float4 sdfSample = SAMPLE_TEXTURE2D(faceSdfMap, sampler_faceSdfMap, sdfUV);
    return VividToonEvaluateFaceSDFSpecular(
        lightDirWS,
        viewDirWS,
        headForwardWS,
        headRightWS,
        headUpWS,
        viewBlend,
        shiftScale,
        specWidth,
        softness,
        flipHorizontal,
        pitchFadeStart,
        sdfSample.gb);
}

// Evaluates Girls' Frontline 2 (GFL2)-style delicate anime nose-tip vertical shadow slit and
// complementary nose-flank soft shadow linked to the G/B dual-SDF nose highlight:
//   returns float2(noseSlitMask, noseFlankShadowMask)
//   - noseSlitMask: resolution-independent analytic tapered vertical slit in sdfUV space
//     with fwidth anti-aliasing, subtle perspective/light micro-shift & tilt, and smooth
//     view-azimuth fade-out toward side profile so it never doubles the 3D nose outline.
//   - noseFlankShadowMask: delicate translucent nose-side shadow wedge on the flank opposite
//     the lit side (reusing _FaceSDFMap.gb with zero extra texture fetches), cleanly gated
//     to the nose region above the lower lip and pitch-faded near zenith/nadir.
float2 VividToonEvaluateFaceNoseShadow(
    float2 sdfUV,
    float3 lightDirWS,
    float3 viewDirWS,
    float3 headForwardWS,
    float3 headRightWS,
    float3 headUpWS,
    float4 noseLineCenterAndSize, // xy = UV center, z = halfWidth, w = halfHeight
    float viewShiftScale,
    float viewFadeAngleSin,
    float edgeSoftness,
    float flipHorizontal,
    float faceSpecMask,
    float2 faceSpecGB)
{
    // 1. Project view and light into head horizontal plane
    float vUp = dot(viewDirWS, headUpWS);
    float3 vHoriz = viewDirWS - headUpWS * vUp;
    float vHorizLenSq = dot(vHoriz, vHoriz);
    float vFwd = 1.0f;
    float vRight = 0.0f;
    if (vHorizLenSq > 1e-5f)
    {
        float3 vHorizN = vHoriz * rsqrt(vHorizLenSq);
        vFwd = dot(vHorizN, headForwardWS);
        vRight = dot(vHorizN, headRightWS);
    }

    float lUp = dot(lightDirWS, headUpWS);
    float3 lHoriz = lightDirWS - headUpWS * lUp;
    float lHorizLenSq = dot(lHoriz, lHoriz);
    float lFwd = 1.0f;
    float lRight = 0.0f;
    if (lHorizLenSq > 1e-5f)
    {
        float3 lHorizN = lHoriz * rsqrt(lHorizLenSq);
        lFwd = dot(lHorizN, headForwardWS);
        lRight = dot(lHorizN, headRightWS);
    }

    // Standard front-projected UV1: u=0 is viewer-left (+headRightWS), u=1 is viewer-right (-headRightWS).
    float signedView = (flipHorizontal > 0.5f) ? vRight : -vRight;
    float signedLight = (flipHorizontal > 0.5f) ? lRight : -lRight;

    // Subtle counter-shift separates the nose-tip underside slit naturally from the sliding bridge highlight.
    float shiftU = (-signedView * 0.70f - signedLight * 0.30f) * viewShiftScale;
    float2 centerUV = noseLineCenterAndSize.xy + float2(shiftU, 0.0f);
    float halfW = max(noseLineCenterAndSize.z, 1e-4f);
    float halfH = max(noseLineCenterAndSize.w, 1e-4f);

    float nx = (sdfUV.x - centerUV.x) / halfW;
    float ny = (sdfUV.y - centerUV.y) / halfH;

    // Gentle perspective lean so the slit points gracefully up toward the angled nose bridge in 3/4 view.
    float nxTilted = nx - signedView * 0.32f * ny;

    // Tapered anime brush-tip vertical spindle: fullest near middle-upper core, needle-tapered at top & bottom.
    float yCap = saturate(1.0f - ny * ny);
    float widthProfile = pow(yCap, 0.72f) * (1.0f + 0.14f * ny);
    float slitSdf = abs(nxTilted) - widthProfile;

    // Screen-space derivative AA keeps the delicate 1-2px vertical slit razor-crisp at both macro & far Game View.
    float aa = max(max(edgeSoftness, 0.02f), fwidth(slitSdf) * 0.90f);
    float yMask = smoothstep(1.06f, 0.86f, abs(ny));
    float rawSlit = smoothstep(aa, -aa, slitSdf) * yMask;

    // Smoothly fade out toward 3/4 side profile (> ~38..55 deg) and extreme pitch so 3D nose outline takes over cleanly.
    float fadeMid = clamp(viewFadeAngleSin, 0.30f, 0.95f);
    float viewAzimuthFade = 1.0f - smoothstep(max(fadeMid - 0.15f, 0.10f), min(fadeMid + 0.15f, 0.99f), abs(vRight));
    float viewFrontFade = smoothstep(-0.05f, 0.25f, vFwd);
    float viewPitchFade = 1.0f - smoothstep(0.62f, 0.92f, abs(vUp));
    float noseSlitMask = rawSlit * viewAzimuthFade * viewFrontFade * viewPitchFade;

    // 2. Complementary delicate translucent nose-flank shadow wedge on the side opposite the key light.
    //    Reuses _FaceSDFMap.gb (zero extra samplers) and gates strictly to the nose region above the lower lip.
    float specLeft = faceSpecGB.x;
    float specRight = faceSpecGB.y;
    // When key light comes from viewer-left (signedLight < 0), right flank (B) receives soft nose shadow; mirror for right light.
    float lightSideT = smoothstep(-0.22f, 0.22f, signedLight);
    float shadowFlank = lerp(specRight, specLeft, lightSideT);
    // Gate strictly to the nose bridge/tip above the slit base so the lower lip is never shadowed.
    float noseOnlyGate = smoothstep(noseLineCenterAndSize.y - halfH * 0.4f, noseLineCenterAndSize.y + halfH * 1.5f, sdfUV.y);
    float sideLightFactor = smoothstep(0.12f, 0.56f, abs(signedLight)) * smoothstep(-0.15f, 0.30f, lFwd);
    float lightPitchFade = 1.0f - smoothstep(0.65f, 0.92f, abs(lUp));
    float flankWedge = smoothstep(0.22f, 0.80f, shadowFlank) * (1.0f - saturate(faceSpecMask * 1.25f));
    float noseFlankShadowMask = flankWedge * noseOnlyGate * sideLightFactor * viewFrontFade * lightPitchFade;

    return float2(noseSlitMask, noseFlankShadowMask);
}

float2 VividToonEvaluateFaceNoseShadow(
    float2 sdfUV,
    float3 lightDirWS,
    float3 viewDirWS,
    float3 headForwardWS,
    float3 headRightWS,
    float3 headUpWS,
    float4 noseLineCenterAndSize, // xy = UV center, z = halfWidth, w = halfHeight
    float viewShiftScale,
    float viewFadeAngleSin,
    float edgeSoftness,
    float flipHorizontal,
    float faceSpecMask,
    TEXTURE2D_PARAM(faceSdfMap, sampler_faceSdfMap))
{
    float4 sdfSample = SAMPLE_TEXTURE2D(faceSdfMap, sampler_faceSdfMap, sdfUV);
    return VividToonEvaluateFaceNoseShadow(
        sdfUV,
        lightDirWS,
        viewDirWS,
        headForwardWS,
        headRightWS,
        headUpWS,
        noseLineCenterAndSize,
        viewShiftScale,
        viewFadeAngleSin,
        edgeSoftness,
        flipHorizontal,
        faceSpecMask,
        sdfSample.gb);
}

// Evaluates pixel-sharp screen-space bang shadow cast onto face / sclera by offsetting screen UV
// along the clamped view-space main light vector and sampling _ToonBangDepthTexture.
// Returns 1.0 = unshadowed, 0.0 = fully shadowed by bangs.
float VividToonEvaluateScreenSpaceBangShadow(
    float2 screenUV,
    float faceLinearZ,
    float3 lightDirWS,
    float3 headUpWS,
    float offsetScale,
    float depthBiasMeters,
    float maxThicknessMeters,
    float filterRadiusPx,
    float maxElevationSin)
{
    float globalStrength = saturate(_ToonGlobalParams1.x) * saturate(VividToonGetBangShadowScale());
    if (_ToonHasBangDepth == 0u || globalStrength <= 1e-4f || offsetScale <= 1e-5f)
        return 1.0f;

    // Clamp light elevation in head space so extreme overhead sun doesn't stretch shadows across the chin,
    // and smoothly fade out under-chin uplighting so bangs never project shadows upward onto the forehead.
    float lightUp = dot(lightDirWS, headUpWS);
    float uplightFade = smoothstep(-0.30f, -0.05f, lightUp);
    if (uplightFade <= 1e-4f)
        return 1.0f;

    float maxSin = clamp(maxElevationSin, 0.15f, 0.95f);
    float clampedUp = clamp(lightUp, -maxSin * 0.5f, maxSin);
    float3 clampedLightWS = SafeNormalize(lightDirWS + headUpWS * (clampedUp - lightUp));

    // Fade out gracefully when light comes almost straight from behind the camera or straight behind the head.
    float3 lightDirVS = TransformWorldToViewDir(clampedLightWS, true);
    float2 screenOffsetDir = VividToonViewDirXYToScreenOffsetDir(lightDirVS.xy);

    // Projection and distance scaling keep world-space shadow drop consistent across camera zoom / FOV.
    float projScaleY = clamp(abs(UNITY_MATRIX_P[1][1]) * 0.57735f, 0.35f, 3.0f);
    float invDist = clamp(1.0f / max(faceLinearZ, 0.25f), 0.05f, 4.0f);
    float2 invScreen = VividToonGetInvScreenSize();

    // Base UV shift in screen space toward the light source (where the casting bangs sit).
    float2 baseOffsetUV = screenOffsetDir * (offsetScale * 18.0f * projScaleY * invDist) * invScreen;

    // 4-tap rotated grid for anti-aliased crisp anime shadow edge.
    static const float2 kOffsets[4] =
    {
        float2( 0.38f,  0.92f),
        float2(-0.92f,  0.38f),
        float2(-0.38f, -0.92f),
        float2( 0.92f, -0.38f),
    };

    float2 filterStepUV = max(filterRadiusPx, 0.0f) * invScreen;
    float bias = max(depthBiasMeters, 0.001f);
    float maxThick = max(maxThicknessMeters, bias * 4.0f);

    float shadowAccum = 0.0f;
    [unroll]
    for (int i = 0; i < 4; i++)
    {
        float2 sampleUV = screenUV + baseOffsetUV + kOffsets[i] * filterStepUV;
        if (sampleUV.x < 0.0f || sampleUV.x > 1.0f || sampleUV.y < 0.0f || sampleUV.y > 1.0f)
            continue;

        float rawBangDepth = _ToonBangDepthTexture.SampleLevel(sampler_PointClamp, sampleUV, 0).r;
        if (rawBangDepth == UNITY_RAW_FAR_CLIP_VALUE)
            continue;

        float bangLinearZ = VividToonRawDepthToLinearEyeDepth(rawBangDepth);
        float depthDiff = faceLinearZ - bangLinearZ;

        // Bangs must sit strictly in front of the face (> bias) and within the same character's head thickness (< maxThick).
        float inFront = smoothstep(bias * 0.5f, bias * 1.5f, depthDiff);
        float withinHead = 1.0f - smoothstep(maxThick * 0.72f, maxThick, depthDiff);
        shadowAccum += inFront * withinHead;
    }

    float occluded = saturate(shadowAccum * 0.25f) * globalStrength * uplightFade;
    return 1.0f - occluded;
}

#endif // VIVIDRP_TOON_BANG_SHADOW_INCLUDED
