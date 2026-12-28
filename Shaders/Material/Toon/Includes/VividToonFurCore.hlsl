#ifndef VIVIDRP_TOON_FUR_CORE_INCLUDED
#define VIVIDRP_TOON_FUR_CORE_INCLUDED

// Shared shell-extrusion, dual-frequency clumped anime fur strand lattice, grazing silhouette
// fullness, and spatio-temporal IGN dither helpers for VividRP/Material/Toon/ToonFur.
// Designed for zero-GC GPU instancing via VividFurShellRenderer + CommandBuffer.DrawMeshInstanced (outside-in h: 1 -> 0).
//
// Expects the including shader's HLSLINCLUDE to declare:
//   - UnityPerMaterial CBUFFER with all ToonFur geometry & coverage uniforms
//   - TEXTURE2D(_FurMaskMap) / TEXTURE2D(_BaseMap) / TEXTURE2D(_RampAtlas)

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Texture.hlsl"

float _ShellStep;
float4x4 _VividFurPrevObjectToWorld;
float _VividFurUsePrevObjectToWorld;
float _VividFurObjectMoved;
UNITY_INSTANCING_BUFFER_START(VividFurInstancedProps)
    UNITY_DEFINE_INSTANCED_PROP(float, _ShellHeight)
UNITY_INSTANCING_BUFFER_END(VividFurInstancedProps)

struct VividToonFurStrandSample
{
    float alpha;
    float2 strandOffsetTS;  // Micro-cylinder offset within fine strand [-1, 1]
    float2 clumpOffsetTS;   // Macro fur-lock dome offset within anime tuft [-1, 1]
    float strandVariation;  // Deterministic per-strand [0, 1] brightness seed
    float clumpVariation;   // Deterministic per-clump [0, 1] tuft color/length seed
    float tipFactor;        // Normalized progress along this strand [0, 1]
};

float3 VividToonFurHash23(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * float3(0.1031f, 0.1030f, 0.0973f));
    p3 += dot(p3, p3.yzx + 33.33f);
    return frac((p3.xxy + p3.yzz) * p3.zyx);
}

// Wrap cell integer X with exact period so cylindrical UV1 (u in [0, 1] / unwrapped seam)
// has 100.0% seamless continuity across 360 degrees with zero seam artifacts.
float2 VividToonFurWrapCell(float2 cell, float periodX)
{
    if (periodX > 0.5f)
        cell.x = cell.x - periodX * floor(cell.x / periodX);
    return cell;
}

// Jorge Jimenez Interleaved Gradient Noise with optional TAA jitter-locked temporal offset.
float VividToonFurIGN(float2 pixelCoord, float2 jitterXY, bool temporalEnabled)
{
    float2 temporalShift = temporalEnabled ? (jitterXY * float2(173.0f, 251.0f)) : 0.0f.xx;
    float2 coord = floor(pixelCoord) + temporalShift;
    return frac(52.9829189f * frac(dot(coord, float2(0.06711056f, 0.00583715f))));
}

// Resolves smooth extrusion normal in object space (supports optional UV7 tangent-space smooth normals).
float3 VividToonFurResolveSmoothNormalOS(float3 normalOS, float4 tangentOS, float3 uv7SmoothTS)
{
    if (_UseUv7SmoothNormal > 0.5f && dot(uv7SmoothTS, uv7SmoothTS) > 0.01f)
    {
        float3 nOS = SafeNormalize(normalOS);
        float3 tOS = SafeNormalize(tangentOS.xyz - nOS * dot(tangentOS.xyz, nOS));
        float3 bOS = SafeNormalize(cross(nOS, tOS) * (tangentOS.w < 0.0f ? -1.0f : 1.0f));
        float3 smoothTS = SafeNormalize(uv7SmoothTS);
        return SafeNormalize(tOS * smoothTS.x + bOS * smoothTS.y + nOS * smoothTS.z);
    }
    return SafeNormalize(normalOS);
}

