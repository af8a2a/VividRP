#ifndef VIVIDRP_STOCKING_SURFACE_INCLUDED
#define VIVIDRP_STOCKING_SURFACE_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividFabricSurface.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividMaterialNodeLibrary.hlsl"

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
    float rimThicknessPower;         // [0.5, 4]: shapes NdotV grazing darkening falloff
    float stretchFactor;             // [0, 1]: stretched fabric opens pores & reveals more skin
    float3 stockingColor;            // Fiber dye / diffuse color (e.g. charcoal black, espresso, burgundy, nude)
    float3 stockingSheenColor;       // Specular & grazing nylon/silk sheen tint
    float stockingSmoothness;        // [0, 1]: glossy silk hose (~0.74) vs matte velvet tights (~0.25)
    float stockingSpecularBoost;     // [0, 1]: scales nylon/silk dielectric F0 / IOR
    float oilGloss;                  // [0, 1]: aligned glossy filaments retain their lobe through sparse coverage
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
    p.oilGloss = 0.0f;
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
    float rimPow = clamp(rimThicknessPower, 0.5f, 4.0f);
    float projected = pow(max(saturate(NdotV), 1e-4f), rimPow);
    // A high rim power reaches the path limit well inside the silhouette. Round that knee
    // for the extended range, retaining the original response for existing presets.
    const float minCos = 0.085f;
    float cosTerm = lerp(max(projected, minCos), sqrt(lerp(minCos * minCos, 1.0f, projected * projected)),
                         smoothstep(2.2f, 3.2f, rimPow));
    float opticalPath = 1.05f + rcp(cosTerm);
    return exp(-sigma * opticalPath);
}

// Parallel and perpendicular projections give two zero-centred components
// from the same gradient. The short filament field has no constant cell tint.
float2 VividStockingKnitProjection(float2 g, float2 p)
{
    return float2(dot(g, p), g.x * p.y - g.y * p.x);
}

// Use the same lattice for smooth tension offsets and gradient noise. The
// caller wraps UV0 before scaling. Wrap the last knot to the first as well.
float2 VividStockingKnitNoise(float2 uv, float2 cells, bool filament)
{
    float2 p = uv * cells;
    float2 a = floor(p);
    float2 b = a + 1.0f;
    b -= cells * step(cells, b);
    float2 f = frac(p);
    float2 w = f * f * (3.0f - 2.0f * f);
    float2 n00 = VividAOTHash22(a);
    float2 n10 = VividAOTHash22(float2(b.x, a.y));
    float2 n01 = VividAOTHash22(float2(a.x, b.y));
    float2 n11 = VividAOTHash22(b);
    if (filament)
    {
        n00 = VividStockingKnitProjection(n00, f);
        n10 = VividStockingKnitProjection(n10, f - float2(1, 0));
        n01 = VividStockingKnitProjection(n01, f - float2(0, 1));
        n11 = VividStockingKnitProjection(n11, f - 1.0f);
    }
    return lerp(lerp(n00, n10, w.x), lerp(n01, n11, w.x), w.y);
}

