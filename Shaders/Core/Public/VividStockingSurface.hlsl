#ifndef VIVIDRP_STOCKING_SURFACE_INCLUDED
#define VIVIDRP_STOCKING_SURFACE_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividFabricSurface.hlsl"

// Procedural stocking pattern modes (when no external _PatternMap is used, or combined with it):
//   0 = Plain Sheer (pure knitted nylon/silk hosiery)
//   1 = Classic Back Seam (opaque vertical seam along u = 0.5)
//   2 = Fine Diamond Mesh / Fishnet (crisp diamond lattice over sheer nylon)
//   3 = Floral Lace Band & Diamond Motif (ornamental lace pattern over sheer base)
#define VIVID_STOCKING_PATTERN_NONE 0u
#define VIVID_STOCKING_PATTERN_BACK_SEAM 1u
#define VIVID_STOCKING_PATTERN_DIAMOND_MESH 2u
#define VIVID_STOCKING_PATTERN_LACE_MOTIF 3u

struct VividStockingSurfaceParams
{
    // Underlying Skin Layer (with Burley Normalized Diffusion inline MFP SSS)
    float3 skinColor;
    float skinRoughness;
    float skinIor;
    float skinSubsurfaceWeight;
    float3 skinSubsurfaceTint;
    float skinSubsurfaceRadiusMm;
    float3 skinSubsurfaceRadiusScale;
    float skinSubsurfaceTransmission;

    // Sheer Stocking Fiber Layer (Beer-Lambert Denier Grazing Thickening)
    float denier;                    // [5, 120]: 15D ultra-sheer, 40D classic black, 80D opaque tights
    float densityScale;              // Local density multiplier (e.g. from mask or material tweak)
    float rimThicknessPower;         // [0.5, 2.5]: shapes NdotV grazing darkening falloff
    float stretchFactor;             // [0, 1]: stretched fabric opens pores & reveals more skin
    float3 stockingColor;            // Fiber dye / diffuse color (e.g. charcoal black, espresso, burgundy, nude)
    float3 stockingSheenColor;       // Specular & grazing nylon/silk sheen tint
    float stockingSmoothness;        // [0, 1]: glossy silk hose (~0.74) vs matte velvet tights (~0.25)
    float stockingSpecularBoost;     // [0, 1]: scales nylon/silk dielectric F0 / IOR
    float anisotropy;                // [-1, 1]: circumferential / longitudinal knit highlight streak
    float anisotropyRotation;        // radians
    float fuzzWeight;                // [0, 1]: grazing nylon micro-filament rim sheen
    float fuzzRoughness;             // [0.1, 1.0]

    // Opaque Lace / Seam / Embroidery Overlay
    float opaquePatternMask;         // [0, 1]: 1 = dense opaque lace/seam, 0 = sheer denier base
    float3 patternColor;             // Color of opaque lace/embroidery (defaults to stockingColor)
    float patternNormalVariance;     // [0, 1]: filtered-out micro-cord slope variance for Specular AA

    // Geometry & Lighting Frame
    float ambientOcclusion;
    float3 normalWS;
    float3 tangentWS;
    float tangentHandedness;
    float3 viewDirWS;
    float3 emission;
};

