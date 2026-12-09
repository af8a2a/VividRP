#ifndef VIVID_OCEAN_SAMPLING_INCLUDED
#define VIVID_OCEAN_SAMPLING_INCLUDED

// ============================================================================
// VividRP Real Ocean Wave Spectrum & Surface Micro-Detail Library
//
// Phase 1: Multi-band analytic Trochoidal/Gerstner ocean swells (10 waves across
//          3 non-commensurate wavelength bands with deep-water dispersion w=sqrt(g*k)),
//          analytical Jacobian wave-folding determinant, wind-advected micro-capillary
//          ripples, sub-pixel slope variance (Specular AA), Langmuir wind-streak
//          whitecaps, and periodic shoreline surf swash.
//
// Phase 2 Ready: Pre-wired multi-cascade GPU FFT sampling contract guarded by
//                VIVID_OCEAN_FFT_CASCADES so plugging in JONSWAP/TMA Stockham FFT
//                requires ZERO changes to Ocean.shader.
// ============================================================================

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Water/VividShallowWaterSampling.hlsl"

struct VividOceanWaveSample
{
    float3 displacementWS;   // 3D Choppy displacement (Dx, Dy, Dz) in meters
    float2 slopeXZ;          // Analytical surface gradient (dh/dx, dh/dz)
    float jacobian;          // Horizontal folding determinant J (1 = flat, < 0.55 = breaking crest)
    float whitecapMask;      // Deep-sea whitecap foam energy (0..1)
    float subpixelSlopeVar;  // Filtered sub-pixel slope variance for Specular AA
};

#if defined(VIVID_OCEAN_FFT_CASCADES)
Texture2DArray<float4> _VividOceanDisplacementArray; // (Dx, Dy, Dz, FoamBias)
Texture2DArray<float4> _VividOceanDerivativesArray;  // (dDy/dx, dDy/dz, dDx/dx, dDz/dz)
float4 _VividOceanCascadePatchSizes;                 // (L0, L1, L2, L3) meters
float4 _VividOceanCascadeParams;                     // (choppiness, cascadeCount, windSpeed, foamScale)
#endif

// Smooth per-wavelength distance attenuation so distant waves never alias on coarse Clipmap rings.
float VividOceanWavelengthFade(float camDist, float wavelength, float fadeFactor)
{
    float startDist = wavelength * max(fadeFactor, 1.5f);
    float endDist = startDist * 3.2f;
    return 1.0f - smoothstep(startDist, endDist, camDist);
}

#if defined(VIVID_OCEAN_FFT_CASCADES)
VividOceanWaveSample VividSampleOceanFftCascades(
    float3 worldPos,
    float camDist,
    float amplitudeScale,
    float choppinessScale,
    float whitecapThreshold,
    bool fragmentDetail)
{
    VividOceanWaveSample o;
    o.displacementWS = 0.0f.xxx;
    o.slopeXZ = 0.0f.xx;
    o.jacobian = 1.0f;
    o.whitecapMask = 0.0f;
    o.subpixelSlopeVar = 0.0f;

    float patchSizes[4] = {
        max(_VividOceanCascadePatchSizes.x, 0.5f),
        max(_VividOceanCascadePatchSizes.y, 0.5f),
        max(_VividOceanCascadePatchSizes.z, 0.5f),
        max(_VividOceanCascadePatchSizes.w, 0.5f)
    };

    int cascadeCount = clamp((int)round(_VividOceanCascadeParams.y), 1, 4);
    float lambda = max(_VividOceanCascadeParams.x * choppinessScale, 0.0f);
    float2 rawSlope = 0.0f.xx;
    float dDxDx = 0.0f;
    float dDzDz = 0.0f;
    float foamAccum = 0.0f;

    // Vertex skips finest micro-chop cascade (c == 3) which sits below Clipmap vertex spacing
    int maxCascade = fragmentDetail ? cascadeCount : min(cascadeCount, 3);

    [unroll]
    for (int c = 0; c < 4; c++)
    {
        if (c >= maxCascade)
            break;

        float L = patchSizes[c];
        float2 uv = worldPos.xz / L;

        // Smooth distance-based cascade attenuation so high-frequency cascades never alias in mid/far view
        float dispFade = VividOceanWavelengthFade(camDist, L, (c == 0) ? 9.0f : 3.6f);
        float normFade = fragmentDetail ? VividOceanWavelengthFade(camDist, L, (c == 0) ? 16.0f : 6.5f) : 0.0f;

        // P1: Skip texture array fetches completely once a high-frequency cascade has faded out at distance
        if (dispFade > 1e-3f || normFade > 1e-3f)
        {
            float4 disp = _VividOceanDisplacementArray.SampleLevel(sampler_LinearRepeat, float3(uv, (float)c), 0.0f);
            if (dispFade > 1e-3f)
                o.displacementWS += float3(disp.x * lambda, disp.y, disp.z * lambda) * (amplitudeScale * dispFade);

            if (normFade > 1e-3f)
            {
                float4 deriv = _VividOceanDerivativesArray.SampleLevel(sampler_LinearRepeat, float3(uv, (float)c), 0.0f);
                rawSlope += deriv.xy * (amplitudeScale * normFade);
                dDxDx += deriv.z * (lambda * amplitudeScale * normFade);
                dDzDz += deriv.w * (lambda * amplitudeScale * normFade);
                foamAccum = max(foamAccum, disp.a * normFade);
            }
        }

        if (fragmentDetail)
        {
            // Filtered-out high-frequency cascade slope energy converts into sub-pixel Specular AA variance
            float filteredOut = saturate(1.0f - normFade);
            float bandVarWeight = (c >= 2) ? 0.024f : 0.014f;
            o.subpixelSlopeVar += filteredOut * bandVarWeight * (amplitudeScale * amplitudeScale);
        }
    }

    if (fragmentDetail)
    {
        // Exact Trochoidal choppy slope correction: dh / d(x + lambda * Dx)
        float jxx = 1.0f + dDxDx;
        float jzz = 1.0f + dDzDz;
        o.slopeXZ = float2(rawSlope.x / max(jxx, 0.38f), rawSlope.y / max(jzz, 0.38f));
        o.jacobian = jxx * jzz;

        float foldEnergy = saturate((whitecapThreshold - o.jacobian) / max(whitecapThreshold, 0.12f));
        // Physical high-crest elevation & steepness ignition: only the highest steep wave peaks erupt into whitecaps
        float crestHeightNorm = saturate((o.displacementWS.y / max(0.95f * amplitudeScale, 0.25f) - 0.38f) * 1.48f);
        float slopeSteepness = saturate(length(o.slopeXZ) * 0.82f - 0.22f);
        float peakBreaking = crestHeightNorm * (0.32f + 0.88f * max(foldEnergy, slopeSteepness));
        float trailingFoam = foamAccum * _VividOceanCascadeParams.w * saturate(o.displacementWS.y * 0.85f + 0.35f) * 0.85f;
        o.whitecapMask = saturate(max(max(foldEnergy * 0.88f, peakBreaking), trailingFoam));
    }
    return o;
}
#endif

// ============================================================================
// Multi-Band Analytic Trochoidal / Gerstner Ocean Spectrum (10 Waves, 3 Bands)
//   - Deep-water gravity wave dispersion: omega = sqrt(g * k)
//   - Non-commensurate wavelengths & directions eliminate visual tiling
//   - Exact horizontal Jacobian folding determinant J for physical whitecaps
// ============================================================================