// Measure the shear of the knit in world space. Inverting the UV Jacobian
// gives the course and wale up to a common factor, which cancels in the cosine.
float VividStockingDiagonalCrest(
    const VividSlabEvalContext ctx, float2 uvScale, float2 drift, float2 filament,
    float contrast, float crest, float balance, inout float poreGain)
{
    float2 dx = ctx.uv0Ddx;
    float2 dy = ctx.uv0Ddy;
    float3 course = ctx.positionWSDdx * dy.y - ctx.positionWSDdy * dx.y;
    float3 wale = ctx.positionWSDdy * dx.x - ctx.positionWSDdx * dy.x;
    float axisProduct = dot(course, course) * dot(wale, wale);
    float2 areaTerms = dx * dy.yx;
    if (axisProduct < 1e-35f || abs(areaTerms.x - areaTerms.y) <= 1e-5f * (abs(areaTerms.x) + abs(areaTerms.y)))
        return crest;

    float shear = dot(course, wale) * rsqrt(axisProduct);
    float2 uv = frac(ctx.uv0);
    // The two sloping arms of the loop repeat an integer number of times.
    // The existing pitch drift and filaments break up long, straight ribs.
    float2 phase = float2(dot(uv, round(uvScale * float2(-0.29f, 0.96f))),
                          dot(uv, round(uvScale * float2(0.69f, 0.43f))));
    phase += float2(0.81f, 0.42f) * drift + 0.19f * filament.yx;

    // Cross-fade the arms to keep one direction dominant. Modulate the pore
    // locally, with less headroom at the densest and most open stitches.
    float2 arms = float2(0.78f, 1.0f) * sin(TWO_PI * phase);
    float weight = smoothstep(-0.115f, -0.010f, shear + 0.025f * drift.y);
    float thread = lerp(arms.x, arms.y, weight) * (1.0f + 0.54f * drift.x);
    float opening = 4.0f * crest * (1.0f - crest);
    float original = saturate(crest + contrast * opening * thread);

    // Only resolve extra yarn detail where the steep arm is visible.
    [branch]
    if (balance <= 0.0f)
        return original;
    float aspect = dot(course, course) * rsqrt(axisProduct) * (uvScale.y / uvScale.x);
    // A wide loop, or one pulled to the side, exposes more of its other arm.
    float exposure = aspect + 0.15f * smoothstep(0.0f, 0.065f, shear);
    float openness = smoothstep(0.62f, 0.82f, exposure) * smoothstep(0.29f, 0.80f, weight);
    // A wide or skewed head of the loop shortens the exposed run.
    float elongated = 1.0f - smoothstep(0.95f, 1.02f, aspect + 0.60f * abs(shear));
    float amount = saturate(balance) * openness * elongated * smoothstep(0.05f, 0.57f, contrast);
    [branch]
    if (amount > 0.0f)
    {
        // The transverse course, tuck and rising arm can show through in
        // different proportions as the loops open and shear.
        float2 runSlope = round(uvScale * float2(0.60f, 0.417f));
        float bend = cos(TWO_PI * dot(uv, float2(2.0f, 6.0f)));
        float run = dot(uv, runSlope) - 0.0064f * uvScale.y * bend;
        float row = uv.y * round(uvScale.y * 0.69f);
        float tuck = dot(uv, round(uvScale * float2(0.32f, -0.25f)));
        float relaxed = smoothstep(-0.046f, -0.014f, shear + 0.006f * drift.y);
        float spread = smoothstep(0.67f, 0.80f, aspect);
        // Break up the aligned filaments where the run turns back into the loop.
        float taut = smoothstep(0.82f, 0.94f, aspect) * relaxed * (1.0f - 0.5f * saturate(-bend));
        float3 stitch = float3(row, tuck, run);
        stitch += float3(0.73f, 0.73f, lerp(0.27f, 0.08f, taut)) * drift.yxy
                + float3(0.25f, 0.25f, lerp(0.16f, 0.08f, taut)) * filament.xyx;
        float3 part = sin(TWO_PI * stitch);
        float yarn = lerp(part.x, lerp(part.y, part.z, spread), relaxed);
        // As the stitch opens, more of the straight run is visible between
        // turns of the loop. Keep pore modulation centred at half coverage.
        poreGain += lerp(0.13f, 0.64f, taut) * amount;
        float amplitude = lerp(0.58f, 0.88f, taut) + 0.21f * drift.x;
        float alternating = saturate(0.5f + amplitude * yarn + lerp(0.74f, 0.37f, taut) * (crest - 0.5f));
        return lerp(original, alternating, amount);
    }
    return original;
}

