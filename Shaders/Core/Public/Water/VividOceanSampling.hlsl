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
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Water/VividOceanShelter.hlsl"

struct VividOceanWaveSample
{
    float3 displacementWS;   // 3D Choppy displacement (Dx, Dy, Dz) in meters
    float2 slopeXZ;          // Analytical surface gradient (dh/dx, dh/dz)
    float jacobian;          // Horizontal folding determinant J (1 = flat, < 0.55 = breaking crest)
    float whitecapMask;      // Deep-sea whitecap foam energy (0..1)
    float trailingFoam;      // Persistent temporal FFT breaking foam trail (0..1)
    float subpixelSlopeVar;  // Total filtered sub-pixel slope variance for isotropic Specular AA
    float2 leadrSlopeVarXZ;  // Exact LEADR directional 2D slope variance (Var[Sx], Var[Sz]) for anisotropic GGX
    float surfaceFolding;    // Real-time signed horizontal compression (1 - J; >0 pinched crest, <0 stretched trough)
    float foamWaveHats;      // Large-wave-prioritized active breaking crest energy (1.0 / 0.5 / 0.25 / 0.125 weights)
    float foamEnergy;        // Cascade-coordinated diffused whitecap cloud energy (0..1)
};

float4 _VividOceanStormParams; // (stormIntensity, stormCrestJadeGlow, spectrumAmpScale, 0)
Texture2D<float4> _VividOceanWhitecapMaskMap; // Clean-room 1024x1024 BC7 RGBA composite open-sea whitecap mask
SamplerState sampler_VividOceanWhitecapMaskMap;

#if defined(VIVID_OCEAN_FFT_CASCADES)
Texture2DArray<float4> _VividOceanDisplacementArray; // (Dx, Dy, Dz, TemporalFoam) — Trilinear + Aniso 8x + full Mip Chain
SamplerState sampler_VividOceanDisplacementArray;
Texture2DArray<float4> _VividOceanDerivativesArray;  // (dDy/dx, dDy/dz, dDx/dx, dDz/dz) — Trilinear + Aniso 8x + full Mip Chain
SamplerState sampler_VividOceanDerivativesArray;
Texture2DArray<float4> _VividOceanSlopeMomentsArray; // LEADR (Sx, Sz, Sx^2, Sz^2) — Trilinear + Aniso 8x + full Mip Chain
SamplerState sampler_VividOceanSlopeMomentsArray;
Texture2DArray<float4> _VividOceanOrbitalArray;      // (Dx, Dz, dDx/dt, dDz/dt) per unit amplitude, choppiness excluded — mip 0 only
float4 _VividOceanCascadePatchSizes;                 // (L0, L1, L2, L3) meters
float4 _VividOceanCascadeParams;                     // (choppiness, cascadeCount, windSpeed, foamScale)
#endif

#if defined(VIVID_OCEAN_SHORE_FIELD)
Texture2D<float4> _VividOceanShoreFieldMap;       // (shoreDistMeters, trueVerticalDepthMeters, shoreNormalX, shoreNormalZ)
Texture2D<float>  _VividOceanShoreSmoothDepthMap; // Cliff-protected separable smooth seabed depth (meters)
float4 _VividOceanShoreFieldParams;               // (originMinX, originMinZ, invWorldSize, worldSize)
float4 _VividOceanShoreDepthAttenParams;          // (strength, minVerticalRetention, chopExponent, wavelengthRatio)

bool VividOceanTrySampleShoreField(
    float2 worldXZ,
    out float shoreDistMeters,
    out float trueVerticalDepth,
    out float2 shoreNormalXZ)
{
    float2 uv = (worldXZ - _VividOceanShoreFieldParams.xy) * _VividOceanShoreFieldParams.z;
    if (uv.x > 0.02f && uv.x < 0.98f && uv.y > 0.02f && uv.y < 0.98f)
    {
        float4 sf = _VividOceanShoreFieldMap.SampleLevel(sampler_LinearClamp, uv, 0.0f);
        shoreDistMeters = max(sf.x, 0.0f);
        trueVerticalDepth = max(sf.y, 0.0f);
        float2 n = sf.zw;
        float nLen = length(n);
        shoreNormalXZ = (nLen > 1e-3f) ? (n / nLen) : float2(0.0f, 1.0f);
        return true;
    }

    shoreDistMeters = 100.0f;
    trueVerticalDepth = 40.0f;
    shoreNormalXZ = float2(0.0f, 1.0f);
    return false;
}

bool VividOceanTrySampleSmoothDepth(float2 worldXZ, out float smoothDepthMeters)
{
    float2 uv = (worldXZ - _VividOceanShoreFieldParams.xy) * _VividOceanShoreFieldParams.z;
    if (uv.x > 0.02f && uv.x < 0.98f && uv.y > 0.02f && uv.y < 0.98f)
    {
        smoothDepthMeters = max(_VividOceanShoreSmoothDepthMap.SampleLevel(sampler_LinearClamp, uv, 0.0f), 0.0f);
        return true;
    }

    smoothDepthMeters = -1.0f;
    return false;
}

// Per-cascade physical finite-depth attenuation driven by linear Airy dispersion sqrt(tanh(k_c * d)):
//   - Long deep-water swells (L0, L1) feel the rising seabed early and smoothly subside on shallow beaches
//   - Short wind ripples (L2, L3) remain crisp and active right into the shallow turquoise bay
//   - Deep open sea (kd >= 2.0) saturates identically to 1.0 for bit-exact open-sea zero regression
void VividOceanCascadeDepthAttenuation(float smoothDepth, float patchSize, out float attenY, out float attenXZ)
{
    attenY = 1.0f;
    attenXZ = 1.0f;
    float strength = _VividOceanShoreDepthAttenParams.x;
    if (smoothDepth < 0.0f || strength <= 1e-4f)
        return;

    float blend = saturate(strength);
    float depthScale = rcp(max(strength, 1.0f));
    float minVert = saturate(_VividOceanShoreDepthAttenParams.y);
    float chopExp = max(_VividOceanShoreDepthAttenParams.z, 1.0f);
    float wlRatio = max(_VividOceanShoreDepthAttenParams.w, 0.15f);

    float lambdaC = max(patchSize * wlRatio, 0.5f);
    float kC = 6.2831853f / lambdaC;
    float kd = kC * max(smoothDepth * depthScale, 0.02f);
    // For kd >= 1.61, sqrt(tanh(kd)) / 0.96 >= 1.0008 -> physAtten saturates identically to 1.0.
    if (kd >= 1.61f)
        return;

    float physAtten = saturate(sqrt(tanh(kd)) * (1.0f / 0.96f));
    float targetY = lerp(minVert, 1.0f, physAtten);
    attenY = lerp(1.0f, targetY, blend);
    float targetXZ = pow(max(targetY, 1e-4f), chopExp);
    attenXZ = lerp(1.0f, targetXZ, blend);
}
#endif

// Smooth per-wavelength distance attenuation so distant waves never alias on coarse Clipmap rings.
float VividOceanWavelengthFade(float camDist, float wavelength, float fadeFactor)
{
    float startDist = wavelength * max(fadeFactor, 1.5f);
    float endDist = startDist * 3.2f;
    return 1.0f - smoothstep(startDist, endDist, camDist);
}

#if defined(VIVID_OCEAN_FFT_CASCADES)
VividOceanWaveSample VividSampleOceanFftCascadesGrad(
    float3 worldPos,
    float camDist,
    float amplitudeScale,
    float choppinessScale,
    float whitecapThreshold,
    bool fragmentDetail,
    bool useAnisoGrad,
    float2 dWorldXZ_dx,
    float2 dWorldXZ_dy)
{
    VividOceanWaveSample o;
    o.displacementWS = 0.0f.xxx;
    o.slopeXZ = 0.0f.xx;
    o.jacobian = 1.0f;
    o.whitecapMask = 0.0f;
    o.trailingFoam = 0.0f;
    o.subpixelSlopeVar = 0.0f;
    o.leadrSlopeVarXZ = 0.0f.xx;
    o.surfaceFolding = 0.0f;
    o.foamWaveHats = 0.0f;
    o.foamEnergy = 0.0f;

    float patchSizes[4] = {
        max(_VividOceanCascadePatchSizes.x, 0.5f),
        max(_VividOceanCascadePatchSizes.y, 0.5f),
        max(_VividOceanCascadePatchSizes.z, 0.5f),
        max(_VividOceanCascadePatchSizes.w, 0.5f)
    };

    int cascadeCount = clamp((int)round(_VividOceanCascadeParams.y), 1, 4);
    float lambda = max(_VividOceanCascadeParams.x * choppinessScale, 0.0f);
    float swellScale = VividOceanSwellScale(worldPos.xz);
    amplitudeScale *= swellScale;
    float ampSq = amplitudeScale * amplitudeScale;
    float2 rawSlope = 0.0f.xx;
    float dDxDx = 0.0f;
    float dDzDz = 0.0f;
    float foamAccum = 0.0f;
    float2 leadrVar = 0.0f.xx;
    float cascadeFold[4] = { 0.0f, 0.0f, 0.0f, 0.0f };
    float cascadeFoam[4] = { 0.0f, 0.0f, 0.0f, 0.0f };

    // Vertex skips finest micro-chop cascade (c == 3) which sits below Clipmap vertex spacing
    int maxCascade = fragmentDetail ? cascadeCount : min(cascadeCount, 3);

    float dispTexResSq = 65536.0f;
    if (fragmentDetail && useAnisoGrad)
    {
        uint dispW, dispH, dispSlices;
        _VividOceanDisplacementArray.GetDimensions(dispW, dispH, dispSlices);
        dispTexResSq = (float)max(dispW * dispH, 1u);
    }

    float smoothBedDepth = -1.0f;
    #if defined(VIVID_OCEAN_SHORE_FIELD)
    if (_VividOceanShoreDepthAttenParams.x > 1e-4f)
    {
        float sampledDepth;
        if (VividOceanTrySampleSmoothDepth(worldPos.xz, sampledDepth))
            smoothBedDepth = sampledDepth;
    }
    #endif

    [unroll]
    for (int c = 0; c < 4; c++)
    {
        if (c >= maxCascade)
            break;

        float L = patchSizes[c];
        float invL = rcp(L);
        float2 uv = worldPos.xz * invL;

        float depthAttenY = 1.0f;
        float depthAttenXZ = 1.0f;
        #if defined(VIVID_OCEAN_SHORE_FIELD)
        if (smoothBedDepth >= 0.0f)
            VividOceanCascadeDepthAttenuation(smoothBedDepth, L, depthAttenY, depthAttenXZ);
        #endif
        float depthVarScale = depthAttenY * depthAttenY;

        // With full hardware Mipmaps + Aniso 8x + LEADR, cascades stay alias-free much further than mip-0 sampling;
        // smooth far-horizon fade prevents popping while exact 1x1 top-mip moments preserve total roughness energy.
        float dispFade = VividOceanWavelengthFade(camDist, L, (c == 0) ? 10.0f : 4.2f);
        float normFade = fragmentDetail ? VividOceanWavelengthFade(camDist, L, (c == 0) ? 24.0f : 11.0f) : 0.0f;

        if (dispFade > 1e-3f || normFade > 1e-3f)
        {
            float2 uvDx = dWorldXZ_dx * invL;
            float2 uvDy = dWorldXZ_dy * invL;

            // Displacement/TemporalFoam never drive surface normals; isotropic trilinear SampleLevel avoids
            // 4x Aniso-8x RGBA16F texture fetches while keeping full Aniso-8x SampleGrad on Derivatives & LEADR Moments.
            float maxGradSq = max(dot(uvDx, uvDx), dot(uvDy, uvDy));
            float gradTexelSq = maxGradSq * dispTexResSq;
            float4 disp;
            if (fragmentDetail && useAnisoGrad)
            {
                float dispLod = 0.5f * log2(max(gradTexelSq, 1.0f));
                disp = _VividOceanDisplacementArray.SampleLevel(sampler_VividOceanDisplacementArray, float3(uv, (float)c), dispLod);
            }
            else
            {
                disp = _VividOceanDisplacementArray.SampleLevel(sampler_VividOceanDisplacementArray, float3(uv, (float)c), 0.0f);
            }
            if (dispFade > 1e-3f)
                o.displacementWS += float3(disp.x * (lambda * depthAttenXZ), disp.y * depthAttenY, disp.z * (lambda * depthAttenXZ)) * (amplitudeScale * dispFade);

            if (normFade > 1e-3f)
            {
                float4 deriv = useAnisoGrad
                    ? _VividOceanDerivativesArray.SampleGrad(sampler_VividOceanDerivativesArray, float3(uv, (float)c), uvDx, uvDy)
                    : _VividOceanDerivativesArray.SampleLevel(sampler_VividOceanDerivativesArray, float3(uv, (float)c), 0.0f);
                float cDxDx = deriv.z * (lambda * depthAttenXZ * amplitudeScale * normFade);
                float cDzDz = deriv.w * (lambda * depthAttenXZ * amplitudeScale * normFade);
                rawSlope += deriv.xy * (amplitudeScale * depthAttenY * normFade);
                dDxDx += cDxDx;
                dDzDz += cDzDz;
                float cFoam = disp.a * normFade * smoothstep(0.18f, 0.85f, depthAttenY);
                foamAccum = max(foamAccum, cFoam);
                cascadeFold[c] = 1.0f - (1.0f + cDxDx) * (1.0f + cDzDz);
                cascadeFoam[c] = cFoam;

                // Exact LEADR directional slope variance from hardware-filtered (E[Sx], E[Sz], E[Sx^2], E[Sz^2]).
                // Skip fetching SlopeMoments when hardware strictly samples mip 0 (gradTexelSq <= 0.25) and normFade == 1,
                // where sub-texel variance E[S^2]-E[S]^2 is identically zero (saves 1-3 Aniso-8x RGBA16F taps near camera).
                if (!useAnisoGrad || gradTexelSq > 0.25f || normFade < 0.999f)
                {
                    float4 mom = useAnisoGrad
                        ? _VividOceanSlopeMomentsArray.SampleGrad(sampler_VividOceanSlopeMomentsArray, float3(uv, (float)c), uvDx, uvDy)
                        : _VividOceanSlopeMomentsArray.SampleLevel(sampler_VividOceanSlopeMomentsArray, float3(uv, (float)c), 0.0f);
                    float2 mipVar = max(mom.zw - mom.xy * mom.xy, 0.0f.xx);
                    // Any residual resolved slope energy attenuated by normFade transfers smoothly into LEADR variance
                    float2 fadedSlopeEnergy = (mom.xy * mom.xy) * saturate(1.0f - normFade);
                    leadrVar += (mipVar + fadedSlopeEnergy) * (ampSq * depthVarScale);
                }
            }
        }
        else if (fragmentDetail)
        {
            // Far horizon: fetch single cached 1x1 top-mip LEADR second moments so directional roughness stays 100% energy-conserving
            float4 topMom = _VividOceanSlopeMomentsArray.SampleLevel(sampler_VividOceanSlopeMomentsArray, float3(0.5f, 0.5f, (float)c), 8.0f);
            leadrVar += max(topMom.zw - topMom.xy * topMom.xy, 0.0f.xx) * (ampSq * depthVarScale);
        }
    }

    if (fragmentDetail)
    {
        // Exact Trochoidal choppy slope correction: dh / d(x + lambda * Dx)
        float jxx = 1.0f + dDxDx;
        float jzz = 1.0f + dDzDz;
        o.slopeXZ = float2(rawSlope.x / max(jxx, 0.38f), rawSlope.y / max(jzz, 0.38f));
        o.jacobian = jxx * jzz;
        o.leadrSlopeVarXZ = min(leadrVar, 1.25f.xx);
        o.subpixelSlopeVar = 0.5f * (o.leadrSlopeVarXZ.x + o.leadrSlopeVarXZ.y);

        // Strict Jacobian-gated wave breaking: calm non-folding swells (J >= whitecapThreshold) stay 100% foam-free;
        // tall crest elevation amplifies breaking energy ONLY after horizontal folding triggers (J < whitecapThreshold).
        // In storm regimes (_VividOceanStormParams.x > 0), persistent trailing foam survives down wave backs & troughs.
        float stormT = saturate(_VividOceanStormParams.x);
        float foldDenom = max(abs(whitecapThreshold) + 0.38f, 0.38f);
        float foldEnergy = saturate((whitecapThreshold - o.jacobian) / foldDenom);
        float crestHeightNorm = saturate((o.displacementWS.y / max(0.90f * amplitudeScale, 0.25f) - 0.26f) * 1.55f);
        float crestAmp = 0.42f + 1.05f * crestHeightNorm;
        float instantBreak = saturate(foldEnergy * crestAmp);

        float calmElevGate = saturate(o.displacementWS.y * 0.78f + 0.32f);
        float stormElevGate = 0.46f + 0.54f * saturate(o.displacementWS.y * 0.26f + 0.56f);
        float elevGate = lerp(calmElevGate, stormElevGate, stormT);
        float trailingFoam = saturate(foamAccum * swellScale * _VividOceanCascadeParams.w * elevGate);
        o.trailingFoam = trailingFoam;
        o.whitecapMask = saturate(max(instantBreak, trailingFoam));

        // Dual-track WaveWorks-inspired cascade foam outputs (0 extra VRAM):
        //   1) surfaceFolding : real-time signed compression (>0 pinched crests, <0 stretched troughs)
        //   2) foamWaveHats   : large-wave-prioritized active breaking crowns gated by true surface folding
        //   3) foamEnergy     : cascade-coordinated diffused foam cloud energy with true 0.7/sqrt(L_prev/L_cur) attenuation
        o.surfaceFolding = clamp(1.0f - o.jacobian, -1.5f, 2.5f);

        float hatFoldSum = max(cascadeFold[0], 0.0f) * 0.55f
                         + ((maxCascade > 1) ? max(cascadeFold[1], 0.0f) * 0.62f : 0.0f)
                         + ((maxCascade > 2) ? max(cascadeFold[2], 0.0f) * 0.36f : 0.0f)
                         + ((maxCascade > 3) ? max(cascadeFold[3], 0.0f) * 0.18f : 0.0f);
        float hatBreakGate = smoothstep(whitecapThreshold + 0.14f, whitecapThreshold - 0.24f, o.jacobian);
        float hatBase = max(hatFoldSum * 1.25f, max(o.surfaceFolding, 0.0f) * 0.80f) * (0.28f + 0.72f * hatBreakGate);
        o.foamWaveHats = max(hatBase * (0.45f + 0.78f * crestHeightNorm) * swellScale, 0.0f);

        float coarseFoam = cascadeFoam[0];
        float midFoam = (maxCascade > 1) ? cascadeFoam[1] : 0.0f;
        float fineFoam = (maxCascade > 2) ? cascadeFoam[2] : 0.0f;
        float microFoam = (maxCascade > 3) ? cascadeFoam[3] : 0.0f;

        // True WaveWorks scale-ratio step attenuation (0.7 / sqrt(L_prev / L_cur)) + multiplicative
        // fine-on-coarse coordination so 250m swells never bloat into solid white horizon slabs.
        float ratio01 = sqrt(max(patchSizes[0] / max(patchSizes[1], 0.5f), 1.0f));
        float ratio12 = sqrt(max(patchSizes[1] / max(patchSizes[2], 0.5f), 1.0f));
        float atten0 = clamp(0.70f / ratio01, 0.28f, 0.58f);
        float atten1 = clamp(0.70f / ratio12 + 0.30f, 0.52f, 0.80f);
        float fineMix = max(fineFoam, microFoam * 0.85f);
        float coarseCoordinated = coarseFoam * lerp(0.32f, 0.95f, saturate(midFoam * 1.65f + fineMix * 0.85f)) * atten0;
        float midCoordinated = midFoam * (0.74f + 0.34f * fineMix) * atten1;
        float coordinatedFoam = max(coarseCoordinated, max(midCoordinated, fineMix * 0.90f));
        float diffusedCloud = saturate(coordinatedFoam * swellScale * _VividOceanCascadeParams.w * elevGate);
        o.foamEnergy = saturate(max(instantBreak * 0.90f, diffusedCloud));
    }
    return o;
}