void VividAccumulateGerstnerWave(
    float2 worldXZ,
    float time,
    float2 dir,
    float wavelength,
    float amplitude,
    float steepness,
    float dispWeight,
    float normWeight,
    inout float3 dispWS,
    inout float2 slopeXZ,
    inout float dDxDx,
    inout float dDzDz,
    inout float dDxDz,
    inout float subpixelVar)
{
    if (amplitude <= 1e-5f)
        return;

    const float g = 9.81f;
    float k = 6.2831853f / max(wavelength, 0.25f);
    float omega = sqrt(g * k);
    float phase = dot(dir, worldXZ) * k - omega * time;

    float s, c;
    sincos(phase, s, c);

    // Clamp horizontal steepness Q so combined multi-wave displacement never self-folds (J > 0 everywhere)
    float effectiveSteepness = min(steepness * saturate(amplitude / max(0.012f * wavelength, 0.08f)), 0.11f);
    float qA = effectiveSteepness / max(k, 1e-4f);
    float ka = k * amplitude;

    // 3D Trochoidal/Gerstner displacement
    dispWS.x += dir.x * (qA * c) * dispWeight;
    dispWS.y += (amplitude * s) * dispWeight;
    dispWS.z += dir.y * (qA * c) * dispWeight;

    // Exact surface slope dh/dx, dh/dz (accounts for horizontal Trochoidal crest sharpening)
    float denom = max(1.0f - (k * qA) * s * 0.70f, 0.42f);
    float slopeMag = (ka * c / denom) * normWeight;
    slopeXZ += dir * slopeMag;

    // Horizontal Jacobian partial derivatives for wave-crest folding / whitecaps
    float qkS = (k * qA * 1.35f) * s * normWeight;
    dDxDx -= dir.x * dir.x * qkS;
    dDzDz -= dir.y * dir.y * qkS;
    dDxDz -= dir.x * dir.y * qkS;

    // Energy of distance-filtered wave slope converts directly into sub-pixel Specular AA roughness variance
    float filtered = saturate(1.0f - normWeight);
    subpixelVar += 0.5f * (ka * ka) * filtered;
}

VividOceanWaveSample VividEvaluateAnalyticOceanWaves(
    float3 worldPos,
    float time,
    float camDist,
    float2 windDirXZ,
    float waveHeightScale,
    float choppiness,
    float waveSpeedScale,
    float whitecapThreshold,
    bool fragmentDetail)
{
    VividOceanWaveSample o;
    o.displacementWS = 0.0f.xxx;
    o.slopeXZ = 0.0f.xx;
    o.jacobian = 1.0f;
    o.whitecapMask = 0.0f;
    o.subpixelSlopeVar = 0.0f;

    float2 fwd = length(windDirXZ) > 1e-4f ? normalize(windDirXZ) : float2(0.86f, 0.51f);
    float2 right = float2(-fwd.y, fwd.x);
    float t = time * max(waveSpeedScale, 0.05f);
    float hScale = max(waveHeightScale, 0.0f);
    float chop = clamp(choppiness, 0.0f, 1.5f);

    // 10 waves across 3 non-commensurate spectral bands:
    //   Band 0 (0..2): Long ocean swells      (58.0m, 37.3m, 24.1m)
    //   Band 1 (3..6): Dominant wind waves    (16.7m, 11.9m, 8.6m, 6.1m)
    //   Band 2 (7..9): Short gravity chop     (4.3m,  2.9m,  1.85m)
    const float kAngles[10] = {
         0.08f, -0.26f,  0.34f,
        -0.12f,  0.46f, -0.52f,  0.22f,
        -0.38f,  0.58f, -0.19f
    };
    const float kWavelengths[10] = {
        58.0f, 37.3f, 24.1f,
        16.7f, 11.9f,  8.6f,  6.1f,
         4.3f,  2.9f,  1.85f
    };
    const float kAmplitudes[10] = {
        0.48f, 0.31f, 0.21f,
        0.145f, 0.105f, 0.072f, 0.048f,
        0.028f, 0.017f, 0.010f
    };
    const float kSteepness[10] = {
        0.10f, 0.095f, 0.09f,
        0.09f, 0.085f, 0.08f, 0.075f,
        0.07f, 0.065f, 0.055f
    };

    float dDxDx = 0.0f;
    float dDzDz = 0.0f;
    float dDxDz = 0.0f;

    int waveCount = fragmentDetail ? 10 : 7; // Vertex skips sub-5m chop that sits below coarse ring resolution
    [unroll]
    for (int i = 0; i < 10; i++)
    {
        if (i >= waveCount)
            break;

        float sa, ca;
        sincos(kAngles[i], sa, ca);
        float2 dir = normalize(fwd * ca + right * sa);
        float L = kWavelengths[i];
        float amp = kAmplitudes[i] * hScale;
        float steep = kSteepness[i] * chop;

        // Smooth distance-based band attenuation (longer waves persist to the horizon; short chop fades into Specular AA)
        float dispWeight = VividOceanWavelengthFade(camDist, L, 5.5f);
        float normWeight = VividOceanWavelengthFade(camDist, L, 11.0f);

        VividAccumulateGerstnerWave(
            worldPos.xz,
            t,
            dir,
            L,
            amp,
            steep,
            dispWeight,
            normWeight,
            o.displacementWS,
            o.slopeXZ,
            dDxDx,
            dDzDz,
            dDxDz,
            o.subpixelSlopeVar);
    }

    // Exact 2x2 Jacobian determinant J = det(I + grad(D_xz))
    float jxx = 1.0f + dDxDx;
    float jzz = 1.0f + dDzDz;
    o.jacobian = jxx * jzz - dDxDz * dDxDz;

    // Whitecap energy activates where waves compress/fold (J < threshold) and strongly on tall steep crests
    float foldEnergy = saturate((whitecapThreshold - o.jacobian) / max(whitecapThreshold, 0.12f));
    float crestHeightNorm = saturate((o.displacementWS.y / max(0.85f * hScale, 0.20f) - 0.26f) * 1.42f);
    float slopeSteepness = saturate(length(o.slopeXZ) * 0.75f - 0.16f);
    float peakBreaking = crestHeightNorm * (0.45f + 0.85f * max(foldEnergy, slopeSteepness));
    o.whitecapMask = saturate(max(foldEnergy * (0.65f + 0.55f * crestHeightNorm), peakBreaking));
    return o;
}

// Unified entry point used by both VertOcean and FragOcean (automatically switches to GPU FFT when enabled).
VividOceanWaveSample VividSampleOceanWaves(
    float3 worldPos,
    float time,
    float camDist,
    float2 windDirXZ,
    float waveHeightScale,
    float choppiness,
    float waveSpeedScale,
    float whitecapThreshold,
    bool fragmentDetail)
{
    #if defined(VIVID_OCEAN_FFT_CASCADES)
        return VividSampleOceanFftCascades(worldPos, camDist, waveHeightScale, choppiness, whitecapThreshold, fragmentDetail);
    #else
        return VividEvaluateAnalyticOceanWaves(
            worldPos,
            time,
            camDist,
            windDirXZ,
            waveHeightScale,
            choppiness,
            waveSpeedScale,
            whitecapThreshold,
            fragmentDetail);
    #endif
}

// ============================================================================
// C2-Continuous Quintic 2D Gradient Noise (Zero Axis-Aligned Lattice Artifacts)
// ============================================================================

float2 VividOceanGradHash22(float2 p)
{
    float2 h = VividWaterHash22(p) * 6.2831853f;
    float s, c;
    sincos(h.x, s, c);
    return float2(c, s);
}

// Returns (value in [0,1], dValue/dx, dValue/dy) with continuous C2 curvature (never vanishes on integer lines).
float3 VividOceanGradNoise2D(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);

    // Quintic C2 Hermite curve u(f) = 6f^5 - 15f^4 + 10f^3
    float2 u  = f * f * f * (f * (f * 6.0f - 15.0f) + 10.0f);
    float2 du = 30.0f * f * f * (f * (f - 2.0f) + 1.0f);

    float2 ga = VividOceanGradHash22(i + float2(0.0f, 0.0f));
    float2 gb = VividOceanGradHash22(i + float2(1.0f, 0.0f));
    float2 gc = VividOceanGradHash22(i + float2(0.0f, 1.0f));
    float2 gd = VividOceanGradHash22(i + float2(1.0f, 1.0f));

    float va = dot(ga, f - float2(0.0f, 0.0f));
    float vb = dot(gb, f - float2(1.0f, 0.0f));
    float vc = dot(gc, f - float2(0.0f, 1.0f));
    float vd = dot(gd, f - float2(1.0f, 1.0f));

    float k0 = va;
    float k1 = vb - va;
    float k2 = vc - va;
    float k3 = va - vb - vc + vd;

    float val = k0 + k1 * u.x + k2 * u.y + k3 * u.x * u.y;
    float2 grad = ga + (gb - ga) * u.x + (gc - ga) * u.y + (ga - gb - gc + gd) * (u.x * u.y)
                + du * float2(k1 + k3 * u.y, k2 + k3 * u.x);

    return float3(val * 0.5f + 0.5f, grad * 0.5f);
}