// Resolves world-space comb flow vector (root -> tip along tail spine from UV2, or global fallback).
float3 VividToonFurResolveCombDirWS(float3 combOS, float3 normalWS)
{
    float3 dirWS = _CombDirWS.xyz;
    if (_UseUv2CombFlow > 0.5f && dot(combOS, combOS) > 0.01f)
        dirWS = TransformObjectToWorldDir(combOS);

    // Project cleanly onto tangent plane perpendicular to extrusion normal
    float3 projected = dirWS - normalWS * dot(dirWS, normalWS);
    float lenSq = dot(projected, projected);
    if (lenSq > 1e-6f)
        return projected * rsqrt(lenSq);
    return SafeNormalize(dirWS);
}

// Combed curved shell extrusion + quadratic gravity droop + optional sinusoidal wind sway.
// Identical invocation with _TimeParameters.x and _LastTimeParameters.x guarantees ghost-free MotionVectors.
float3 VividToonFurEvaluateVertexOffset(
    float3 positionWS,
    float3 normalWS,
    float3 combDirWS,
    float vertexLengthMask,
    float shellHeight,
    float timeSeconds)
{
    float h = saturate(shellHeight);
    float effLen = max(_FurLength, 0.0f) * lerp(1.0f, saturate(vertexLengthMask), saturate(_VertexLengthMaskWeight));
    if (h <= 1e-5f || effLen <= 1e-5f)
        return 0.0f.xxx;

    float h2 = h * h;
    float3 nWS = SafeNormalize(normalWS);

    // Volumetric radial push + progressive quadratic sweep along root->tip comb flow
    float3 offset = nWS * (h * effLen);
    offset += combDirWS * (h2 * effLen * _CombBendStrength);

    // Subtle gravity droop
    offset += _GravityWS.xyz * (h2 * effLen * _GravityStrength);

    // Optional animated breeze sway along outer fluffy tips
    if (_WindStrength > 1e-5f)
    {
        float3 wDir = dot(_WindDirWS.xyz, _WindDirWS.xyz) > 1e-6f
            ? normalize(_WindDirWS.xyz)
            : float3(1.0f, 0.0f, 0.0f);
        float phase = dot(positionWS, wDir * 2.4f + float3(0.7f, 1.3f, 0.9f))
            + timeSeconds * max(_WindFrequency, 0.1f);
        float gust = sin(phase) + 0.45f * sin(phase * 2.13f + 1.37f);
        offset += wDir * (gust * _WindStrength * effLen * h2);
    }

    return offset;
}

// Resolves tangent-space basis (T, B) orthogonal to geomN for heightfield slope & micro-normal relief.
void VividToonFurBuildTangentFrame(float3 geomN, float4 tangentWS, out float3 outT, out float3 outB)
{
    float3 t = tangentWS.xyz - geomN * dot(tangentWS.xyz, geomN);
    float tLenSq = dot(t, t);
    if (tLenSq > 1e-6f)
    {
        outT = t * rsqrt(tLenSq);
        outB = SafeNormalize(cross(geomN, outT) * (tangentWS.w < 0.0f ? -1.0f : 1.0f));
    }
    else
    {
        float3 upRef = abs(geomN.y) < 0.92f ? float3(0.0f, 1.0f, 0.0f) : float3(1.0f, 0.0f, 0.0f);
        outT = SafeNormalize(cross(upRef, geomN));
        outB = SafeNormalize(cross(geomN, outT));
    }
}