VividStockingSurfaceParams VividCreateDefaultStockingSurfaceParams()
{
    VividStockingSurfaceParams p;
    p.skinColor = float3(0.76f, 0.56f, 0.45f);
    p.skinRoughness = 0.46f;
    p.skinIor = 1.40f;
    p.skinSubsurfaceWeight = 0.90f;
    p.skinSubsurfaceTint = float3(0.92f, 0.56f, 0.44f);
    p.skinSubsurfaceRadiusMm = 4.6f;
    p.skinSubsurfaceRadiusScale = float3(1.0f, 0.35f, 0.19f);
    p.skinSubsurfaceTransmission = 0.30f;

    p.denier = 40.0f;
    p.densityScale = 1.0f;
    p.rimThicknessPower = 1.0f;
    p.stretchFactor = 0.0f;
    p.stockingColor = float3(0.025f, 0.025f, 0.030f);
    p.stockingSheenColor = float3(0.45f, 0.46f, 0.52f);
    p.stockingSmoothness = 0.62f;
    p.stockingSpecularBoost = 0.65f;
    p.anisotropy = 0.68f;
    p.anisotropyRotation = 0.0f;
    p.fuzzWeight = 0.42f;
    p.fuzzRoughness = 0.45f;

    p.opaquePatternMask = 0.0f;
    p.patternColor = float3(0.02f, 0.02f, 0.025f);
    p.patternNormalVariance = 0.0f;

    p.ambientOcclusion = 1.0f;
    p.normalWS = float3(0.0f, 1.0f, 0.0f);
    p.tangentWS = float3(1.0f, 0.0f, 0.0f);
    p.tangentHandedness = 1.0f;
    p.viewDirWS = float3(0.0f, 0.0f, 1.0f);
    p.emission = 0.0f.xxx;
    return p;
}

// Evaluates Beer-Lambert view-dependent skin transmission T(NdotV) through a sheer knitted fiber layer.
// At straight-on viewing (NdotV -> 1), light passes through the thin open knit pores revealing skin.
// At grazing angles (NdotV -> 0), effective optical path grows as 1 / pow(NdotV, rimPower), thickening
// the nylon layer toward full opacity.
float VividEvaluateStockingSkinTransmission(
    float NdotV,
    float denier,
    float densityScale,
    float rimThicknessPower,
    float stretchFactor)
{
    float clampedDenier = clamp(denier, 2.0f, 150.0f);
    float stretchAtten = 1.0f - 0.55f * saturate(stretchFactor);
    // Double-pass Beer-Lambert optical depth (incoming diffuse light + view-angle exit path):
    //   pathFactor = 1.05 (avg incoming) + 1 / pow(NdotV, rimPower) (view exit)
    //   15D -> T(1.0) ~ 0.48 (sheer warm skin center), T(0.35) ~ 0.24, T(0.15) ~ 0.06 (crisp dark rim)
    //   40D -> T(1.0) ~ 0.17 (smoky charcoal center), T(0.45) ~ 0.06, T(0.25) ~ 0.008 (deep black rim)
    //   80D -> T(1.0) ~ 0.03 (rich opaque velvet tights)
    float sigma = clampedDenier * 0.022f * max(densityScale, 0.0f) * stretchAtten;
    float rimPow = clamp(rimThicknessPower, 0.45f, 2.5f);
    float cosTerm = max(pow(max(saturate(NdotV), 1e-4f), rimPow), 0.085f);
    float opticalPath = 1.05f + rcp(cosTerm);
    return exp(-sigma * opticalPath);
}

// Derivative-antialiased procedural micro-knit nylon structure (fine tricot loops).
// Perturbs tangent normal subtly and opens sub-millimeter pore modulation at close range without moire.
void VividApplyProceduralStockingKnit(
    const VividSlabEvalContext ctx,
    float knitScale,
    float knitStrength,
    float stretchFactor,
    inout float3 normalTS,
    inout float densityScale,
    inout float ambientOcclusion)
{
    float strength = saturate(knitStrength);
    if (strength <= 1e-4f)
        return;

    float2 uvScale = float2(1.0f, 1.35f) * max(knitScale, 16.0f);
    float2 grid = ctx.uv0 * uvScale;
    float filterWidth = max(length(ctx.uv0Ddx * uvScale), length(ctx.uv0Ddy * uvScale));
    float aaAtten = 1.0f - smoothstep(0.28f, 1.15f, filterWidth);
    float effStrength = strength * aaAtten;
    if (effStrength <= 1e-4f)
        return;

    // Interlocking knitted wale/course loop pattern (chevron V-loops characteristic of jersey/tricot hosiery)
    float2 cellUv = frac(grid);
    float rowShift = 0.5f * frac(floor(grid.y) * 0.5f) * 2.0f;
    float loopU = frac(grid.x + rowShift * 0.5f);
    float loopV = cellUv.y;

    float vRib = sin(loopU * TWO_PI);
    float hCourse = sin((loopV + 0.18f * abs(loopU - 0.5f)) * TWO_PI);
    float fiberCrest = saturate(0.5f + 0.35f * vRib + 0.25f * hCourse);

    float slopeX = cos(loopU * TWO_PI) * 0.55f;
    float slopeY = cos((loopV + 0.18f * abs(loopU - 0.5f)) * TWO_PI) * 0.45f;
    float3 knitNormalTS = SafeNormalize(float3(-slopeX * effStrength, -slopeY * effStrength, 1.0f));
    normalTS = VividBlendNormalRNM(normalTS, knitNormalTS);

    // Stretched knit opens slightly wider pores between loops
    float poreContrast = lerp(0.18f, 0.34f, saturate(stretchFactor));
    densityScale *= lerp(1.0f, lerp(1.0f - poreContrast, 1.0f + poreContrast, fiberCrest), effStrength);
    ambientOcclusion *= lerp(1.0f, lerp(0.88f, 1.0f, fiberCrest), effStrength);
}