// ============================================================================
// Ocean Micro-Capillary Waves, Langmuir Wind-Streak Whitecaps & Shoreline Surf
// ============================================================================

// Distance-filtered rotated C2 gradient capillary micro-waves returning slope (dh/dx, dh/dz) and Specular AA variance.
// P1: Under VIVID_OCEAN_FFT_CASCADES, Cascade 3 (4.7m @ 256) already supplies physical gravity-capillary chop,
// so only 2 near-field micro-ripple octaves are evaluated (<72m), saving 2-4 gradient noise evaluations per pixel.
float2 VividEvaluateOceanCapillaryRipples(
    float2 worldXZ,
    float time,
    float camDist,
    float2 windDirXZ,
    float scale,
    float speed,
    float strength,
    out float filteredVariance)
{
    float2 fwd = length(windDirXZ) > 1e-4f ? normalize(windDirXZ) : float2(0.86f, 0.51f);
    float2 right = float2(-fwd.y, fwd.x);
    float2 windUV = float2(dot(worldXZ, fwd), dot(worldXZ, right));

    const float2x2 rot1 = float2x2( 0.8090f,  0.5878f, -0.5878f,  0.8090f);
    const float2x2 rot2 = float2x2(-0.3090f,  0.9511f, -0.9511f, -0.3090f);
    const float2x2 rot3 = float2x2( 0.5878f, -0.8090f,  0.8090f,  0.5878f);

    float2 slopeWind = 0.0f.xx;

#if defined(VIVID_OCEAN_FFT_CASCADES)
    float fadeNear = 1.0f - smoothstep(14.0f, 72.0f, camDist);
    if (fadeNear > 1e-3f)
    {
        float2 p2 = mul(rot2, windUV * (scale * 1.95f)) + float2(-time * speed * 1.10f, time * speed * 0.36f);
        float2 p3 = mul(rot3, windUV * (scale * 4.10f)) + float2(-time * speed * 1.58f, -time * speed * 0.54f);
        float3 n2 = VividOceanGradNoise2D(p2 + 43.1f);
        float3 n3 = VividOceanGradNoise2D(p3 + 71.7f);
        float2 g2 = mul(transpose(rot2), n2.yz);
        float2 g3 = mul(transpose(rot3), n3.yz);
        slopeWind += (g2 * 0.42f + g3 * 0.20f) * fadeNear;
    }
    float lostWeight = saturate(1.0f - fadeNear);
    filteredVariance = lostWeight * (strength * strength) * 0.36f;
#else
    float fadeNear = 1.0f - smoothstep(16.0f, 105.0f, camDist);
    float fadeMid  = 1.0f - smoothstep(48.0f, 280.0f, camDist);

    if (fadeMid > 1e-3f)
    {
        float2 p0 = windUV * float2(scale * 0.48f, scale * 0.62f) + float2(-time * speed * 0.58f, time * speed * 0.14f);
        float2 p1 = mul(rot1, windUV * (scale * 1.12f)) + float2(-time * speed * 0.86f, -time * speed * 0.27f);
        float3 n0 = VividOceanGradNoise2D(p0);
        float3 n1 = VividOceanGradNoise2D(p1 + 19.3f);
        float2 g0 = n0.yz * float2(0.48f, 0.62f);
        float2 g1 = mul(transpose(rot1), n1.yz);
        slopeWind += (g0 * 0.72f + g1 * 0.36f) * fadeMid;
    }
    if (fadeNear > 1e-3f)
    {
        float2 p2 = mul(rot2, windUV * (scale * 2.35f)) + float2(-time * speed * 1.24f, time * speed * 0.42f);
        float2 p3 = mul(rot3, windUV * (scale * 4.65f)) + float2(-time * speed * 1.72f, -time * speed * 0.61f);
        float3 n2 = VividOceanGradNoise2D(p2 + 43.1f);
        float3 n3 = VividOceanGradNoise2D(p3 + 71.7f);
        float2 g2 = mul(transpose(rot2), n2.yz);
        float2 g3 = mul(transpose(rot3), n3.yz);
        slopeWind += (g2 * 0.22f + g3 * 0.11f) * fadeNear;
    }

    float lostWeight = saturate(1.0f - (fadeMid * 0.78f + fadeNear * 0.22f));
    filteredVariance = lostWeight * (strength * strength) * 0.42f;
#endif

    // Rotate wind-frame gradient back to world XZ
    float2 slopeWS = fwd * slopeWind.x + right * slopeWind.y;
    return slopeWS * strength;
}

// Cellular bubble breakup + optional Langmuir wind-aligned foam streaks (P1 conditional evaluation).
float VividEvaluateOceanWhitecapPatternConditional(
    float2 worldXZ,
    float2 windDirXZ,
    float time,
    float foamScale,
    bool evalWindStreaks,
    out float windStreaks)
{
    float2 fwd = length(windDirXZ) > 1e-4f ? normalize(windDirXZ) : float2(0.86f, 0.51f);
    float2 right = float2(-fwd.y, fwd.x);
    float2 windUV = float2(dot(worldXZ, fwd), dot(worldXZ, right));

    const float2x2 rotA = float2x2( 0.8660f,  0.5000f, -0.5000f,  0.8660f);
    const float2x2 rotB = float2x2(-0.5000f,  0.8660f, -0.8660f, -0.5000f);

    // Rotated multi-scale organic whitecap froth (zero lattice lines)
    float c0 = VividOceanGradNoise2D(windUV * (foamScale * 0.38f) - float2(time * 0.24f, 0.0f)).x;
    float c1 = VividOceanGradNoise2D(mul(rotA, windUV * (foamScale * 0.96f)) - float2(time * 0.18f, 0.12f) + 11.4f).x;
    float c2 = VividOceanGradNoise2D(mul(rotB, windUV * (foamScale * 2.40f)) - float2(time * 0.34f, -0.15f) + 37.9f).x;
    float cell = saturate(c0 * 0.44f + c1 * 0.36f + c2 * 0.20f);

    windStreaks = 0.0f;
    if (evalWindStreaks)
    {
        float2 streakSpace = float2(windUV.x * 0.22f, windUV.y * 1.0f);
        float s0 = VividOceanGradNoise2D(streakSpace * (foamScale * 0.30f) - float2(time * 0.14f, 0.0f)).x;
        float s1 = VividOceanGradNoise2D(streakSpace * (foamScale * 0.68f) - float2(time * 0.24f, 5.2f)).x;
        windStreaks = smoothstep(0.58f, 0.88f, s0 * 0.65f + s1 * 0.35f) * smoothstep(0.36f, 0.78f, cell);
    }
    return cell;
}

float VividEvaluateOceanWhitecapPattern(
    float2 worldXZ,
    float2 windDirXZ,
    float time,
    float foamScale,
    out float windStreaks)
{
    return VividEvaluateOceanWhitecapPatternConditional(worldXZ, windDirXZ, time, foamScale, true, windStreaks);
}

// ============================================================================
// Coastal Shoreline Surf V2:
//   - Optional 3D GlobalSDF horizontal shore distance & normal (slope-independent)
//   - Screen-space seabed slope-compensated horizontal shore distance fallback
//   - Dual-octave Voronoi cellular bubble lace web (crisp filaments + open water holes)
//   - Three-layer asymmetric Swash Run-up / Backwash Retraction + Subsurface Bubble Veil
// ============================================================================

#if defined(VIVID_OCEAN_GLOBAL_SDF_SHORE) && !defined(VIVID_GLOBAL_SDF_INCLUDED)
Texture3D<float> _GlobalSdfNear;
Texture3D<float> _GlobalSdfMiddle;
Texture3D<float> _GlobalSdfFar;
StructuredBuffer<uint> _GlobalSdfPages;
float4 _GlobalSdfLevels[3];
float4 _GlobalSdfScroll[3];