// Dual-frequency stylized anime fur strand field:
//   - Macro Voronoi clumps gather neighboring wisps into rounded, sculpted anime fur tufts
//   - Fine tapered strand lattice carves crisp, feathery tips inside each tuft
//   - Exact integer cylindrical period on U guarantees zero seam on wrapped tail UV1
VividToonFurStrandSample VividToonFurEvaluateStrands(
    float2 furUv,
    float shellHeight,
    float densityMask,
    float grazingBoost)
{
    VividToonFurStrandSample result;
    result.alpha = 1.0f;
    result.strandOffsetTS = 0.0f.xx;
    result.clumpOffsetTS = 0.0f.xx;
    result.strandVariation = 0.5f;
    result.clumpVariation = 0.5f;
    result.tipFactor = saturate(shellHeight);

    float h = saturate(shellHeight);
    float2 tiling = max(_StrandTiling.xy, 0.25f.xx);
    float density = max(_FurDensity, 8.0f);

    // Snap horizontal frequency to an integer when cylindrical wrap is active so u=0 and u=1 match seamlessly.
    float freqX = _CylindricalWrapU > 0.5f ? max(round(tiling.x * density), 4.0f) : (tiling.x * density);
    float freqY = max(tiling.y * density, 4.0f);

    // Macro clump frequency is an exact integer divisor of freqX so macro clumps ALSO wrap seamlessly!
    float clumpDiv = max(round(max(_ClumpScale, 2.0f)), 2.0f);
    float clumpFreqX = _CylindricalWrapU > 0.5f ? max(round(freqX / clumpDiv), 2.0f) : (freqX / clumpDiv);
    float clumpFreqY = max(freqY / clumpDiv, 2.0f);
    if (_CylindricalWrapU > 0.5f)
        freqX = clumpFreqX * clumpDiv;

    float2 clumpGrid = float2(furUv.x * clumpFreqX, furUv.y * clumpFreqY);
    float2 clumpCell = floor(clumpGrid);
    float2 clumpLocal = frac(clumpGrid);

    // 3x3 nearest-neighbor Voronoi clump search eliminates harsh square cell borders between macro tufts!
    float bestClumpDistSq = 10.0f;
    float2 bestClumpDelta = 0.0f.xx;
    float3 bestClumpRand = 0.5f.xxx;
    float clumpPeriodX = _CylindricalWrapU > 0.5f ? clumpFreqX : 0.0f;

    [unroll]
    for (int oy = -1; oy <= 1; ++oy)
    {
        [unroll]
        for (int ox = -1; ox <= 1; ++ox)
        {
            float2 nbCell = clumpCell + float2((float)ox, (float)oy);
            float2 wrappedNb = VividToonFurWrapCell(nbCell, clumpPeriodX);
            float3 nbRand = VividToonFurHash23(wrappedNb + 19.37f);
            float2 nbCenter = float2((float)ox, (float)oy) + (0.18f + 0.64f * nbRand.xy);
            float2 d = clumpLocal - nbCenter;
            float dSq = dot(d, d);
            if (dSq < bestClumpDistSq)
            {
                bestClumpDistSq = dSq;
                bestClumpDelta = d;
                bestClumpRand = nbRand;
            }
        }
    }

    float clumpDist = sqrt(bestClumpDistSq);
    result.clumpOffsetTS = clamp(bestClumpDelta * 1.45f, -1.0f.xx, 1.0f.xx);
    result.clumpVariation = bestClumpRand.z;

    // Pull fine strands progressively toward their macro tuft peak as height h rises -> sculpted anime hair locks!
    float2 strandGrid = float2(furUv.x * freqX, furUv.y * freqY);
    if (_ClumpStrength > 1e-4f && h > 1e-4f)
    {
        float pull = saturate(_ClumpStrength) * (0.58f * pow(h, 0.85f));
        strandGrid -= bestClumpDelta * (clumpDiv * pull);
    }

    float2 fineCell = VividToonFurWrapCell(floor(strandGrid), _CylindricalWrapU > 0.5f ? freqX : 0.0f);
    float2 fineLocal = frac(strandGrid);
    float3 fineRand = VividToonFurHash23(fineCell + 7.13f);
    float2 strandCenter = 0.24f + 0.52f * fineRand.xy;
    float2 fineDelta = fineLocal - strandCenter;
    float fineDist = length(fineDelta);

    result.strandVariation = lerp(fineRand.z, bestClumpRand.z, 0.45f);
    result.strandOffsetTS = clamp(fineDelta * 2.0f, -1.0f.xx, 1.0f.xx);

    // Base skin shell (h == 0) is ALWAYS 100% solid opaque so no gaps ever expose the mesh interior.
    if (h <= 1e-4f)
    {
        result.alpha = 1.0f;
        result.tipFactor = 0.0f;
        return result;
    }

    // Macro tuft envelope shapes rounded conical tufts (tallest near clump center, shorter in crevices)
    float clumpProfile = saturate(1.0f - clumpDist * (0.62f * saturate(_ClumpStrength)));
    float combinedVar = lerp(fineRand.z, bestClumpRand.z, 0.55f);
    float maxLen = lerp(1.0f - saturate(_LengthVariance), 1.0f, combinedVar)
        * lerp(1.0f, 0.55f + 0.55f * clumpProfile, saturate(_ClumpStrength))
        * saturate(densityMask);

    // Subtle grazing boost keeps curved silhouette edges lush and feathery instead of thin/gappy
    maxLen = saturate(maxLen + grazingBoost * 0.14f);

    if (maxLen <= 1e-3f || h >= maxLen)
    {
        result.alpha = 0.0f;
        result.tipFactor = 1.0f;
        return result;
    }

    float tipFrac = saturate(h / maxLen);
    result.tipFactor = tipFrac;

    float baseRadius = clamp(_StrandThickness + grazingBoost * 0.10f, 0.10f, 0.72f);
    float radiusAtH = baseRadius * pow(saturate(1.0f - tipFrac), clamp(_StrandTaper, 0.25f, 3.0f));
    float edgeSoft = max(radiusAtH * 0.42f, 0.025f);
    float strandAlpha = saturate((radiusAtH - fineDist) / edgeSoft);

    // Soften macro tuft crevices slightly near tips so distinct fluffy locks read clearly at mid-distance
    float tuftTipGate = smoothstep(0.95f, 0.42f, clumpDist * lerp(0.45f, 1.05f, tipFrac * saturate(_ClumpStrength)));
    result.alpha = strandAlpha * lerp(1.0f, tuftTipGate, 0.45f * saturate(_ClumpStrength));
    return result;
}