VividOceanWaveSample VividSampleOceanFftCascades(
    float3 worldPos,
    float camDist,
    float amplitudeScale,
    float choppinessScale,
    float whitecapThreshold,
    bool fragmentDetail)
{
    return VividSampleOceanFftCascadesGrad(
        worldPos,
        camDist,
        amplitudeScale,
        choppinessScale,
        whitecapThreshold,
        fragmentDetail,
        false,
        0.0f.xx,
        0.0f.xx);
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
    o.trailingFoam = 0.0f;
    o.subpixelSlopeVar = 0.0f;
    o.leadrSlopeVarXZ = 0.0f.xx;
    o.surfaceFolding = 0.0f;
    o.foamWaveHats = 0.0f;
    o.foamEnergy = 0.0f;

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

    // Strict Jacobian-gated wave breaking amplified by tall wave crests (zero whitecaps on calm non-folding swells)
    float foldDenom = max(abs(whitecapThreshold) + 0.38f, 0.38f);
    float foldEnergy = saturate((whitecapThreshold - o.jacobian) / foldDenom);
    float crestHeightNorm = saturate((o.displacementWS.y / max(0.85f * hScale, 0.20f) - 0.26f) * 1.50f);
    o.whitecapMask = saturate(foldEnergy * (0.45f + 1.05f * crestHeightNorm));
    o.leadrSlopeVarXZ = o.subpixelSlopeVar.xx;
    o.surfaceFolding = clamp(1.0f - o.jacobian, -1.5f, 2.5f);
    o.foamWaveHats = saturate(o.whitecapMask * 0.95f);
    o.foamEnergy = o.whitecapMask;
    return o;
}

// Fragment-precision entry point with hardware Aniso 8x Trilinear Mipmap + LEADR slope moments.
VividOceanWaveSample VividSampleOceanWavesGrad(
    float3 worldPos,
    float time,
    float camDist,
    float2 windDirXZ,
    float waveHeightScale,
    float choppiness,
    float waveSpeedScale,
    float whitecapThreshold,
    float2 dWorldXZ_dx,
    float2 dWorldXZ_dy)
{
    #if defined(VIVID_OCEAN_FFT_CASCADES)
        return VividSampleOceanFftCascadesGrad(
            worldPos,
            camDist,
            waveHeightScale,
            choppiness,
            whitecapThreshold,
            true,
            true,
            dWorldXZ_dx,
            dWorldXZ_dy);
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
            true);
    #endif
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