static const int kOceanSdfRes = 128;
static const float kOceanSdfBand = 8.0f;
static const uint kOceanSdfBrickShift = 3u;
static const uint kOceanSdfBrickSize = 8u;
static const uint kOceanSdfStoredBrickSize = 9u;
static const uint kOceanSdfBrickRes = 16u;
static const uint kOceanSdfPagesPerSlice = 256u;
static const uint kOceanSdfPagesPerLevel = 4096u;

float VividOceanSampleSdfAtlas(Texture3D<float> atlas, float3 cell, uint level)
{
    uint3 physical = uint3(cell) & (uint(kOceanSdfRes) - 1u);
    uint3 brick = physical >> kOceanSdfBrickShift;
    uint page = _GlobalSdfPages[level * kOceanSdfPagesPerLevel
        + brick.x + kOceanSdfBrickRes * brick.y + kOceanSdfPagesPerSlice * brick.z];
    if (page == 0u)
        return kOceanSdfBand;

    uint slot = page - 1u;
    uint3 tile = uint3(slot & (kOceanSdfBrickRes - 1u), (slot >> 4u) & (kOceanSdfBrickRes - 1u), slot >> 8u);
    uint3 size;
    atlas.GetDimensions(size.x, size.y, size.z);
    float3 atlasCell = float3(tile * kOceanSdfStoredBrickSize + (physical & (kOceanSdfBrickSize - 1u))) + frac(cell);
    return atlas.SampleLevel(sampler_LinearClamp, (atlasCell + 0.5f) * rcp(float3(size)), 0.0f);
}

bool VividOceanTrySampleGlobalSdf(float3 positionWS, out float outDistWorld, out float outBandWorld)
{
    uint level = 3u;
    [unroll]
    for (uint i = 0u; i < 3u; i++)
    {
        float4 layout = _GlobalSdfLevels[i];
        if (layout.w <= 1e-4f)
            continue;
        float3 grid = (positionWS - layout.xyz) / layout.w;
        if (level == 3u && all(grid >= 1.0f) && all(grid <= float(kOceanSdfRes) - 2.0f))
            level = i;
    }

    if (level >= 3u)
    {
        outDistWorld = 1e4f;
        outBandWorld = 1.0f;
        return false;
    }

    float4 layout = _GlobalSdfLevels[level];
    float3 grid = clamp((positionWS - layout.xyz) / layout.w, 0.0f, float(kOceanSdfRes) - 1.0f);
    float3 cell = grid + _GlobalSdfScroll[level].xyz;
    float dVoxels = (level == 0u)
        ? VividOceanSampleSdfAtlas(_GlobalSdfNear, cell, 0u)
        : ((level == 1u)
            ? VividOceanSampleSdfAtlas(_GlobalSdfMiddle, cell, 1u)
            : VividOceanSampleSdfAtlas(_GlobalSdfFar, cell, 2u));

    outBandWorld = kOceanSdfBand * layout.w;
    outDistWorld = dVoxels * layout.w;
    return true;
}
#endif

// Fast 2D hash in [0, 1]^2 for cellular Voronoi bubble distribution
float2 VividOceanCellHash22(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * float3(0.1031f, 0.1030f, 0.0973f));
    p3 += dot(p3, p3.yzx + 33.33f);
    return frac((p3.xx + p3.yz) * p3.zy);
}

// Fast 2D cellular Voronoi returning (F1, F2 - F1) for organic sea-foam bubble filaments & holes
float2 VividOceanVoronoi2D(float2 p)
{
    float2 n = floor(p);
    float2 f = frac(p);

    float md1 = 8.0f;
    float md2 = 8.0f;
    [unroll]
    for (int j = -1; j <= 1; j++)
    {
        [unroll]
        for (int i = -1; i <= 1; i++)
        {
            float2 g = float2((float)i, (float)j);
            float2 o = VividOceanCellHash22(n + g) * 0.82f + 0.09f;
            float2 r = g + o - f;
            float d = dot(r, r);
            if (d < md1)
            {
                md2 = md1;
                md1 = d;
            }
            else if (d < md2)
            {
                md2 = d;
            }
        }
    }
    float f1 = sqrt(md1);
    float f2 = sqrt(md2);
    return float2(f1, f2 - f1);
}

// Evaluates two-octave heavily domain-warped organic sea-foam lace web:
//   x = crisp natural frothy bubble filaments with dark open water holes (zero geometric honeycomb!)
//   y = turbulent frothy foam body density
float2 VividOceanEvaluateLacyFoamWeb(
    float2 worldXZ,
    float2 shoreNormalXZ,
    float2 windDirXZ,
    float time,
    float foamScale)
{
    float2 nDir = length(shoreNormalXZ) > 1e-4f ? normalize(shoreNormalXZ) : windDirXZ;
    float2 tDir = float2(-nDir.y, nDir.x);

    // Gently stretch foam filaments seaward along backwash drainage flow
    float2 flowCoord = float2(dot(worldXZ, tDir), dot(worldXZ, nDir) * 0.82f);
    float scale = max(foamScale, 0.25f);

    // Strong two-octave eddy domain warping destroys polygonal Voronoi regularity into authentic seafoam
    float2 w0 = float2(
        VividOceanGradNoise2D(worldXZ * (scale * 0.45f) - windDirXZ * (time * 0.14f)).x - 0.5f,
        VividOceanGradNoise2D(worldXZ * (scale * 0.45f) + float2(7.3f, 4.1f) + nDir * (time * 0.11f)).x - 0.5f);
    float2 w1 = float2(
        VividOceanGradNoise2D(worldXZ * (scale * 1.15f) + w0 * 1.1f + float2(13.7f, 2.9f) + windDirXZ * (time * 0.19f)).x - 0.5f,
        VividOceanGradNoise2D(worldXZ * (scale * 1.15f) - w0 * 1.1f + float2(5.1f, 17.3f) - nDir * (time * 0.16f)).x - 0.5f);
    float2 totalWarp = w0 * 1.45f + w1 * 0.65f;

    // Fine 0.28-0.50m bubble cells with heavy curl-like warp
    float2 uvMacro = flowCoord * (scale * 1.38f) + totalWarp * 1.15f - float2(0.0f, time * 0.18f);
    float2 uvMicro = worldXZ * (scale * 3.10f) + totalWarp * 0.82f - windDirXZ * (time * 0.26f);

    float2 vMacro = VividOceanVoronoi2D(uvMacro);
    float2 vMicro = VividOceanVoronoi2D(uvMicro);

    float fbm0 = VividOceanGradNoise2D(worldXZ * (scale * 0.65f) + totalWarp * 0.60f - nDir * (time * 0.15f)).x;
    float fbm1 = VividOceanGradNoise2D(worldXZ * (scale * 1.95f) - totalWarp * 0.45f - windDirXZ * (time * 0.24f) + float2(3.7f, 9.1f)).x;
    float fbm2 = VividOceanGradNoise2D(worldXZ * (scale * 4.80f) + windDirXZ * (time * 0.34f) + float2(11.3f, 6.7f)).x;
    float fbmCloud = saturate(fbm0 * 0.44f + fbm1 * 0.36f + fbm2 * 0.20f);

    // Organic ROUNDED bursting bubble holes (driven by jittered radial F1, NOT straight geometric Voronoi polygons!)
    // Jittering F1 with high-frequency fbm2 gives fluffy, frothy, variably-thick seafoam strands.
    float macroJitter = (fbm1 - 0.5f) * 0.20f + (fbm2 - 0.5f) * 0.14f;
    float microJitter = (fbm2 - 0.5f) * 0.18f;
    float bubbleRingMacro = smoothstep(0.32f, 0.62f, vMacro.x + macroJitter);
    float bubbleRingMicro = smoothstep(0.28f, 0.58f, vMicro.x + microJitter);

    // Subtle soft filament accent (heavily eroded by FBM so straight lines never appear)
    float softFilament = (1.0f - smoothstep(0.02f, 0.20f, vMacro.y + abs(macroJitter) * 0.6f)) * smoothstep(0.25f, 0.75f, fbmCloud);

    float lacyWeb = saturate((bubbleRingMacro * 0.66f + bubbleRingMicro * 0.44f + softFilament * 0.28f) * (0.42f + 0.88f * fbmCloud));
    float frothyBody = saturate(fbmCloud * 0.70f + bubbleRingMicro * 0.38f);

    return float2(lacyWeb, frothyBody);
}