// Texture-driven curly plush / shearling heightfield + fine downy micro-fuzz tip carving.
// Compatible with Hybrid Slab Raymarch (uses explicit texture gradients for loop-safe sampling).
VividToonFurStrandSample VividToonFurEvaluateHeightfieldPlush(
    float2 furUv,
    float2 dUvDx,
    float2 dUvDy,
    float shellHeight,
    float densityMask,
    float grazingBoost,
    bool computeGradientNormal)
{
    VividToonFurStrandSample result;
    result.alpha = 1.0f;
    result.strandOffsetTS = 0.0f.xx;
    result.clumpOffsetTS = 0.0f.xx;
    result.strandVariation = 0.5f;
    result.clumpVariation = 0.5f;
    result.tipFactor = saturate(shellHeight);

    float h = saturate(shellHeight);
    float2 tiling = max(_FurHeightTiling.xy, 0.01f.xx);
    float2 huv = furUv * tiling + _FurHeightTiling.zw;
    float2 dHuvDx = dUvDx * tiling;
    float2 dHuvDy = dUvDy * tiling;

    float rawH = SAMPLE_TEXTURE2D_GRAD(_FurHeightMap, sampler_FurHeightMap, huv, dHuvDx, dHuvDy).r;
    float curlH = pow(saturate(rawH), clamp(_PlushHeightPower, 0.35f, 2.5f));
    result.clumpVariation = curlH;

    // Fine downy micro-fuzz cell field adds delicate feathery wool wisps along curl crests & silhouettes.
    float fuzzDetail = saturate(_PlushFuzzDetail);
    float fuzzVal = 0.5f;
    float2 fineDelta = 0.0f.xx;
    if (fuzzDetail > 1e-4f)
    {
        float fuzzFreq = max(_PlushFuzzFreq, 8.0f);
        float2 fuzzGrid = huv * (fuzzFreq / 6.0f);
        float2 fuzzCell = floor(fuzzGrid);
        float2 fuzzLocal = frac(fuzzGrid);
        float3 fuzzRand = VividToonFurHash23(fuzzCell + 13.71f);
        float2 fuzzCenter = 0.22f + 0.56f * fuzzRand.xy;
        fineDelta = fuzzLocal - fuzzCenter;
        float fuzzDist = length(fineDelta);
        float fuzzRadius = lerp(0.56f, 0.24f, h);
        float wisp = saturate(1.0f - fuzzDist / max(fuzzRadius, 0.08f));
        fuzzVal = lerp(fuzzRand.z, wisp, 0.65f);
        result.strandVariation = fuzzRand.z;
        result.strandOffsetTS = clamp(fineDelta * 2.0f, -1.0f.xx, 1.0f.xx);
    }

    if (computeGradientNormal && _PlushSlopeNormal > 1e-4f)
    {
        // Fast 3-tap finite-difference curl slope for crisp 3D shearling relief even under front lighting.
        float eps = 0.008f;
        float hR = pow(saturate(SAMPLE_TEXTURE2D_GRAD(_FurHeightMap, sampler_FurHeightMap, huv + float2(eps, 0.0f), dHuvDx, dHuvDy).r), clamp(_PlushHeightPower, 0.35f, 2.5f));
        float hU = pow(saturate(SAMPLE_TEXTURE2D_GRAD(_FurHeightMap, sampler_FurHeightMap, huv + float2(0.0f, eps), dHuvDx, dHuvDy).r), clamp(_PlushHeightPower, 0.35f, 2.5f));
        float2 slope = float2(curlH - hR, curlH - hU) * (4.5f * _PlushSlopeNormal);
        result.clumpOffsetTS = clamp(slope, -1.0f.xx, 1.0f.xx);
    }

    if (h <= 1e-4f)
    {
        result.alpha = 1.0f;
        result.tipFactor = 0.0f;
        return result;
    }

    // Blend macro curly shearling envelope with fine outer downy wisps + grazing silhouette fullness.
    float wispMod = (fuzzVal - 0.45f) * (fuzzDetail * lerp(0.18f, 0.52f, h));
    float maxLen = saturate((curlH + wispMod) * saturate(densityMask) + grazingBoost * 0.14f);

    if (maxLen <= 1e-3f)
    {
        result.alpha = 0.0f;
        result.tipFactor = 1.0f;
        return result;
    }

    result.tipFactor = saturate(h / max(maxLen, 1e-3f));
    float softness = clamp(_PlushSoftness, 0.01f, 0.35f);
    result.alpha = smoothstep(h - softness, h + softness, maxLen);
    return result;
}