// Zero-mean periodic first antiderivative of a 1D unit-period pulse of duty cycle w on [0, w):
//   I1_tilde(x) = (1 - w) * x  for 0 <= x < w,  w * (1 - x)  for w <= x < 1.
// Strictly periodic and bounded in [0, w*(1-w)], preventing FP32 cancellation at large UV tiling.
float VividPeriodicPulseIntegral1(float t, float w)
{
    float x = frac(t);
    return (x < w) ? ((1.0f - w) * x) : (w * (1.0f - x));
}

// Zero-mean periodic second antiderivative of the same 1D unit-period pulse:
//   I2_hat(x) = 0.5*(1 - w)*x*(x - w)   for 0 <= x < w
//             = -0.5*w*(x - w)*(x - 1)  for w <= x < 1
// Continuous and C1-smooth everywhere with I2_hat(0) = I2_hat(w) = I2_hat(1) = 0.
float VividPeriodicPulseIntegral2(float t, float w)
{
    float x = frac(t);
    return (x < w)
        ? (0.5f * (1.0f - w) * x * (x - w))
        : (-0.5f * w * (x - w) * (x - 1.0f));
}

// Exact analytical Tent-filtered 1D periodic pulse centered at frac(coord) == 0.5 with duty cycle w.
// Frequency response is sinc^2(pi * f) >= 0 (strictly non-negative: zero phase reversal, O(1/f^2) decay),
// and smoothly clamps to exact area average w beyond f >= 1.0 to eliminate residual far-field ripple.
float VividFilterPeriodicPulseTent(float coord, float w, float filterWidth)
{
    float duty = saturate(w);
    float f = max(filterWidth, 1e-3f);
    // Shift phase so the pulse [0, duty) is centered at frac(coord) == 0.5
    float t = coord - 0.5f + 0.5f * duty;
    float iPlus = VividPeriodicPulseIntegral2(t + f, duty);
    float iMid = VividPeriodicPulseIntegral2(t, duty);
    float iMinus = VividPeriodicPulseIntegral2(t - f, duty);
    float tentAvg = saturate(duty + (iPlus - 2.0f * iMid + iMinus) * rcp(f * f));
    // At f == 1.0, tentAvg is already exact duty; fade smoothly above f = 0.92 to kill <4% secondary lobe
    float farFade = smoothstep(0.92f, 1.55f, f);
    return lerp(tentAvg, duty, farFade);
}