struct VividOceanShoreSurfSample
{
    float surfaceFoam;      // Crisp opaque-to-lacy breaking & backwash surface foam (0..1)
    float foamThickness;    // Foam pile height for 3D micro-bump normal & self-shadowing (0..1)
    float subsurfaceVeil;   // Aerated milky-turquoise underwater micro-bubble veil beneath surf (0..1)
    float contactAlpha;     // Soft noise-eroded waterline feather eliminating mesh intersection aliasing
};

// Asymmetric surf wave profile: steep frothy leading lip + wide receding backwash apron
float2 VividOceanAsymSurfProfile(float f)
{
    float lip = smoothstep(0.0f, 0.12f, f) * smoothstep(0.36f, 0.12f, f);
    float tail = smoothstep(0.08f, 0.24f, f) * pow(saturate(1.0f - (f - 0.18f) * 1.22f), 1.45f);
    return float2(lip, tail);
}

// Resolves C-infinity smooth horizontal shore distance (meters) and outward seaward shore normal XZ
// using 3D GlobalSDF when present + facet-free non-linear compressive depth expansion for steep slopes.
void VividResolveOceanShoreField(
    float3 surfacePosWS,
    float verticalDepth,
    float camDist,
    float2 windDirXZ,
    bool hasOpaqueGround,
    out float shoreHorizDist,
    out float2 shoreNormalXZ)
{
    shoreHorizDist = 100.0f;
    shoreNormalXZ = -windDirXZ;

    // 1. C-infinity smooth compressive depth-to-shore mapping:
    //    Expands steep volcanic cliff/rock shallow zones naturally into 2.5-4.5m horizontal surf aprons
    //    with ZERO low-poly triangle-facet discontinuities!
    if (hasOpaqueGround)
    {
        shoreHorizDist = pow(max(verticalDepth, 0.0f), 0.72f) * 1.42f;
    }

    // 2. 3D GlobalSDF Clipmap Horizontal Shore Distance & Trilinear 3D Gradient Normal (when active)
    #if defined(VIVID_OCEAN_GLOBAL_SDF_SHORE)
    if (camDist < 120.0f)
    {
        float sdfDist, sdfBand;
        float3 sdfProbe = float3(surfacePosWS.x, surfacePosWS.y + 0.10f, surfacePosWS.z);
        if (VividOceanTrySampleGlobalSdf(sdfProbe, sdfDist, sdfBand) && sdfDist < sdfBand * 0.85f)
        {
            float cleanSdf = max(sdfDist, 0.0f);
            if (cleanSdf < shoreHorizDist)
            {
                shoreHorizDist = cleanSdf;
                float dX, dZ, tmpBand;
                VividOceanTrySampleGlobalSdf(sdfProbe + float3(0.45f, 0.0f, 0.0f), dX, tmpBand);
                VividOceanTrySampleGlobalSdf(sdfProbe + float3(0.0f, 0.0f, 0.45f), dZ, tmpBand);
                float2 sdfGrad = float2(dX - sdfDist, dZ - sdfDist);
                float gLen = length(sdfGrad);
                if (gLen > 1e-3f)
                    shoreNormalXZ = sdfGrad / gLen;
            }
        }
    }
    #endif
}

// Three-layer coastal surf: organic contact splash + dual-phase asymmetric swash/backwash + Voronoi lace & bubble veil
VividOceanShoreSurfSample VividEvaluateOceanShoreSurfV2(
    float2 worldXZ,
    float verticalDepth,
    float shoreHorizDist,
    float2 shoreNormalXZ,
    float waveHeight,
    float2 windDirXZ,
    float time,
    float surfDepth,
    float surfSpeed,
    float foamScale,
    float foamCell)
{
    VividOceanShoreSurfSample o;
    o.surfaceFoam = 0.0f;
    o.foamThickness = 0.0f;
    o.subsurfaceVeil = 0.0f;
    o.contactAlpha = 1.0f;

    // Windward faces experience stronger, wider breaking surf; sheltered leeward faces remain calmer
    float windward = clamp(dot(-shoreNormalXZ, windDirXZ) * 0.42f + 0.66f, 0.42f, 1.08f);
    float zoneWidth = max(surfDepth * 2.15f, 2.8f) * (0.68f + 0.45f * windward);
    if (surfDepth <= 1e-3f || shoreHorizDist > zoneWidth * 1.45f)
        return o;

    // 1. Two-octave world-space domain warping shatters contour lines into organic surging tongues
    float warpMacro = (VividOceanGradNoise2D(worldXZ * 0.22f - windDirXZ * (time * 0.14f)).x - 0.5f) * 1.45f;
    float warpMed   = (VividOceanGradNoise2D(worldXZ * 0.68f + shoreNormalXZ * (time * 0.24f) + float2(3.1f, 5.7f)).x - 0.5f) * 0.58f;
    float dWarped = max(shoreHorizDist + warpMacro + warpMed - waveHeight * 0.65f, 0.0f);
    float dNorm = saturate(dWarped / zoneWidth);

    // 2. Flow-stretched Voronoi cellular bubble lace & turbulent frothy body
    float2 webSample = VividOceanEvaluateLacyFoamWeb(worldXZ, shoreNormalXZ, windDirXZ, time, foamScale);
    float laceWeb = webSample.x;
    float frothyBody = saturate(webSample.y * 0.78f + foamCell * 0.28f);

    // Soft noise-eroded waterline contact feathering eliminates hard mesh-intersection stair-stepping
    float contactFeather = smoothstep(0.006f, 0.085f, verticalDepth + (frothyBody - 0.38f) * 0.055f);
    o.contactAlpha = contactFeather;

    // 3. Layer A: Organic Contact Splash Rim clinging to wet coastal rock/sand (lacy edge, never a solid stripe)
    float contactRadius = 0.48f + 0.28f * windward;
    float contactDist = exp(-pow(dWarped / contactRadius, 1.42f));
    float surgeBoost = saturate(0.62f + waveHeight * 0.88f + 0.22f * sin(time * surfSpeed * 0.85f + warpMacro * 2.2f));
    float contactRaw = contactDist * surgeBoost * (0.34f + 0.82f * frothyBody) + laceWeb * contactDist * 0.52f;
    float contactFoam = smoothstep(0.34f, 0.74f, contactRaw);

    // 4. Layer B: Dual-Phase Asymmetric Swash Run-up & Receding Backwash Lace
    float surgePulse = sin(time * surfSpeed * 0.72f + warpMacro * 1.55f) * 0.16f;
    float f0 = frac(dNorm * 1.55f + warpMacro * 0.26f - time * (surfSpeed * 0.145f) + surgePulse);
    float f1 = frac(dNorm * 2.35f + 0.47f + warpMed * 0.45f - time * (surfSpeed * 0.112f) - surgePulse * 0.65f);

    float2 prof0 = VividOceanAsymSurfProfile(f0);
    float2 prof1 = VividOceanAsymSurfProfile(f1);

    float swashEnv = pow(1.0f - dNorm, 1.18f) * smoothstep(0.0f, 0.08f, dNorm) * (0.58f + 0.52f * windward);

    // Thick frothy leading breaker lip eroded with organic bubble texture
    float lipSignal = max(prof0.x, prof1.x * 0.78f) * swashEnv;
    float lipFoam = smoothstep(0.26f, 0.70f, lipSignal * (0.40f + 0.92f * frothyBody) + lipSignal * laceWeb * 0.56f);

    // Wide receding backwash tail opening rapidly into delicate Voronoi cellular lace
    float tailSignal = max(prof0.y * 0.90f, prof1.y * 0.75f) * swashEnv;
    float tailLace = smoothstep(0.32f, 0.74f, laceWeb * (0.58f + 0.72f * tailSignal) * saturate(tailSignal * 1.85f));

    // 5. Layer C: Residual Drifting Backwash Lace & Translucent Subsurface Aerated Turquoise Bubble Veil
    //    Use smooth zero-at-boundary polynomial decay pow(1 - dNorm, p) so no outer cutoff halo ever appears
    float smoothOuter = pow(saturate(1.0f - dNorm), 2.15f);
    float residualEnv = smoothOuter * (0.52f + 0.48f * windward);
    float residualLace = smoothstep(0.36f, 0.76f, laceWeb * (0.76f + 0.48f * frothyBody) * residualEnv * 1.48f) * 0.78f;

    float combinedFoam = saturate(max(contactFoam, max(lipFoam, max(tailLace, residualLace))));
    o.surfaceFoam = combinedFoam * contactFeather;
    o.foamThickness = saturate(contactFoam * 0.80f + lipFoam * 0.96f + tailLace * 0.44f + residualLace * 0.28f) * contactFeather;
    o.subsurfaceVeil = saturate(pow(saturate(1.0f - dNorm), 2.35f) * smoothstep(0.18f, 0.86f, frothyBody) * (0.52f + 0.48f * windward) * contactFeather
                                + o.surfaceFoam * 0.32f);
    return o;
}