// Linear-theory horizontal motion of free-surface particles from the FFT cascades (choppiness
// lambda = 1, the physical excursion). offsetXZ is the excursion about the mean position in
// metres and velocityXZ its time derivative, the surface orbital velocity in m/s. Both are
// deep-water values; the caller applies any finite-depth growth. The finest cascade is skipped
// like the vertex displacement, so the motion matches the rendered swell.
void VividSampleOceanOrbitalMotion(float2 worldXZ, float amplitudeScale, out float2 offsetXZ, out float2 velocityXZ)
{
    offsetXZ = 0.0f.xx;
    velocityXZ = 0.0f.xx;
    #if defined(VIVID_OCEAN_FFT_CASCADES)
    float4 patchSizes = max(_VividOceanCascadePatchSizes, 0.5f.xxxx);
    int cascadeCount = min(clamp((int)round(_VividOceanCascadeParams.y), 1, 4), 3);
    float smoothBedDepth = -1.0f;
    #if defined(VIVID_OCEAN_SHORE_FIELD)
    if (_VividOceanShoreDepthAttenParams.x > 1e-4f)
    {
        float sampledDepth;
        if (VividOceanTrySampleSmoothDepth(worldXZ, sampledDepth))
            smoothBedDepth = sampledDepth;
    }
    #endif
    [unroll]
    for (int c = 0; c < 3; c++)
    {
        if (c >= cascadeCount)
            break;
        float depthAttenY = 1.0f;
        float depthAttenXZ = 1.0f;
        #if defined(VIVID_OCEAN_SHORE_FIELD)
        VividOceanCascadeDepthAttenuation(smoothBedDepth, patchSizes[c], depthAttenY, depthAttenXZ);
        #endif
        float4 orbital = _VividOceanOrbitalArray.SampleLevel(sampler_LinearRepeat,
            float3(worldXZ * rcp(patchSizes[c]), (float)c), 0.0f);
        offsetXZ += orbital.xy * depthAttenY;
        velocityXZ += orbital.zw * depthAttenY;
    }
    float amplitude = max(amplitudeScale, 0.0f) * VividOceanSwellScale(worldXZ);
    offsetXZ *= amplitude;
    velocityXZ *= amplitude;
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

// Value-only C2 quintic 2D gradient noise (bit-identical to VividOceanGradNoise2D(p).x, skipping analytic gradient ALU).
float VividOceanGradNoise2DVal(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    float2 u = f * f * f * (f * (f * 6.0f - 15.0f) + 10.0f);

    float2 ga = VividOceanGradHash22(i + float2(0.0f, 0.0f));
    float2 gb = VividOceanGradHash22(i + float2(1.0f, 0.0f));
    float2 gc = VividOceanGradHash22(i + float2(0.0f, 1.0f));
    float2 gd = VividOceanGradHash22(i + float2(1.0f, 1.0f));

    float va = dot(ga, f);
    float vb = dot(gb, f - float2(1.0f, 0.0f));
    float vc = dot(gc, f - float2(0.0f, 1.0f));
    float vd = dot(gd, f - float2(1.0f, 1.0f));

    float k0 = va;
    float k1 = vb - va;
    float k2 = vc - va;
    float k3 = va - vb - vc + vd;
    float val = k0 + k1 * u.x + k2 * u.y + k3 * u.x * u.y;
    return val * 0.5f + 0.5f;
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
    [branch]
    if (fadeNear > 1e-3f && strength > 1e-4f)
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
// When needCellOutput is false and evalWindStreaks is true, evaluates the 2 streak octaves first and
// early-exits bit-identically whenever the streak envelope is zero (~75% of open ocean pixels), skipping c0..c2.
float VividEvaluateOceanWhitecapPatternConditional(
    float2 worldXZ,
    float2 windDirXZ,
    float time,
    float foamScale,
    bool evalWindStreaks,
    out float windStreaks,
    bool needCellOutput = true)
{
    float2 fwd = length(windDirXZ) > 1e-4f ? normalize(windDirXZ) : float2(0.86f, 0.51f);
    float2 right = float2(-fwd.y, fwd.x);
    float2 windUV = float2(dot(worldXZ, fwd), dot(worldXZ, right));

    windStreaks = 0.0f;
    float streakEnv = 0.0f;
    if (evalWindStreaks)
    {
        float2 streakSpace = float2(windUV.x * 0.22f, windUV.y * 1.0f);
        float s0 = VividOceanGradNoise2DVal(streakSpace * (foamScale * 0.30f) - float2(time * 0.14f, 0.0f));
        float s1 = VividOceanGradNoise2DVal(streakSpace * (foamScale * 0.68f) - float2(time * 0.24f, 5.2f));
        streakEnv = smoothstep(0.58f, 0.88f, s0 * 0.65f + s1 * 0.35f);
        if (!needCellOutput && streakEnv <= 0.0f)
            return 0.0f;
    }

    const float2x2 rotA = float2x2( 0.8660f,  0.5000f, -0.5000f,  0.8660f);
    const float2x2 rotB = float2x2(-0.5000f,  0.8660f, -0.8660f, -0.5000f);

    // Rotated multi-scale organic whitecap froth (zero lattice lines)
    float c0 = VividOceanGradNoise2DVal(windUV * (foamScale * 0.38f) - float2(time * 0.24f, 0.0f));
    float c1 = VividOceanGradNoise2DVal(mul(rotA, windUV * (foamScale * 0.96f)) - float2(time * 0.18f, 0.12f) + 11.4f);
    float c2 = VividOceanGradNoise2DVal(mul(rotB, windUV * (foamScale * 2.40f)) - float2(time * 0.34f, -0.15f) + 37.9f);
    float cell = saturate(c0 * 0.44f + c1 * 0.36f + c2 * 0.20f);

    if (evalWindStreaks)
        windStreaks = streakEnv * smoothstep(0.36f, 0.78f, cell);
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
//   - Priority 1: World-space 2D JFA Coastal Shore Field (VIVID_OCEAN_SHORE_FIELD)
//                 100% view-independent horizontal shore distance, true seabed depth & 360-deg outward normal
// ============================================================================
//   - Priority 1: World-Space 2D JFA Coastal Shore Field (declared near top of file)
//   - Priority 2: Optional 3D GlobalSDF horizontal shore distance & normal (VIVID_OCEAN_GLOBAL_SDF_SHORE)
//   - Priority 3: Smooth compressive vertical-depth fallback outside shore field coverage
//   - Dual-octave organic bubble-hole lace web + Three-layer asymmetric Swash/Backwash + Subsurface Bubble Veil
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

// Evaluates distortion-free world-space coastal foam structure at meso & micro scales:
//   x = clumpDensity : structured multi-scale frothy foam clumps with flow elongation
//   y = filamentWeb  : crisp lacy Voronoi (F2-F1) cell-wall web + 7-tap flow-oriented LIC ribbons/filaments
//   z = poreCutout   : crisp multi-scale open-water bubble holes (F1) + flow-ripped shear rifts (0 = open water, 1 = foam)
//   w = microMottle  : high-frequency bubble-pile height/luminance mottling & ragged boundary perturbation
float4 VividOceanSampleCoastalFlowFoam(
    float2 posXZ,
    float2 flowDir,
    float shearStrength,
    float curlStrength,
    float scale,
    float nearDetail)
{
    const float2x2 rot1 = float2x2( 0.8090f,  0.5878f, -0.5878f,  0.8090f);
    const float2x2 rot2 = float2x2(-0.3090f,  0.9511f, -0.9511f, -0.3090f);

    float invScale = rcp(max(scale, 0.35f));

    // Divergence-free multi-scale curl warp: bends foam into recirculation hooks & leeward vortex curls
    // while keeping coordinates strictly bounded in invariant world XZ (ZERO radial comb distortion!)
    float3 w0 = VividOceanGradNoise2D(posXZ * (scale * 0.30f));
    float3 w1 = VividOceanGradNoise2D(posXZ * (scale * 0.85f) + float2(11.3f, 5.7f));
    float2 curl0 = float2(w0.z, -w0.y);
    float2 curl1 = float2(w1.z, -w1.y);
    float warpAmp = lerp(0.28f, 0.92f, saturate(curlStrength)) * invScale;
    float2 p = posXZ + (curl0 * 0.72f + curl1 * 0.28f) * warpAmp;

    // 7-tap Line Integral Convolution (LIC) strictly along local flowDir (bounded local offset):
    // creates unmistakable long sheared flank ribbons & curved trailing filaments without any UV seam.
    float licSpan = lerp(0.14f, 0.68f, saturate(shearStrength)) * invScale;
    float2 licStep = flowDir * (licSpan * 0.3333f);

    float rM3 = 1.0f - abs(VividOceanGradNoise2D((p - licStep * 3.0f) * (scale * 1.48f) + float2(3.1f, 8.7f)).x * 2.0f - 1.0f);
    float rM2 = 1.0f - abs(VividOceanGradNoise2D((p - licStep * 2.0f) * (scale * 1.48f) + float2(3.1f, 8.7f)).x * 2.0f - 1.0f);
    float rM1 = 1.0f - abs(VividOceanGradNoise2D((p - licStep)        * (scale * 1.48f) + float2(3.1f, 8.7f)).x * 2.0f - 1.0f);
    float r0  = 1.0f - abs(VividOceanGradNoise2D( p                   * (scale * 1.48f) + float2(3.1f, 8.7f)).x * 2.0f - 1.0f);
    float rP1 = 1.0f - abs(VividOceanGradNoise2D((p + licStep)        * (scale * 1.48f) + float2(3.1f, 8.7f)).x * 2.0f - 1.0f);
    float rP2 = 1.0f - abs(VividOceanGradNoise2D((p + licStep * 2.0f) * (scale * 1.48f) + float2(3.1f, 8.7f)).x * 2.0f - 1.0f);
    float rP3 = 1.0f - abs(VividOceanGradNoise2D((p + licStep * 3.0f) * (scale * 1.48f) + float2(3.1f, 8.7f)).x * 2.0f - 1.0f);
    float ridgedLic = r0 * 0.24f + (rM1 + rP1) * 0.19f + (rM2 + rP2) * 0.12f + (rM3 + rP3) * 0.07f;
    float flowFilaments = smoothstep(0.48f, 0.84f, ridgedLic);

    // 3-tap flow-elongated meso foam clumps (blocks & lobes stretch naturally along flowDir)
    float cM = VividOceanGradNoise2D((p - licStep * 1.8f) * (scale * 0.88f)).x;
    float c0 = VividOceanGradNoise2D( p                   * (scale * 0.88f)).x;
    float cP = VividOceanGradNoise2D((p + licStep * 1.8f) * (scale * 0.88f)).x;
    float flowClump = c0 * 0.44f + (cM + cP) * 0.28f;

    // High-frequency crisp bubble grain (attenuated gently in far field to prevent shimmer)
    float fFine0 = VividOceanGradNoise2D(mul(rot1, p * (scale * 2.90f)) + float2(7.3f, 2.9f)).x;
    float fFine1 = (nearDetail > 1e-3f)
        ? VividOceanGradNoise2D(mul(rot2, p * (scale * 6.80f)) + float2(15.1f, 9.7f)).x
        : 0.5f;
    float fFine2 = (nearDetail > 1e-3f)
        ? VividOceanGradNoise2D(p * (scale * 12.6f) + float2(-8.2f, 21.4f)).x
        : 0.5f;

    float microMottle = saturate(
        fFine0 * 0.36f
        + lerp(0.5f, fFine1, nearDetail) * 0.40f
        + lerp(0.5f, fFine2, nearDetail) * 0.24f);

    // Sharp flow-ripped open-water shear rifts slicing across foam lobes
    float riftField = VividOceanGradNoise2D((p - licStep * 1.5f) * (scale * 1.08f) + float2(19.4f, 4.1f)).x * 0.64f
                    + VividOceanGradNoise2D(p * (scale * 2.55f) + float2(3.7f, 13.8f)).x * 0.36f;
    float shearRift = smoothstep(0.10f, 0.34f, abs(riftField * 2.0f - 1.0f));

    // Dual-scale Voronoi cellular foam structure:
    //   - F1 (v.x) -> crisp rounded/torn open-water bubble pores punching true holes through foam sheets
    //   - F2 - F1 (v.y) -> delicate polygonal lacy cell-wall filaments bridging between clumps
    float2 vCoarse = VividOceanVoronoi2D(p * (scale * 1.18f));
    float2 vFine   = VividOceanVoronoi2D(mul(rot1, p * (scale * 2.75f)) + float2(4.1f, 9.7f));

    float holeCoarse = smoothstep(0.32f, 0.58f, vCoarse.x + (fFine0 - 0.5f) * 0.26f + (microMottle - 0.5f) * 0.16f);
    float holeFine   = smoothstep(0.28f, 0.54f, vFine.x   + (microMottle - 0.5f) * 0.24f);
    float poreCutout = saturate(lerp(1.0f, holeCoarse, 0.90f) * lerp(1.0f, holeFine, 0.62f * nearDetail + 0.24f) * lerp(0.22f, 1.0f, shearRift));

    float webCoarse = 1.0f - smoothstep(0.02f, 0.19f, vCoarse.y + (fFine0 - 0.5f) * 0.09f);
    float webFine   = (1.0f - smoothstep(0.02f, 0.16f, vFine.y + (microMottle - 0.5f) * 0.08f)) * (0.45f + 0.55f * nearDetail);
    float cellWeb   = saturate(max(webCoarse * 0.88f, webFine * 0.68f));

    // Blend polygonal Voronoi bubble web with 7-tap flow-stretched LIC filaments according to local shear
    float filamentWeb = saturate(lerp(
        max(cellWeb * 0.86f, flowFilaments * 0.60f),
        max(flowFilaments * 0.98f, cellWeb * 0.54f),
        saturate(shearStrength * 0.90f)));

    float clumpDensity = saturate(flowClump * 0.48f + fFine0 * 0.30f + microMottle * 0.22f);
    return float4(clumpDensity, filamentWeb, poreCutout, microMottle);
}

struct VividOceanShoreSurfSample
{
    float surfaceFoam;      // Crisp coverage-thresholded coastal foam mask (0..1, never soft grey mist)
    float foamThickness;    // Non-uniform internal foam pile density (0..1) for luminance & roughness
    float foamRelief;       // Tactile 3D micro-bubble pile height (0..1) for distinct foam normal perturbation
    float subsurfaceVeil;   // Tight localized aerated turquoise bubble glow strictly under active windward crash
    float contactAlpha;     // Soft waterline contact feather eliminating hard mesh intersection aliasing
};

// Resolves 100% view-independent horizontal shore distance (meters) and 360-deg outward shore normal XZ:
//   1) World-space 2D JFA Shore Field (VIVID_OCEAN_SHORE_FIELD) when inside cached window
//   2) 3D GlobalSDF Clipmap (VIVID_OCEAN_GLOBAL_SDF_SHORE) if closer
//   3) Smooth compressive vertical-depth fallback ONLY when neither world-space field covers the pixel
void VividResolveOceanShoreField(
    float3 surfacePosWS,
    float verticalDepth,
    float camDist,
    float2 windDirXZ,
    bool hasOpaqueGround,
    out float shoreHorizDist,
    out float trueWaterDepth,
    out float2 shoreNormalXZ,
    out bool usedWorldSpaceField)
{
    shoreHorizDist = 100.0f;
    trueWaterDepth = verticalDepth;
    shoreNormalXZ = -windDirXZ;
    usedWorldSpaceField = false;

    // 1. World-space 2D JFA Coastal Shore Field (100% view-independent, supports all MeshRenderers & Terrains!)
    #if defined(VIVID_OCEAN_SHORE_FIELD)
    {
        float sfDist, sfDepth;
        float2 sfNormal;
        if (VividOceanTrySampleShoreField(surfacePosWS.xz, sfDist, sfDepth, sfNormal))
        {
            shoreHorizDist = sfDist;
            trueWaterDepth = sfDepth;
            shoreNormalXZ = sfNormal;
            usedWorldSpaceField = true;
        }
    }
    #endif

    // 2. 3D GlobalSDF Clipmap Horizontal Shore Distance & Trilinear 3D Gradient Normal (when active & closer)
    #if defined(VIVID_OCEAN_GLOBAL_SDF_SHORE)
    if (camDist < 120.0f)
    {
        float sdfDist, sdfBand;
        float3 sdfProbe = float3(surfacePosWS.x, surfacePosWS.y + 0.10f, surfacePosWS.z);
        if (VividOceanTrySampleGlobalSdf(sdfProbe, sdfDist, sdfBand) && sdfDist < sdfBand * 0.85f)
        {
            float cleanSdf = max(sdfDist, 0.0f);
            if (!usedWorldSpaceField || cleanSdf < shoreHorizDist)
            {
                shoreHorizDist = cleanSdf;
                usedWorldSpaceField = true;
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

    // 3. Fallback outside world-space coverage (far coastal cliffs beyond 128m window)
    if (!usedWorldSpaceField && hasOpaqueGround)
    {
        shoreHorizDist = pow(max(verticalDepth, 0.0f), 0.72f) * 1.42f;
    }
}

// ============================================================================
// WaveWorks P1: World-Space Coastal Snell Wave Refraction & Shoaling Breakers
//   - Driven by 2D JFA Shore Field (shoreDist, trueDepth, shoreNormalXZ)
//   - Refracts the incoming swell onto beaches and bends travelling crests
//     around obstructions using two finite paths through the shore field
//   - Compresses wavelength, lifts & pitches crests forward (Stokes/Cnoidal
//     shoaling) and collapses into breaking surf at Miche limit H/d > 0.78
// ============================================================================

struct VividCoastalShoalingSample
{
    float3 displacementWS;  // Refracted & shoaled 3D coastal roller displacement (meters)
    float2 slopeXZ;         // Analytical steepened coastal wave slope (dh/dx, dh/dz)
    float openSeaAttenY;    // Vertical swell retention across waterline (kept ~1.0 to avoid rock craters/mounds!)
    float openSeaAttenXZ;   // Horizontal Trochoidal chop damping near cliffs (prevents triangle fold-over)
    float breakingEnergy;   // Miche H/d > 0.78 breaking roller foam injection (0..1)
    float swashRunup;       // Dynamic wave-set runup intensity (0..1) driving wet shoreline splash
    float2 reefContact;     // Steep-face weight and instant wave-driven foam source
    float3 reefTransport;   // XZ path gradient correction and upstream shelter for mobile foam
    float breakerAge;       // Fraction of a period since the refracted primary crest passed
    float breakerIndex;     // Integral cycle of that same crest, including the local refraction delay
};

// Horizontal reach of shore-driven breakers, independent of the depth of a shallow shelf.
float VividOceanShoreBreakerWeight(float shoreDist)
{
    return 1.0f - smoothstep(1.25f, 4.5f, shoreDist);
}

// Excess depth over a sloping beach distinguishes a steep bank from a sand shelf.
float VividOceanShoreWallWeight(float shoreDist, float trueDepth)
{
    return smoothstep(0.38f, 0.82f, trueDepth - 0.32f * shoreDist);
}

float VividOceanShoalZoneDistance(float shoalingDepth)
{
    return max(shoalingDepth * 5.5f, 22.0f);
}

// Along a consistent seaward normal the distance to land grows by the probe length.
// Where two shores compete, fade out the directional roller before its normal flips.
float VividOceanShoreDirectionWeight(float2 worldXZ, float shoreDist, float2 shoreNormalXZ, float shoalingDepth)
{
#if defined(VIVID_OCEAN_SHORE_FIELD)
    float contact = VividOceanShoreBreakerWeight(shoreDist);
    if (contact < 1.0f && shoreDist < VividOceanShoalZoneDistance(shoalingDepth))
    {
        float span = min(0.5f * shoreDist, 3.0f);
        float nextDist, unusedDepth;
        float2 unusedNormal;
        if (VividOceanTrySampleShoreField(worldXZ + shoreNormalXZ * span, nextDist, unusedDepth, unusedNormal))
        {
            float alignment = smoothstep(0.0f, 0.85f, (nextDist - shoreDist) / span);
            return lerp(alignment, 1.0f, contact);
        }
    }
#endif
    return 1.0f;
}

// Blockage and its XZ gradient, in units of the local sampling footprint.
// Widen the footprint over several shore texels so individual JFA seeds
// cannot switch the preferred route at the centre of a wake.
float3 VividOceanReefBlockage(float2 positionXZ, float invScale)
{
#if defined(VIVID_OCEAN_SHORE_FIELD)
    float2 uv = (positionXZ - _VividOceanShoreFieldParams.xy) * _VividOceanShoreFieldParams.z;
    if (uv.x > 0.02f && uv.x < 0.98f && uv.y > 0.02f && uv.y < 0.98f)
    {
        float4 sf = _VividOceanShoreFieldMap.SampleLevel(sampler_LinearClamp, uv, 0.0f);
        float dist = max(sf.x, 0.0f);
        float u = dist * (0.25f * invScale);
        if (u >= 1.0f)
            return 0.0f.xxx;
        float2 n = sf.zw;
        float nLenSq = dot(n, n);
        float2 normal = (nLenSq > 1e-6f) ? (n * rsqrt(nLenSq)) : float2(0.0f, 1.0f);
        float oneMinusU = 1.0f - u;
        return float3(oneMinusU * oneMinusU * (1.0f + 2.0f * u), -1.5f * u * oneMinusU * normal);
    }
#endif
    return 0.0f.xxx;
}

// A short footprint upstream on either side of the incident ray. The two
// paths may encounter different parts of a reef or pass through a gap.
float3 VividOceanReefPath(float2 p, float2 forward, float2 side, float invScale)
{
    return 0.45f * VividOceanReefBlockage(p - 2.5f * forward + 1.5f * side, invScale)
         + 0.35f * VividOceanReefBlockage(p - 5.5f * forward + 2.3f * side, invScale)
         + 0.20f * VividOceanReefBlockage(p - 9.0f * forward + 3.0f * side, invScale);
}

// The scalar is a path correction in metres. Its gradient steers both
// the horizontal displacement and the surface normal along the same crest.
float3 VividOceanReefDetour(float2 p, float2 incident, float shoreDist, float wavelength,
    float phase, float waveNumber, bool evalRipples, out float transmission, out float3 ripples)
{
    transmission = 1.0f;
    ripples = 0.0f.xxx;
    float scale = clamp(wavelength * 0.08f, 0.65f, 1.5f);
    // Farthest tap is sqrt(9^2 + 3^2) footprints away, with a radius of 4.
    [branch]
    if (shoreDist > 14.0f * scale)
        return 0.0f.xxx;

    float2 forward = incident * scale;
    float2 side = float2(-forward.y, forward.x);
    float invScale = rcp(scale);
    float3 ahead = VividOceanReefBlockage(p + 3.5f * forward, invScale);
    float3 left = VividOceanReefPath(p, forward, -side, invScale);
    float3 right = VividOceanReefPath(p, forward, side, invScale);

    // Smooth minimum including its derivative. Prefer the open flank, then
    // recover the incident wave as both paths clear the obstacle.
    float3 diff = left - right;
    float len = sqrt(diff.x * diff.x + 0.12f * 0.12f);
    float3 lee = 0.5f * (left + right) - 0.42f * float3(len - 0.12f, (diff.x / len) * diff.yz);
    transmission = 1.0f - 0.52f * lee.x;

    // Resolve the two shorter wavelets separately where an obstruction
    // shadows the opposite route. They superpose as they enter the lee.
    // Skip sincos & ripple gradient completely when active Coastal 2D SWE takes over.
    if (evalRipples)
    {
        float2 blockage = float2(left.x, right.x);
        float2 weights = blockage.yx * (1.0f - 0.72f * blockage);
        float2 s, c;
        sincos(phase - (waveNumber * 2.4f * scale) * blockage, s, c);
        float2 slope = weights.x * c.x * (incident + 2.4f * left.yz)
                     + weights.y * c.y * (incident + 2.4f * right.yz);
        ripples = float3(dot(s, weights), -waveNumber * slope);
    }

    // The opposite signs turn the incident rays outwards ahead of the
    // obstruction, then bend them back towards the slower lee centre.
    return (3.45f * lee - 1.8f * ahead) * float3(scale, 1.0f, 1.0f);
}

// Height, horizontal pitch and crest pulse of the same asymmetric wave.
// Differentiate each train before blending: phases can differ by many cycles.
float3 VividOceanRollerProfile(float2 phase, float steepness, float2 grad1, float2 grad2, out float2 slope)
{
    float3 s, c;
    sincos(float3(phase.x, 2.0f * phase.x - 0.44f, phase.y), s, c);
    slope = grad1 * (c.x + 2.0f * steepness * c.y) + grad2 * (0.30f * c.z);
    float height = s.x + steepness * s.y + 0.30f * s.z;
    float pitch = 0.65f * c.x + 0.55f * steepness * c.y + 0.20f * c.z;
    return float3(height, pitch, s.x);
}

VividCoastalShoalingSample VividEvaluateCoastalShoalingWaves(
    float2 worldXZ,
    float shoreDist,
    float trueDepth,
    float2 shoreNormalXZ,
    float2 windDirXZ,
    float time,
    float baseWaveScale,
    float refractionStrength,
    float breakerAmp,
    float baseWavelength,
    float shoalingDepth,
    bool evalFragmentDetail,
    float3 localSwell = float3(0.0f, 0.0f, 0.0f))
{
    VividCoastalShoalingSample o;
    o.displacementWS = 0.0f.xxx;
    o.slopeXZ = 0.0f.xx;
    o.openSeaAttenY = 1.0f;
    o.openSeaAttenXZ = 1.0f;
    o.breakingEnergy = 0.0f;
    o.swashRunup = 0.0f;
    o.reefContact = 0.0f.xx;
    o.reefTransport = 0.0f.xxx;
    o.breakerAge = 0.0f;
    o.breakerIndex = 0.0f;

    float shoalZoneDist = VividOceanShoalZoneDistance(shoalingDepth);
    if (shoreDist > shoalZoneDist && trueDepth > max(shoalingDepth * 2.2f, 9.0f))
        return o;

    // 1. Separate vertical vs horizontal attenuation around rocks & beaches:
    //    - NEVER crush long-wavelength vertical swell height (Y) to 0 at shoreDist=0 (doing so pins
    //      inside-rock vertices to y=0, causing a deep sinkhole crater on crests & volcano cone on troughs!).
    //    - Damp ONLY horizontal Trochoidal chop (XZ) near steep rock walls so mesh triangles stay clean.
    float shallowAttenDepth = max(shoalingDepth * 1.45f, 2.8f);
    float depthAtten = smoothstep(0.15f, shallowAttenDepth, trueDepth);
    float wallAtten = smoothstep(0.25f, 4.2f, shoreDist);
    o.openSeaAttenY = 1.0f;
    o.openSeaAttenXZ = lerp(0.20f, 1.0f, min(depthAtten, wallAtten));

    if (refractionStrength <= 1e-3f || breakerAmp <= 1e-4f)
        return o;

    float2 nShore = (dot(shoreNormalXZ, shoreNormalXZ) > 1e-4f) ? normalize(shoreNormalXZ) : float2(0.0f, 1.0f);
    float2 inwardDir = -nShore; // Points from open sea straight into the coastline
    float2 deepDir = (dot(windDirXZ, windDirXZ) > 1e-4f) ? normalize(windDirXZ) : float2(0.86f, 0.51f);

    // A shelf between rocks can be shallow on both sides of the gap.
    // Check for a steep drop at the lip and along the incoming wave.
    float face = VividOceanShoreWallWeight(shoreDist, trueDepth);
#if defined(VIVID_OCEAN_SHORE_FIELD)
    [branch]
    if (face < 1.0f && shoreDist < 2.75f)
    {
        float d, depth;
        float2 normal;
        if (shoreDist < 1.25f && VividOceanTrySampleShoreField(worldXZ + nShore * (1.25f - shoreDist), d, depth, normal))
            face = max(face, smoothstep(0.70f, 1.16f, depth) * (1.0f - smoothstep(0.5f, 1.25f, shoreDist)));
        if (VividOceanTrySampleShoreField(worldXZ - deepDir * 4.5f, d, depth, normal))
            face = max(face, smoothstep(0.86f, 1.20f, depth - 0.45f * trueDepth) * (1.0f - smoothstep(1.45f, 2.75f, shoreDist)));
    }
#endif
    o.reefContact.x = face;

    // Only the cross-shore beach roller needs a consistent nearest shore.
    // The travelling wave must cross the medial axis between two rocks.
    float reef = max(face, smoothstep(0.50f, 1.05f, trueDepth));
    if (reef < 1.0f)
    {
        float alignment = VividOceanShoreDirectionWeight(worldXZ, shoreDist, nShore, shoalingDepth);
        refractionStrength *= lerp(alignment, 1.0f, reef);
        if (refractionStrength <= 1e-3f)
            return o;
    }

    // Windward faces receive full energetic rollers; sheltered leeward coves get gentle diffracted ripples
    float cosAttack = dot(inwardDir, deepDir);
    float exposure = lerp(0.32f, 1.0f, smoothstep(-0.42f, 0.62f, cosAttack));

    // 2. Finite-depth dispersion c(d)/c0 = sqrt(tanh(k*d)) -> Snell refraction + wavelength compression
    float L0 = max(baseWavelength, 4.0f);
    float kDeep = 6.2831853f / L0;
    float kd = clamp(kDeep * max(trueDepth, 0.18f), 0.14f, 6.0f);
    float cRatio = sqrt(tanh(kd));
    float kCompress = lerp(1.0f, 1.48f, saturate((1.0f - cRatio) * 1.35f));
    float snellBend = saturate((1.0f - cRatio) * 1.55f * refractionStrength);

    // Keep the compressed beach phase as the clock for the sand and foam histories.
    // Two-scale along-shore phase undulation (21m bay curve + 4.8m local shoaling stagger)
    // breaks synchronized straight wave bars so adjacent beach sections surge and recede organically.
    float kEff = kDeep * kCompress;
    float obliqueWeight = lerp(0.52f, 0.12f, snellBend);
    float organicWarp = (VividOceanGradNoise2DVal(worldXZ * 0.048f) - 0.5f) * 1.45f
                      + (VividOceanGradNoise2DVal(worldXZ * 0.21f + float2(7.3f, 13.1f)) - 0.5f) * 0.90f;

    float omega1 = sqrt(9.81f * kDeep);
    float phaseCoord = shoreDist * kEff - dot(worldXZ, deepDir) * (kDeep * obliqueWeight);
    float phi1 = phaseCoord + omega1 * time + organicWarp;
    float breakerCycles = phi1 * (1.0f / TWO_PI) - 0.25f;
    o.breakerAge = frac(breakerCycles);
    o.breakerIndex = floor(breakerCycles);

    float steepSkew = lerp(0.18f, 0.34f, saturate(1.0f - cRatio));
    float3 profile = 0.0f.xxx;
    float2 slope = 0.0f.xx;
    float2 pitchDir = inwardDir;
    float energy = 0.0f;
    if (reef < 1.0f)
    {
        float k2 = kDeep * 1.46f;
        float phi2 = (shoreDist * (k2 * kCompress) - dot(worldXZ, deepDir) * (k2 * obliqueWeight * 1.12f))
                   + sqrt(9.81f * k2) * time + 1.85f + organicWarp * 0.75f;
        profile = VividOceanRollerProfile(float2(phi1, phi2), steepSkew,
            nShore * kEff - deepDir * (kDeep * obliqueWeight),
            nShore * (k2 * kCompress) - deepDir * (k2 * obliqueWeight * 1.12f), slope);
        float alongWind = kCompress * cosAttack + obliqueWeight;
        energy = exposure * smoothstep(-0.12f, 0.25f, alongWind);
    }

    // Outside the swash, propagate along the incident swell. Using the
    // nearest-shore distance here would close the crests into rings.
    [branch]
    if (reef > 0.0f)
    {
        // Inside active 2D Coastal SWE coverage, hand off fake sinusoidal diffraction ripples to genuine
        // 2D SWE reflected & diffracted wave trains (keeping full fallback outside the 96m SWE window).
        float analyticRippleWeight = 0.60f;
        #if defined(VIVID_SHALLOW_WATER_GLOBAL_FIELD)
        if (_VividShallowWaterParams.x > 0.5f && _VividShallowWaterBounds.z > 1e-6f && _VividShallowWaterBounds.w > 1e-6f)
        {
            float2 sweUV = (worldXZ - _VividShallowWaterBounds.xy) * _VividShallowWaterBounds.zw;
            if (all(sweUV > 0.0f) && all(sweUV < 1.0f))
                analyticRippleWeight *= (1.0f - VividShallowWaterDomainMask(sweUV));
        }
        #endif
        bool evalAnalyticRipples = (analyticRippleWeight > 1e-3f);

        float transmission;
        float kRipple = evalAnalyticRipples ? min(kDeep * 3.45f, 2.85f) : 0.0f;
        float ripplePhase = evalAnalyticRipples ? (sqrt(9.81f * kRipple) * time - kRipple * dot(worldXZ, deepDir) + organicWarp * 1.35f) : 0.0f;
        float3 ripples;
        float3 detour = VividOceanReefDetour(worldXZ, deepDir, shoreDist, L0,
            ripplePhase, kRipple, evalAnalyticRipples, transmission, ripples);
        o.reefTransport = float3(detour.yz, 1.0f - transmission) * reef;
        // Keep the primary swell smooth across the reef silhouette (avoid a sharp trueDepth cliff
        // that pins inside-rock vertices higher than surrounding wave troughs and creates a steep
        // vertical water skirt draped across the rock face).
        o.openSeaAttenY -= 0.42f * o.reefTransport.z;
        float2 travel = deepDir + detour.yz;
        float dist = dot(worldXZ, deepDir) + detour.x;
        float kShort = kDeep * 2.12f;
        float2 phase = float2(omega1 * time - kDeep * dist + organicWarp,
            sqrt(9.81f * kShort) * time - kShort * dist + 1.85f + organicWarp * 0.75f);
        float2 reefSlope;
        float3 bent = VividOceanRollerProfile(phase, steepSkew, -travel * kDeep, -travel * kShort, reefSlope);
        if (evalAnalyticRipples)
        {
            ripples *= analyticRippleWeight;
            bent.x += ripples.x;
            reefSlope += ripples.yz;
        }
        profile = lerp(profile, bent, reef);
        slope = lerp(slope, reefSlope, reef);
        pitchDir = lerp(inwardDir, travel * rsqrt(max(dot(travel, travel), 1e-4f)), reef);
        energy = lerp(energy, transmission, reef);
    }
    float s1 = profile.z;

    // 3. Green's Law shoaling rise -> forward-pitched Cnoidal/Stokes crest -> Miche breaking collapse (H/d > 0.78)
    //    Bounded in both height and horizontal pitch so ocean triangles NEVER fold or spike up steep rock walls!
    float enterShoal = smoothstep(shoalZoneDist, 5.8f, shoreDist);
    float shallowShoalWeight = lerp(0.35f, 1.0f, smoothstep(max(shoalingDepth * 2.2f, 8.5f), max(shoalingDepth * 0.55f, 1.5f), trueDepth));
    float greenShoalBoost = lerp(1.0f, 1.28f, smoothstep(max(shoalingDepth * 1.35f, 4.0f), 1.4f, trueDepth));
    float collapseAtten = smoothstep(0.45f, lerp(3.25f, 1.95f, reef), shoreDist) * smoothstep(0.18f, 1.15f, trueDepth);

    // Retain the approaching roller all the way to a steep face. Only the
    // beach roller collapses on the last stretch of shoaling sand.
    collapseAtten = lerp(collapseAtten, 1.0f, face);

    // Wave-set envelope modulates breaker height organically over time
    float setMod = 0.78f + 0.22f * sin(time * 0.42f + organicWarp * 0.8f);
    float waveScaleClamp = clamp(baseWaveScale, 0.45f * (1.0f - face), 1.25f);
    float amp = breakerAmp * waveScaleClamp * energy * enterShoal * shallowShoalWeight * greenShoalBoost * collapseAtten * setMod * saturate(refractionStrength);

    float normProfile = rcp(1.0f + steepSkew + 0.30f);
    float eta = profile.x * normProfile;
    float rawHorizPitch = profile.y * normProfile * amp * lerp(0.40f, 0.80f, saturate(1.0f - cRatio));
    // Hard geometric safety bound: vertex can never pitch horizontally closer than 0.6m to a vertical cliff
    float maxSafeHoriz = max(shoreDist - 0.60f, 0.0f) * 0.30f;
    float horizPitch = clamp(rawHorizPitch, -maxSafeHoriz, maxSafeHoriz);

    float breakerWeight = VividOceanShoreBreakerWeight(shoreDist);
    float windwardHit = smoothstep(-0.18f, 0.78f, cosAttack);
    float crestPulse = pow(saturate(s1 * 0.50f + 0.50f), 1.65f);
    float runUpBand = exp(-shoreDist * 0.72f);
    float runUpY = min(breakerAmp * waveScaleClamp * 0.55f, 0.22f) * windwardHit * runUpBand * crestPulse * setMod * saturate(refractionStrength);
    runUpY *= 1.0f - face;

    // Compress the rising flank over a fraction of the incident wavelength.
    // The local wave reaches the offshore edge first. The mirrored wave
    // below only drives the last push at the wall and the returning shoulder.
    float approachLength = clamp(0.40f * L0, 2.4f, 6.5f);
    float approach = saturate(shoreDist / approachLength);
    float rising = -dot(localSwell.xz, deepDir);
    float incoming = smoothstep(0.0f, 0.32f, localSwell.y + 0.80f * rising)
                   * smoothstep(-0.13f, 0.08f, rising);
    float bank = max(face, smoothstep(0.72f, 1.15f, trueDepth - 0.11f * shoreDist));
    // Bound vertical pile-up slope right against steep reefs so single ocean mesh triangles
    // straddling shoreDist=0 never spike into steep vertical water skirts stretching 2D foam.
    float compression = min(0.82f * breakerAmp * waveScaleClamp, 0.18f) * incoming * bank
                      * smoothstep(0.08f, 0.88f, cosAttack) * saturate(refractionStrength)
                      * (1.0f - o.reefTransport.z);
    runUpY += compression * (1.0f - approach) * (1.0f - approach) * (1.0f + 2.0f * approach);
    float2 impactSlope = -nShore * (compression * 6.0f * approach * (1.0f - approach) / approachLength);

    // Mirror the incident field for a phase-continuous rebound at the rock.
    // Never feed the amplified result back into the breaker.
    float incidentWeight = face * saturate(refractionStrength) * saturate(1.0f - o.reefTransport.z);
    float exposed = incidentWeight * smoothstep(0.03f, 0.80f, cosAttack) * (1.0f - smoothstep(1.15f, 2.75f, shoreDist));
    [branch]
    if (exposed > 1e-3f)
    {
        float2 mirror = worldXZ - 2.0f * shoreDist * nShore;
        float3 incident = VividSampleOceanWaves(float3(mirror.x, 0.0f, mirror.y),
            time, 0.0f, deepDir, baseWaveScale, 1.0f, 1.0f, 0.0f, false).displacementWS;
        float strike = VividOceanReefStrike(incident, deepDir);
        o.reefContact.y = strike * incidentWeight * VividOceanReefContactWeight(shoreDist, cosAttack);

        // Gentle, broader uprush pile so ocean surface rises naturally against rocks without steep needle-stretching walls
        float pile = min(0.46f * breakerAmp * waveScaleClamp, 0.11f) * strike * exposed * exp(-0.82f * shoreDist);
        float rebound = clamp(incident.y, -0.10f, 0.28f) * 0.26f * exposed * runUpBand;
        runUpY += pile + rebound;
        impactSlope -= nShore * (0.82f * pile + 0.72f * rebound);
    }

    float totalCoastalY = eta * amp + runUpY;
    o.displacementWS = float3(pitchDir.x * horizPitch, totalCoastalY, pitchDir.y * horizPitch);

    // 4. Analytical surface gradient for crisp glossy roller wave faces + reflected interference chop
    if (evalFragmentDetail)
    {
        float crestSharpen = rcp(max(1.0f - s1 * 0.32f * saturate(1.0f - cRatio), 0.58f));
        float2 rollerSlope = slope * (amp * normProfile * crestSharpen);
        o.slopeXZ = rollerSlope + impactSlope;
    }

    // 5. Miche H/d > 0.78 breaking roller foam energy + windward rock-slam boiling surf boost
    float crestPeak = pow(saturate(s1 * 0.52f + 0.52f), 2.1f);
    float breakBand = breakerWeight * smoothstep(0.10f, 0.75f, shoreDist);
    float micheExcess = saturate((amp * 2.6f) / max(trueDepth, 0.25f) - 0.38f);
    float beachRunup = saturate(runUpBand * (0.45f + 0.85f * crestPulse) * windwardHit * 0.925f);
    o.breakingEnergy = saturate(max(crestPeak * max(breakBand * 0.85f, micheExcess * enterShoal) * exposure * 1.20f, beachRunup * 1.15f));
    o.breakingEnergy = lerp(o.breakingEnergy, o.reefContact.y, face);
    o.swashRunup = saturate((0.46f + 0.54f * crestPulse) * setMod * (0.35f + 0.65f * windwardHit));
    return o;
}

// Three-scale physically motivated coastal foam around rocks & coastlines:
//   [Macro] Asymmetric along main wave direction:
//           1) Tight bright white contour collar hugging the windward obstacle waterline
//           2) Fan/lobe/tongue-shaped breaking apron with local gaps & recirculation curvature
//           3) Long tangentially sheared ribbons stretching along both rock flanks
//           4) Attenuated, vortex-curled residual wake trailing downwind behind the leeward face
//   [Meso]  Clump islands + open-water cellular holes + lacy Voronoi/LIC filaments + shear cracks
//   [Micro] Crisp AA coverage-thresholded edges (NO soft milky alpha haze!), high-freq edge jitter,
//           non-uniform internal luminance density & 3D bubble pile relief for separate foam PBR.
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
    float surfIntensity,
    float foamScale,
    float camDist,
    float foamCell)
{
    VividOceanShoreSurfSample o;
    o.surfaceFoam = 0.0f;
    o.foamThickness = 0.0f;
    o.foamRelief = 0.0f;
    o.subsurfaceVeil = 0.0f;
    o.contactAlpha = 1.0f;

    if (surfDepth <= 1e-3f || surfIntensity <= 1e-3f)
        return o;

    float2 waveDir   = length(windDirXZ) > 1e-4f ? normalize(windDirXZ) : float2(0.86f, 0.51f);
    float2 waveRight = float2(-waveDir.y, waveDir.x);
    float2 nShore    = length(shoreNormalXZ) > 1e-4f ? normalize(shoreNormalXZ) : -waveDir;

    // 1. Macro Hydrodynamic Directional Regimes around the Obstacle:
    //    cosImpact = +1 on windward impact face, 0 on sheared side flanks, -1 on leeward wake
    float cosImpact  = dot(-nShore, waveDir);
    float windward   = smoothstep(-0.12f, 0.78f, cosImpact);
    float flankShear = exp(-pow((cosImpact - 0.04f) / 0.42f, 2.0f));
    float leeBack    = smoothstep(0.08f, -0.45f, cosImpact);

    // Upwind obstacle-shadow probe in the cached world-space 2D JFA shore field:
    // detects true elongated downwind wake directly behind rocks along +waveDir!
    float inLeeShadow = 0.0f;
    #if defined(VIVID_OCEAN_SHORE_FIELD)
    if (cosImpact < 0.25f && shoreHorizDist < max(surfDepth * 8.6f, 8.8f))
    {
        float dUp1, dUp2, tmpD;
        float2 tmpN;
        float minUp = 100.0f;
        if (VividOceanTrySampleShoreField(worldXZ - waveDir * 2.5f, dUp1, tmpD, tmpN))
            minUp = min(minUp, dUp1);
        if (VividOceanTrySampleShoreField(worldXZ - waveDir * 5.6f, dUp2, tmpD, tmpN))
            minUp = min(minUp, dUp2);
        inLeeShadow = smoothstep(1.75f, 0.15f, minUp);
    }
    #endif

    float leeWakeMask = saturate(max(leeBack * 0.48f, inLeeShadow * smoothstep(0.22f, -0.18f, cosImpact)));
    float energyScale = clamp(surfIntensity / 0.72f, 0.0f, 1.85f);

    float windwardReach = max(surfDepth * 2.75f, 2.50f) * lerp(0.72f, 1.25f, saturate(energyScale));
    float leeWakeLen    = max(surfDepth * 7.20f, 6.60f) * lerp(0.72f, 1.20f, saturate(energyScale));
    float localMaxDist  = max(
        windwardReach * lerp(0.45f, 1.45f, saturate(windward + flankShear * 0.65f)),
        leeWakeLen * leeWakeMask);
    if (shoreHorizDist > localMaxDist * 1.28f)
        return o;

    // Distance-adaptive frothy coverage threshold width & micro-detail LOD (crisp yet tactile, never 1-bit cel ink!)
    float nearDetail = 1.0f - smoothstep(18.0f, 82.0f, camDist);
    float aaWidth    = lerp(0.068f, 0.155f, smoothstep(8.0f, 75.0f, camDist));

    // 2. Physical 2D Surface Flow Field (Tangential Flank Shear + Swash Run-up/Backwash + Vortex Recirculation)
    float2 tangentVec  = waveDir - nShore * dot(waveDir, nShore);
    float tLen         = length(tangentVec);
    float2 tangentFlow = (tLen > 1e-3f) ? (tangentVec / tLen) : float2(-nShore.y, nShore.x);
    if (dot(tangentFlow, waveDir) < 0.0f)
        tangentFlow = -tangentFlow;

    // Macro asymmetric lobe harmonics & incoming wave progression
    float alongWave   = dot(worldXZ, waveDir);
    float acrossWave  = dot(worldXZ, waveRight);
    float lobeNoise   = VividOceanGradNoise2D(worldXZ * 0.23f - waveDir * (time * 0.12f)).x;
    float tongueNoise = VividOceanGradNoise2D(worldXZ * 0.56f - waveDir * (time * 0.24f) + float2(6.3f, 2.1f)).x;

    float swashPhase  = alongWave * 0.44f - shoreHorizDist * 0.68f - time * (surfSpeed * 0.80f) + (lobeNoise - 0.5f) * 2.5f;
    float surgeCrest  = smoothstep(-0.22f, 0.84f, sin(swashPhase)); // 1 = run-up surge, 0 = backwash retraction

    // Divergence-free recirculation eddy & alternating Karman-style wake swirl behind obstacle
    float3 eddyN      = VividOceanGradNoise2D(worldXZ * 0.40f - waveDir * (time * 0.22f) + float2(14.7f, -9.2f));
    float2 eddyCurl   = float2(eddyN.z, -eddyN.y);
    float wakeSign    = (dot(nShore, waveRight) >= 0.0f) ? 1.0f : -1.0f;
    float karmanPhase = sin(alongWave * 0.64f - time * (surfSpeed * 0.62f) + acrossWave * 0.28f);
    float2 wakeVortex = waveRight * (karmanPhase * 0.68f - wakeSign * 0.42f * smoothstep(0.5f, 4.5f, shoreHorizDist))
                      + eddyCurl * 0.88f;

    // Combined physically coherent velocity field across all 3 obstacle zones
    float2 flowVel = tangentFlow * (0.28f + 1.65f * flankShear + 0.30f * windward)
                   + nShore * (0.55f * (1.0f - surgeCrest) * windward - 0.72f * surgeCrest * windward)
                   + waveDir * (0.78f * leeWakeMask)
                   + wakeVortex * (0.98f * leeWakeMask + 0.38f * (1.0f - surgeCrest) * windward);
    float flowSpeed = max(length(flowVel), 0.16f);
    float2 flowDir  = flowVel / flowSpeed;

    // 3. Contrast-Preserving Valve Dual-Phase Flowmap Advection
    float flowClock = time * max(surfSpeed * 0.24f, 0.18f);
    float phase0    = frac(flowClock);
    float phase1    = frac(flowClock + 0.5f);
    float blendW    = abs(2.0f * phase0 - 1.0f);

    float advectDist    = 1.40f;
    float shearStrength = saturate(flankShear * 1.18f + leeWakeMask * 0.76f + (1.0f - surgeCrest) * 0.36f);
    float curlStrength  = saturate(leeWakeMask * 1.15f + (1.0f - surgeCrest) * 0.62f + flankShear * 0.32f);

    float4 s0 = VividOceanSampleCoastalFlowFoam(worldXZ - flowVel * (phase0 * advectDist), flowDir, shearStrength, curlStrength, foamScale, nearDetail);
    float4 s1 = VividOceanSampleCoastalFlowFoam(worldXZ - flowVel * (phase1 * advectDist), flowDir, shearStrength, curlStrength, foamScale, nearDetail);

    // Re-expand dynamic range at crossfade mid-point so pores & crisp filaments never blur to flat 0.5 grey!
    float crossBoost   = 1.0f + 0.58f * (1.0f - abs(blendW * 2.0f - 1.0f));
    float clumpDensity = saturate((lerp(s0.x, s1.x, blendW) - 0.5f) * crossBoost + 0.5f);
    float filamentWeb  = saturate((lerp(s0.y, s1.y, blendW) - 0.5f) * crossBoost + 0.5f);
    float poreCutout   = saturate(lerp(s0.z, s1.z, blendW) * min(s0.z + 0.36f, s1.z + 0.36f));
    float microMottle  = saturate((lerp(s0.w, s1.w, blendW) - 0.5f) * crossBoost + 0.5f);

    // Un-crossfaded high-frequency boundary roughness guarantees jagged frothy edges at every phase
    float hfEdge = (nearDetail > 1e-3f)
        ? VividOceanGradNoise2D((worldXZ - flowDir * (time * 0.28f)) * (foamScale * 8.4f)).x
        : 0.5f;
    float edgeJitter = (hfEdge - 0.5f) * (0.28f * nearDetail) + (microMottle - 0.5f) * 0.18f;

    // Tight waterline contact feathering so the windward bright collar hugs the rock silhouette cleanly
    float contactFeather = smoothstep(0.002f, 0.028f, verticalDepth + (clumpDensity - 0.35f) * 0.022f);
    o.contactAlpha = contactFeather;

    // -----------------------------------------------------------------
    // 4. Four Macro-Meso Hydrodynamic Foam Regions (Graded Coverage-Thresholded!)
    // -----------------------------------------------------------------

    // Region A: Tight, narrow, bright white contour collar hugging ONLY the windward rock waterline (~15..36 cm)
    float collarPresence = saturate(windward * 1.12f + flankShear * 0.36f) * (1.0f - leeBack * 0.95f);
    float collarWidth    = lerp(0.11f, 0.36f, windward) * (0.88f + 0.24f * surgeCrest) * lerp(0.72f, 1.15f, saturate(energyScale));
    float collarDist     = max(shoreHorizDist + (microMottle - 0.5f) * 0.12f + (tongueNoise - 0.5f) * 0.08f, 0.0f);
    float collarSignal   = (1.0f - collarDist / max(collarWidth, 0.06f)) * collarPresence
                         + (clumpDensity - 0.42f) * 0.34f * collarPresence
                         + edgeJitter * 0.78f;
    float collarCov      = smoothstep(0.20f - aaWidth * 0.75f, 0.20f + aaWidth * 0.75f, collarSignal)
                         * smoothstep(0.08f, 0.34f, collarPresence);

    // Region B: Asymmetric windward fan/lobe/tongue-shaped breaking foam apron
    //           (Persists smoothly across run-up & backwash; perforated by open-water holes + connecting lacy filaments!)
    float lobeShape    = lobeNoise * 0.62f + tongueNoise * 0.38f;
    float lobeReach    = (lobeShape - 0.36f) * 2.40f * smoothstep(0.12f, 0.72f, shoreHorizDist);
    float lobeBreak    = smoothstep(0.20f, 0.64f, lobeNoise * 0.66f + tongueNoise * 0.44f);
    float dynamicRunup = waveHeight * 0.38f + surgeCrest * 0.28f * windward;
    float dApron       = max(shoreHorizDist - lobeReach - dynamicRunup, 0.0f);
    float apronScale   = windwardReach * lerp(0.32f, 1.28f, saturate(windward * 0.96f + flankShear * 0.30f));
    float apronEnv     = exp(-pow(dApron / max(apronScale * 0.56f, 0.35f), 1.28f))
                       * saturate(windward * 1.02f + flankShear * 0.28f)
                       * (0.84f + 0.26f * surgeCrest)
                       * lerp(0.38f, 1.24f, lobeBreak)
                       * (1.0f - leeBack * 0.94f);

    // Dense perforated clumps: balanced pore cutout punches crisp dark-water holes without vanishing on backwash!
    float apronClumpSig = apronEnv * 1.28f - (1.0f - poreCutout) * 0.92f - (1.0f - clumpDensity) * 0.46f + edgeJitter;
    float apronClumpCov = smoothstep(0.22f - aaWidth, 0.22f + aaWidth, apronClumpSig) * lerp(0.76f, 0.98f, clumpDensity);

    // Delicate lacy spider-web filaments & torn outer tongues bridging clumps (semi-translucent frothy coverage!)
    float apronWebSig   = apronEnv * (0.50f + 1.12f * filamentWeb) - (1.0f - poreCutout) * 0.40f - 0.26f + edgeJitter * 0.85f;
    float apronWebCov   = smoothstep(0.16f - aaWidth * 1.15f, 0.16f + aaWidth * 1.15f, apronWebSig)
                        * lerp(0.44f, 0.84f, filamentWeb * 0.70f + microMottle * 0.30f);

    // Region C: Long tangentially sheared ribbons stretching along both rock flanks (perforated with lacy holes!)
    float flankDist      = max(shoreHorizDist - (tongueNoise - 0.42f) * 1.20f, 0.0f);
    float flankWidth     = max(surfDepth * 2.65f, 2.35f) * lerp(0.74f, 1.20f, saturate(energyScale));
    float flankEnv       = exp(-pow(flankDist / max(flankWidth * 0.58f, 0.38f), 1.25f))
                         * flankShear * (0.76f + 0.36f * lobeBreak);
    float flankRibbonSig = flankEnv * (0.42f + 1.28f * filamentWeb) - (1.0f - poreCutout) * 0.62f
                         + (clumpDensity - 0.48f) * 0.28f * flankEnv + edgeJitter * 0.82f;
    float flankRibbonCov = smoothstep(0.28f - aaWidth * 1.05f, 0.28f + aaWidth * 1.05f, flankRibbonSig)
                         * lerp(0.48f, 0.88f, filamentWeb * 0.72f + clumpDensity * 0.28f);

    // Region D: Attenuated, porous, vortex-curled residual foam wake trailing downwind behind the leeward face
    float leeDetach    = smoothstep(0.20f, 0.95f, shoreHorizDist); // Calm pocket directly behind rock back wall
    float leeCurlMod   = 0.52f + 0.70f * smoothstep(0.20f, 0.84f, 0.5f + 0.5f * karmanPhase * 0.62f + (eddyN.x - 0.5f) * 0.92f);
    float leeEnv       = pow(saturate(1.0f - shoreHorizDist / max(leeWakeLen, 1.5f)), 1.28f)
                       * leeWakeMask * leeDetach * leeCurlMod;
    float leeWakeSig   = leeEnv * (0.34f + 1.34f * filamentWeb) - (1.0f - poreCutout) * 0.68f
                       + (clumpDensity - 0.50f) * 0.26f * leeEnv + edgeJitter * 0.80f;
    float leeWakeCov   = smoothstep(0.22f - aaWidth * 1.25f, 0.22f + aaWidth * 1.25f, leeWakeSig)
                       * lerp(0.28f, 0.62f, filamentWeb * 0.72f + clumpDensity * 0.28f);

    // Combine graded coverage-thresholded regions:
    //   Collar (0.95-1.0) > Apron Clumps (0.76-0.98) > Flank Ribbons (0.48-0.88) > Apron Web (0.42-0.82) > Lee Wake (0.28-0.62)
    float rawCoverage = saturate(max(
        max(collarCov, apronClumpCov),
        max(apronWebCov, max(flankRibbonCov, leeWakeCov))));
    o.surfaceFoam = rawCoverage * contactFeather;

    // 5. Wide Non-Uniform Internal Luminance Density & 3D Tactile Bubble Pile Relief
    //    (Softly feathers collar brightness into adjacent clumps so there is no stepped contour line!)
    float internalVar    = saturate(clumpDensity * 0.52f + microMottle * 0.48f);
    float collarThickEnv = smoothstep(0.02f, 0.52f, collarSignal) * smoothstep(0.08f, 0.34f, collarPresence);
    float tCollar        = max(collarCov * 0.72f, collarThickEnv) * lerp(0.84f, 1.00f, internalVar);
    float tClump         = apronClumpCov * lerp(0.38f, 0.88f, internalVar * (0.68f + 0.32f * surgeCrest));
    float tFlank         = flankRibbonCov * lerp(0.26f, 0.66f, internalVar);
    float tWeb           = apronWebCov * lerp(0.18f, 0.48f, internalVar);
    float tLee           = leeWakeCov * lerp(0.12f, 0.38f, internalVar);

    o.foamThickness = saturate(max(max(tCollar, tClump), max(tFlank, max(tWeb, tLee)))) * contactFeather;
    o.foamRelief    = saturate(o.foamThickness * 0.62f + microMottle * 0.38f * rawCoverage + collarCov * 0.20f) * contactFeather;

    // Strictly localized underwater turquoise bubble scatter ONLY under active windward crash & dense clumps
    float localBubble = exp(-pow(dApron / max(apronScale * 0.40f, 0.25f), 1.65f))
                      * saturate(windward * 0.92f + flankShear * 0.22f)
                      * (1.0f - leeBack * 0.96f)
                      * smoothstep(0.38f, 0.80f, clumpDensity) * poreCutout;
    o.subsurfaceVeil = saturate((localBubble * 0.30f + apronClumpCov * 0.28f + collarCov * 0.38f) * contactFeather);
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
        worldXZ, verticalDepth, verticalDepth, -windDirXZ, 0.0f, windDirXZ, time, surfDepth, surfSpeed, 0.72f, 1.0f, 18.0f, foamCell);
    return s.surfaceFoam;
}

// ============================================================================
// High-Crest Boiling Ocean Whitecaps (WaveWorks-Inspired 4-Tap Aniso Erosion):
//   - Evaluates 4 hardware-aniso SampleGrad taps on undisplaced Lagrangian XZ
//     using the 1024x1024 BC7 composite whitecap mask (R=Filigree+Halo,
//     G=Micro-Bubble Pores, B=Breaking Wave Hats, A=Macro Breakup):
//       1) sLow  (22.0m): Macro filigree/cloud carving (unclamped -> open pockets) + A breakup
//       2) sHigh ( 6.2m): Fine Voronoi-ridged filigree lace webs
//       3) sBub  ( 4.0m): 3-scale micro-bubble pinholes (clean Kaiser mip convergence)
//       4) sVHi  ( 2.9m): Fluffy turbulent breaking wave-hat crown billows
//   - Couples real-time signed Jacobian folding (compression thickening / trough
//     stretch tearing) with spatially diffused FFT foam trails & aerated SSS clouds.
// ============================================================================

struct VividOceanCrestWhitecapSample
{
    float surfaceFoam;      // Combined breaking wave hats + lacy filigree + micro-bubble cutouts (0..1)
    float foamThickness;    // 3D billowing pile height for micro-bump normal & crevice AO (0..1)
    float subsurfaceCloud;  // Luminous jade-aquamarine aerated underwater bubble cloud (0..1)
};

VividOceanCrestWhitecapSample VividEvaluateOceanCrestWhitecaps(
    float2 undisplacedXZ,
    float2 dUndisplacedXZ_dx,
    float2 dUndisplacedXZ_dy,
    float2 windDirXZ,
    float time,
    float camDist,
    float foamScale,
    float surfaceFolding,
    float foamWaveHats,
    float foamEnergy,
    float hatsThreshold,
    float foldModulation,
    Texture2D<float4> whitecapMaskTex,
    SamplerState whitecapMaskSamp)
{
    VividOceanCrestWhitecapSample o;
    o.surfaceFoam = 0.0f;
    o.foamThickness = 0.0f;
    o.subsurfaceCloud = 0.0f;

    float hatExcessRaw = max(0.0f, foamWaveHats - hatsThreshold);
    if (foamEnergy <= 0.02f && hatExcessRaw <= 0.01f)
        return o;

    // Align UVs with wind frame using an exact orthonormal basis so screen derivatives rotate cleanly
    float2 fwd = length(windDirXZ) > 1e-4f ? normalize(windDirXZ) : float2(0.86f, 0.51f);
    float2 right = float2(-fwd.y, fwd.x);
    float2 windUV = float2(dot(undisplacedXZ, fwd), dot(undisplacedXZ, right));
    float2 dWind_dx = float2(dot(dUndisplacedXZ_dx, fwd), dot(dUndisplacedXZ_dx, right));
    float2 dWind_dy = float2(dot(dUndisplacedXZ_dy, fwd), dot(dUndisplacedXZ_dy, right));

    // Scale relative to default _FoamScale = 1.65 so existing materials preserve physical world tiling
    float scaleNorm = clamp(foamScale * (1.0f / 1.65f), 0.35f, 2.5f);

    // Non-commensurate orthonormal rotations eliminate any grid lock across the 4 scales
    const float2x2 rotHigh = float2x2( 0.7986f,  0.6018f, -0.6018f,  0.7986f); // +37 deg
    const float2x2 rotBub  = float2x2( 0.6018f, -0.7986f,  0.7986f,  0.6018f); // -53 deg
    const float2x2 rotVHi  = float2x2(-0.4695f,  0.8829f, -0.8829f, -0.4695f); // +118 deg

    // Gentle downwind surface drift (~0.14 m/s Lagrangian wind-slip)
    float2 drift = float2(-time * 0.14f, 0.0f);

    float invLow  = scaleNorm * (1.0f / 22.0f);
    float invHigh = scaleNorm * (1.0f / 6.2f);
    float invBub  = scaleNorm * (1.0f / 4.0f);
    float invVHi  = scaleNorm * (1.0f / 2.9f);

    float2 uvLow  = (windUV + drift) * invLow;
    float2 uvHigh = mul(rotHigh, windUV + drift * 1.15f) * invHigh + float2(0.17f, 0.31f);
    float2 uvBub  = mul(rotBub,  windUV + drift * 0.85f) * invBub  + float2(0.43f, 0.19f);
    float2 uvVHi  = mul(rotVHi,  windUV + drift * 1.35f) * invVHi  + float2(0.29f, 0.61f);

    float4 sLow  = whitecapMaskTex.SampleGrad(whitecapMaskSamp, uvLow,  dWind_dx * invLow,  dWind_dy * invLow);
    float4 sHigh = whitecapMaskTex.SampleGrad(whitecapMaskSamp, uvHigh, mul(rotHigh, dWind_dx) * invHigh, mul(rotHigh, dWind_dy) * invHigh);
    float4 sBub  = whitecapMaskTex.SampleGrad(whitecapMaskSamp, uvBub,  mul(rotBub,  dWind_dx) * invBub,  mul(rotBub,  dWind_dy) * invBub);
    float4 sVHi  = whitecapMaskTex.SampleGrad(whitecapMaskSamp, uvVHi,  mul(rotVHi,  dWind_dx) * invVHi,  mul(rotVHi,  dWind_dy) * invVHi);

    // 1. Macro anti-tiling modulation (Channel A) + real-time Jacobian folding coupling
    //    Compressed crests (surfaceFolding > 0) thicken foam; stretched troughs (< 0) tear trails apart.
    //    Gentle far-field energy moderation compensates for mip-averaging of Channel R (~0.586) so distant
    //    swells stay deep ocean blue dotted with crisp silver-white ridges instead of milky horizon bands.
    float farHorizonAtten = lerp(1.0f, 0.60f, smoothstep(55.0f, 220.0f, camDist));
    float macroBreakup = lerp(0.68f, 1.28f, sLow.a);
    float baseEnergy = saturate(foamEnergy * macroBreakup * farHorizonAtten);
    float foldDelta = clamp(surfaceFolding, -0.85f, 1.40f) * (0.28f * max(foldModulation, 0.0f));
    float energyPresence = saturate(baseEnergy * 3.0f);
    float effectiveEnergy = saturate(baseEnergy + foldDelta * energyPresence);

    // 2. WaveWorks Additive Threshold Erosion:
    //    - highErode isolates crisp filigree ridges at low energy and thick frothy webs at high energy
    //    - lowErode stays UNCLAMPED so negative dark pockets carve authentic open-water voids out of trails
    float highErode = max(0.0f, sHigh.r - 1.0f + effectiveEnergy * 1.06f);
    float lowErode  = sLow.r - 1.0f + effectiveEnergy * 0.96f;
    float laceBase  = saturate(highErode * 1.42f + lowErode * 0.72f);

    // 3. Large-wave-prioritized fluffy breaking Wave Hats (Channel B) strictly on active breaking peaks
    float hatDistFade = 1.0f - smoothstep(85.0f, 260.0f, camDist);
    float waveHats = saturate(sVHi.b * 2.10f * hatExcessRaw * hatDistFade * (0.58f + 0.72f * sHigh.r) * lerp(0.75f, 1.22f, sLow.a));

    // 4. Clean skirt trim + non-linear contrast lift (pow 0.72) + 3-scale micro-bubble perforation (Channel G)
    //    Skirt trim prevents dusty low-alpha haze inside dark open-water pockets while keeping lacy filaments razor-crisp.
    //    Retain subtle 28% micro-pore aeration even on thick Wave Hats so 1.5m close-ups stay frothy rather than flat cream.
    float rawSurface = saturate(laceBase + waveHats);
    float trimmedSurface = rawSurface * smoothstep(0.04f, 0.18f, rawSurface);
    float shapedFoam = pow(max(trimmedSurface, 0.0f), 0.72f);
    float bubbleCut  = saturate(4.5f * (sBub.g - 0.76f));
    float foamMask   = saturate(shapedFoam * lerp(bubbleCut, 1.0f, saturate(waveHats * 0.90f) * 0.72f));

    // 5. Luminous aerated underwater bubble cloud glowing tightly beneath breaking crests & trails
    float cloudPattern = saturate(sLow.r * 0.62f + sHigh.r * 0.38f);
    float cloudSignal  = effectiveEnergy * 1.12f - (1.0f - cloudPattern) * 0.66f + hatExcessRaw * hatDistFade * 0.28f;
    o.subsurfaceCloud  = saturate(smoothstep(0.14f, 0.64f, cloudSignal) * (0.58f + 0.42f * saturate(waveHats * 1.5f + effectiveEnergy)) * 0.80f);

    o.surfaceFoam = foamMask;
    o.foamThickness = saturate(
        waveHats * (0.58f + 0.42f * sVHi.b)
        + foamMask * (0.28f + 0.48f * saturate(sHigh.r * 0.62f + sLow.r * 0.38f)) * (0.52f + 0.48f * effectiveEnergy));
    return o;
}

// ============================================================================
// Storm Giant-Wave Braided Foam Network (Sea of Thieves Style):
//   Evaluated in Lagrangian rest-surface coordinates (undisplacedXZ) so foam
//   veins naturally compress & pile up on sharp pinched wave peaks while draping
//   and stretching continuously down steep curved wave backs into deep troughs!
//     - Layer 1: Braided gale-sheared windrow rivers & fibrous ridged-FBM veins
//     - Layer 2: Stretched Voronoi (F2-F1) lacy webbing & elongated (F1) dark pores
//     - Layer 3: Sharp pinched wave-crest snow-white crowns & downwind spindrift
//     - Layer 4: Luminous pale storm-jade subsurface bubble veil under wave flanks
// ============================================================================

struct VividOceanStormFoamSample
{
    float surfaceFoam;      // Graded fibrous storm foam coverage (braided windrows + lacy veins + crest crowns)
    float foamThickness;    // Internal foam pile thickness (0.15 thin trough veil -> 1.0 thick boiling crest crown)
    float foamRelief;       // Tactile sculpted 3D foam relief for storm-wave micro-normal bump
    float subsurfaceVeil;   // Aerated storm-jade underwater bubble glow beneath foam streams & upper wave slopes
};

VividOceanStormFoamSample VividEvaluateOceanStormFoam(
    float2 undisplacedXZ,
    float2 dUndisplacedXZ_dx,
    float2 dUndisplacedXZ_dy,
    float2 worldXZ,
    float3 waveDispWS,
    float2 waveSlopeXZ,
    float jacobian,
    float trailingFoam,
    float2 windDirXZ,
    float time,
    float camDist,
    float foamScale,
    float waveHeightScale,
    float stormIntensity,
    float whitecapThreshold,
    Texture2D<float4> whitecapMaskTex,
    SamplerState whitecapMaskSamp)
{
    VividOceanStormFoamSample o;
    o.surfaceFoam = 0.0f;
    o.foamThickness = 0.0f;
    o.foamRelief = 0.0f;
    o.subsurfaceVeil = 0.0f;

    float storm = clamp(stormIntensity, 0.0f, 1.5f);
    if (storm <= 1e-3f)
        return o;

    float storm01 = saturate(storm);
    float distFade = 1.0f - smoothstep(260.0f, 1150.0f, camDist);
    if (distFade <= 1e-3f)
        return o;

    float2 fwd   = length(windDirXZ) > 1e-4f ? normalize(windDirXZ) : float2(0.86f, 0.51f);
    float2 right = float2(-fwd.y, fwd.x);
    float scale  = max(foamScale, 0.35f);

    // Distance LOD filters: razor-crisp fibrous webs near the ship/camera, smooth shimmer-free storm bands to horizon
    float nearDetail = 1.0f - smoothstep(22.0f, 115.0f, camDist);
    float midDetail  = 1.0f - smoothstep(65.0f, 340.0f, camDist);

    // 1. Lagrangian Wave-Draped Coordinates:
    //    Using undisplacedXZ guarantees sweeping foam streamlines pinch into sharp peaks (J < 0.4)
    //    and curve gracefully down giant wave backs into dark troughs!
    float2 lagXZ = lerp(worldXZ, undisplacedXZ, 0.90f);
    float2 lagWindUV = float2(dot(lagXZ, fwd), dot(lagXZ, right));

    // Wave-geometry signals (crest height, steepness, leeward back-slope vs dark rising front face, horizontal pinch)
    float normAmp     = max(waveHeightScale * 1.65f, 0.65f);
    float heightNorm  = saturate((waveDispWS.y / normAmp) * 0.52f + 0.46f);       // 0 = deep trough, 1 = towering peak
    float upperWave   = smoothstep(0.42f, 0.90f, heightNorm);                     // Upper wave shoulders
    float peakRidge   = smoothstep(0.68f, 0.97f, heightNorm);                     // Sharpest pyramidal wave peaks
    float slopeMag    = length(waveSlopeXZ);
    float steepFace   = smoothstep(0.32f, 0.95f, slopeMag);
    // Back slope = trailing leeward slope behind the crest where broken foam streams down!
    float backSlope   = smoothstep(-0.20f, 0.55f, dot(waveSlopeXZ, fwd));
    float pinchEnergy = saturate((whitecapThreshold + 0.08f * storm01 - jacobian) / max(abs(whitecapThreshold) + 0.52f, 0.52f));

    // 2. Macro Sweeping Gale Windrow Ribbons (curved organic storm foam streams + dramatic dark storm-water valleys!)
    float3 macroCurlN = VividOceanGradNoise2D(float2(lagWindUV.x * 0.022f - time * 0.042f, lagWindUV.y * 0.048f));
    float2 macroWarp  = float2(macroCurlN.z * 4.8f, -macroCurlN.y * 7.2f)
                      + float2(dot(waveSlopeXZ, fwd) * 1.45f, dot(waveSlopeXZ, right) * 2.85f);

    float2 riverCoord = float2(lagWindUV.x * 0.030f - time * 0.058f, lagWindUV.y * 0.125f) + macroWarp * 0.26f;
    float rBand0 = VividOceanGradNoise2D(riverCoord).x;
    float rBand1 = VividOceanGradNoise2D(riverCoord * float2(1.85f, 2.05f) + float2(7.4f, -3.9f)).x;
    // Broad sweeping windrow corridors separated by deep dark storm-water channels
    float windrowCorridor = smoothstep(0.28f, 0.78f, rBand0 * 0.65f + rBand1 * 0.35f);

    // Broad dark-water storm pockets (dramatic alternating dark valleys and foamy wave backs like Sea of Thieves!)
    float pocketNoise = VividOceanGradNoise2D(float2(lagWindUV.x * 0.028f - time * 0.032f, lagWindUV.y * 0.046f) + float2(19.2f, 5.1f)).x;
    float pocketMod   = lerp(0.32f, 1.12f, smoothstep(0.18f, 0.80f, pocketNoise));

    // 3. Silky Sweeping Fibrous Gale Streamlines (2-stage curl-warped braided streams — ZERO cow-spots, ZERO Voronoi dots!)
    float3 mesoCurlN  = VividOceanGradNoise2D(float2(lagWindUV.x * 0.080f - time * 0.072f, lagWindUV.y * 0.17f) + float2(3.7f, 12.4f));
    float2 veinWarp   = float2(mesoCurlN.z * 1.65f, -mesoCurlN.y * 2.85f) + macroWarp * 0.48f;

    // Long curved gale-whipped streamline coordinate space (~6:1 stretch along wind, curved by wave slope & curl!)
    float2 streakCoord = float2(lagWindUV.x * 0.13f - time * 0.16f, lagWindUV.y * 0.80f) * (scale * 0.48f) + veinWarp * 0.36f;

    // 4-octave wind-streaked fibrous sheets + braided ridge veins (stays crisp & fibrous even at 60-150m!)
    float s0 = VividOceanGradNoise2D(streakCoord * float2(0.70f, 0.92f)).x;
    float s1 = VividOceanGradNoise2D(streakCoord * float2(1.55f, 2.10f) + float2(11.3f, 6.7f)).x;
    float s2 = (midDetail > 1e-3f)
        ? VividOceanGradNoise2D(streakCoord * float2(3.25f, 4.40f) + float2(-5.2f, 17.9f)).x
        : 0.50f;
    float s3 = (nearDetail > 1e-3f)
        ? VividOceanGradNoise2D(streakCoord * float2(6.50f, 8.60f) + float2(23.1f, -9.4f)).x
        : 0.50f;

    float silkySheet = saturate(s0 * 0.40f + s1 * 0.32f + lerp(0.50f, s2, midDetail) * 0.18f + lerp(0.50f, s3, nearDetail) * 0.10f);

    // Multi-scale fibrous braided foam threads (sweeping silky white veins & wispy spindrift lines!)
    float v0 = pow(saturate(1.0f - abs(s0 * 2.0f - 1.0f)), 1.35f);
    float v1 = pow(saturate(1.0f - abs(s1 * 2.0f - 1.0f)), 1.30f);
    float v2 = pow(saturate(1.0f - abs(s2 * 2.0f - 1.0f)), 1.25f);
    float v3 = pow(saturate(1.0f - abs(s3 * 2.0f - 1.0f)), 1.20f);
    float fibrousVeins = saturate(v0 * 0.36f + v1 * 0.34f + lerp(0.38f, v2, midDetail) * 0.20f + lerp(0.35f, v3, nearDetail) * 0.10f);

    // Fine organic frothy seafoam detail via 2 hardware-aniso BC7 SampleGrad taps on undisplacedXZ
    // (shares OceanWhitecapMask_1024 R=filigree lace, G=3-scale micro-bubble pores, B=crown tufts)
    // so 1.5-2m close-ups in storm mode retain crisp perforated lace instead of blurry procedural gradients!
    float scaleNorm = clamp(scale * (1.0f / 1.65f), 0.35f, 2.5f);
    float2 dWind_dx = float2(dot(dUndisplacedXZ_dx, fwd), dot(dUndisplacedXZ_dx, right));
    float2 dWind_dy = float2(dot(dUndisplacedXZ_dy, fwd), dot(dUndisplacedXZ_dy, right));
    float2 stormWindUV = float2(dot(undisplacedXZ, fwd), dot(undisplacedXZ, right)) + float2(-time * 0.16f, 0.0f);
    const float2x2 rotStormLace = float2x2( 0.8290f,  0.5592f, -0.5592f,  0.8290f); // +34 deg
    const float2x2 rotStormBub  = float2x2( 0.5299f, -0.8480f,  0.8480f,  0.5299f); // -58 deg
    float invStormLace = scaleNorm * (1.0f / 6.8f);
    float invStormBub  = scaleNorm * (1.0f / 4.2f);
    float2 uvStormLace = mul(rotStormLace, stormWindUV) * invStormLace + float2(0.23f, 0.41f);
    float2 uvStormBub  = mul(rotStormBub,  stormWindUV) * invStormBub  + float2(0.57f, 0.13f);
    float4 sStormLace = whitecapMaskTex.SampleGrad(whitecapMaskSamp, uvStormLace, mul(rotStormLace, dWind_dx) * invStormLace, mul(rotStormLace, dWind_dy) * invStormLace);
    float4 sStormBub  = whitecapMaskTex.SampleGrad(whitecapMaskSamp, uvStormBub,  mul(rotStormBub,  dWind_dx) * invStormBub,  mul(rotStormBub,  dWind_dy) * invStormBub);

    float stormFiligree = sStormLace.r;
    float stormTufts    = sStormLace.b;
    float stormBubCut   = saturate(4.5f * (sStormBub.g - 0.76f));
    float microFroth    = saturate(stormFiligree * 0.62f + stormTufts * 0.38f);

    // 4. Feathered Multi-Strand Sea-of-Thieves Storm Foam Assembly:
    //    Soft wispy seafoam veil aura -> sweeping curved braided white ribbons -> dense sculpted breaking crest ridges!
    float trailBoost = saturate(trailingFoam * 0.92f) * (0.48f + 0.52f * windrowCorridor);
    float drapeEnv   = saturate(
        windrowCorridor * pocketMod * (0.44f + 0.42f * backSlope + 0.30f * upperWave)
        + trailBoost * (0.50f + 0.50f * backSlope)
        + steepFace * upperWave * 0.24f) * storm;

    // Layer A: Crisp lacy storm foam veil draping continuously down wave slopes & into troughs
    float veilDensity = drapeEnv * (0.44f + 0.72f * silkySheet + 0.38f * fibrousVeins + 0.24f * stormFiligree);
    float drapedVeilCov = smoothstep(0.26f, 0.76f, veilDensity)
                        * lerp(0.18f, 0.58f, saturate(silkySheet * 0.40f + fibrousVeins * 0.32f + stormFiligree * 0.28f));

    // Layer B: Sweeping curved braided white foam ribbons & wind-whipped filigree strands
    float spineDensity = drapeEnv * (0.24f + 1.05f * fibrousVeins + 0.28f * silkySheet) * (0.58f + 0.62f * stormFiligree);
    float braidedSpineCov = smoothstep(0.32f, 0.74f, spineDensity)
                          * lerp(0.42f, 0.90f, saturate(fibrousVeins * 0.52f + stormFiligree * 0.48f));

    // Layer C: Sculpted wind-sheared breaking crest ridges & spindrift plumes with crisp Wave-Hat tuft texture
    float crestEnergy = saturate(
        (pinchEnergy * (0.60f + 0.88f * peakRidge)
         + peakRidge * steepFace * 0.84f
         + trailBoost * upperWave * 0.64f) * storm);
    float crestFroth = saturate(fibrousVeins * 0.38f + stormFiligree * 0.34f + stormTufts * 0.36f);
    float crestCrownCov = smoothstep(0.24f, 0.70f, crestEnergy * (0.54f + 0.92f * crestFroth))
                        * lerp(0.70f, 0.98f, crestFroth);

    // Combine smoothly graded multi-strand storm foam + 3-scale micro-bubble perforation (preserving dense boiling crowns)
    float rawStormCov = saturate(max(crestCrownCov, max(braidedSpineCov, drapedVeilCov)));
    float totalCov = saturate(rawStormCov * lerp(stormBubCut, 1.0f, saturate(crestCrownCov * 0.85f) * 0.68f)) * distFade;
    o.surfaceFoam = totalCov;

    // Sculpted non-uniform thickness & 3D relief for volumetric storm wave billows
    float tCrown = crestCrownCov * lerp(0.64f, 1.00f, saturate(stormTufts * 0.55f + fibrousVeins * 0.45f));
    float tSpine = braidedSpineCov * lerp(0.32f, 0.76f, saturate(fibrousVeins * 0.55f + stormFiligree * 0.45f));
    float tVeil  = drapedVeilCov * lerp(0.10f, 0.34f, saturate(silkySheet * 0.60f + stormFiligree * 0.40f));
    o.foamThickness = saturate(max(tCrown, max(tSpine, tVeil))) * distFade;
    o.foamRelief    = saturate(o.foamThickness * 0.68f + (fibrousVeins * 0.16f + microFroth * 0.16f) * totalCov) * distFade;

    // Subtle aerated sea-glass storm veil tightly under breaking crests & braided ribbons (fades smoothly past 180m)
    float jadeDistFade = 1.0f - smoothstep(80.0f, 240.0f, camDist);
    float subMask = saturate(
        (drapedVeilCov * 0.36f + braidedSpineCov * 0.48f + crestCrownCov * 0.64f) * (0.45f + 0.55f * upperWave));
    o.subsurfaceVeil = saturate(subMask * storm01 * jadeDistFade);
    return o;
}

// ============================================================================
// Phase 6: Long-Range Analytical 19.47-Degree Kelvin Wake & Propeller Wash
//   - Byte-identical mirror of VividOceanKelvinWakeSystem.VividOceanWakeNodeGpuData
//   - Global and four-segment bounds reject samples outside the curved track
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
float4 _VividOceanWakeGroupBounds[32]; // 128 nodes, four segments per group, shared endpoints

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
    float2 washFlowDir = 0.0f.xx;
    float washFlowWeight = 0.0f;

    [loop]
    for (uint i = 0u; i + 1u < nodeCount; i++)
    {
        // Test once per group before touching the node buffer. Keep the original
        // segment order so overlapping wave packets accumulate identically.
        if ((i & 3u) == 0u)
        {
            float4 bounds = _VividOceanWakeGroupBounds[i >> 2u];
            if (any(worldXZ < bounds.xy) || any(worldXZ > bounds.zw))
            {
                i += 3u;
                continue;
            }
        }

        // Keep VGPR footprint minimal (node buffer is ~2 KB and L1-resident; avoid holding 12-VGPR cached structs).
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

        // --- A. Huygens Kelvin Wave Packet at segment midpoint ---
        float sMid = 0.5f * (a.posAndAge.w + b.posAndAge.w);
        float ageMid = 0.5f * (a.posAndAge.z + b.posAndAge.z);
        float maxAgeMid = max(0.5f * (a.strengthParams.z + b.strengthParams.z), 1.0f);
        float ageNorm = saturate(ageMid / maxAgeMid);
        float speedMid = 0.5f * (a.dirAndSpeed.z + b.dirAndSpeed.z);
        float speedScale = saturate(speedMid / 4.0f);
        float halfBeam = max(0.5f * (a.dirAndSpeed.w + b.dirAndSpeed.w), 0.35f);
        float kStr = 0.5f * (a.strengthParams.x + b.strengthParams.x) * kelvinGlobal;

        // Reject cheap ring-radius & age bounds BEFORE pow() and sqrt(abLenSq).
        if (kStr > 1e-4f && ageNorm < 0.995f && speedScale > 1e-3f && sMid > 0.8f)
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
                float2 dir = rel * rcp(r);

                float2 fwdRaw = a.dirAndSpeed.xy + b.dirAndSpeed.xy;
                float fwdLenSq = dot(fwdRaw, fwdRaw);
                float2 fwd = (fwdLenSq > 1e-8f) ? (fwdRaw * rsqrt(fwdLenSq)) : float2(0.0f, 1.0f);
                float2 right = float2(fwd.y, -fwd.x);

                // Suppress forward-facing hemisphere so waves stay behind bow along the 19.47 deg wedge
                float fwdDot = dot(dir, fwd);
                float aftMask = smoothstep(0.28f, -0.22f, fwdDot);
                float ageFade = (aftMask > 1e-3f) ? pow(saturate(1.0f - ageNorm), 1.35f) : 0.0f;
                if (aftMask > 1e-3f && ageFade > 1e-3f)
                {
                    float segLen = sqrt(abLenSq);
                    float dr = r - ringR;
                    float invSigma = rcp(sigma);
                    float normDr = dr * invSigma;
                    float ringEnv = exp(-0.5f * normDr * normDr) * aftMask;

                    // Riemann arc-length weight keeps integral amplitude invariant to node spacing
                    float bowRamp = smoothstep(0.8f, 4.5f, sMid);
                    float geomDecay = rsqrt(1.0f + sMid * 0.045f);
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
                        float core = exp(-uSq * 1.65f) * wAmp;
                        // Twin jets are offset from the track, not radial rings around
                        // each clamped segment endpoint. Fade the end caps along the tangent.
                        float axial = dot(dVec, ab) * (invW * rsqrt(abLenSq));
                        float lateral = sqrt(max(uSq - axial * axial, 0.0f)) - 0.72f;
                        float twin = exp(-lateral * lateral * 8.5f - axial * axial * 3.0f)
                            * smoothstep(38.0f, 3.5f, sSeg) * wAmp;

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

        // The three noise octaves only modulate foam and wash. The slope and
        // displacement above still apply to water with no breaking crests.
        [branch]
        if (cuspFoamAccum == 0.0f && washCoreMax == 0.0f && washTwinMax == 0.0f)
            return o;

        // World-space continuous lacy cellular foam breakup (ZERO Voronoi / UV seams on curved tracks!)
        float2 flowDir = (washFlowWeight > 1e-4f && length(washFlowDir) > 1e-4f)
            ? normalize(washFlowDir)
            : float2(0.0f, 1.0f);
        // A bounded local shear avoids stretching the noise indefinitely along a curved wake.
        float2 advect = float2(0.24f, 0.18f) * simTime + flowDir * 0.65f;

        float n0 = VividOceanGradNoise2DVal(worldXZ * 0.34f - advect);
        float n1 = VividOceanGradNoise2DVal(worldXZ * 0.92f + advect * 0.65f + float2(4.7f, 2.3f));
        float n2 = VividOceanGradNoise2DVal(worldXZ * 2.15f - advect * 0.45f + float2(11.3f, 7.9f));
        float fbm = n0 * 0.50f + n1 * 0.32f + n2 * 0.18f;

        // Soft lacy breakup on Kelvin 19.47 deg cusp whitewater
        float cuspRaw = saturate(cuspFoamAccum * normScale);
        float cuspLacy = cuspRaw * smoothstep(0.26f, 0.78f, fbm + cuspRaw * 0.32f);

        // Boiling aerated centerline propeller wash with lacy outer dissipation
        float washEnv = saturate(washCoreMax * 0.88f + washTwinMax * 0.48f);
        float washLacy = smoothstep(0.29f, 0.80f, fbm * 0.82f + washEnv * 0.42f + (n2 - 0.5f) * 0.78f);
        float washFoam = saturate(washEnv * washLacy * 1.08f);

        o.foamMask = saturate(max(cuspLacy * 0.82f, washFoam * 0.92f));
        o.propWashMask = saturate(washCoreMax * (0.55f + 0.45f * n0) * 0.78f);
    }

    return o;
}
#endif // VIVID_OCEAN_KELVIN_WAKE

// ============================================================================
// WaveWorks P2: 3D Open-Deck Vessel Hull Water-Exclusion Volumes
//   - Driven by VividOceanHullCutoutSystem (StructuredBuffer <= 16 hulls, < 2 KB)
//   - Zero RenderGraph / .vrdg / Depth-format changes
//   - O(1) world-space bounding-sphere early-reject skips 99%+ of open-ocean pixels
//   - Tests exact 3D point inside tapered V-hull interior (zero false distant-ocean masking!)
// ============================================================================

#if defined(VIVID_OCEAN_HULL_CUTOUT)
struct VividOceanHullCutoutVolume
{
    float4 worldToLocalRow0;
    float4 worldToLocalRow1;
    float4 worldToLocalRow2;
    float4 boundsCenterAndRadiusSq; // (centerWS.xyz, radiusSq)
    float4 localCenterAndFloodY;    // (localCenter.xyz, floodLocalRelativeY)
    float4 halfExtents;             // (halfWidthX, halfHeightY, halfLengthZ, 0)
    float4 shapeParams;             // (bowTaper, sternTaper, keelRise, 0)
};

StructuredBuffer<VividOceanHullCutoutVolume> _VividOceanHullCutouts;
float4 _VividOceanHullCutoutParams; // (activeCount, 0, 0, 0)

bool VividIsInsideOceanHullCutout(float3 posWS)
{
    int count = clamp((int)round(_VividOceanHullCutoutParams.x), 0, 16);
    if (count <= 0)
        return false;

    [loop]
    for (int i = 0; i < count; i++)
    {
        VividOceanHullCutoutVolume h = _VividOceanHullCutouts[i];
        float3 d = posWS - h.boundsCenterAndRadiusSq.xyz;
        if (dot(d, d) > h.boundsCenterAndRadiusSq.w)
            continue;

        float4 p4 = float4(posWS, 1.0f);
        float3 localPos = float3(
            dot(h.worldToLocalRow0, p4),
            dot(h.worldToLocalRow1, p4),
            dot(h.worldToLocalRow2, p4));
        float3 p = localPos - h.localCenterAndFloodY.xyz;

        float hx = max(h.halfExtents.x, 1e-4f);
        float hy = max(h.halfExtents.y, 1e-4f);
        float hz = max(h.halfExtents.z, 1e-4f);

        float u = p.z * rcp(hz);
        float zAbs = abs(u);
        if (zAbs > 1.0f || p.y > hy || p.y < -hy)
            continue;

        float taper = (u >= 0.0f) ? h.shapeParams.x : h.shapeParams.y;
        float zExp = 2.0f * rcp(max(taper, 0.25f));
        float wProfile = sqrt(max(1.0f - pow(max(zAbs, 1e-6f), zExp), 0.0f));
        float halfW = hx * wProfile;
        if (halfW <= 1e-4f || abs(p.x) > halfW)
            continue;

        float xNorm = saturate(abs(p.x) * rcp(halfW));
        float floorY = -hy + hy * h.shapeParams.z * (zAbs * zAbs * 0.65f + xNorm * xNorm * 0.35f);
        float minDryY = max(floorY, h.localCenterAndFloodY.w);
        if (p.y >= minDryY)
            return true;
    }

    return false;
}
#else
bool VividIsInsideOceanHullCutout(float3 posWS)
{
    return false;
}
#endif // VIVID_OCEAN_HULL_CUTOUT

#endif // VIVID_OCEAN_SAMPLING_INCLUDED