// Derivative-antialiased procedural micro-knit nylon structure (fine tricot loops).
// Perturbs tangent normal subtly and opens sub-millimeter pore modulation at close range without moire.
void VividApplyProceduralStockingKnit(
    const VividSlabEvalContext ctx,
    float knitScale,
    float knitStrength,
    float stretchFactor,
    float oilGloss,
    inout float3 normalTS,
    inout float densityScale,
    inout float ambientOcclusion,
    float irregularity = 0.0f,
    float biasStrength = 0.0f,
    float biasBalance = 0.0f)
{
    float strength = saturate(knitStrength);
    if (strength <= 1e-4f)
        return;

    float variation = saturate(irregularity);
    float2 uvScale = float2(1.0f, 1.35f) * max(knitScale, 16.0f);
    // A course repeats after two rows. Use whole repeats for the wrapped cloth.
    if (variation > 0.0f)
        uvScale = float2(round(uvScale.x), 2.0f * round(0.5f * uvScale.y));
    float2 grid = ctx.uv0 * uvScale;
    float filterWidth = max(length(ctx.uv0Ddx * uvScale), length(ctx.uv0Ddy * uvScale));
    float aaAtten = 1.0f - smoothstep(0.28f, 1.15f, filterWidth);
    // Level the loop normals before the reflection gets narrow enough to split into multiple lines.
    float leveling = oilGloss * (2.0f - oilGloss);
    aaAtten *= 1.0f - leveling * smoothstep(0.22f, 0.52f, filterWidth);
    float effStrength = strength * aaAtten;
    if (effStrength <= 1e-4f)
        return;

    // Vary the pitch over several loops, then the filament shape within a
    // loop. Both fields stay attached to UV0 and use the existing footprint.
    float2 drift = 0.0f;
    float2 filament = 0.0f;
    if (variation > 0.0f)
    {
        float2 uv = frac(ctx.uv0);
        drift = VividStockingKnitNoise(uv, round(uvScale * float2(0.23f, 0.29f)), false);
        float2 fibers = round(uvScale * float2(1.0f, 2.7f));
        float footprint = max(length(ctx.uv0Ddx * fibers), length(ctx.uv0Ddy * fibers));
        float fade = 1.0f - smoothstep(0.32f, 0.9f, footprint);
        // Follow the stretched course instead of breaking up into round spots.
        float2 fiberUv = frac(uv + 0.32f * drift / uvScale);
        filament = VividStockingKnitNoise(fiberUv, fibers, true) * (2.25f * fade);
        grid = uv * uvScale + variation * (0.62f * drift + 0.08f * filament);
    }

    // Interlocking knitted wale/course loop pattern (chevron V-loops characteristic of jersey/tricot hosiery)
    float2 cellUv = frac(grid);
    float rowShift = frac(floor(grid.y) * 0.5f);
    float tension = 0.0f;
    if (oilGloss > 1e-4f)
    {
        // Join adjacent courses continuously across the glint. Vary the yarn tension in UV space,
        // tapering to zero at cell boundaries so neighbouring stitches share the same endpoints.
        float2 window = 4.0f * cellUv * (1.0f - cellUv);
        float2 stitch = floor(grid);
        if (variation > 0.0f)
            stitch -= floor(stitch / uvScale) * uvScale;
        tension = (VividAOTHash21(stitch) - 0.5f) * window.x * window.y * oilGloss;
        rowShift = lerp(rowShift, abs(frac(grid.y * 0.5f) - 0.5f), leveling) + tension;
    }
    float loopU = frac(grid.x + rowShift * 0.5f);
    float loopV = cellUv.y;

    float vRib = sin(loopU * TWO_PI);
    float hCourse = sin((loopV + 0.18f * abs(loopU - 0.5f)) * TWO_PI);
    float fiberCrest = saturate(0.5f + 0.35f * vRib + 0.25f * hCourse + tension);

    float slopeX = cos(loopU * TWO_PI) * 0.55f + tension;
    float slopeY = cos((loopV + 0.18f * abs(loopU - 0.5f)) * TWO_PI) * 0.45f;
    if (variation > 0.0f)
    {
        // Trade part of the coherent ribs for fine, zero-centred irregularity.
        // Keep the same 0.5 pore midpoint, strength and glossy relief.
        float blend = 0.66f * variation;
        fiberCrest = saturate(lerp(fiberCrest, 0.5f + 0.76f * filament.x, blend));
        slopeX = lerp(slopeX, filament.y, blend);
        slopeY = lerp(slopeY, -0.8f * filament.x, blend);
    }
    float poreGain = 1.0f;
    float contrast = saturate(biasStrength) * (1.0f - smoothstep(0.155f, 0.265f, filterWidth));
    [branch]
    if (contrast > 0.0f)
        fiberCrest = VividStockingDiagonalCrest(ctx, uvScale, drift, filament, contrast, fiberCrest, biasBalance, poreGain);

    // The glossy finish levels the yarn surface without filling the gaps between loops.
    float relief = effStrength * lerp(1.0f, 0.03f, leveling);
    float3 knitNormalTS = SafeNormalize(float3(-slopeX * relief, -slopeY * relief, 1.0f));
    normalTS = VividBlendNormalRNM(normalTS, knitNormalTS);

    // Stretched knit opens slightly wider pores between loops
    float poreContrast = lerp(0.18f, 0.34f, saturate(stretchFactor));
    poreContrast = saturate(poreContrast * (1.0f + 2.0f * oilGloss) * poreGain);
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
VividOpenPBRV2Inputs VividStockingParamsToOpenPBRV2Inputs(
    VividStockingSurfaceParams p, out float3 visibleSkin, out float3 fiberAlbedo)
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
    fiberAlbedo = lerp(stockingColor, patternColor, patternMask);
    float skinLuma = dot(skinColor, float3(0.2126f, 0.7152f, 0.0722f));
    float3 desaturatedSkin = lerp(skinColor, skinLuma.xxx, (1.0f - sheerTransmission) * 0.28f);
    float3 dyeFilter = lerp(1.0f.xxx, lerp(float3(0.76f, 0.75f, 0.78f), saturate(stockingColor + 0.55f), 0.45f), 1.0f - sheerTransmission);
    float3 transmittedSkinColor = saturate(desaturatedSkin * dyeFilter);
    visibleSkin = transmittedSkinColor * skinVisibility;
    float3 compositeAlbedo = saturate(lerp(fiberAlbedo, transmittedSkinColor, skinVisibility));

    // 3. Dual-layer specular & anisotropy blending (skin epidermal lobe -> nylon/silk anisotropic lobe)
    float3 sheenColor = saturate(p.stockingSheenColor);
    float sheenMax = max(sheenColor.r, max(sheenColor.g, sheenColor.b));
    float3 normalizedSpecTint = sheenMax > 1e-4f
        ? saturate(sheenColor / sheenMax)
        : 1.0f.xxx;

    // Even at 15D center, nylon threads sit on top of skin so specular retains partial stocking character
    float fiberSpecBlend = saturate(lerp(0.32f, 1.0f, fiberCoverage));
    // Aligned, polished yarn can dominate the shape of the reflection even through a very open knit.
    // Keep dye transmission, IOR and tint tied to coverage, and let opaque embroidery stay matte.
    float finish = saturate(p.oilGloss) * (1.0f - patternMask);
    float fiberLobeBlend = lerp(fiberSpecBlend, 1.0f, finish);
    float targetNylonF0 = clamp(lerp(0.035f, 0.14f, saturate(p.stockingSpecularBoost)) * max(sheenMax, 0.30f), 0.025f, 0.16f);
    float sqrtF0 = sqrt(targetNylonF0);
    float nylonIor = clamp((1.0f + sqrtF0) / max(1.0f - sqrtF0, 0.15f), 1.38f, 2.35f);
    float nylonRoughness = clamp(1.0f - saturate(p.stockingSmoothness), 0.16f, 0.88f);
    float skinRoughness = clamp(p.skinRoughness, 0.08f, 0.95f);

    // Opaque embroidered lace is matte velvet-like so floral motifs never show harsh glossy glints
    float effectiveNylonRoughness = lerp(nylonRoughness, max(nylonRoughness, 0.72f), patternMask * 0.90f);
    float compositeRoughness = lerp(skinRoughness, effectiveNylonRoughness, fiberLobeBlend);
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
    float effectiveAniso = abs(anisoClamped) * fiberLobeBlend * (1.0f - patternMask * 0.65f);
    v2.tangentWS = unitTangent;
    v2.tangentHandedness = handedness;
    v2.specularAnisotropyRotation = (anisoClamped < 0.0f ? (PI * 0.5f) : 0.0f) + p.anisotropyRotation;
    if (finish > 0.0f)
    {
        // Adjacent yarns mask the glint more across the knit than along its long axis. Match
        // OpenPBR's rotation around the normal, so looking down the leg preserves the streak.
        float s, c;
        sincos(v2.specularAnisotropyRotation, s, c);
        float3 longAxis = unitTangent * c + cross(unitNormal, unitTangent) * s;
        float along = dot(viewDir, longAxis);
        float visibility = saturate(NdotV * NdotV + effectiveAniso * along * along);
        v2.core.specularColor *= lerp(1.0f, visibility * visibility, finish);
        // Broaden the narrow GGX axis at grazing angles and avoid a delta lobe at full anisotropy.
        float grazing = 1.0f - sqrt(visibility);
        effectiveAniso = lerp(effectiveAniso, min(effectiveAniso, 0.97f) * (1.0f - grazing * grazing), finish);
    }
    v2.specularAnisotropy = effectiveAniso;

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

VividOpenPBRV2Inputs VividStockingParamsToOpenPBRV2Inputs(VividStockingSurfaceParams p)
{
    float3 visibleSkin, fiberAlbedo;
    return VividStockingParamsToOpenPBRV2Inputs(p, visibleSkin, fiberAlbedo);
}

#endif // VIVIDRP_STOCKING_SURFACE_INCLUDED