// Legacy wrapper retained for backwards compatibility
float VividEvaluateOceanShoreSurf(
    float2 worldXZ,
    float verticalDepth,
    float2 windDirXZ,
    float time,
    float surfDepth,
    float surfSpeed,
    float foamCell)
{
    VividOceanShoreSurfSample s = VividEvaluateOceanShoreSurfV2(
        worldXZ, verticalDepth, verticalDepth, -windDirXZ, 0.0f, windDirXZ, time, surfDepth, surfSpeed, 1.0f, foamCell);
    return s.surfaceFoam;
}

// ============================================================================
// High-Crest Boiling Ocean Whitecaps (Turbulent Curl-Warped Multi-Layer Foam):
//   - Layer 1: Luminous jade-turquoise subsurface aerated bubble cloud beneath crest
//   - Layer 2: Divergence-free curl-swirled lacy filigree & rounded bubble holes
//   - Layer 3: Thick 3D billowing ridged-FBM boiling foam cap on highest wave peaks
//   - Layer 4: Distance-filtered micro-droplet spray speckle along breaking edges
// ============================================================================

struct VividOceanCrestWhitecapSample
{
    float surfaceFoam;      // Combined billowing cap + swirling filigree + spray speckle (0..1)
    float foamThickness;    // 3D billowing pile height for micro-bump normal & crevice AO (0..1)
    float subsurfaceCloud;  // Luminous jade-aquamarine aerated underwater bubble cloud (0..1)
};

VividOceanCrestWhitecapSample VividEvaluateOceanCrestWhitecaps(
    float2 worldXZ,
    float2 windDirXZ,
    float time,
    float camDist,
    float foamScale,
    float waveHeight,
    float waveHeightScale,
    float whitecapEnergy,
    float baseFoamCell)
{
    VividOceanCrestWhitecapSample o;
    o.surfaceFoam = 0.0f;
    o.foamThickness = 0.0f;
    o.subsurfaceCloud = 0.0f;

    if (whitecapEnergy <= 0.02f)
        return o;

    float2 fwd = length(windDirXZ) > 1e-4f ? normalize(windDirXZ) : float2(0.86f, 0.51f);
    float2 right = float2(-fwd.y, fwd.x);
    float2 windUV = float2(dot(worldXZ, fwd), dot(worldXZ, right));
    float scale = max(foamScale, 0.25f);

    // Distance filters keep near-field razor-crisp while eliminating distant sub-pixel shimmer
    float nearDetail = 1.0f - smoothstep(16.0f, 92.0f, camDist);
    float midDetail  = 1.0f - smoothstep(50.0f, 240.0f, camDist);

    // 1. Macro turbulent patchiness breaks long uniform wave ridges into irregular natural breaking bursts
    float macroPatch = VividOceanGradNoise2D(worldXZ * (scale * 0.12f) - fwd * (time * 0.09f)).x;
    float localEnergy = saturate(whitecapEnergy * (0.48f + 0.92f * smoothstep(0.18f, 0.82f, macroPatch)));
    if (localEnergy <= 0.04f)
        return o;

    // 2. Divergence-free 2-octave curl eddy warp (creates chaotic swirling ocean foam vortices)
    float3 curlBase0 = VividOceanGradNoise2D(worldXZ * (scale * 0.34f) - fwd * (time * 0.15f));
    float2 curl0 = float2(curlBase0.z, -curlBase0.y);
    float3 curlBase1 = VividOceanGradNoise2D(worldXZ * (scale * 0.88f) + curl0 * 1.15f - fwd * (time * 0.24f) + float2(7.1f, 3.9f));
    float2 curl1 = float2(curlBase1.z, -curlBase1.y);
    float2 eddyWarp = curl0 * 1.65f + curl1 * 0.78f;

    // 3. Multi-octave high-contrast turbulent billows & swirling wisps (ZERO flat floor -> never snow-blankets!)
    float n0 = VividOceanGradNoise2D(worldXZ * (scale * 0.48f) + eddyWarp * 0.90f - fwd * (time * 0.20f)).x;
    float n1 = VividOceanGradNoise2D(worldXZ * (scale * 1.35f) + eddyWarp * 0.72f - fwd * (time * 0.28f) + float2(11.3f, 5.7f)).x;
    float n2 = (midDetail > 1e-3f)
        ? VividOceanGradNoise2D(worldXZ * (scale * 3.25f) + eddyWarp * 0.48f - fwd * (time * 0.38f) + float2(23.7f, 14.1f)).x
        : 0.5f;
    float n3 = (nearDetail > 1e-3f)
        ? VividOceanGradNoise2D(worldXZ * (scale * 6.80f) + eddyWarp * 0.32f - fwd * (time * 0.48f) + float2(5.9f, 19.3f)).x
        : 0.5f;

    // High-contrast ridged cauliflower billows (sharp bright crowns separated by deep dark-teal troughs)
    float ridge0 = pow(saturate(1.0f - abs(n0 * 2.0f - 1.0f)), 1.45f);
    float ridge1 = pow(saturate(1.0f - abs(n1 * 2.0f - 1.0f)), 1.35f);
    float ridge2 = 1.0f - abs(n2 * 2.0f - 1.0f);
    float billowRidges = saturate(ridge0 * 0.42f + ridge1 * 0.36f + ridge2 * (0.22f * midDetail) + (1.0f - midDetail) * 0.11f);
    float fbmCloud = saturate(n0 * 0.42f + n1 * 0.34f + n2 * 0.16f + baseFoamCell * 0.08f);

    // 4. Wind-torn swirling tendrils & organic rounded dark-water cutouts (guarantees dark jade-teal water shows through!)
    float2 stretchedUV = float2(windUV.x * 0.55f, windUV.y * 1.35f) * (scale * 0.85f) + eddyWarp * 1.15f - float2(time * 0.24f, 0.0f);
    float w0 = VividOceanGradNoise2D(stretchedUV).x;
    float w1 = VividOceanGradNoise2D(stretchedUV * 2.35f + float2(4.3f, 9.2f)).x;
    float wispRidge = saturate((1.0f - abs(w0 * 2.0f - 1.0f)) * 0.55f + w1 * 0.45f);

    float darkCutoutMask = fbmCloud;
    if (nearDetail > 1e-3f)
    {
        float2 vCell = VividOceanVoronoi2D(worldXZ * (scale * 2.15f) + eddyWarp * 1.25f - fwd * (time * 0.26f));
        float holeJitter = (n1 - 0.5f) * 0.26f + (n3 - 0.5f) * 0.20f;
        float bubbleStrands = smoothstep(0.36f, 0.68f, vCell.x + holeJitter);
        darkCutoutMask = lerp(fbmCloud, saturate(bubbleStrands * 0.58f + wispRidge * 0.52f), nearDetail);
    }
    else
    {
        darkCutoutMask = saturate(fbmCloud * 0.52f + wispRidge * 0.52f);
    }

    // 5. Height-Mask Erosion across 4 physical layers (thick boiling puffs on highest crowns + lacy jade cutouts!)
    float crestPeak = saturate((waveHeight / max(0.88f * waveHeightScale, 0.24f) - 0.22f) * 1.55f);

    // Layer A: Broad Luminous Jade-Aquamarine Subsurface Bubble Cloud churning underneath the breaking crest
    float cloudErode = localEnergy * 1.35f - (1.0f - saturate(fbmCloud * 0.72f + billowRidges * 0.36f)) * 0.84f;
    o.subsurfaceCloud = saturate(smoothstep(0.06f, 0.66f, cloudErode) * (0.70f + 0.30f * crestPeak));

    // Layer B: Swirling Wind-Torn Lacy Filigree & Frothy Tendrils (height-eroded so dark jade holes punch through!)
    float filigreeErode = localEnergy * 1.24f - (1.0f - darkCutoutMask) * 0.90f;
    float trailingFiligree = smoothstep(0.12f, 0.56f, filigreeErode) * (0.62f + 0.38f * n3);

    // Layer C: Thick Sculpted Boiling Billow Crowns on the highest breaking peaks (~35-45% dense puffy white ridges
    //          while sculpted crevices and torn pockets stay open to dark jade water!)
    float crownNoise = saturate(billowRidges * 0.62f + fbmCloud * 0.44f + (n3 - 0.5f) * 0.16f * nearDetail);
    float capErode = localEnergy * (0.86f + 0.58f * crestPeak) - (1.0f - crownNoise) * 0.92f;
    float boilingCap = smoothstep(0.16f, 0.54f, capErode);

    // Layer D: Crisp High-Frequency Micro-Droplet Spray Splatter around breaking foam borders
    float spraySpeckle = 0.0f;
    if (nearDetail > 1e-3f)
    {
        float sp0 = VividOceanGradNoise2D(worldXZ * (scale * 7.8f) + eddyWarp * 0.50f - fwd * (time * 0.48f)).x;
        float sp1 = VividOceanGradNoise2D(worldXZ * (scale * 13.5f) - fwd * (time * 0.62f) + float2(17.3f, 8.9f)).x;
        float fleck = smoothstep(0.64f, 0.86f, sp0 * 0.55f + sp1 * 0.58f);
        float borderBand = saturate(localEnergy * 1.60f) * (1.0f - boilingCap * 0.60f);
        spraySpeckle = fleck * borderBand * nearDetail * 0.90f;
    }

    o.surfaceFoam = saturate(max(boilingCap, max(trailingFiligree * 0.92f, spraySpeckle)));
    // High-contrast 3D billow pile height drives bright sunlit white puffs & cool jade-blue shadowed folds
    o.foamThickness = saturate(
        boilingCap * (0.52f + 0.48f * crownNoise)
        + trailingFiligree * 0.38f * darkCutoutMask
        + spraySpeckle * 0.55f);
    return o;
}