// Exact analytical band-limited slope of a rounded cord centered at frac(coord) == 0.5.
// Uses the continuous second difference of I1_tilde with effective kernel half-width
// sqrt(f^2 + (0.5*w)^2), so it is C0-continuous across all cell boundaries, scale-invariant
// at close range (peaks ~ +-1), and strictly band-limited to zero before Nyquist aliasing.
float VividFilterPeriodicCordSlope(float coord, float w, float filterWidth, out float outAtten)
{
    float duty = max(saturate(w), 1e-3f);
    float f = max(filterWidth, 1e-3f);
    float halfW = 0.5f * duty;
    float fNorm = sqrt(f * f + halfW * halfW);
    float t = coord - 0.5f + halfW;
    float i1Plus = VividPeriodicPulseIntegral1(t + fNorm, duty);
    float i1Mid = VividPeriodicPulseIntegral1(t, duty);
    float i1Minus = VividPeriodicPulseIntegral1(t - fNorm, duty);
    // Peak magnitude at f -> 0 is 2.0 / duty; scale by -0.5 * duty to normalize near-field peak to +-1.0
    float rawSlope = -halfW * (i1Plus - 2.0f * i1Mid + i1Minus) * rcp(fNorm * fNorm);
    float sigma = 0.55f * f;
    float gaussAtten = exp(-2.0f * (PI * sigma) * (PI * sigma));
    float cutoff = 1.0f - smoothstep(0.55f, 0.95f, f);
    outAtten = saturate(gaussAtten * cutoff);
    return rawSlope * outAtten;
}