VividToonFurStrandSample VividToonFurEvaluatePattern(
    float2 furUv,
    float2 dUvDx,
    float2 dUvDy,
    float shellHeight,
    float densityMask,
    float grazingBoost,
    bool computeGradientNormal)
{
    if (_FurPatternMode > 0.5f)
    {
        return VividToonFurEvaluateHeightfieldPlush(
            furUv, dUvDx, dUvDy, shellHeight, densityMask, grazingBoost, computeGradientNormal);
    }
    return VividToonFurEvaluateStrands(furUv, shellHeight, densityMask, grazingBoost);
}

struct VividToonFurHybridHit
{
    bool hit;
    float hitShellHeight;
    VividToonFurStrandSample strand;
};

// Scale-invariant screen-space 2x2 Jacobian mapping a world-space tangent offset into fur UV delta.
float2 VividToonFurProjectWorldDeltaToUV(
    float3 deltaTangentWS,
    float3 dPosDx,
    float3 dPosDy,
    float2 dUvDx,
    float2 dUvDy)
{
    float lenSqMax = max(dot(dPosDx, dPosDx), dot(dPosDy, dPosDy));
    if (lenSqMax <= 1e-12f)
        return 0.0f.xx;

    float invScale = rsqrt(lenSqMax);
    float3 pX = dPosDx * invScale;
    float3 pY = dPosDy * invScale;
    float3 deltaScaled = deltaTangentWS * invScale;

    float a = dot(pX, pX);
    float b = dot(pX, pY);
    float c = dot(pY, pY);
    float det = a * c - b * b;
    if (det <= 1e-6f)
        return 0.0f.xx;

    float ux = dot(deltaScaled, pX);
    float uy = dot(deltaScaled, pY);
    float invDet = rcp(det);
    float sx = (c * ux - b * uy) * invDet;
    float sy = (a * uy - b * ux) * invDet;
    return sx * dUvDx + sy * dUvDy;
}

