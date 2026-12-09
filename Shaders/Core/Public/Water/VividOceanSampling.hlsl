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
        o.whitecapMask = saturate(max(foldEnergy, foamAccum * _VividOceanCascadeParams.w));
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

    // Whitecap energy activates where waves compress/fold (J < threshold) and near tall crests
    float foldEnergy = saturate((whitecapThreshold - o.jacobian) / max(whitecapThreshold, 0.12f));
    float crestBoost = saturate((o.displacementWS.y / max(0.65f * hScale, 0.15f) - 0.35f) * 0.9f);
    o.whitecapMask = saturate(foldEnergy * (0.65f + 0.55f * crestBoost));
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

// Periodic onshore coastal surf / breaking swash bands driven by true vertical water depth.
float VividEvaluateOceanShoreSurf(
    float2 worldXZ,
    float verticalDepth,
    float2 windDirXZ,
    float time,
    float surfDepth,
    float surfSpeed,
    float foamCell)
{
    if (surfDepth <= 1e-3f || verticalDepth >= surfDepth * 1.25f)
        return 0.0f;

    float depthNorm = saturate(verticalDepth / max(surfDepth, 0.05f));
    float shoreEnvelope = (1.0f - depthNorm) * smoothstep(0.0f, 0.06f, depthNorm);

    // Noise-warped depth creates organic undulating onshore surf lines
    float warp = (VividOceanGradNoise2D(worldXZ * 0.24f - windDirXZ * (time * 0.12f)).x - 0.5f) * 0.55f;
    float wavePhase = (depthNorm + warp) * 14.5f - time * surfSpeed;
    float swashLine = pow(saturate(sin(wavePhase) * 0.5f + 0.5f), 4.0f);

    // Immediate lapping foam edge + rhythmic onshore surf bands
    float contactEdge = pow(saturate(1.0f - depthNorm * 3.2f), 2.0f);
    float rawSurf = saturate(swashLine * shoreEnvelope * 1.15f + contactEdge * 0.85f);
    return smoothstep(0.28f, 0.78f, rawSurf * (0.65f + 0.75f * foamCell));
}

#endif // VIVID_OCEAN_SAMPLING_INCLUDED