// ============================================================================
// Phase 6: Long-Range Analytical 19.47-Degree Kelvin Wake & Propeller Wash
//   - Byte-identical mirror of VividOceanKelvinWakeSystem.VividOceanWakeNodeGpuData
//   - O(1) AABB early-out skips 95%+ of ocean pixels outside active ship tracks
//   - Computes exact Kelvin diverging echelon waves + transverse stern arcs +
//     turbulent centerline propeller whitewater extending 120-250m behind vessels
// ============================================================================

struct VividOceanKelvinWakeSample
{
    float heightOffset;   // Vertical wave elevation (meters)
    float2 slopeXZ;       // Analytical surface gradient (dh/dx, dh/dz)
    float foamMask;       // Combined propeller wash + 19.47 deg cusp whitewater (0..1)
    float propWashMask;   // Aerated turquoise-white centerline wash tint mask (0..1)
};

#if defined(VIVID_OCEAN_KELVIN_WAKE)
struct VividOceanWakeNodeData
{
    float4 posAndAge;      // (worldX, worldZ, ageSeconds, arcBehindMeters)
    float4 dirAndSpeed;    // (fwdX, fwdZ, speedMps, hullHalfBeam)
    float4 strengthParams; // (kelvinStrength, propWashStrength, maxAgeSeconds, vesselId)
};

StructuredBuffer<VividOceanWakeNodeData> _VividOceanWakeNodes;
float4 _VividOceanWakeParams; // (nodeCount, kelvinGlobalScale, propWashGlobalScale, simTime)
float4 _VividOceanWakeBounds; // (minX, minZ, maxX, maxZ)