// Hybrid Slab Raymarch: marches along the view ray through each volumetric shell slab
// [hTop - shellStep, hTop], unwinding combed tail flow + gravity bend to fuse discrete shells
// into continuous silky anime fur strands even under extreme macro close-up.
VividToonFurHybridHit VividToonFurEvaluateHybridSlab(
    float2 furUv,
    float3 positionWS,
    float3 geomNormalWS,
    float3 combDirWS,
    float effFurLength,
    float shellHeightTop,
    float shellStep,
    float densityMask,
    float grazingBoost,
    float ign)
{
    VividToonFurHybridHit hitResult;
    hitResult.hit = false;
    hitResult.hitShellHeight = saturate(shellHeightTop);
    hitResult.strand.alpha = 0.0f;
    hitResult.strand.strandOffsetTS = 0.0f.xx;
    hitResult.strand.clumpOffsetTS = 0.0f.xx;
    hitResult.strand.strandVariation = 0.5f;
    hitResult.strand.clumpVariation = 0.5f;
    hitResult.strand.tipFactor = 1.0f;

    float hTop = saturate(shellHeightTop);
    float3 dPosDx = ddx(positionWS);
    float3 dPosDy = ddy(positionWS);
    float2 dUvDx = ddx(furUv);
    float2 dUvDy = ddy(furUv);

    if (hTop <= 1e-4f || effFurLength <= 1e-5f)
    {
        hitResult.hit = true;
        hitResult.hitShellHeight = 0.0f;
        hitResult.strand = VividToonFurEvaluatePattern(furUv, dUvDx, dUvDy, 0.0f, densityMask, grazingBoost, true);
        return hitResult;
    }

    // Slight 1.15x slab overlap bridges non-uniform shell height power spacing cleanly.
    float slabDeltaH = min(hTop, max(shellStep * 1.15f, 1e-4f));
    float slabThicknessWS = slabDeltaH * effFurLength;

    float3 nWS = SafeNormalize(geomNormalWS);
    float3 rayDirWS = SafeNormalize(positionWS - _WorldSpaceCameraPos);
    float cosTheta = max(abs(dot(nWS, rayDirWS)), rcp(max(_HybridMaxParallax, 1.0f)));
    float slabRayDist = slabThicknessWS / cosTheta;

    float3 rayDeltaWS = rayDirWS * slabRayDist;
    float3 tangentRayDeltaWS = rayDeltaWS - nWS * dot(rayDeltaWS, nWS);

    // Unwind quadratic combed sweep + gravity droop across the slab thickness.
    float3 bendVecWS = combDirWS * _CombBendStrength + _GravityWS.xyz * _GravityStrength;
    float3 bendDeltaWS = bendVecWS * (2.0f * hTop * slabDeltaH * effFurLength);
    float3 tangentBendDeltaWS = bendDeltaWS - nWS * dot(bendDeltaWS, nWS);

    float2 uvDeltaPerSlab = VividToonFurProjectWorldDeltaToUV(
        tangentRayDeltaWS + tangentBendDeltaWS,
        dPosDx, dPosDy, dUvDx, dUvDy);

    // Clamp extreme grazing UV jumps right at silhouette creases
    float maxUvJump = 0.25f;
    float uvJumpSq = dot(uvDeltaPerSlab, uvDeltaPerSlab);
    if (uvJumpSq > maxUvJump * maxUvJump)
        uvDeltaPerSlab *= maxUvJump * rsqrt(uvJumpSq);

    int steps = clamp((int)round(_HybridSteps), 1, 6);
    float invSteps = rcp((float)steps);
    float ignAlpha = frac(ign + 0.6180339887f);
    float ditherCutoff = lerp(0.05f, 0.95f, ignAlpha);
    float baseCut = saturate(_AlphaCutoff - grazingBoost * 0.10f);
    float threshold = lerp(baseCut, ditherCutoff, saturate(_DitherStrength));

    [loop]
    for (int k = 0; k < steps; ++k)
    {
        float s = ((float)k + ign) * invSteps;
        float hSample = max(hTop - slabDeltaH * s, 0.0f);
        float2 uvSample = furUv + uvDeltaPerSlab * s;

        VividToonFurStrandSample sampleVal = VividToonFurEvaluatePattern(
            uvSample, dUvDx, dUvDy, hSample, densityMask, grazingBoost, false);
        if (sampleVal.alpha >= threshold)
        {
            hitResult.hit = true;
            hitResult.hitShellHeight = hSample;
            if (_FurPatternMode > 0.5f && _PlushSlopeNormal > 1e-4f)
            {
                hitResult.strand = VividToonFurEvaluateHeightfieldPlush(
                    uvSample, dUvDx, dUvDy, hSample, densityMask, grazingBoost, true);
            }
            else
            {
                hitResult.strand = sampleVal;
            }
            return hitResult;
        }
    }

    return hitResult;
}

