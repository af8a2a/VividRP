Shader "Hidden/VividRP/OceanUnderwater"
{
    Properties
    {
    }

    HLSLINCLUDE
    #pragma target 5.0
    #pragma use_dxc
    #pragma multi_compile _ VIVID_OCEAN_FFT_CASCADES
    #pragma multi_compile _ VIVID_SHALLOW_WATER_GLOBAL_FIELD
    #pragma multi_compile _ VIVID_OCEAN_HULL_CUTOUT

    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Water/VividShallowWaterSampling.hlsl"
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Water/VividOceanSampling.hlsl"

    Texture2D<float4> _OceanUnderSceneColor;
    Texture2D<float> _OceanUnderSceneDepth;
    Texture2D<float> _OceanUnderOpaqueDepth;
    Texture2D<float> _OceanUnderDirShadow;
    Texture2D<float4> _OceanUnderGodRaysTex;

    float4 _OceanUnderViewportSize;   // (width, height, 1/width, 1/height)
    float4 _OceanUnderHalfSize;       // (halfW, halfH, 1/halfW, 1/halfH)
    float4 _OceanUnderSeaParams;      // (seaLevelY, waveHeightScale, waveChoppiness, meniscusHalfWidth)
    float4 _OceanUnderSunDirAndElev;  // (sunDirWS.xyz, sunElevation)
    float4 _OceanUnderSunRadiance;    // (sunRadiance.rgb, godRayIntensity)
    float4 _OceanUnderAbsorption;     // (sigmaR, sigmaG, sigmaB, absorptionScale)
    float4 _OceanUnderScatterColor;   // (scatterRGB, hgAnisotropy)
    float4 _OceanUnderDeepColor;      // (deepRGB, turbidityFogDensity)
    float4 _OceanUnderCausticsParams; // (causticsStrength, causticsScale, causticsDepthFade, causticsDispersion)
    float4 _OceanUnderGodRayParams;   // (godRayMaxDist, godRaySteps, underwaterDistMax, frameIndex)

    struct Attributes
    {
        uint vertexID : SV_VertexID;
        UNITY_VERTEX_INPUT_INSTANCE_ID
    };

    struct Varyings
    {
        float4 positionCS : SV_POSITION;
        float2 uv : TEXCOORD0;
        UNITY_VERTEX_OUTPUT_STEREO
    };

    Varyings VertFullscreen(Attributes input)
    {
        Varyings o;
        UNITY_SETUP_INSTANCE_ID(input);
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
        o.positionCS = GetFullScreenTriangleVertexPosition(input.vertexID);
        o.uv = 0.0f.xx;
        return o;
    }

    // Reconstruct world-space position matching Ocean.shader's exact ComputeWorldSpacePosition(screenUV, depth, UNITY_MATRIX_I_VP) contract.
    float3 ScreenUVToWorldPos(float2 screenUV, float deviceDepth)
    {
        return ComputeWorldSpacePosition(screenUV, deviceDepth, UNITY_MATRIX_I_VP);
    }

    float InterleavedGradientNoise(float2 pixelCoord, float frameIdx)
    {
        float2 p = pixelCoord + frameIdx * float2(5.588238f, 5.588238f);
        return frac(52.9829189f * frac(dot(p, float2(0.06711056f, 0.00583715f))));
    }

    float HenyeyGreensteinPhase(float cosTheta, float g)
    {
        float g2 = g * g;
        float denom = max(1.0f + g2 - 2.0f * g * cosTheta, 0.04f);
        return (1.0f - g2) / (4.0f * PI * denom * sqrt(denom));
    }

    // Samples live multi-cascade FFT displacement at undisplaced worldXZ (Cascades 0..2)
    float3 SampleOceanFftDisplacementRaw(float2 worldXZ, float ampScale, float chopScale)
    {
    #if defined(VIVID_OCEAN_FFT_CASCADES)
        float3 total = 0.0f.xxx;
        float lambda = max(_VividOceanCascadeParams.x * chopScale, 0.0f);
        int cascadeCount = clamp((int)round(_VividOceanCascadeParams.y), 1, 4);
        int maxC = min(cascadeCount, 3);
        float patchSizes[4] = {
            max(_VividOceanCascadePatchSizes.x, 0.5f),
            max(_VividOceanCascadePatchSizes.y, 0.5f),
            max(_VividOceanCascadePatchSizes.z, 0.5f),
            max(_VividOceanCascadePatchSizes.w, 0.5f)
        };
        [unroll]
        for (int c = 0; c < 3; c++)
        {
            if (c >= maxC)
                break;
            float2 uv = worldXZ / patchSizes[c];
            float4 disp = _VividOceanDisplacementArray.SampleLevel(sampler_LinearRepeat, float3(uv, (float)c), 0.0f);
            total += float3(disp.x * lambda, disp.y, disp.z * lambda) * ampScale;
        }
        return total * VividOceanSwellScale(worldXZ);
    #else
        return 0.0f.xxx;
    #endif
    }

    // Evaluates exact displaced world-space ocean surface Y at worldXZ using 2-iteration
    // fixed-point Trochoidal horizontal-chop inversion + local 2D shallow-water wake overlay.
    float EvaluateLiveOceanSurfaceY(float2 worldXZ)
    {
        float seaLevelY = _OceanUnderSeaParams.x;
        float ampScale = _OceanUnderSeaParams.y;
        float chopScale = _OceanUnderSeaParams.z;

        float2 restXZ = worldXZ;
        float3 d0 = SampleOceanFftDisplacementRaw(restXZ, ampScale, chopScale);
        restXZ = worldXZ - d0.xz;
        float3 d1 = SampleOceanFftDisplacementRaw(restXZ, ampScale, chopScale);
        restXZ = worldXZ - d1.xz;
        float3 d2 = SampleOceanFftDisplacementRaw(restXZ, ampScale, chopScale);

        float surfaceY = seaLevelY + d2.y;

    #if defined(VIVID_SHALLOW_WATER_GLOBAL_FIELD)
        VividShallowWaterSample swe = VividSampleGlobalShallowWater(float3(worldXZ.x, surfaceY, worldXZ.y));
        surfaceY += swe.heightOffset;
    #endif
        return surfaceY;
    }

    // Evaluates physical FFT-derivative convergence caustics at a given surface XZ coordinate.
    // Negative horizontal divergence -(dDx/dx + dDz/dz) corresponds directly to wave-lens focusing!
    float EvaluateFftWaveFocusingSingle(float2 surfXZ)
    {
    #if defined(VIVID_OCEAN_FFT_CASCADES)
        int cascadeCount = clamp((int)round(_VividOceanCascadeParams.y), 1, 4);
        float L1 = max(_VividOceanCascadePatchSizes.y, 1.0f);
        float L2 = max(_VividOceanCascadePatchSizes.z, 1.0f);
        float L3 = max(_VividOceanCascadePatchSizes.w, 0.5f);

        float4 deriv1 = _VividOceanDerivativesArray.SampleLevel(sampler_LinearRepeat, float3(surfXZ / L1, 1.0f), 0.0f);
        float4 deriv2 = _VividOceanDerivativesArray.SampleLevel(sampler_LinearRepeat, float3(surfXZ / L2, 2.0f), 0.0f);
        float4 deriv3 = (cascadeCount >= 4)
            ? _VividOceanDerivativesArray.SampleLevel(sampler_LinearRepeat, float3(surfXZ / L3, 3.0f), 0.0f)
            : float4(0.0f, 0.0f, 0.0f, 0.0f);

        // Horizontal convergence of wave facets (negative Jacobian trace = concave lens focusing sunlight)
        float conv2 = saturate(-(deriv2.z + deriv2.w) * 1.35f + 0.15f);
        float conv3 = saturate(-(deriv3.z + deriv3.w) * 1.15f + 0.12f);
        float slopeRidge = saturate(1.0f - length(deriv2.xy * 1.25f + deriv3.xy * 0.9f));

        // Dual-scale focusing network: crisp bright filaments where slope->0 and curvature converges
        float focusA = pow(saturate(conv2 * 0.72f + conv3 * 0.62f), 2.6f);
        float focusB = pow(saturate(slopeRidge * (0.45f + 0.75f * conv2 + 0.55f * conv3)), 4.2f);
        float swellMod = saturate(0.75f - (deriv1.z + deriv1.w) * 0.65f);
        return saturate((focusA * 1.15f + focusB * 1.45f) * swellMod);
    #else
        return VividEvaluateShallowCaustics(surfXZ, float2(0.86f, 0.51f), _Time.y, _OceanUnderCausticsParams.y, 0.9f);
    #endif
    }

    // Evaluates chromatic FFT-driven seabed/hull caustics with RGB dispersion split & Voronoi fine-scale breakup
    float3 EvaluateUnderwaterFftCaustics(float3 hitPosWS, float depthBelowSurface, float3 sunDirWS)
    {
        float strength = _OceanUnderCausticsParams.x;
        if (strength <= 1e-4f || depthBelowSurface <= 0.005f)
            return 0.0f.xxx;

        const float ior = 1.333f;
        float3 refractedSun = refract(-sunDirWS, float3(0.0f, 1.0f, 0.0f), rcp(ior));
        refractedSun = (dot(refractedSun, refractedSun) > 1e-4f) ? normalize(refractedSun) : float3(0.0f, -1.0f, 0.0f);

        // Trace from submerged hit point back up along refracted sun ray to the waving surface
        float2 sunOffset = (-refractedSun.xz / max(abs(refractedSun.y), 0.25f)) * depthBelowSurface;
        float2 baseSurfXZ = hitPosWS.xz + sunOffset;

        // Chromatic dispersion shift proportional to water depth (red/green/blue focus slightly offset)
        float dispMeters = _OceanUnderCausticsParams.w * min(depthBelowSurface * 0.06f, 0.28f);
        float2 dispDir = (length(sunDirWS.xz) > 1e-4f) ? normalize(sunDirWS.xz) : float2(0.86f, 0.51f);

        float cR = EvaluateFftWaveFocusingSingle(baseSurfXZ + dispDir * dispMeters);
        float cG = EvaluateFftWaveFocusingSingle(baseSurfXZ);
        float cB = EvaluateFftWaveFocusingSingle(baseSurfXZ - dispDir * dispMeters);

        // Blend subtle fine Voronoi capillary caustic detail for crisp near-seabed shimmer
        float fineCap = VividEvaluateShallowCaustics(baseSurfXZ * 0.65f, dispDir, _Time.y, _OceanUnderCausticsParams.y, 0.85f);
        float3 caustics = float3(cR, cG, cB) * 0.82f + fineCap.xxx * float3(0.32f, 0.36f, 0.40f);

        // Smooth fade right near zero depth (avoid seam) and exponential attenuation with depth
        float nearFade = smoothstep(0.02f, 0.35f, depthBelowSurface);
        float depthFade = exp(-depthBelowSurface / max(_OceanUnderCausticsParams.z, 0.5f));
        return caustics * (strength * nearFade * depthFade);
    }

    float3 EvaluateBeerLambertTransmittance(float distanceMeters)
    {
        float3 sigma = max(_OceanUnderAbsorption.rgb * _OceanUnderAbsorption.w, 1e-4f.xxx);
        return exp(-sigma * max(distanceMeters, 0.0f));
    }

    // =========================================================================
    // Pass 0: Half-Resolution Volumetric Underwater God Rays
    //   Outputs float4(PreExposedGodRaysRGB, LinearUnderwaterRayDist)
    // =========================================================================
    float4 FragGodRaysHalfRes(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float2 uv = input.positionCS.xy * _OceanUnderHalfSize.zw;

        float sceneRawDepth = _OceanUnderSceneDepth.SampleLevel(sampler_PointClamp, uv, 0).r;
        float opaqueRawDepth = _OceanUnderOpaqueDepth.SampleLevel(sampler_PointClamp, uv, 0).r;

        float3 nearPosWS = ScreenUVToWorldPos(uv, UNITY_NEAR_CLIP_VALUE);
        float liveWaveNear = EvaluateLiveOceanSurfaceY(nearPosWS.xz);
        float meniscusHalf = max(_OceanUnderSeaParams.w, 0.015f);

        // Skip rays that start clearly in air above the wave surface
        if (nearPosWS.y > liveWaveNear + meniscusHalf * 1.5f)
            return float4(0.0f, 0.0f, 0.0f, 0.0f);

        float3 midPosWS = ScreenUVToWorldPos(uv, 0.5f);
        float3 rayDir = SafeNormalize(midPosWS - nearPosWS);

        bool hasSceneHit = (sceneRawDepth != UNITY_RAW_FAR_CLIP_VALUE);
        bool hasOpaqueHit = (opaqueRawDepth != UNITY_RAW_FAR_CLIP_VALUE);
        float linearSceneZ = hasSceneHit ? LinearEyeDepth(sceneRawDepth, _ZBufferParams) : _OceanUnderGodRayParams.z;
        float linearOpaqueZ = hasOpaqueHit ? LinearEyeDepth(opaqueRawDepth, _ZBufferParams) : _OceanUnderGodRayParams.z;
        bool hitIsOceanUnderside = hasSceneHit && (!hasOpaqueHit || (linearSceneZ < linearOpaqueZ - 0.008f));
        float camForwardDot = max(dot(rayDir, -UNITY_MATRIX_V[2].xyz), 0.15f);
        float rayDistToHit = min(linearSceneZ / camForwardDot, _OceanUnderGodRayParams.z);

        float godRayIntensity = _OceanUnderSunRadiance.w;
        float sunElevation = _OceanUnderSunDirAndElev.w;
        if (godRayIntensity <= 1e-4f || sunElevation <= 1e-3f)
            return float4(0.0f, 0.0f, 0.0f, rayDistToHit);

        float marchMax = min(rayDistToHit, _OceanUnderGodRayParams.x);
        float nearDist = max(length(nearPosWS - _WorldSpaceCameraPos), 0.05f);
        if (marchMax <= nearDist + 0.05f)
            return float4(0.0f, 0.0f, 0.0f, rayDistToHit);

        int steps = clamp((int)round(_OceanUnderGodRayParams.y), 8, 24);
        float stepLen = (marchMax - nearDist) / (float)steps;
        float jitter = InterleavedGradientNoise(input.positionCS.xy, _OceanUnderGodRayParams.w);

        float3 sunDirWS = SafeNormalize(_OceanUnderSunDirAndElev.xyz);
        float3 sunRad = max(_OceanUnderSunRadiance.rgb, 0.0f.xxx);
        float cosTheta = dot(rayDir, sunDirWS);
        float phase = lerp(1.0f / (4.0f * PI), HenyeyGreensteinPhase(cosTheta, _OceanUnderScatterColor.w), 0.78f);

        // Only modulate God Rays by opaque screen-space shadow when the ray actually hits submerged opaque geometry
        // (never sample shadow from above-water cabin/cliffs behind the ocean underside!)
        float hitShadow = (!hitIsOceanUnderside && hasOpaqueHit)
            ? _OceanUnderDirShadow.SampleLevel(sampler_LinearClamp, uv, 0).r
            : 1.0f;
        float shaftShadowMod = lerp(0.62f, 1.0f, hitShadow);

        const float ior = 1.333f;
        float3 refractedSun = refract(-sunDirWS, float3(0.0f, 1.0f, 0.0f), rcp(ior));
        refractedSun = (dot(refractedSun, refractedSun) > 1e-4f) ? normalize(refractedSun) : float3(0.0f, -1.0f, 0.0f);
        float2 sunRayTiltXZ = -refractedSun.xz / max(abs(refractedSun.y), 0.25f);

        float seaLevelY = _OceanUnderSeaParams.x;
        float3 scatterTint = max(_OceanUnderScatterColor.rgb, 0.02f.xxx);
        float3 accumShafts = 0.0f.xxx;

        [loop]
        for (int i = 0; i < steps; i++)
        {
            float t = nearDist + ((float)i + jitter) * stepLen;
            float3 sampleWS = _WorldSpaceCameraPos + rayDir * t;
            float depthBelowSea = seaLevelY - sampleWS.y;
            if (depthBelowSea < -0.5f)
                continue;

            float dSub = max(depthBelowSea, 0.02f);
            float2 surfXZ = sampleWS.xz + sunRayTiltXZ * dSub;

            // Live FFT wave-lens focusing shaft modulation
            float waveShaft = EvaluateFftWaveFocusingSingle(surfXZ);
            float shaftFactor = 0.22f + waveShaft * 1.85f;

            // Spectral attenuation from surface -> sample point -> camera
            float3 sunTrans = EvaluateBeerLambertTransmittance(dSub / max(abs(refractedSun.y), 0.35f));
            float3 viewTrans = EvaluateBeerLambertTransmittance(t);

            accumShafts += (sunTrans * viewTrans) * (shaftFactor * stepLen);
        }

        float3 godRaysLit = accumShafts * scatterTint * sunRad * (phase * sunElevation * godRayIntensity * shaftShadowMod * 0.38f);
        float3 godRaysPreExposed = VividApplyPreExposure(min(godRaysLit, 12.0f.xxx));
        return float4(max(godRaysPreExposed, 0.0f.xxx), rayDistToHit);
    }

    // =========================================================================
    // Pass 1: Full-Resolution Underwater Optical Composite + Meniscus Waterline
    // =========================================================================
    float3 SampleGodRaysBilateral(float2 uv, float centerRayDist)
    {
        float2 halfTexel = _OceanUnderHalfSize.zw;
        float2 baseUV = uv - halfTexel * 0.5f;

        float4 s00 = _OceanUnderGodRaysTex.SampleLevel(sampler_PointClamp, baseUV + float2(0.0f, 0.0f), 0);
        float4 s10 = _OceanUnderGodRaysTex.SampleLevel(sampler_PointClamp, baseUV + float2(halfTexel.x, 0.0f), 0);
        float4 s01 = _OceanUnderGodRaysTex.SampleLevel(sampler_PointClamp, baseUV + float2(0.0f, halfTexel.y), 0);
        float4 s11 = _OceanUnderGodRaysTex.SampleLevel(sampler_PointClamp, baseUV + halfTexel, 0);

        float invSigma = rcp(max(centerRayDist * 0.18f, 0.45f));
        float w00 = exp(-abs(s00.a - centerRayDist) * invSigma) + 1e-4f;
        float w10 = exp(-abs(s10.a - centerRayDist) * invSigma) + 1e-4f;
        float w01 = exp(-abs(s01.a - centerRayDist) * invSigma) + 1e-4f;
        float w11 = exp(-abs(s11.a - centerRayDist) * invSigma) + 1e-4f;

        return (s00.rgb * w00 + s10.rgb * w10 + s01.rgb * w01 + s11.rgb * w11) / (w00 + w10 + w01 + w11);
    }

    float4 FragUnderwaterComposite(Varyings input) : SV_Target
    {
        UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
        float2 uv = input.positionCS.xy * _OceanUnderViewportSize.zw;

        float3 nearPosWS = ScreenUVToWorldPos(uv, UNITY_NEAR_CLIP_VALUE);
        float liveWaveNear = EvaluateLiveOceanSurfaceY(nearPosWS.xz);
        float meniscusHalf = max(_OceanUnderSeaParams.w, 0.015f);
        float signedNearHeight = nearPosWS.y - liveWaveNear;

        // Fast-path: pixel's near-plane point is cleanly in air or inside a dry below-waterline hull cabin
        if (signedNearHeight > meniscusHalf || VividIsInsideOceanHullCutout(nearPosWS))
        {
            return _OceanUnderSceneColor.SampleLevel(sampler_PointClamp, uv, 0);
        }

        // Meniscus parameter: +1 = air edge, 0 = exact water-air film center, -1 = fully submerged
        float meniscusT = clamp(signedNearHeight / meniscusHalf, -1.0f, 1.0f);
        float underwaterWeight = smoothstep(1.0f, -1.0f, meniscusT);
        float inMeniscusBand = (1.0f - meniscusT * meniscusT); // smooth bell curve peaking at 0

        // Curved lens meniscus UV refraction distortion inside the thin water-air interface band
        float2 sampleUV = uv;
        if (inMeniscusBand > 1e-4f)
        {
            float2 meniscusOffset = float2(0.0f, -sin(meniscusT * PI) * 0.0085f * inMeniscusBand);
            sampleUV = clamp(uv + meniscusOffset, 0.001f.xx, 0.999f.xx);
        }

        float3 sceneColor = max(_OceanUnderSceneColor.SampleLevel(sampler_LinearClamp, sampleUV, 0).rgb, 0.0f.xxx);
        float sceneRawDepth = _OceanUnderSceneDepth.SampleLevel(sampler_PointClamp, sampleUV, 0).r;
        float opaqueRawDepth = _OceanUnderOpaqueDepth.SampleLevel(sampler_PointClamp, sampleUV, 0).r;

        float3 midPosWS = ScreenUVToWorldPos(sampleUV, 0.5f);
        float3 rayDir = SafeNormalize(midPosWS - nearPosWS);
        float camForwardDot = max(dot(rayDir, -UNITY_MATRIX_V[2].xyz), 0.15f);

        bool hasSceneHit = (sceneRawDepth != UNITY_RAW_FAR_CLIP_VALUE);
        bool hasOpaqueHit = (opaqueRawDepth != UNITY_RAW_FAR_CLIP_VALUE);

        float linearSceneZ = hasSceneHit ? LinearEyeDepth(sceneRawDepth, _ZBufferParams) : _OceanUnderGodRayParams.z;
        float linearOpaqueZ = hasOpaqueHit ? LinearEyeDepth(opaqueRawDepth, _ZBufferParams) : _OceanUnderGodRayParams.z;
        float rayDist = min(linearSceneZ / camForwardDot, _OceanUnderGodRayParams.z);

        // Ocean.shader writes depth on !isFrontFace, whereas _OpaqueDepthTexture excludes the ocean mesh.
        // Therefore sceneZ < opaqueZ identifies rays hitting the Ocean Underside (Snell's Window / TIR)!
        bool hitIsOceanUnderside = hasSceneHit && (!hasOpaqueHit || (linearSceneZ < linearOpaqueZ - 0.008f));

        float3 sunDirWS = SafeNormalize(_OceanUnderSunDirAndElev.xyz);
        float sunElevation = _OceanUnderSunDirAndElev.w;
        float3 sunRad = max(_OceanUnderSunRadiance.rgb, 0.0f.xxx);

        // -----------------------------------------------------------------
        // 1. FFT-Derivative Shadowed Caustics on Submerged Seabed, Reefs & Hulls
        // -----------------------------------------------------------------
        float3 litScene = sceneColor;
        if (hasSceneHit && !hitIsOceanUnderside && _OceanUnderCausticsParams.x > 1e-4f)
        {
            float3 hitPosWS = ScreenUVToWorldPos(sampleUV, sceneRawDepth);
            float surfaceYAtHit = EvaluateLiveOceanSurfaceY(hitPosWS.xz);
            float depthBelowSurf = surfaceYAtHit - hitPosWS.y;
            if (depthBelowSurf > 0.005f)
            {
                float dirShadow = _OceanUnderDirShadow.SampleLevel(sampler_LinearClamp, sampleUV, 0).r;
                float3 caustics = EvaluateUnderwaterFftCaustics(hitPosWS, depthBelowSurf, sunDirWS);
                // Distance fade so distant seabed caustics stay crisp without shimmering
                float distFade = 1.0f - smoothstep(22.0f, 65.0f, rayDist);
                float3 causticsPreExposed = VividApplyPreExposure(caustics * sunRad * (dirShadow * sunElevation * distFade * 0.95f));
                litScene += causticsPreExposed;
            }
        }

        // -----------------------------------------------------------------
        // 2. Beer-Lambert Spectral Absorption + Depth-Dependent In-Scattering + HG Sun Halo
        // -----------------------------------------------------------------
        float3 transmittance = EvaluateBeerLambertTransmittance(rayDist);

        // Ambient underwater in-scattering dims naturally as camera dives deeper into the water column
        float camSubmergeDepth = max(_OceanUnderSeaParams.x - _WorldSpaceCameraPos.y, 0.0f);
        float3 depthAmbientAtten = EvaluateBeerLambertTransmittance(camSubmergeDepth * 0.65f);

        float cosTheta = dot(rayDir, sunDirWS);
        float hgPhase = HenyeyGreensteinPhase(cosTheta, _OceanUnderScatterColor.w);
        float upFactor = smoothstep(-0.55f, 0.55f, rayDir.y);

        float3 baseWaterScatter = lerp(_OceanUnderDeepColor.rgb, _OceanUnderScatterColor.rgb, upFactor)
            * (0.35f + 0.65f * sunElevation);
        float3 solarForwardScatter = _OceanUnderScatterColor.rgb * sunRad * (hgPhase * sunElevation * 0.22f);
        float3 inScatterPreExposed = VividApplyPreExposure((baseWaterScatter + solarForwardScatter) * depthAmbientAtten);

        // When looking out into infinite deep open water (no seabed mesh), ensure the abyssal background
        // seamlessly uses deep underwater scatter instead of SkyAtmosphere's black sub-horizon pixels.
        if (!hasSceneHit)
            litScene = inScatterPreExposed;

        // Composite Beer-Lambert attenuation + in-scattering medium
        float3 underwaterColor = litScene * transmittance + inScatterPreExposed * (1.0f - transmittance);

        // -----------------------------------------------------------------
        // 3. Depth-Aware Bilateral Upsampled Volumetric Underwater God Rays
        // -----------------------------------------------------------------
        if (_OceanUnderSunRadiance.w > 1e-4f && sunElevation > 1e-3f)
        {
            float3 godRays = SampleGodRaysBilateral(sampleUV, rayDist);
            underwaterColor += godRays;
        }

        // -----------------------------------------------------------------
        // 4. Blend Across Half-Submerged Meniscus Waterline (with Dual-Rim Specular Film)
        // -----------------------------------------------------------------
        float3 finalColor = lerp(sceneColor, underwaterColor, underwaterWeight);
        if (inMeniscusBand > 1e-4f)
        {
            // Dark TIR edge just beneath the film + bright refracted sky/sun specular rim right at the crest
            float darkBand = exp(-pow((meniscusT + 0.35f) * 2.6f, 2.0f));
            float brightRim = exp(-pow((meniscusT - 0.20f) * 3.2f, 2.0f));
            finalColor *= lerp(1.0f, 0.58f, darkBand * 0.65f);
            float3 meniscusRimTint = lerp(_OceanUnderScatterColor.rgb * 1.4f, float3(0.82f, 0.96f, 1.0f), 0.55f);
            float3 rimGlow = VividApplyPreExposure(meniscusRimTint * (sunRad * (0.22f * sunElevation) + 0.35f.xxx));
            finalColor += rimGlow * (brightRim * 0.55f);
        }

        return float4(max(finalColor, 0.0f.xxx), 1.0f);
    }
    ENDHLSL

    SubShader
    {
        Tags { "RenderPipeline" = "VividRenderPipeline" }

        // Pass 0: Half-Res Volumetric Underwater God Rays
        Pass
        {
            Name "OceanUnderwaterGodRays"
            Cull Off
            ZWrite Off
            ZTest Always
            Blend One Zero

            HLSLPROGRAM
            #pragma vertex VertFullscreen
            #pragma fragment FragGodRaysHalfRes
            ENDHLSL
        }

        // Pass 1: Full-Res Underwater Optical Composite + Meniscus Waterline
        Pass
        {
            Name "OceanUnderwaterComposite"
            Cull Off
            ZWrite Off
            ZTest Always
            Blend One Zero

            HLSLPROGRAM
            #pragma vertex VertFullscreen
            #pragma fragment FragUnderwaterComposite
            ENDHLSL
        }
    }

    FallBack Off
}