// Analytically antialiased procedural lace / back-seam / diamond mesh pattern generator.
// Returns opaque pattern mask in [0, 1], perturbs normalTS along raised threads with anisotropic
// band-limiting, and outputs filtered-out normal slope variance for Specular AA roughness compensation.
float VividEvaluateProceduralStockingPattern(
    const VividSlabEvalContext ctx,
    uint patternMode,
    float patternScale,
    float patternWeight,
    inout float3 normalTS,
    out float outNormalVariance)
{
    outNormalVariance = 0.0f;
    if (patternMode == VIVID_STOCKING_PATTERN_NONE || patternWeight <= 1e-4f)
        return 0.0f;

    float mask = 0.0f;
    float2 gradTS = 0.0f.xx;

    if (patternMode == VIVID_STOCKING_PATTERN_BACK_SEAM)
    {
        // Classic couture vertical back seam at u = 0.5 (isolated non-periodic strip)
        float distFromSeam = abs(ctx.uv0.x - 0.5f);
        float fw = max(length(float2(ctx.uv0Ddx.x, ctx.uv0Ddy.x)), 1e-4f);
        float halfWidth = 0.0085f;
        mask = 1.0f - smoothstep(halfWidth - fw, halfWidth + fw, distFromSeam);
        float atten = 1.0f - smoothstep(halfWidth * 0.5f, halfWidth * 2.0f, fw);
        float bevel = clamp((ctx.uv0.x - 0.5f) / max(halfWidth, 1e-4f), -1.0f, 1.0f) * mask * atten;
        gradTS = float2(bevel * 0.35f, 0.0f);
        outNormalVariance = mask * (1.0f - atten * atten) * (0.5f * 0.35f * 0.35f);
    }
    else if (patternMode == VIVID_STOCKING_PATTERN_DIAMOND_MESH)
    {
        // Anisotropic closed-form Tent-filtered diamond fishnet lattice along diagonal axes u = px+py, v = px-py
        float2 uvScale = float2(1.0f, 1.6f) * max(patternScale, 4.0f);
        float2 p = ctx.uv0 * uvScale;
        float2 dpDx = ctx.uv0Ddx * uvScale;
        float2 dpDy = ctx.uv0Ddy * uvScale;

        float u = p.x + p.y;
        float v = p.x - p.y;
        // Rotationally invariant L2 screen-space pixel footprint along each diagonal lattice axis
        float fu = max(length(float2(dpDx.x + dpDx.y, dpDy.x + dpDy.y)) * 1.05f, 1e-3f);
        float fv = max(length(float2(dpDx.x - dpDx.y, dpDy.x - dpDy.y)) * 1.05f, 1e-3f);

        const float lineDuty = 0.14f;
        float maskU = VividFilterPeriodicPulseTent(u, lineDuty, fu);
        float maskV = VividFilterPeriodicPulseTent(v, lineDuty, fv);
        // Probabilistic union of orthogonal filtered bands:
        //   near: crisp diamond lattice (0 outside, 1 on cords & knots)
        //   far:  exact linear area coverage 1 - (1 - 0.14)^2 = 0.2604 matching mipmapped texture reference
        mask = saturate(maskU + maskV - maskU * maskV);

        // Anisotropically band-limited rounded cord normals along perpendicular diagonal directions
        float attenU = 0.0f;
        float attenV = 0.0f;
        float slopeU = VividFilterPeriodicCordSlope(u, lineDuty, fu, attenU);
        float slopeV = VividFilterPeriodicCordSlope(v, lineDuty, fv, attenV);

        const float bevelAmp = 0.26f;
        const float2 nDirU = float2(0.70710678f, 0.70710678f);
        const float2 nDirV = float2(0.70710678f, -0.70710678f);
        gradTS = (nDirU * slopeU + nDirV * slopeV) * bevelAmp;

        // Convert filtered-out cord normal variance into Specular AA roughness compensation
        float lostVarU = maskU * (1.0f - attenU * attenU);
        float lostVarV = maskV * (1.0f - attenV * attenV);
        outNormalVariance = saturate((lostVarU + lostVarV) * (0.5f * bevelAmp * bevelAmp));
    }
    else if (patternMode == VIVID_STOCKING_PATTERN_LACE_MOTIF)
    {
        // Ornamental diamond lattice (Tent-filtered) + floral rosette medallion (band-limited to mean coverage)
        float2 uvScale = float2(1.0f, 1.5f) * max(patternScale, 4.0f);
        float2 p = ctx.uv0 * uvScale;
        float2 dpDx = ctx.uv0Ddx * uvScale;
        float2 dpDy = ctx.uv0Ddy * uvScale;

        float u = p.x + p.y;
        float v = p.x - p.y;
        float fu = max(length(float2(dpDx.x + dpDx.y, dpDy.x + dpDy.y)) * 1.05f, 1e-3f);
        float fv = max(length(float2(dpDx.x - dpDx.y, dpDy.x - dpDy.y)) * 1.05f, 1e-3f);

        const float trellisDuty = 0.085f;
        float trellisU = VividFilterPeriodicPulseTent(u, trellisDuty, fu);
        float trellisV = VividFilterPeriodicPulseTent(v, trellisDuty, fv);
        float trellis = saturate(trellisU + trellisV - trellisU * trellisV);

        // Rosette floral medallion centered in each diamond cell, faded to its analytical cell area (~0.135) past Nyquist
        float fw = max(max(length(dpDx), length(dpDy)), 1e-3f);
        float aa = max(fw * 1.15f, 0.025f);
        float2 cellCenter = frac(p) - 0.5f;
        float r = length(cellCenter);
        float angle = atan2(cellCenter.y, cellCenter.x);
        float petalRadius = 0.21f + 0.065f * cos(angle * 6.0f);
        float outerPetal = 1.0f - smoothstep(petalRadius - aa, petalRadius + aa, r);
        float innerCutout = 1.0f - smoothstep(0.075f - aa, 0.075f + aa, r);
        float floralRing = saturate(outerPetal - innerCutout * 0.65f);
        float centerDot = 1.0f - smoothstep(0.042f - aa, 0.042f + aa, r);
        float rawMedallion = saturate(max(floralRing, centerDot));
        float medallionFade = smoothstep(0.35f, 0.95f, fw);
        float medallion = lerp(rawMedallion, 0.135f, medallionFade);

        mask = saturate(trellis + medallion - trellis * medallion);

        float normalAtten = 1.0f - smoothstep(0.22f, 0.65f, fw);
        float2 radialDir = r > 1e-4f ? (cellCenter / r) : 0.0f.xx;
        gradTS = radialDir * (floralRing * 0.11f * normalAtten);
        outNormalVariance = medallion * (1.0f - normalAtten * normalAtten) * (0.5f * 0.11f * 0.11f);
    }

    float weight = saturate(patternWeight);
    mask *= weight;
    outNormalVariance *= weight * weight;
    if (dot(gradTS, gradTS) > 1e-6f)
    {
        float3 patternNormalTS = SafeNormalize(float3(gradTS * weight, 1.0f));
        normalTS = VividBlendNormalRNM(normalTS, patternNormalTS);
    }
    return mask;
}