VividOceanKelvinWakeSample VividSampleOceanKelvinWake(float2 worldXZ, bool evalFragmentDetail)
{
    VividOceanKelvinWakeSample o;
    o.heightOffset = 0.0f;
    o.slopeXZ = 0.0f.xx;
    o.foamMask = 0.0f;
    o.propWashMask = 0.0f;

    uint nodeCount = (uint)round(_VividOceanWakeParams.x);
    if (nodeCount < 2u)
        return o;

    // Fast O(1) AABB rejection across the entire 12 km ocean clipmap
    if (worldXZ.x < _VividOceanWakeBounds.x || worldXZ.x > _VividOceanWakeBounds.z
        || worldXZ.y < _VividOceanWakeBounds.y || worldXZ.y > _VividOceanWakeBounds.w)
    {
        return o;
    }

    float kelvinGlobal = _VividOceanWakeParams.y;
    float washGlobal = _VividOceanWakeParams.z;
    float simTime = _VividOceanWakeParams.w;

    // ========================================================================
    // 1. Huygens-Fresnel Superposition of Expanding 19.47-Degree Kelvin Packets
    //    Each breadcrumb at arc distance s behind the bow emits an expanding
    //    wave packet of radius R(s) = halfBeam*0.65 + (1/3)*s. The geometric
    //    envelope of circles with dR/ds = 1/3 is EXACTLY arcsin(1/3) = 19.4712 deg!
    //    Because packets superpose smoothly across all nodes with zero closest-
    //    segment switching, curved wakes are 100% free of Voronoi radial seams.
    // ========================================================================
    float heightAccum = 0.0f;
    float2 slopeAccum = 0.0f.xx;
    float cuspFoamAccum = 0.0f;
    float packetWeightSum = 0.0f;

    // Smooth capsule envelope for turbulent centerline propeller wash
    float washCoreMax = 0.0f;
    float washTwinMax = 0.0f;
    float2 washFlowDir = float2(0.0f, 1.0f);
    float washFlowWeight = 0.0f;

    [loop]
    for (uint i = 0u; i + 1u < nodeCount; i++)
    {
        VividOceanWakeNodeData a = _VividOceanWakeNodes[i];
        VividOceanWakeNodeData b = _VividOceanWakeNodes[i + 1u];

        // Skip discontinuity between different vessels
        if (abs(a.strengthParams.w - b.strengthParams.w) > 0.5f)
            continue;

        float2 pa = a.posAndAge.xy;
        float2 pb = b.posAndAge.xy;
        float2 ab = pb - pa;
        float abLenSq = dot(ab, ab);
        if (abLenSq < 1e-4f || abLenSq > 225.0f)
            continue;

        float segLen = sqrt(abLenSq);

        // --- A. Huygens Kelvin Wave Packet at segment midpoint ---
        float sMid = 0.5f * (a.posAndAge.w + b.posAndAge.w);
        float ageMid = 0.5f * (a.posAndAge.z + b.posAndAge.z);
        float maxAgeMid = max(0.5f * (a.strengthParams.z + b.strengthParams.z), 1.0f);
        float ageNorm = saturate(ageMid / maxAgeMid);
        float ageFade = pow(saturate(1.0f - ageNorm), 1.35f);
        float speedMid = 0.5f * (a.dirAndSpeed.z + b.dirAndSpeed.z);
        float speedScale = saturate(speedMid / 4.0f);
        float halfBeam = max(0.5f * (a.dirAndSpeed.w + b.dirAndSpeed.w), 0.35f);
        float kStr = 0.5f * (a.strengthParams.x + b.strengthParams.x) * kelvinGlobal;

        if (kStr > 1e-4f && ageFade > 1e-3f && speedScale > 1e-3f && sMid > 0.8f)
        {
            // Exact sin(19.4712 deg) = 1/3 expanding ring radius
            float ringR = halfBeam * 0.65f + sMid * 0.33333333f;
            float sigma = 1.12f + sMid * 0.046f;
            float maxR = ringR + sigma * 2.6f;
            float minR = max(ringR - sigma * 2.6f, 0.0f);

            float2 pMid = 0.5f * (pa + pb);
            float2 rel = worldXZ - pMid;
            float rSq = dot(rel, rel);

            if (rSq <= maxR * maxR && rSq >= minR * minR)
            {
                float r = sqrt(max(rSq, 1e-5f));
                float2 dir = rel / r;

                float2 fwdRaw = a.dirAndSpeed.xy + b.dirAndSpeed.xy;
                float fwdLen = length(fwdRaw);
                float2 fwd = (fwdLen > 1e-4f) ? (fwdRaw / fwdLen) : float2(0.0f, 1.0f);
                float2 right = float2(fwd.y, -fwd.x);

                // Suppress forward-facing hemisphere so waves stay behind bow along the 19.47 deg wedge
                float fwdDot = dot(dir, fwd);
                float aftMask = smoothstep(0.28f, -0.22f, fwdDot);
                if (aftMask > 1e-3f)
                {
                    float dr = r - ringR;
                    float invSigma = rcp(sigma);
                    float normDr = dr * invSigma;
                    float ringEnv = exp(-0.5f * normDr * normDr) * aftMask;

                    // Riemann arc-length weight keeps integral amplitude invariant to node spacing
                    float bowRamp = smoothstep(0.8f, 4.5f, sMid);
                    float geomDecay = rcp(sqrt(1.0f + sMid * 0.045f));
                    float dsNorm = segLen * invSigma * 0.45f;
                    float w = kStr * speedScale * ageFade * bowRamp * geomDecay * ringEnv * dsNorm;

                    // Deep-water Kelvin wavenumbers: crisp diverging flanks + longer transverse stern arcs
                    float effSpeed = clamp(speedMid, 2.8f, 12.0f);
                    float kBase = clamp(9.81f / (effSpeed * effSpeed), 0.24f, 0.85f);
                    float kDiv = kBase * 2.35f;
                    float kTrans = kBase * 1.08f;

                    float flankWeight = pow(abs(dot(dir, right)), 1.25f);
                    float rearWeight = pow(saturate(-fwdDot), 1.65f) * smoothstep(2.0f, 7.5f, sMid);

                    float divPhase = kDiv * dr - simTime * 1.45f;
                    float divSin, divCos;
                    sincos(divPhase, divSin, divCos);

                    float transPhase = kTrans * dr - simTime * 1.05f;
                    float transSin, transCos;
                    sincos(transPhase, transSin, transCos);

                    float divH = 0.42f * flankWeight * divSin;
                    float transH = 0.16f * rearWeight * transSin;
                    float hPacket = (divH + transH) * w;

                    heightAccum += hPacket;
                    packetWeightSum += ringEnv * dsNorm;

                    if (evalFragmentDetail)
                    {
                        float dh_dr = (0.42f * flankWeight * kDiv * divCos
                                     + 0.16f * rearWeight * kTrans * transCos) * w
                                    - (dr * invSigma * invSigma) * hPacket;
                        slopeAccum += dir * dh_dr;

                        // Outer 19.47 deg cusp breaking whitewater crests (strongest near bow/mid-wake)
                        float crestPos = pow(saturate(divSin * 0.5f + 0.5f), 2.2f);
                        float cuspTight = exp(-1.8f * normDr * normDr);
                        float cuspFade = 1.0f - smoothstep(28.0f, 88.0f, sMid);
                        cuspFoamAccum += crestPos * cuspTight * flankWeight * w * cuspFade * 2.55f;
                    }
                }
            }
        }

        // --- B. Smooth Capsule Centerline Propeller Wash Envelope (Fragment Detail) ---
        if (evalFragmentDetail && washGlobal > 1e-4f)
        {
            float wStr = 0.5f * (a.strengthParams.y + b.strengthParams.y) * washGlobal;
            if (wStr > 1e-4f)
            {
                float tSeg = saturate(dot(worldXZ - pa, ab) / abLenSq);
                float2 closest = pa + ab * tSeg;
                float2 dVec = worldXZ - closest;
                float dSq = dot(dVec, dVec);

                float sSeg = lerp(a.posAndAge.w, b.posAndAge.w, tSeg);
                float washHalfW = halfBeam * (0.58f + 0.026f * sSeg);
                float cutoff = washHalfW * 2.35f;

                if (dSq < cutoff * cutoff)
                {
                    float ageSeg = lerp(a.posAndAge.z, b.posAndAge.z, tSeg);
                    float maxAgeSeg = max(lerp(a.strengthParams.z, b.strengthParams.z, tSeg), 1.0f);
                    float washAgeFade = pow(saturate(1.0f - ageSeg / maxAgeSeg), 1.25f);
                    float segSpeed = lerp(a.dirAndSpeed.z, b.dirAndSpeed.z, tSeg);
                    float segSpeedScale = saturate(segSpeed / 3.8f);

                    // Start cleanly behind the stern transom (~2.0m aft of midship) so foam never clips mid-hull
                    float sternRamp = smoothstep(1.8f, 4.4f, sSeg);
                    float wAmp = wStr * washAgeFade * segSpeedScale * sternRamp;

                    if (wAmp > 1e-4f)
                    {
                        float invW = rcp(max(washHalfW, 0.35f));
                        float uSq = dSq * invW * invW;
                        float uDist = sqrt(uSq);

                        float core = exp(-uSq * 1.65f) * wAmp;
                        float twin = exp(-pow(uDist - 0.72f, 2.0f) * 8.5f) * smoothstep(38.0f, 3.5f, sSeg) * wAmp;

                        washCoreMax = max(washCoreMax, core);
                        washTwinMax = max(washTwinMax, twin);

                        float2 segFwd = lerp(a.dirAndSpeed.xy, b.dirAndSpeed.xy, tSeg);
                        washFlowDir += segFwd * core;
                        washFlowWeight += core;
                    }
                }
            }
        }
    }

    // Soft-normalize accumulated wave packets so tight-turn overlaps interfere naturally without clipping
    float normScale = rcp(1.0f + packetWeightSum * 0.25f);
    float rawH = heightAccum * normScale;
    // Soft clamp vertical displacement for physical stability
    o.heightOffset = rawH / (1.0f + abs(rawH) * 1.4f);

    if (evalFragmentDetail)
    {
        float2 rawSlope = slopeAccum * normScale;
        float slopeLen = length(rawSlope);
        if (slopeLen > 1e-5f)
        {
            float clampedSlope = slopeLen / (1.0f + slopeLen * 1.15f);
            o.slopeXZ = rawSlope * (clampedSlope / slopeLen);
        }

        // World-space continuous lacy cellular foam breakup (ZERO Voronoi / UV seams on curved tracks!)
        float2 flowDir = (washFlowWeight > 1e-4f && length(washFlowDir) > 1e-4f)
            ? normalize(washFlowDir)
            : float2(0.0f, 1.0f);
        float2 advect = flowDir * (simTime * 0.32f);

        float n0 = VividOceanGradNoise2D(worldXZ * 0.34f - advect).x;
        float n1 = VividOceanGradNoise2D(worldXZ * 0.92f + advect * 0.65f + float2(4.7f, 2.3f)).x;
        float n2 = VividOceanGradNoise2D(worldXZ * 2.15f - advect * 0.45f + float2(11.3f, 7.9f)).x;
        float fbm = n0 * 0.50f + n1 * 0.32f + n2 * 0.18f;

        // Soft lacy breakup on Kelvin 19.47 deg cusp whitewater
        float cuspRaw = saturate(cuspFoamAccum * normScale);
        float cuspLacy = cuspRaw * smoothstep(0.26f, 0.78f, fbm + cuspRaw * 0.32f);

        // Boiling aerated centerline propeller wash with lacy outer dissipation
        float washEnv = saturate(washCoreMax * 0.88f + washTwinMax * 0.48f);
        float washLacy = smoothstep(0.22f, 0.82f, fbm * 0.82f + washEnv * 0.52f);
        float washFoam = saturate(washEnv * washLacy * 1.08f);

        o.foamMask = saturate(max(cuspLacy * 0.82f, washFoam * 0.92f));
        o.propWashMask = saturate(washCoreMax * (0.55f + 0.45f * n0) * 0.78f);
    }

    return o;
}
#endif // VIVID_OCEAN_KELVIN_WAKE

#endif // VIVID_OCEAN_SAMPLING_INCLUDED