void VividToonFurEvaluateCoverage(
    float2 uv0,
    float2 uv1,
    float3 positionWS,
    float3 normalWS,
    float3 combDirWS,
    float vertexLengthMask,
    float4 positionCS,
    float shellHeight,
    bool useTemporalDither,
    bool allowHybridRaymarch,
    out float outAlpha,
    out float outCutoff,
    out float outEffectiveHeight,
    out VividToonFurStrandSample outStrand)
{
    float h = saturate(shellHeight);
    outEffectiveHeight = h;
    float2 furUv = _FurUseUV1 > 0.5f ? uv1 : uv0;

    float vLenMask = lerp(1.0f, saturate(vertexLengthMask), saturate(_VertexLengthMaskWeight));
    float furRegionGate = smoothstep(0.01f, 0.12f, vLenMask);

    // On bare smooth skin regions (e.g., pink inner cat ear where vertexLengthMask == 0),
    // clip all outer shells (h > 0) cleanly so zero shells Z-fight on top of solid h = 0 skin.
    if (h > 1e-4f && vLenMask <= 0.015f)
    {
        outStrand.alpha = 0.0f;
        outStrand.strandOffsetTS = 0.0f.xx;
        outStrand.clumpOffsetTS = 0.0f.xx;
        outStrand.strandVariation = 0.5f;
        outStrand.clumpVariation = 0.5f;
        outStrand.tipFactor = 1.0f;
        outAlpha = 0.0f;
        outCutoff = 1.0f;
        outEffectiveHeight = 0.0f;
        return;
    }

    float2 maskUv = uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
    float densityMask = SAMPLE_TEXTURE2D(_FurMaskMap, sampler_FurMaskMap, maskUv).r * furRegionGate;

    float3 V = SafeNormalize(GetWorldSpaceCameraViewDir(positionWS));
    float NdotV = saturate(abs(dot(SafeNormalize(normalWS), V)));
    float grazing = pow(saturate(1.0f - NdotV), 2.2f) * saturate(_SilhouetteBoost);

    if (h <= 1e-4f)
    {
        outStrand = VividToonFurEvaluatePattern(furUv, ddx(furUv), ddy(furUv), 0.0f, densityMask, grazing, true);
        outAlpha = 1.0f;
        outCutoff = 0.0f;
        outEffectiveHeight = 0.0f;
        return;
    }

    float ign = VividToonFurIGN(positionCS.xy, _JitterParams.xy, useTemporalDither);

    if (allowHybridRaymarch && _HybridRaymarch > 0.5f)
    {
        float effLen = max(_FurLength, 0.0f) * lerp(1.0f, saturate(vertexLengthMask), saturate(_VertexLengthMaskWeight));
        VividToonFurHybridHit hit = VividToonFurEvaluateHybridSlab(
            furUv, positionWS, normalWS, combDirWS, effLen, h, _ShellStep, densityMask, grazing, ign);
        outStrand = hit.strand;
        outEffectiveHeight = hit.hit ? hit.hitShellHeight : h;
        outAlpha = hit.hit ? 1.0f : 0.0f;
        outCutoff = 0.5f;
        return;
    }

    outStrand = VividToonFurEvaluatePattern(furUv, ddx(furUv), ddy(furUv), h, densityMask, grazing, true);
    outAlpha = outStrand.alpha;
    float ditherCutoff = lerp(0.05f, 0.95f, ign);
    float baseCut = saturate(_AlphaCutoff - grazing * 0.10f);
    outCutoff = lerp(baseCut, ditherCutoff, saturate(_DitherStrength));
}

#endif // VIVIDRP_TOON_FUR_CORE_INCLUDED