// Converts Stocking + Underlying Skin parameters into OpenPBR V2 single-closure Substrate inputs
// combining:
//   - Beer-Lambert Denier view-angle thickening (sheer skin center -> opaque fiber rim)
//   - Underlying Skin Burley Inline MFP Subsurface Scattering attenuated by sheer transmission
//   - Anisotropic nylon/silk specular highlight & Disney LTC grazing micro-filament Fuzz sheen
VividOpenPBRV2Inputs VividStockingParamsToOpenPBRV2Inputs(VividStockingSurfaceParams p)
{
    VividOpenPBRV2Inputs v2 = VividCreateDefaultOpenPBRV2Inputs();

    float3 unitNormal = VividSanitizeSurfaceSummaryNormal(p.normalWS);
    float3 tangent = p.tangentWS - unitNormal * dot(p.tangentWS, unitNormal);
    float tangentLenSq = dot(tangent, tangent);
    float3 unitTangent = tangentLenSq > 1e-8f ? tangent * rsqrt(tangentLenSq) : float3(1.0f, 0.0f, 0.0f);
    float handedness = p.tangentHandedness < 0.0f ? -1.0f : 1.0f;

    float3 viewDir = SafeNormalize(p.viewDirWS);
    float NdotV = saturate(dot(unitNormal, viewDir));

    // 1. Beer-Lambert view-dependent transmission through the sheer nylon/silk mesh
    float sheerTransmission = VividEvaluateStockingSkinTransmission(
        NdotV,
        p.denier,
        p.densityScale,
        p.rimThicknessPower,
        p.stretchFactor);
    float patternMask = saturate(p.opaquePatternMask);
    float skinVisibility = sheerTransmission * (1.0f - patternMask);
    float fiberCoverage = saturate(1.0f - skinVisibility);

    // 2. Optical dye filtering: light traversing the stocking twice picks up subtle fiber absorption
    //    and slight desaturation so black/charcoal nylon reads smoky rather than overly warm brown.
    float3 skinColor = saturate(p.skinColor);
    float3 stockingColor = saturate(p.stockingColor);
    float3 patternColor = saturate(p.patternColor);
    float3 fiberAlbedo = lerp(stockingColor, patternColor, patternMask);
    float skinLuma = dot(skinColor, float3(0.2126f, 0.7152f, 0.0722f));
    float3 desaturatedSkin = lerp(skinColor, skinLuma.xxx, (1.0f - sheerTransmission) * 0.28f);
    float3 dyeFilter = lerp(1.0f.xxx, lerp(float3(0.76f, 0.75f, 0.78f), saturate(stockingColor + 0.55f), 0.45f), 1.0f - sheerTransmission);
    float3 transmittedSkinColor = saturate(desaturatedSkin * dyeFilter);
    float3 compositeAlbedo = saturate(lerp(fiberAlbedo, transmittedSkinColor, skinVisibility));

    // 3. Dual-layer specular & anisotropy blending (skin epidermal lobe -> nylon/silk anisotropic lobe)
    float3 sheenColor = saturate(p.stockingSheenColor);
    float sheenMax = max(sheenColor.r, max(sheenColor.g, sheenColor.b));
    float3 normalizedSpecTint = sheenMax > 1e-4f
        ? saturate(sheenColor / sheenMax)
        : 1.0f.xxx;

    // Even at 15D center, nylon threads sit on top of skin so specular retains partial stocking character
    float fiberSpecBlend = saturate(lerp(0.32f, 1.0f, fiberCoverage));
    float targetNylonF0 = clamp(lerp(0.035f, 0.14f, saturate(p.stockingSpecularBoost)) * max(sheenMax, 0.30f), 0.025f, 0.16f);
    float sqrtF0 = sqrt(targetNylonF0);
    float nylonIor = clamp((1.0f + sqrtF0) / max(1.0f - sqrtF0, 0.15f), 1.38f, 2.35f);
    float nylonRoughness = clamp(1.0f - saturate(p.stockingSmoothness), 0.16f, 0.88f);
    float skinRoughness = clamp(p.skinRoughness, 0.08f, 0.95f);

    // Opaque embroidered lace is matte velvet-like so floral motifs never show harsh glossy glints
    float effectiveNylonRoughness = lerp(nylonRoughness, max(nylonRoughness, 0.72f), patternMask * 0.90f);
    float compositeRoughness = lerp(skinRoughness, effectiveNylonRoughness, fiberSpecBlend);
    // Specular AA: fold filtered-out procedural cord normal variance into microfacet roughness
    float normalVar = max(p.patternNormalVariance, 0.0f);
    if (normalVar > 1e-6f)
    {
        float alpha = compositeRoughness * compositeRoughness;
        float alphaSq = min(alpha * alpha + 2.0f * normalVar, 1.0f);
        compositeRoughness = sqrt(sqrt(alphaSq));
    }
    float compositeIor = lerp(clamp(p.skinIor, 1.25f, 1.65f), lerp(nylonIor, 1.38f, patternMask * 0.85f), fiberSpecBlend);
    float3 compositeSpecColor = lerp(1.0f.xxx, normalizedSpecTint, fiberSpecBlend);

    v2.core.baseWeight = 1.0f;
    v2.core.baseColor = compositeAlbedo;
    v2.core.baseDiffuseRoughness = lerp(0.28f, lerp(0.45f, 0.72f, patternMask), fiberCoverage);
    v2.core.baseMetalness = 0.0f;
    v2.core.specularWeight = 1.0f;
    v2.core.specularColor = compositeSpecColor;
    v2.core.specularRoughness = compositeRoughness;
    v2.core.specularIor = compositeIor;
    v2.core.normalWS = unitNormal;

    v2.coatWeight = 0.0f;
    v2.coatNormalWS = unitNormal;
    v2.hasIndependentCoatNormal = 0u;

    // 4. Anisotropic stocking highlight (stretched along knitted cylinder direction)
    float anisoClamped = clamp(p.anisotropy, -1.0f, 1.0f);
    float effectiveAniso = abs(anisoClamped) * fiberSpecBlend * (1.0f - patternMask * 0.65f);
    v2.tangentWS = unitTangent;
    v2.tangentHandedness = handedness;
    v2.specularAnisotropy = effectiveAniso;
    v2.specularAnisotropyRotation = (anisoClamped < 0.0f ? (PI * 0.5f) : 0.0f) + p.anisotropyRotation;

    // 5. Grazing nylon/silk micro-filament Fuzz sheen (lifts black stocking silhouettes realistically)
    v2.fuzzWeight = saturate(p.fuzzWeight * lerp(0.35f, 1.0f, fiberCoverage));
    v2.fuzzColor = lerp(sheenColor, lerp(sheenColor, patternColor + 0.12f, 0.5f), patternMask);
    v2.fuzzRoughness = clamp(p.fuzzRoughness, 0.12f, 1.0f);

    // 6. Underlying Skin Burley Inline MFP SSS (naturally attenuated by sheer transmission)
    v2.subsurfaceWeight = saturate(p.skinSubsurfaceWeight * skinVisibility);
    v2.subsurfaceColor = saturate(lerp(transmittedSkinColor, transmittedSkinColor * saturate(p.skinSubsurfaceTint), 0.30f));
    v2.subsurfaceMfpMeters = (clamp(p.skinSubsurfaceRadiusMm, 0.1f, 50.0f) * 0.001f) * max(p.skinSubsurfaceRadiusScale, 0.01f.xxx);
    v2.subsurfaceTransmissionScale = saturate(p.skinSubsurfaceTransmission);

    // 7. Emission
    float3 emission = max(p.emission, 0.0f.xxx);
    float emissionMax = max(emission.r, max(emission.g, emission.b));
    if (emissionMax > 0.0f)
    {
        v2.core.emissionLuminance = emissionMax;
        v2.core.emissionColor = saturate(emission / emissionMax);
    }
    else
    {
        v2.core.emissionLuminance = 0.0f;
        v2.core.emissionColor = 0.0f.xxx;
    }

    return v2;
}

#endif // VIVIDRP_STOCKING_SURFACE_INCLUDED
