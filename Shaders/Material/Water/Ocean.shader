// VividRP Physically-Based Forward Real Ocean Shader (Phase 1 + FFT Cascade Ready)
//   - Runs in ForwardRefractionPass (LightMode = "VividRefraction") directly after OpaqueColorPyramidPass:
//       * Multi-band 3D Choppy Trochoidal/Gerstner ocean waves (pre-wired for Phase 2 GPU FFT cascades)
//       * Exact horizontal Jacobian folding determinant -> physical deep-sea Whitecaps & Langmuir wind streaks
//       * Distance-filtered Slope-Variance + Curvature Specular Anti-Aliasing (silky shimmer-free horizon)
//       * Dual-Lobe Physical GGX Sun Glint (sharp primary specular + wide sun glitter path to horizon)
//       * Backlit Wave-Crest Subsurface Scattering (emerald/turquoise at noon, golden-jade at sunset)
//       * Seamless Deep-Ocean Volume Scattering <-> Shallow Coastal Snell Refraction, Beer-Lambert, Caustics & Surf
//       * 24-step Screen-Space Local Reflections (SSR) + Physical Sky IBL + UE5 SkyAtmosphere Aerial Perspective
//       * Live VividWindSystem wind direction/speed coupling + VividShallowWaterSystem local wake overlay
Shader "VividRP/Material/Water/Ocean"
{
    Properties
    {
        [Header(Ocean Waves and Wind Coupling)]
        _WaveHeightScale ("Wave Height Scale", Range(0.0, 2.5)) = 1.0
        _WaveChoppiness ("Wave Choppiness (Horizontal Pinch)", Range(0.0, 1.5)) = 0.88
        _WaveSpeed ("Wave Time Scale", Range(0.0, 2.5)) = 1.0
        _WindDirection ("Base Swell Direction (XZ)", Vector) = (0.86, 0.0, 0.51, 0.0)
        _WindCoupling ("VividWind Direction & Chop Coupling", Range(0.0, 1.5)) = 0.75
        _CapillaryScale ("Micro Capillary Scale", Range(0.5, 16.0)) = 2.8
        _CapillarySpeed ("Micro Capillary Speed", Range(0.0, 4.0)) = 1.15
        _CapillaryStrength ("Micro Capillary Normal Strength", Range(0.0, 0.5)) = 0.14
        [Normal] _DetailNormalMap ("Optional Detail Normal Map", 2D) = "bump" {}
        _DetailNormalScale ("Detail Normal Scale", Range(0.0, 1.5)) = 0.0
        _DetailNormalTiling ("Detail Normal World Tiling", Range(0.05, 4.0)) = 0.25

        [Header(Deep Ocean Optics and Wave Crest SSS)]
        _DeepScatterColor ("Deep Ocean Scatter Color", Color) = (0.012, 0.068, 0.115, 1.0)
        _ShallowColor ("Shallow Coastal Tint", Color) = (0.68, 0.94, 0.90, 1.0)
        _AbsorptionColor ("Coastal Beer-Lambert Absorption", Color) = (0.04, 0.28, 0.32, 1.0)
        _AbsorptionDepth ("Coastal Absorption Depth (m)", Range(0.2, 12.0)) = 2.6
        _ShallowTransitionDepth ("Shallow-to-Deep Transition (m)", Range(0.5, 16.0)) = 5.5
        _Turbidity ("Coastal Turbidity", Range(0.0, 1.0)) = 0.12
        _WaterIOR ("Seawater IOR", Range(1.1, 1.5)) = 1.333
        _EdgeFadeDepth ("Shoreline Soft Feather Depth (m)", Range(0.01, 0.6)) = 0.12
        _WetShoreDarkening ("Wet Coastal Rock Darkening", Range(0.0, 0.6)) = 0.35
        _ShoreWetHeight ("Dynamic Shoreline Wet Band Height (m)", Range(0.0, 4.0)) = 1.65
        _SandDryHalfLife ("Sand Moisture Half-Life (s, 0 disables history)", Range(0.0, 30.0)) = 7.5
        _ShoreWetGlossiness ("Dynamic Shoreline Wet Sheen Gloss", Range(0.0, 1.5)) = 0.90
        _RockCrashWashIntensity ("Rock-Face Wave Crash Wash", Range(0.0, 2.0)) = 1.15
        _ShoalingDepth ("Coastal Shoaling Depth (m)", Range(0.5, 12.0)) = 4.2
        _ShoalingNormalDamp ("Coastal Slope Damping", Range(0.0, 0.9)) = 0.58
        _ShoalingSurfBoost ("Coastal Breaking Surf Boost", Range(0.0, 2.0)) = 0.85
        _CoastalRefractionStrength ("Coastal Snell Wave Refraction", Range(0.0, 1.5)) = 0.85
        _CoastalBreakerAmplitude ("Coastal Shoaling Breaker Height (m)", Range(0.0, 1.2)) = 0.32
        _CoastalBreakerWavelength ("Coastal Shoaling Wavelength (m)", Range(4.0, 28.0)) = 12.5

        [Header(Subsurface Scattering in Wave Crests)]
        _ScatterColor ("Body Subsurface Scatter Tint", Color) = (0.02, 0.26, 0.30, 1.0)
        _CrestScatterColor ("Wave-Crest Backlit SSS Tint", Color) = (0.06, 0.58, 0.48, 1.0)
        _ScatterStrength ("Wave-Crest SSS Intensity", Range(0.0, 3.0)) = 1.15
        _ScatterDistortion ("SSS Normal Distortion", Range(0.0, 1.0)) = 0.42
        _ScatterPower ("SSS Forward Focus Power", Range(1.0, 12.0)) = 4.2

        [Header(Reflections Specular AA and Sun Glint)]
        _Smoothness ("Base Water Smoothness", Range(0.6, 0.998)) = 0.968
        _SpecularAAStrength ("Specular AA Curvature Filter", Range(0.0, 2.0)) = 0.65
        _GlitterStrength ("Wide Sun Glitter Path Weight", Range(0.0, 1.0)) = 0.22
        _GlitterRoughness ("Wide Sun Glitter Roughness", Range(0.08, 0.45)) = 0.19
        _ReflectionIntensity ("Reflection Intensity", Range(0.0, 2.0)) = 1.05
        _SSRStrength ("Coastal / Island SSR Weight", Range(0.0, 1.0)) = 0.72
        _SSRMaxDistance ("SSR Trace Distance (m)", Range(2.0, 48.0)) = 22.0
        _SSRThickness ("SSR Hit Thickness (m)", Range(0.05, 1.5)) = 0.35
        _HorizonRoughness ("Horizon Distance Roughness", Range(0.02, 0.45)) = 0.14

        [Header(Refraction and Coastal Caustics)]
        _RefractionStrength ("Coastal Refraction Strength", Range(0.0, 2.0)) = 0.95
        _CausticsStrength ("Coastal Caustics Intensity", Range(0.0, 2.0)) = 0.42
        _CausticsScale ("Coastal Caustics Scale", Range(0.2, 6.0)) = 1.65
        _CausticsSpeed ("Coastal Caustics Speed", Range(0.0, 3.0)) = 0.85
        _CausticsDepthFade ("Coastal Caustics Max Depth (m)", Range(0.2, 8.0)) = 3.2

        [Header(Three Layer Ocean Foam)]
        _FoamColor ("Foam Albedo", Color) = (0.91, 0.95, 0.97, 1.0)
        _FoamScale ("Foam Cellular Scale", Range(0.2, 8.0)) = 1.65
        [NoScaleOffset] _OceanWhitecapMaskMap ("Open-Sea Whitecap Mask (RGBA Override)", 2D) = "black" {}
        _WhitecapThreshold ("Whitecap Jacobian Threshold", Range(-0.5, 1.0)) = 0.38
        _WhitecapIntensity ("Deep-Sea Whitecaps Intensity", Range(0.0, 2.5)) = 0.88
        _WhitecapHatsThreshold ("Whitecap Wave-Hat Threshold", Range(0.0, 1.5)) = 0.44
        _WhitecapFoldModulation ("Whitecap Jacobian Fold Modulation", Range(0.0, 2.0)) = 1.0
        _FoamLeadrRoughnessBoost ("Whitecap LEADR Roughness Boost", Range(0.0, 0.5)) = 0.22
        _WindStreakIntensity ("Langmuir Wind Streaks Intensity", Range(0.0, 1.5)) = 0.32
        _ShoreSurfDepth ("Shoreline Surf Band Depth (m)", Range(0.0, 3.0)) = 0.85
        _ShoreSurfSpeed ("Shoreline Surf Swash Speed", Range(0.0, 5.0)) = 1.85
        _ShoreSurfIntensity ("Shoreline Surf Intensity", Range(0.0, 2.0)) = 0.72
        [Enum(ProceduralHydrodynamic, 0, MultiRampTexture, 1)] _ShoreFoamMode ("Shore Foam Mode", Float) = 0.0
        [NoScaleOffset] _ShoreFoamMaskMap ("Shore Foam RGB Mask (R=Wisp G=Lace B=Dense A=Breakup)", 2D) = "black" {}
        [NoScaleOffset] _ShoreFoamRampMap ("Shore Foam Multi-Ramp LUT (U=Amount, RGB=Weights, A=Veil)", 2D) = "white" {}
        _ShoreFoamTileScale ("Shore Multi-Ramp World Tile Scale", Range(0.02, 0.5)) = 0.11
        _ShoreFoamFlowSpeed ("Shore Multi-Ramp Flow Speed", Range(0.0, 2.0)) = 0.36
        _ShoreFoamDistortion ("Shore Multi-Ramp Organic Distortion", Range(0.0, 1.2)) = 0.42
        _ShoreFoamContrast ("Shore Multi-Ramp Crisp Contrast", Range(0.5, 2.5)) = 1.35
        _ShoreFoamLifecycle ("Shore Foam Breaker Tracking", Range(0.0, 1.0)) = 0.0
        _ShoreFoamHalfLife ("Stranded Foam Half-Life (s, 0 disables history)", Range(0.0, 8.0)) = 2.8
        _ShoreFoamHeight ("Beach Foam Peak Height (m)", Range(0.0, 0.04)) = 0.022
        [NoScaleOffset] _OceanCloudMap ("Cloud Shadow Coverage", 2D) = "black" {}
        [HideInInspector] _OceanCloudProjection ("Cloud UV Offset, Scale and Strength", Vector) = (0, 0, 0, 0)
        _LocalWakeScale ("VividShallowWater Wake Coupling", Range(0.0, 2.0)) = 1.0
        _StormFoamIntensity ("Storm Giant-Wave Foam Boost", Range(0.0, 1.5)) = 0.0
        _StormCrestJadeGlow ("Storm Thin-Crest Jade Glow", Range(0.0, 2.0)) = 1.0

        [Header(Reef Foam Dynamics and Rock Runoff Tuning)]
        _ReefFoamBaseDecay ("Reef Foam Base Decay (1/s)", Range(0.05, 1.5)) = 0.25
        _ReefFoamBoilCollapse ("Reef Foam Thick Boil Collapse (1/s)", Range(0.0, 3.0)) = 0.92
        _ReefFoamDistanceFade ("Reef Foam Wake Distance Decay (1/s)", Range(0.0, 1.5)) = 0.38
        _ReefFoamFootDecay ("Reef Foam Windward Foot Extra Decay (1/s)", Range(0.0, 1.5)) = 0.11
        _ReefFoamImpactRate ("Reef Foam Crest Impact Birth Rate", Range(1.0, 40.0)) = 20.0
        _ReefFoamRippleSuppress ("Reef Foam Small-Wave Suppression", Range(0.0, 1.0)) = 0.65
        _ReefFoamDriftScale ("Reef Foam Mean Drift Speed Scale", Range(0.0, 3.0)) = 1.0
        _ReefFoamOrbitalScale ("Reef Foam FFT Orbital Slosh Scale", Range(0.0, 2.0)) = 1.0
        _ReefFoamDensityGamma ("Reef Foam Peak/Trough Density Gamma", Range(0.35, 1.5)) = 0.62
        _ReefFoamTroughMinOpacity ("Reef Foam Thin-Lace Min Opacity", Range(0.05, 0.85)) = 0.38
        _ReefFoamSplashReach ("Rock Runoff Splashback Reach (m)", Range(0.15, 1.5)) = 0.68
        _ReefFoamSplashStrength ("Rock Runoff Splashback Strength", Range(0.0, 2.0)) = 1.0
        _RockRunoffFoamDecayScale ("Rock Surface Foam Decay Speed", Range(0.25, 3.0)) = 1.0
        _RockRunoffFoamCoverage ("Rock Surface Foam Coverage Scale", Range(0.0, 2.0)) = 1.0

        [Header(Debug)]
        [Enum(Final, 0, WaterDepth, 1, WorldNormal, 2, WaveCrestSSS, 3, FoamAndJacobian, 4, SpecularAA, 5, ReflectionOnly, 6, WaveHeight, 7, WorldShadowAndLEADR, 8)]
        _DebugMode ("Debug View Mode", Float) = 0.0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "VividRenderPipeline"
            "IgnoreProjector" = "True"
        }

        HLSLINCLUDE
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Input.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/GBuffer.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/AutoExposure.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/PunctualLightCommon.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividAreaLightCommon.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividLightFetch.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSkyLighting.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividEnvironmentFogSampling.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/FluidSmoke/VividBeerShadowMap.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Wind/VividWindSampling.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Water/VividShallowWaterSampling.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Water/VividOceanSampling.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapWorldSample.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _WindDirection;
                float4 _DeepScatterColor;
                float4 _ShallowColor;
                float4 _AbsorptionColor;
                float4 _ScatterColor;
                float4 _CrestScatterColor;
                float4 _FoamColor;

                float _WaveHeightScale;
                float _WaveChoppiness;
                float _WaveSpeed;
                float _WindCoupling;
                float _CapillaryScale;
                float _CapillarySpeed;
                float _CapillaryStrength;
                float _DetailNormalScale;
                float _DetailNormalTiling;

                float _AbsorptionDepth;
                float _ShallowTransitionDepth;
                float _Turbidity;
                float _WaterIOR;
                float _EdgeFadeDepth;
                float _WetShoreDarkening;
                float _ShoreWetHeight;
                float _ShoreWetGlossiness;
                float _SandDryHalfLife;
                float _RockCrashWashIntensity;
                float _ShoalingDepth;
                float _ShoalingNormalDamp;
                float _ShoalingSurfBoost;
                float _CoastalRefractionStrength;
                float _CoastalBreakerAmplitude;
                float _CoastalBreakerWavelength;

                float _ScatterStrength;
                float _ScatterDistortion;
                float _ScatterPower;

                float _Smoothness;
                float _SpecularAAStrength;
                float _GlitterStrength;
                float _GlitterRoughness;
                float _ReflectionIntensity;
                float _SSRStrength;
                float _SSRMaxDistance;
                float _SSRThickness;
                float _HorizonRoughness;

                float _RefractionStrength;
                float _CausticsStrength;
                float _CausticsScale;
                float _CausticsSpeed;
                float _CausticsDepthFade;

                float _FoamScale;
                float _WhitecapThreshold;
                float _WhitecapIntensity;
                float _WhitecapHatsThreshold;
                float _WhitecapFoldModulation;
                float _FoamLeadrRoughnessBoost;
                float _WindStreakIntensity;
                float _ShoreSurfDepth;
                float _ShoreSurfSpeed;
                float _ShoreSurfIntensity;
                float _ShoreFoamMode;
                float _ShoreFoamTileScale;
                float _ShoreFoamFlowSpeed;
                float _ShoreFoamDistortion;
                float _ShoreFoamContrast;
                float _ShoreFoamLifecycle;
                float _ShoreFoamHalfLife;
                float4 _OceanCloudProjection;
                float _LocalWakeScale;
                float _StormFoamIntensity;
                float _StormCrestJadeGlow;
                float _ReefFoamBaseDecay;
                float _ReefFoamBoilCollapse;
                float _ReefFoamDistanceFade;
                float _ReefFoamFootDecay;
                float _ReefFoamImpactRate;
                float _ReefFoamRippleSuppress;
                float _ReefFoamDriftScale;
                float _ReefFoamOrbitalScale;
                float _ReefFoamDensityGamma;
                float _ReefFoamTroughMinOpacity;
                float _ReefFoamSplashReach;
                float _ReefFoamSplashStrength;
                float _RockRunoffFoamDecayScale;
                float _RockRunoffFoamCoverage;
                float _DebugMode;
                float _ShoreFoamHeight;
            CBUFFER_END

            // Edit-mode camera renders can advance the FFT while level time stands still.
            // Use one clock for the displaced breaker, its foam and the wet rock pass.
            float _VividOceanSimTime;
            Texture2D<float> _OceanSandHeight;
            // Signed surface history, in the same wrapped XZ grid. Sand retains positive
            // pore moisture. Flooded rock shelves retain negative, short-lived water.
            Texture2D<float> _VividOceanSandMoisture;
            // G/A: mobile foam and its travel moment. R/B: sand residue and film,
            // or negative run-up height and feed in water cells off a rock face.
            Texture2D<float4> _VividOceanShoreFoamHistory;
            float4 _VividOceanShoreFoamGrid; // origin XZ, inverse extent, extent in metres
            // World-space shallow-film rock overtopping & gravity runoff buffer:
            // R = active water film depth, G = entrained foam mass, BA = world XZ flow velocity (m/s).
            Texture2D<float4> _VividOceanRockRunoff;
            float4 _VividOceanRockRunoffGrid; // origin XZ, inverse extent, extent in metres
            // Local top surface. R/G are metres of water and entrained foam
            // equivalent, BA is horizontal velocity (m/s). No writeback to SWE.
            Texture2D<float> _OceanRockBed;
            Texture2D<float4> _OceanRockFilm;
            float4 _OceanRockFilmGrid;

            float OceanShoreTime()
            {
                #if defined(VIVID_OCEAN_FFT_CASCADES)
                    return _VividOceanSimTime;
                #else
                    return _Time.y * max(_WaveSpeed, 0.05f);
                #endif
            }

            TEXTURE2D(_DetailNormalMap);
            TEXTURE2D(_OceanCloudMap);
            SAMPLER(sampler_DetailNormalMap);
            TEXTURE2D(_ShoreFoamMaskMap);
            SAMPLER(sampler_ShoreFoamMaskMap);
            TEXTURE2D(_ShoreFoamRampMap);
            SAMPLER(sampler_ShoreFoamRampMap);
            TEXTURE2D(_OceanWhitecapMaskMap);
            SAMPLER(sampler_OceanWhitecapMaskMap);

            float4 OceanSampleWhitecapMaskGradCached(float2 uv, float2 uvDx, float2 uvDy, bool useCustomMask)
            {
                if (useCustomMask)
                    return _OceanWhitecapMaskMap.SampleGrad(sampler_OceanWhitecapMaskMap, uv, uvDx, uvDy);
                return _VividOceanWhitecapMaskMap.SampleGrad(sampler_VividOceanWhitecapMaskMap, uv, uvDx, uvDy);
            }

            float4 OceanSampleWhitecapMaskGrad(float2 uv, float2 uvDx, float2 uvDy)
            {
                uint customW = 0u, customH = 0u;
                _OceanWhitecapMaskMap.GetDimensions(customW, customH);
                return OceanSampleWhitecapMaskGradCached(uv, uvDx, uvDy, customW > 4u);
            }

            float4 OceanSampleWhitecapMaskLevel(float2 uv, float lod)
            {
                uint customW = 0u, customH = 0u;
                _OceanWhitecapMaskMap.GetDimensions(customW, customH);
                if (customW > 4u)
                    return _OceanWhitecapMaskMap.SampleLevel(sampler_OceanWhitecapMaskMap, uv, lod);
                return _VividOceanWhitecapMaskMap.SampleLevel(sampler_VividOceanWhitecapMaskMap, uv, lod);
            }

            // Global resources bound by ForwardRefractionPass
            Texture2D<float4> _OpaqueColorPyramid;
            Texture2D<float> _OpaqueDepthTexture;
            Texture2D<float4> _RefractionGBuffer1;
            Texture2D<float> _DirectionalShadowTexture;

            float4 _RefractionScreenSize; // (width, height, 1/width, 1/height)
            float _OpaqueColorPyramidMaxMip;
            int _RefractionHasGBuffer1;
            uint _RefractionEnable;
            uint _PunctualLightCount;
            uint _AreaLightCount;

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float2 OceanWorldToScreenUV(float3 posWS, out float linearViewZ)
            {
                float4 clipPos = TransformWorldToHClip(posWS);
                float invW = rcp(max(abs(clipPos.w), 1e-5f));
                float2 uv = clipPos.xy * invW * 0.5f + 0.5f;
                #if UNITY_UV_STARTS_AT_TOP
                    uv.y = 1.0f - uv.y;
                #endif
                linearViewZ = max(-TransformWorldToView(posWS).z, 1e-4f);
                return uv;
            }

            float2 OceanWorldToScreenUVOnly(float3 posWS)
            {
                float4 clipPos = TransformWorldToHClip(posWS);
                float invW = rcp(max(abs(clipPos.w), 1e-5f));
                float2 uv = clipPos.xy * invW * 0.5f + 0.5f;
                #if UNITY_UV_STARTS_AT_TOP
                    uv.y = 1.0f - uv.y;
                #endif
                return uv;
            }

            float OceanD_GGX(float NdotH, float alpha)
            {
                float a2 = alpha * alpha;
                float d = (NdotH * a2 - NdotH) * NdotH + 1.0f;
                return a2 / max(PI * d * d, 1e-7f);
            }

            float OceanV_SmithGGX(float NdotV, float NdotL, float alpha)
            {
                float a2 = alpha * alpha;
                float lambdaV = NdotL * sqrt((NdotV - NdotV * a2) * NdotV + a2);
                float lambdaL = NdotV * sqrt((NdotL - NdotL * a2) * NdotL + a2);
                return 0.5f / max(lambdaV + lambdaL, 1e-6f);
            }

            // Evaluate Sky IBL (preferred) or physically calibrated daylight/sunset sky dome fallback.
            float3 EvaluateOceanSkyEnvironment(float3 R, float perceptualRoughness, float3 sunDirWS, float3 sunColor)
            {
                if (VividHasSkyIBL())
                    return max(VividSampleSkyIBL(R, perceptualRoughness), 0.0f.xxx);

                float3 dir = SafeNormalize(R);
                float up = saturate(dir.y);
                float sunElev = saturate(sunDirWS.y);

                float3 noonZenith = float3(0.08f, 0.26f, 0.58f);
                float3 noonHorizon = float3(0.52f, 0.68f, 0.84f);
                float3 duskZenith = float3(0.08f, 0.14f, 0.32f);
                float3 duskHorizon = float3(0.95f, 0.48f, 0.24f);

                float daylightT = smoothstep(0.05f, 0.42f, sunElev);
                float3 zenith = lerp(duskZenith, noonZenith, daylightT);
                float3 horizon = lerp(duskHorizon, noonHorizon, daylightT);
                float3 skyGrad = lerp(horizon, zenith, pow(up, 0.52f));

                float sunAlign = saturate(dot(dir, sunDirWS));
                float mieGlow = pow(sunAlign, lerp(10.0f, 36.0f, daylightT)) * lerp(1.25f, 0.35f, perceptualRoughness);
                return max(skyGrad + normalize(max(sunColor, 1e-3f.xxx)) * mieGlow, 0.0f.xxx);
            }

            float2 ResolveOceanWindDirection(float3 worldPos, out float windSpeed)
            {
                float2 baseDir = length(_WindDirection.xz) > 1e-4f
                    ? normalize(_WindDirection.xz)
                    : float2(0.86f, 0.51f);
                windSpeed = 0.0f;

                if (_WindCoupling > 1e-4f && (_WindCountsAndFlags.y & VIVID_WIND_FLAG_HAS_GLOBAL_WIND) != 0u)
                {
                    float2 gDir = _WindGlobalDirAndSpeed.xz;
                    float gLen = length(gDir);
                    windSpeed = max(_WindGlobalDirAndSpeed.w, 0.0f);
                    if (gLen > 1e-4f && windSpeed > 0.25f)
                    {
                        float2 wDir = gDir / gLen;
                        return normalize(lerp(baseDir, wDir, saturate(_WindCoupling * 0.65f)));
                    }
                }
                return baseDir;
            }

            bool OceanShoreWetnessEnabled()
            {
                return _ShoreWetHeight > 1e-3f && (_WetShoreDarkening > 1e-3f || _ShoreWetGlossiness > 1e-3f);
            }

            float4 OceanSampleRockRunoffField(float2 xz, out float weight)
            {
                float4 grid = _VividOceanRockRunoffGrid;
                float2 uv = (xz - grid.xy) * grid.z;
                float2 edge = min(uv, 1.0f - uv);
                weight = grid.z > 0.0f ? smoothstep(0.02f, 0.05f, min(edge.x, edge.y)) : 0.0f;
                weight *= _RockCrashWashIntensity > 1e-3f ? 1.0f : 0.0f;
                if (weight <= 0.0f)
                    return 0.0f.xxxx;
                return _VividOceanRockRunoff.SampleLevel(sampler_LinearClamp, uv, 0.0f);
            }

            // Blend only supported directions. Opposing normals across a ridge can
            // cancel at half weight and turn a tiny change into a 180 degree flip.
            float2 OceanBlendFacing(float2 baseDir, float2 faceDir, float weight)
            {
                float agreement = smoothstep(-0.98f, -0.70f, dot(baseDir, faceDir));
                float2 dir = lerp(baseDir, faceDir, weight * agreement);
                return dir * rsqrt(max(dot(dir, dir), 1e-8f));
            }

            #if defined(VIVID_OCEAN_SHORE_FIELD)
            // Use the same world-space grade for the visible film and its history.
            // Keep the four taps shared with the overhang rejection test.
            float2 OceanShelfDownhill(float2 uv, out float highest)
            {
                const float radius = 0.55f;
                float2 r = float2(radius * _VividOceanShoreFieldParams.z, 0.0f);
                float2 lo = float2(_OceanSandHeight.SampleLevel(sampler_LinearClamp, uv - r.xy, 0),
                                   _OceanSandHeight.SampleLevel(sampler_LinearClamp, uv - r.yx, 0));
                float2 hi = float2(_OceanSandHeight.SampleLevel(sampler_LinearClamp, uv + r.xy, 0),
                                   _OceanSandHeight.SampleLevel(sampler_LinearClamp, uv + r.yx, 0));
                highest = max(max(lo.x, lo.y), max(hi.x, hi.y));
                return (lo - hi) / (2.0f * radius);
            }

            float2 OceanShelfFacing(float2 downhill, float2 shoreNormal)
            {
                float grade = length(downhill);
                float2 bedDir = downhill * rcp(max(grade, 1e-6f));
                // The distance-field normal can point across a ridge on dry land.
                // Only use it to guide a nearly level bed, never reverse a slope.
                return OceanBlendFacing(bedDir, shoreNormal, 1.0f - smoothstep(0.015f, 0.10f, grade));
            }

            // Distinguish a low shelf surrounded by water from the sloping mainland.
            // The cliff-protected depth spans small boulders. Require deep water on
            // three sides and some water on the fourth. A local height spike
            // from a rock or pier leg must not cut a hole in neighbouring sand.
            float OceanRockReceiver(float2 uv, float trueDepth)
            {
                // Center check first: on ~95% of mainland beach/cliff pixels bed <= trueDepth + 0.08,
                // returning 0 identically while skipping all four +-5m neighborhood taps.
                float bed = _VividOceanShoreSmoothDepthMap.SampleLevel(sampler_LinearClamp, uv, 0);
                float bedDiff = bed - trueDepth;
                if (bedDiff <= 0.08f)
                    return 0.0f;

                float2 r = float2(5.0f * _VividOceanShoreFieldParams.z, 0.0f);
                float2 a = float2(_VividOceanShoreSmoothDepthMap.SampleLevel(sampler_LinearClamp, uv - r.xy, 0),
                                  _VividOceanShoreSmoothDepthMap.SampleLevel(sampler_LinearClamp, uv + r.xy, 0));
                float2 b = float2(_VividOceanShoreSmoothDepthMap.SampleLevel(sampler_LinearClamp, uv - r.yx, 0),
                                  _VividOceanShoreSmoothDepthMap.SampleLevel(sampler_LinearClamp, uv + r.yx, 0));
                float third = min(min(max(a.x, a.y), max(b.x, b.y)), max(min(a.x, a.y), min(b.x, b.y)));
                float shallowest = min(min(a.x, a.y), min(b.x, b.y));
                return smoothstep(0.19f, 0.32f, shallowest) * smoothstep(0.48f, 0.66f, third)
                    * smoothstep(0.08f, 0.24f, bedDiff);
            }
            #endif

            // Approximate pile-up at the toe of a shelf. Limit
            // its run-up to one incident amplitude and a small fraction of the
            // maximum wall reach. A trough supplies no extra water.
            float OceanShelfHead(float waterY)
            {
                return waterY + min(max(waterY, 0.0f), 0.12f * _ShoreWetHeight);
            }


            // Trace seaward from the visible rock face into active reef-wash history cells.
            // Blending -wind with the pixel's outward horizontal normal lets both broad sloping
            // windward boulder faces and curved flanks read the adjacent water cells cleanly.
            float2 OceanRockWashHistory(float2 xz, float2 wind, float2 outwardXZ, float shoreDist, out float weight)
            {
                float4 grid = _VividOceanShoreFoamGrid;
                float2 uv = (xz - grid.xy) * grid.z;
                float2 edge = min(uv, 1.0f - uv);
                weight = grid.z > 0.0f ? smoothstep(0.02f, 0.05f, min(edge.x, edge.y)) : 0.0f;
                weight *= _ShoreFoamMode > 0.5f && _ShoreFoamHalfLife > 0.0f ? saturate(_ShoreFoamLifecycle) : 0.0f;
                if (weight <= 0.0f)
                    return 0.0f.xx;

                float2 traceVec = lerp(-wind, outwardXZ, 0.42f);
                float traceLen = length(traceVec);
                float2 traceDir = (traceLen > 1e-4f) ? (traceVec * rcp(traceLen)) : -wind;
                float2 stepUV = traceDir * grid.z;
                uv -= stepUV * min(shoreDist, 0.85f);

                // Search up to 2.65m seaward so sloping coastal boulders reach active reef cells
                // (depth > 0.53m) without abrupt cutoff on upper wet rock shelves.
                static const float kTapMeters[6] = { 0.14f, 0.52f, 0.96f, 1.46f, 2.02f, 2.65f };
                // Average pairs from the same impact. Taking two independent maxima
                // paired an old high-water mark with the feed of a different crest.
                float2 state = 0.0f.xx;
                float sum = 0.0f;
                [unroll]
                for (int i = 0; i < 6; ++i)
                {
                    float d = kTapMeters[i];
                    float2 wash = max(-_VividOceanShoreFoamHistory.SampleLevel(
                        sampler_LinearClamp, uv + stepUV * d, 0.0f).rb, 0.0f.xx);
                    float attenuation = exp2(-0.32f * d);
                    float influence = wash.x * attenuation;
                    state += wash * (influence * attenuation);
                    sum += influence;
                }
                return state / (sum + 0.012f);
            }

            // Stretch-free 3D triplanar noise + exact tangent-space gradient projected onto (acrossDirWS, downDirWS).
            float3 OceanSampleRockNoise3D(float3 posWS, float3 macroN, float3 acrossDirWS, float3 downDirWS,
                float2 scaleWall, float2 scaleTop)
            {
                float3 w = macroN * macroN;
                w = max(w - 0.06f, 0.0f);
                w *= rcp(max(w.x + w.y + w.z, 1e-4f));

                float val = 0.0f;
                float3 gradWS = 0.0f.xxx;

                if (w.x > 1e-3f)
                {
                    float3 nX = VividOceanGradNoise2D(float2(posWS.z, -posWS.y) * scaleWall);
                    val += nX.x * w.x;
                    gradWS += float3(0.0f, -nX.z * scaleWall.y, nX.y * scaleWall.x) * w.x;
                }
                if (w.z > 1e-3f)
                {
                    float3 nZ = VividOceanGradNoise2D(float2(posWS.x, -posWS.y) * scaleWall + float2(7.31f, 3.17f));
                    val += nZ.x * w.z;
                    gradWS += float3(nZ.y * scaleWall.x, -nZ.z * scaleWall.y, 0.0f) * w.z;
                }
                if (w.y > 1e-3f)
                {
                    float3 nY = VividOceanGradNoise2D(posWS.xz * scaleTop + float2(13.7f, 5.9f));
                    val += nY.x * w.y;
                    gradWS += float3(nY.y * scaleTop.x, 0.0f, nY.z * scaleTop.y) * w.y;
                }

                return float3(val, dot(gradWS, acrossDirWS), dot(gradWS, downDirWS));
            }

            float4 OceanSampleRockMaskTriplanar(float3 posWS, float3 macroN, float2 scaleWall, float2 scaleTop, float2 offset, float mip)
            {
                float3 w = macroN * macroN;
                w = max(w - 0.06f, 0.0f);
                w *= rcp(max(w.x + w.y + w.z, 1e-4f));

                float4 acc = 0.0f.xxxx;
                if (w.x > 1e-3f)
                {
                    acc += SAMPLE_TEXTURE2D_LOD(_ShoreFoamMaskMap, sampler_LinearRepeat,
                        float2(posWS.z, -posWS.y) * scaleWall + offset, mip) * w.x;
                }
                if (w.z > 1e-3f)
                {
                    acc += SAMPLE_TEXTURE2D_LOD(_ShoreFoamMaskMap, sampler_LinearRepeat,
                        float2(posWS.x, -posWS.y) * scaleWall + offset + float2(0.31f, 0.17f), mip) * w.z;
                }
                if (w.y > 1e-3f)
                {
                    acc += SAMPLE_TEXTURE2D_LOD(_ShoreFoamMaskMap, sampler_LinearRepeat,
                        posWS.xz * scaleTop + offset + float2(0.53f, 0.29f), mip) * w.y;
                }
                return acc;
            }

            // Bilinear filtering across a ledge can project the water below it
            // onto a dry rock. Reject mismatched heights and weight velocity by
            // water mass. Unsupported vertical faces retain the wall solution.
            float4 OceanRockFilmAt(float3 rockWS, out float support)
            {
                #if defined(VIVID_OCEAN_SHORE_FIELD) && defined(VIVID_OCEAN_FFT_CASCADES)
                float2 uv = (rockWS.xz - _OceanRockFilmGrid.xy) * _OceanRockFilmGrid.z;
                float2 edge = min(uv, 1.0f - uv);
                support = smoothstep(0.015f, 0.07f, min(edge.x, edge.y));
                if (support <= 0.0f)
                    return 0.0f.xxxx;
                uint width, height;
                _OceanRockFilm.GetDimensions(width, height);
                float2 pos = uv * float2(width, height) - 0.5f;
                int2 base = int2(floor(pos));
                float2 f = frac(pos);
                float4 q = 0.0f.xxxx;
                float sum = 0.0f;
                [unroll]
                for (int i = 0; i < 4; ++i)
                {
                    int2 offset = int2(i & 1, i >> 1);
                    int3 coord = int3(base + offset, 0);
                    float2 bilinear = lerp(1.0f - f, f, float2(offset));
                    float mismatch = abs(_OceanRockBed.Load(coord) - rockWS.y);
                    float w = bilinear.x * bilinear.y * (1.0f - smoothstep(0.065f, 0.21f, mismatch));
                    float4 cell = _OceanRockFilm.Load(coord);
                    q += float4(cell.rg, cell.ba * cell.r) * w;
                    sum += w;
                }
                support *= smoothstep(0.08f, 0.63f, sum);
                return float4(q.rg / max(sum, 1e-4f), q.ba / max(q.r, 0.0001f));
                #else
                support = 0.0f;
                return 0.0f.xxxx;
                #endif
            }

            // Sample the climbing wave sheet and 3D gravity-driven runoff streams on exposed rock
            // and just below the waterline so Pass 1 and Pass 2 join seamlessly.
            struct OceanRockSheet
            {
                float film;            // lingering porous rock wetness envelope
                float sheetThickness;  // active flowing transparent liquid sheet + rivulets
                float rivulet;         // concentrated gravity-channeled crevice stream
                float2 flowNormalTS;   // tangent-space liquid ripple & rivulet meniscus slope (across, down)
                float foam;            // crisp aerated lacy foam + uprush lip coverage
                float foamRelief;      // 3D foam mound thickness (0..1)
                float2 foamGradTS;     // 2D foam mound height gradient in (across, down)
                float foamCavity;      // bubble pore / hollow cavity AO (0..1)
                float foamContact;     // contact shadow mask beneath thick foam on wet rock
                float mottle;          // micro luminance variation
            };

            OceanRockSheet OceanSampleRockSheet(
                float3 rockWS, float height, float3 macroN, float3 detailN, float geometricUp,
                float crevice01, float ridge01, float2 wind, float dist,
                float camDist, float waterY, float pulse, float receiver, float shelfWater,
                float2 drain, float wallWeight, float simTime,
                out float3 downDirWS, out float3 acrossDirWS)
            {
                OceanRockSheet sheet = (OceanRockSheet)0;

                // Build 3D steepest-descent surface tangent frame (gravity projected onto rock face)
                float horizLen = length(macroN.xz);
                float3 flatDrain = float3(drain.x, 0.0f, drain.y);
                flatDrain = SafeNormalize(flatDrain - macroN * dot(flatDrain, macroN));
                float3 gravTan = macroN * macroN.y - float3(0.0f, 1.0f, 0.0f);
                float3 gravDownWS = SafeNormalize(lerp(flatDrain, gravTan * rcp(max(horizLen, 1e-4f)), wallWeight));
                downDirWS = gravDownWS;
                acrossDirWS = SafeNormalize(cross(macroN, downDirWS));

                float overhangMask = smoothstep(-0.24f, 0.06f, macroN.y);
                float distCamFade = 1.0f - smoothstep(75.0f, 140.0f, camDist);
                float strength = receiver * _RockCrashWashIntensity * (1.0f - smoothstep(0.65f, 2.4f, dist))
                    * distCamFade * smoothstep(-0.32f, 0.04f, height) * overhangMask;
                if (strength < 1e-3f || !OceanShoreWetnessEnabled())
                    return sheet;

                // Keep the transported water, air and velocity together across the crest.
                float simWeight;
                float4 runoffSim = OceanSampleRockRunoffField(rockWS.xz, simWeight);
                // Height-coherence & vertical ceiling gate: covers up to 1.65m reef boulder crowns while preventing
                // 2D top-down runoff texels at the base of sheer 3m+ cliff walls from projecting vertical stripes.
                float maxOvertopHeight = max(waterY, 0.0f) + _ShoreWetHeight * 1.60f;
                float overtopCeilGate = 1.0f - smoothstep(maxOvertopHeight - 0.18f, maxOvertopHeight + 0.35f, height);
                float sheerCliffDamp = exp2(-max(height - 0.85f, 0.0f) * 1.75f * smoothstep(0.78f, 0.96f, horizLen));
                simWeight *= overtopCeilGate * sheerCliffDamp;
                float simWater = max(runoffSim.r, 0.0f) * simWeight;
                float simFoam = max(runoffSim.g, 0.0f) * simWeight;
                float2 simVelXZ = runoffSim.ba * simWeight;
                float support;
                float4 film = OceanRockFilmAt(rockWS, support);
                // Near a vertical face a single XZ cell covers a tall strip of
                // rock. Hand it back to the wall wash before that strip appears.
                support *= smoothstep(0.18f, 0.57f, min(geometricUp, macroN.y));
                float coverage = smoothstep(0.00045f, 0.014f, film.r);
                float airFraction = saturate(film.g / max(film.r, 0.0015f));
                simVelXZ = lerp(simVelXZ, film.ba, support);

                // Contact, run-up and retained water overlap. Use a single film
                // so the same wave cannot deposit foam twice on the way through.
                float tracking;
                float2 history = OceanRockWashHistory(rockWS.xz, wind, drain, dist, tracking);
                float hAboveWater = height - waterY;
                float shelfGap = height - OceanShelfHead(waterY);
                float surgeContact = (1.0f - smoothstep(-0.03f, 0.055f, shelfGap)) * smoothstep(0.0f, 0.075f, waterY);
                float contact = max(1.0f - smoothstep(-0.035f, 0.045f, hAboveWater), surgeContact);
                float windward = smoothstep(-0.58f, 0.48f, dot(drain, -wind));
                float wall = smoothstep(0.12f, 0.52f, horizLen) * lerp(0.28f, 1.0f, windward);
                float2 state = lerp(float2(_ShoreWetHeight * pulse, pulse), history, tracking);
                float climb = smoothstep(0.01f, 0.22f, state.x) * wall;
                float crestHead = state.x + 0.05f * (crevice01 - ridge01);
                float rise = climb * smoothstep(-0.035f, 0.14f, crestHead - height);
                float carried = smoothstep(0.008f, 0.52f, simWater);
                float held = shelfWater * (1.0f - smoothstep(0.05f, 0.25f, height));
                float liquid = max(max(contact, rise), max(held, carried));
                // The visible waterline can wet the toe immediately. Beyond it
                // the film must have travelled here from a neighbouring cell.
                float toe = (1.0f - smoothstep(0.025f, 0.19f, height)) * contact;
                liquid = lerp(liquid, max(coverage, toe), support);
                carried = lerp(carried, coverage, support);
                float activeStrength = saturate(strength * liquid);
                [branch]
                if (activeStrength < 0.003f)
                    return sheet;

                float waveNear = max(surgeContact, rise * smoothstep(0.035f, 0.44f, state.y));
                waveNear = lerp(waveNear, toe * surgeContact, support);
                // Only a live impact or a moving bore can push uphill.
                float3 simVel3D = float3(simVelXZ.x, 0.0f, simVelXZ.y);
                float vertical = -dot(simVel3D, macroN) / max(macroN.y, 0.35f);
                simVel3D = lerp(simVel3D - macroN * dot(simVel3D, macroN),
                    float3(simVelXZ.x, vertical, simVelXZ.y), support);
                float simSpeed = length(simVel3D);
                float3 simDown3D = gravDownWS * max(dot(simVel3D, gravDownWS), 0.0f);
                float3 simCrossUp3D = simVel3D - simDown3D;
                float activeBoreCarry = smoothstep(0.38f, 1.05f, simWater) * smoothstep(1.10f, 2.60f, simSpeed);
                float parallelAllow = saturate(max(waveNear, activeBoreCarry * 0.72f));
                parallelAllow = lerp(parallelAllow, 1.0f, support);
                float3 gatedSimVel3D = simDown3D + simCrossUp3D * parallelAllow;
                float gatedSimSpeed = length(gatedSimVel3D);
                float simFlowMix = smoothstep(0.22f, 0.95f, gatedSimSpeed) * smoothstep(0.04f, 0.22f, simWater);
                // Keep a stable tangent frame at reversal. Only advect the phase.
                simFlowMix *= 1.0f - support;
                if (simFlowMix > 1e-3f)
                {
                    downDirWS = SafeNormalize(lerp(gravDownWS, gatedSimVel3D * rcp(max(gatedSimSpeed, 1e-4f)), simFlowMix * 0.85f));
                    acrossDirWS = SafeNormalize(cross(macroN, downDirWS));
                }

                float uphill = smoothstep(0.15f, 1.35f, -dot(simVel3D, gravDownWS));
                float feed = max(waveNear, carried * uphill);
                float recede01 = 1.0f - feed;
                float runoff01 = recede01 * smoothstep(0.0f, 0.20f, hAboveWater);
                sheet.film = saturate(strength * smoothstep(0.0f, 0.55f, liquid));
                float contour = VividOceanGradNoise2DVal(rockWS.xz * 0.72f + rockWS.y * 0.28f);
                float detailContour = VividOceanGradNoise2DVal(rockWS.xz * 2.05f + float2(4.1f, 9.3f));

                // Decelerate the draining sheet as the water thins.
                float slopeSin = saturate(horizLen);
                float filmMobility = lerp(0.27f, 1.0f, smoothstep(0.0f, 0.80f, liquid));
                float gravSpeed = lerp(0.18f, 0.86f, sqrt(slopeSin)) * (0.76f + 0.44f * crevice01) * filmMobility;
                float effectiveSpeed = max(gravSpeed, min(gatedSimSpeed * 0.48f, 1.45f));
                float flowRate = 0.32f;
                float flowStride = 2.15f * effectiveSpeed;
                float cycle = simTime * flowRate;
                float p0 = frac(cycle);
                float p1 = frac(cycle + 0.5f);
                float w1 = smoothstep(0.22f, 0.78f, abs(2.0f * p0 - 1.0f));
                float w0 = 1.0f - w1;
                float phaseContrastGain = rsqrt(max(w0 * w0 + w1 * w1, 0.50f));

                // Centre the displacement around the peak weight of each phase.
                // Velocity changes then shear the pattern locally without dragging
                // the full cycle's worth of texture backwards on a reversal.
                float acrossTilt = dot(detailN - macroN, acrossDirWS);
                float3 lateralDeflect = acrossDirWS * clamp(acrossTilt * 0.045f, -0.04f, 0.04f);
                float3 travel = lerp(downDirWS * flowStride,
                    simVel3D * (rcp(flowRate) / (1.0f + 0.65f * simSpeed)), support);
                float3 advPos0 = rockWS - (p0 - 0.5f) * travel + lateralDeflect;
                float3 advPos1 = rockWS - (p1 - 0.5f) * travel + lateralDeflect;

                // Anchor channels to gravity even when the active bore points uphill.
                float3 crossSlope = SafeNormalize(cross(macroN, gravDownWS));
                float3 grooveWarp = crossSlope * ((contour - 0.5f) * 0.28f) + gravDownWS * ((detailContour - 0.5f) * 0.20f);
                float3 channelBase = OceanSampleRockNoise3D(
                    rockWS + grooveWarp, macroN, acrossDirWS, downDirWS,
                    float2(1.95f, 0.78f), float2(1.85f, 1.85f));
                float3 channelFine = OceanSampleRockNoise3D(
                    rockWS + grooveWarp * 1.15f, macroN, acrossDirWS, downDirWS,
                    float2(3.60f, 1.45f), float2(3.20f, 3.20f));
                float rockGroove = saturate(channelBase.x * 0.78f + channelFine.x * 0.22f);
                float grooveAffinity = saturate(0.52f * (crevice01 - 0.32f) * 1.55f + 0.58f * rockGroove - 0.34f * ridge01);

                // Moving liquid surge packets & silky capillary ripples along 3D flow direction.
                // Each phase has flat 0-weight plateaus (44% of cycle); skip the absent phase bit-identically.
                float3 surge0 = 0.0f.xxx;
                float3 surge1 = 0.0f.xxx;
                float3 ripple0 = 0.0f.xxx;
                float3 ripple1 = 0.0f.xxx;
                [branch]
                if (w0 > 0.0f)
                {
                    surge0 = OceanSampleRockNoise3D(advPos0, macroN, acrossDirWS, downDirWS,
                        float2(2.6f, 2.2f), float2(2.4f, 2.4f));
                    ripple0 = OceanSampleRockNoise3D(advPos0, macroN, acrossDirWS, downDirWS,
                        float2(4.6f, 2.8f), float2(4.2f, 4.2f));
                }
                [branch]
                if (w1 > 0.0f)
                {
                    surge1 = OceanSampleRockNoise3D(advPos1, macroN, acrossDirWS, downDirWS,
                        float2(2.6f, 2.2f), float2(2.4f, 2.4f));
                    ripple1 = OceanSampleRockNoise3D(advPos1, macroN, acrossDirWS, downDirWS,
                        float2(4.6f, 2.8f), float2(4.2f, 4.2f));
                }
                float3 surge = surge0 * w0 + surge1 * w1;
                float3 ripple = ripple0 * w0 + ripple1 * w1;

                // Narrow and separate streams as the film empties. Ridges shed
                // first, wet crevices retain a moving meniscus after the crest.
                float vein = grooveAffinity + 0.25f * (surge.x - 0.5f) + 0.11f * (ripple.x - 0.5f);
                float threshold = lerp(0.56f, 0.25f, liquid);
                float channel = smoothstep(threshold - 0.14f, threshold + 0.22f, vein);
                sheet.rivulet = channel * activeStrength;
                float spread = lerp(0.17f + 0.83f * channel, 1.0f, max(feed, 0.6f * carried));
                float filled = smoothstep(0.003f, 0.025f, film.r);
                spread = lerp(spread, lerp(0.19f + 0.81f * channel, 1.0f, max(filled, feed)), support);
                sheet.sheetThickness = saturate(activeStrength * spread * (0.78f + 0.35f * surge.x));

                // Tangent-space liquid normal: subtle smooth rivulet ripples (never harsh beveled edges)
                float2 meniscusSlope = float2(channelBase.y * 0.14f + channelFine.y * 0.05f,
                    channelBase.z * 0.035f) * (0.40f + 0.60f * sheet.rivulet);
                float2 rippleSlope = float2(ripple.y * 0.045f + surge.y * 0.09f,
                    ripple.z * 0.055f + surge.z * 0.11f) * (0.45f + 0.55f * runoff01 + 0.32f * feed);
                sheet.flowNormalTS = (meniscusSlope + rippleSlope) * smoothstep(0.05f, 0.48f, sheet.sheetThickness);

                float rim = surgeContact * (1.0f - smoothstep(0.025f, 0.18f, -shelfGap))
                    * (1.0f - 0.75f * wall);
                float lip = rise * (1.0f - smoothstep(0.04f, 0.30f, crestHead - height));
                float aeration = max(max(saturate(state.y * 1.7f) * rise, rim), lip);
                float entrained = max(saturate(simFoam * 2.5f) * carried, held * held * 0.82f);
                float split = lerp(0.22f + 0.78f * channel, 1.0f, feed);
                float air = max(aeration * 0.80f, entrained * (0.40f + 0.55f * channel));
                float bubbles = smoothstep(0.055f, 0.61f, airFraction);
                air = lerp(air, max(toe * rim * 0.62f, bubbles * (0.83f + 0.24f * channel)), support);
                split = lerp(split, lerp(0.35f + 0.65f * channel, 1.0f, max(filled, feed)), support);

                // movingPatch is saturated and ridge attenuation cannot exceed one.
                // Leave a small margin below the 0.025 coverage threshold.
                [branch]
                if (sheet.sheetThickness <= 0.01f || activeStrength * air * split * 1.12f * max(_RockRunoffFoamCoverage, 0.0f) < 0.0249f)
                    return sheet;

                // Carry coarse islands and fine bubbles with the same liquid.
                float baseMip = clamp(log2(max(camDist * 0.055f, 1.0f)), 0.0f, 2.5f);
                float fineMip = clamp(log2(max(camDist * 0.11f, 1.0f)) + 0.35f * recede01, 0.0f, 3.0f);
                float2 pocketWall = float2(0.58f, 0.24f);
                float2 pocketTop  = float2(0.46f, 0.46f);
                float2 webWall    = float2(1.92f, 0.82f);
                float2 webTop     = float2(1.52f, 1.52f);

                // Phase A & B coarse foam pockets & warped fine webs (skip absent 0-weight phase bit-identically)
                float4 pock0 = 0.0f.xxxx;
                float4 pock1 = 0.0f.xxxx;
                float4 web0 = 0.0f.xxxx;
                float4 web1 = 0.0f.xxxx;
                [branch]
                if (w0 > 0.0f)
                {
                    pock0 = OceanSampleRockMaskTriplanar(advPos0, macroN, pocketWall, pocketTop, 0.0f.xx, baseMip);
                    float3 warp0 = acrossDirWS * ((pock0.g - 0.5f) * 0.14f) + downDirWS * ((pock0.a - 0.5f) * 0.14f);
                    web0 = OceanSampleRockMaskTriplanar(advPos0.zyx + warp0, macroN.zyx, webWall, webTop, float2(0.19f, 0.63f), fineMip);
                }
                [branch]
                if (w1 > 0.0f)
                {
                    pock1 = OceanSampleRockMaskTriplanar(advPos1, macroN, pocketWall, pocketTop, float2(0.41f, 0.27f), baseMip);
                    float3 warp1 = acrossDirWS * ((pock1.g - 0.5f) * 0.14f) + downDirWS * ((pock1.a - 0.5f) * 0.14f);
                    web1 = OceanSampleRockMaskTriplanar(advPos1.zyx + warp1, macroN.zyx, webWall, webTop, float2(0.73f, 0.11f), fineMip);
                }

                // Preserve contrast through both flow phases.
                float pat0 = dot(web0.gba, float3(0.36f, 0.22f, 0.26f)) + dot(pock0.gba, float3(0.24f, 0.14f, 0.20f));
                float pat1 = dot(web1.gba, float3(0.36f, 0.22f, 0.26f)) + dot(pock1.gba, float3(0.24f, 0.14f, 0.20f));
                float rawPat = pat0 * w0 + pat1 * w1;
                float pattern = 0.54f + (rawPat - 0.54f) * phaseContrastGain;

                float4 pockMask = pock0 * w0 + pock1 * w1;
                float4 webMask = web0 * w0 + web1 * w1;

                // Aerate the advancing edge. After impact the remaining air
                // travels with runoff and collapses faster than the clear film.
                float movingPatch = smoothstep(0.25f, 0.68f, 0.52f * pockMask.a + 0.29f * surge.x + 0.19f * contour);
                float density = saturate(activeStrength * air * split * (0.48f + 0.64f * movingPatch)
                    * (1.0f - 0.38f * ridge01) * max(_RockRunoffFoamCoverage, 0.0f));
                float erosion = pattern + 0.15f * (vein - 0.48f) + 0.12f * (surge.x - 0.50f);
                float cut = lerp(0.85f, 0.56f, density) + 0.05f * recede01;
                float softness = lerp(0.12f, 0.21f, saturate(camDist / 60.0f));
                float flakes = smoothstep(cut, cut + softness, erosion);
                float foamCoverage = flakes * smoothstep(0.025f, 0.27f, density)
                    * lerp(0.44f, 0.90f, density) * smoothstep(0.01f, 0.19f, sheet.sheetThickness);
                sheet.foam = foamCoverage;

                // Crisp subtle micro-bubble relief (matches seafoam brightness & porosity without dark cartoon outlines)
                float bubbleCells = saturate(webMask.b * 0.55f + webMask.a * 0.45f);
                sheet.foamRelief = saturate(foamCoverage * (0.55f + 0.45f * bubbleCells));

                // Derive relief from both advected phases. Selecting the phase with
                // the larger weight caused a normal pop twice per cycle.
                float2 foamGrad = (surge.yz * 0.09f + ripple.yz * 0.046f) * (0.60f + 0.65f * bubbleCells);
                sheet.foamGradTS = clamp(foamGrad, -0.55f.xx, 0.55f.xx) * smoothstep(0.12f, 0.50f, foamCoverage);

                // Light pore depth so crisp white bubble clusters stay clean & luminous like adjacent sea foam
                sheet.foamCavity = saturate((1.0f - webMask.a) * 0.24f + (1.0f - sheet.foamRelief) * 0.12f);
                sheet.foamContact = saturate(smoothstep(0.32f, 0.80f, foamCoverage) * (0.40f + 0.60f * sheet.foamRelief));
                sheet.mottle = lerp(0.92f, 1.08f, saturate(bubbleCells * 0.60f + pockMask.a * 0.40f));
                return sheet;
            }

            float3 OceanWashLighting(float3 sun, float3 sky, float NdotL, float shadow, float storm)
            {
                float wrap = saturate(NdotL * 0.76f + 0.24f);
                float shadowLift = 0.54f + 0.46f * shadow;
                return _FoamColor.rgb * (min(sun, 4.5f.xxx) * (0.36f * wrap * shadowLift * lerp(1.0f, 0.62f, storm))
                    + min(sky, 1.25f.xxx) * 0.62f);
            }

            float2 OceanWashSeed(float breakerIndex)
            {
                return VividWaterHash22(float2(breakerIndex, 13.71f));
            }

            // Below the active wash, transition to mobile reef foam. Keep the
            // beach model on gently sloping sand and at the edge of the history.
            // Path A CryENGINE/Crest restraint: keep reef foam tightly localized to ~0..4.2m
            // around active impact pockets so open cove water stays crystal clear.
            float OceanReefFoamWeight(float depth, float dist)
            {
                float bank = smoothstep(0.24f, 0.60f, depth - 0.22f * dist);
                return smoothstep(0.46f, 0.84f, depth) * max(bank, smoothstep(0.81f, 1.12f, depth))
                    * (1.0f - smoothstep(2.4f, 4.4f, dist));
            }

            // Surface flow carrying mobile reef foam, split by time scale:
            //  - Orbital: linear-wave motion of surface particles from the FFT (excursion and
            //    its time derivative), grown by 1/tanh(kh) in shallow water. Foam sloshes back
            //    and forth with every wave but returns to where it started.
            //  - Drift: the net transport, Stokes plus wind drift (about 3% of the wind speed,
            //    0.05-0.2 m/s), steered around the obstacle, slowed in its lee and stirred by
            //    separated eddies whose strength follows the local flow speed.
            // At a solid face both components lose their wall-normal part (no penetration).
            struct OceanReefFoamFlow
            {
                float2 drift;           // m/s, net transport including eddies
                float2 orbitalVelocity; // m/s, oscillates with the waves
                float2 orbitalOffset;   // m, excursion about the mean position
            };

            // Linear-theory surface excursion over its deep-water value, 1/tanh(kh), for the
            // dominant coastal wave. Eckart's explicit dispersion fit is within about 5% of the
            // exact wavenumber. The cap stands in for depth-limited breaking.
            float OceanOrbitalShallowGain(float depth)
            {
                float k0h = (6.2831853f / max(_CoastalBreakerWavelength, 4.0f)) * max(depth, 0.25f);
                float kh = k0h * rsqrt(max(tanh(k0h), 1e-4f));
                return min(rcp(max(tanh(kh), 1e-4f)), 2.5f);
            }

            OceanReefFoamFlow OceanEvaluateReefFoamFlow(float2 xz, float2 wind, float windSpeed,
                float2 normal, float dist, float depth, float3 paths, float time)
            {
                OceanReefFoamFlow flow;
                float windwardCos = dot(-normal, wind);
                float shelter = smoothstep(0.015f, 0.31f, paths.z);
                float rear = smoothstep(0.05f, 0.65f, -windwardCos);
                float lee = max(shelter, rear * (1.0f - smoothstep(1.2f, 4.2f, dist)));
                float2 tangent = float2(-normal.y, normal.x);
                float wall = 1.0f - smoothstep(0.05f, 0.85f, dist);

                // 1. Orbital motion at the amplitude of the rendered swell.
                float amplitude = _WaveHeightScale * (1.0f + saturate((windSpeed - 2.0f) * 0.06f) * _WindCoupling);
                float2 offset, velocity;
                VividSampleOceanOrbitalMotion(xz, amplitude, offset, velocity);
                float gain = OceanOrbitalShallowGain(depth);
                float orbitalScale = max(_ReefFoamOrbitalScale, 0.0f);
                offset *= gain * orbitalScale;
                velocity *= gain * orbitalScale;
                flow.orbitalOffset = offset - normal * (wall * dot(offset, normal));
                flow.orbitalVelocity = velocity - normal * (wall * dot(velocity, normal));

                // 2. Mean drift from the wind that generated the spectrum.
                #if defined(VIVID_OCEAN_FFT_CASCADES)
                    float seaWind = _VividOceanCascadeParams.z;
                #else
                    float seaWind = windSpeed;
                #endif
                float driftSpeed = clamp(0.03f * seaWind, 0.05f, 0.20f) * max(_ReefFoamDriftScale, 0.0f);

                // Keep gentle windward path deflection ahead of the rock, but suppress leeward
                // pull-in so separated shoulder streams do not collapse into a closed ring.
                float shoulderBand = (1.0f - abs(windwardCos)) * smoothstep(-0.25f, 0.15f, windwardCos);
                float2 ray = wind + paths.xy * (0.36f * (1.0f - 0.85f * lee))
                           + normal * (0.14f * shoulderBand * (1.0f - smoothstep(0.8f, 2.8f, dist)));
                float2 drift = ray * rsqrt(max(dot(ray, ray), 0.16f)) * (driftSpeed * lerp(1.0f, 0.35f, lee));

                // Follow the contour only on the windward face and front shoulders; past the
                // shoulders the drift separates into downwind wake plumes.
                float shoulderAttach = smoothstep(-0.22f, 0.25f, windwardCos);
                float contactAttach = (1.0f - smoothstep(0.15f, 1.55f, dist)) * shoulderAttach;
                float slip = clamp(1.55f * dot(tangent, wind + 0.20f * paths.xy), -1.0f, 1.0f);
                drift = lerp(drift, tangent * (slip * driftSpeed), 0.78f * contactAttach);

                // 3. Separated eddies spin up as each wave sweeps past the obstacle, so their
                //    speed follows the drift plus the instantaneous orbital speed.
                float stir = driftSpeed + 0.5f * length(flow.orbitalVelocity);
                float3 broad = VividOceanGradNoise2D((xz - wind * (0.12f * time)) * 0.52f);
                float3 fine = VividOceanGradNoise2D((xz - wind * (0.20f * time)) * 1.18f + 4.6f);
                float2 curl = broad.yz * (0.35f + 0.95f * lee) + fine.yz * (0.18f + 0.40f * lee);
                drift += float2(curl.y, -curl.x) * stir;
                flow.drift = drift - normal * (wall * min(0.0f, dot(drift, normal)));
                return flow;
            }

            // Multi-octave irrational-ratio low-strain curl warp + broad coastal density variation.
            // Uses low spatial frequencies (0.15 & 0.36 /m) so displacement (~0.5-0.9 m) breaks periodic
            // tiling while keeping local Jacobian shear < 12% (zero vortex streaks or bubble stretching).
            float2 OceanFoamOrganicWarp(float2 xz, float2 seed, float strength, out float macroVar)
            {
                const float2x2 kRot37 = float2x2(0.7986355f, -0.6018150f, 0.6018150f, 0.7986355f);
                const float2x2 kRot61 = float2x2(0.4848096f, -0.8746197f, 0.8746197f, 0.4848096f);
                float2 s0 = seed * float2(13.7f, 21.3f);
                float2 s1 = seed.yx * float2(19.1f, -11.9f);
                float3 nBroad = VividOceanGradNoise2D(xz * 0.15f + s0 + float2(3.17f, 7.43f));
                float3 nMid   = VividOceanGradNoise2D(mul(kRot37, xz) * 0.36f + s1 + float2(11.83f, 2.59f));
                float  nMeso  = VividOceanGradNoise2DVal(mul(kRot61, xz) * 0.79f + s0 * 0.5f + float2(-6.13f, 14.27f));
                float  nFine  = VividOceanGradNoise2DVal(xz * 1.63f + s1 * 0.7f + float2(5.41f, -9.83f));
                float2 curlBroad = float2(nBroad.z, -nBroad.y);
                float2 curlMid   = mul(float2(nMid.z, -nMid.y), kRot37);
                float rawMacro = 0.36f * nBroad.x + 0.32f * nMid.x + 0.22f * nMeso + 0.10f * nFine;
                macroVar = smoothstep(0.22f, 0.78f, rawMacro);
                return (curlBroad * 1.45f + curlMid * 0.38f) * strength;
            }

            float OceanDrainage(float2 worldXZ, float2 seed)
            {
                const float2x2 kRot37 = float2x2(0.7986355f, -0.6018150f, 0.6018150f, 0.7986355f);
                float2 s0 = seed * float2(17.0f, 23.0f);
                float3 n0 = VividOceanGradNoise2D(worldXZ * 0.21f + s0 + float2(2.3f, 5.7f));
                float2 warp = float2(n0.z, -n0.y) * 1.65f;
                float n1 = VividOceanGradNoise2DVal(mul(kRot37, worldXZ + warp) * 0.51f + seed.yx * 13.0f + float2(9.1f, -4.3f));
                float n = 0.54f * n0.x + 0.46f * n1;
                return smoothstep(0.26f, 0.74f, n);
            }

            // Horizontal surge lags elevation by about a quarter cycle. Estimate the
            // previous crest to limit new foam as the next swell begins to rise.
            float OceanWashHeight(float height, float surge, float age)
            {
                return height - clamp(surge, -0.22f, 0.22f) * smoothstep(0.0f, 0.33f, age);
            }

            // Both the live wet edge and the moisture update use the same shoaling and
            // one-step horizontal chop inversion at the bed, including weather overrides.
            float OceanShoreElevationWithInit(float2 xz, float seaLevel, float shoreDist, float depth,
                float2 outward, float2 windDir, float effWaveScale, float camDist,
                VividOceanWaveSample wInit,
                out VividCoastalShoalingSample cShore, out float2 swellXZ)
            {
                cShore.displacementWS = 0.0f.xxx;
                cShore.slopeXZ = 0.0f.xx;
                cShore.openSeaAttenY = 1.0f;
                cShore.openSeaAttenXZ = 1.0f;
                cShore.breakingEnergy = 0.0f;
                cShore.swashRunup = 0.0f;
                cShore.reefContact = 0.0f.xx;
                cShore.reefTransport = 0.0f.xxx;
                cShore.breakerAge = 0.0f;
                cShore.breakerIndex = 0.0f;
                #if defined(VIVID_OCEAN_SHORE_FIELD)
                if (_CoastalRefractionStrength > 1e-3f && _ShoalingDepth > 0.1f)
                {
                    cShore = VividEvaluateCoastalShoalingWaves(
                        xz, shoreDist, depth, outward, windDir, OceanShoreTime(),
                        effWaveScale, _CoastalRefractionStrength, _CoastalBreakerAmplitude, _CoastalBreakerWavelength, _ShoalingDepth,
                        false, wInit.displacementWS);
                }
                #endif

                float2 invXZ = xz - wInit.displacementWS.xz * cShore.openSeaAttenXZ - cShore.displacementWS.xz;
                VividOceanWaveSample wExact = VividSampleOceanWaves(
                    float3(invXZ.x, seaLevel, invXZ.y), _Time.y, camDist, windDir, effWaveScale, _WaveChoppiness, _WaveSpeed, _WhitecapThreshold, false);

                swellXZ = wExact.displacementWS.xz;
                return wExact.displacementWS.y * cShore.openSeaAttenY + cShore.displacementWS.y;
            }

            float OceanShoreElevation(float2 xz, float seaLevel, float shoreDist, float depth,
                float2 outward, float2 windDir, float windSpeed, float camDist,
                out VividCoastalShoalingSample cShore, out float2 swellXZ)
            {
                float windAmpBoost = 1.0f + saturate((windSpeed - 2.0f) * 0.06f) * _WindCoupling;
                float effWaveScale = _WaveHeightScale * windAmpBoost;
                float3 seaPlanePos = float3(xz.x, seaLevel, xz.y);

                VividOceanWaveSample wInit = VividSampleOceanWaves(
                    seaPlanePos, _Time.y, camDist, windDir, effWaveScale, _WaveChoppiness, _WaveSpeed, _WhitecapThreshold, false);
                return OceanShoreElevationWithInit(
                    xz, seaLevel, shoreDist, depth, outward, windDir, effWaveScale, camDist, wInit, cShore, swellXZ);
            }

            float2 OceanFoamOutflow(float2 downhill, float distanceToShore, float2 shoreNormal)
            {
                float2 flow = lerp(downhill, shoreNormal, smoothstep(0.0f, 0.85f, distanceToShore));
                return flow * rsqrt(max(dot(flow, flow), 1e-4f));
            }

            // Move the small currents to a new position during the rising front.
            // The phase is continuous across the crest and fixed through drawdown.
            float OceanFilmPhase(VividCoastalShoalingSample roller)
            {
                return roller.breakerIndex + smoothstep(0.0f, 0.15f, roller.breakerAge);
            }

            // Travel per unit of film loss in metres. Neighbouring rivulets run at
            // different speeds and turn across the slope. Rows of the Jacobian
            // are the spatial gradients of the two displacement components.
            float2 OceanFilmTravel(float2 xz, float2 bedSlope, float phase, Texture2D<float4> foam, float2 uv,
                out float2x2 jacobian, out float widthMask)
            {
                float2 downhill = bedSlope * rsqrt(max(dot(bedSlope, bedSlope), 0.015f));
                float2 across = float2(-downhill.y, downhill.x);
                float travel = 0.44f * clamp(_ShoreFoamFlowSpeed, 0.0f, 0.60f);
                const float2 frequency = float2(2.65f, 3.30f);
                const float2 amplitude = float2(2.05f, 2.25f);
                float3 run = VividOceanGradNoise2D(xz * frequency.x + float2(4.3f, 7.1f) + phase * float2(0.21f, -0.29f));
                float3 bend = VividOceanGradNoise2D(xz * frequency.y + float2(9.6f, 2.4f) + phase * float2(-0.38f, 0.31f));
                float2 velocity = float2(0.90f, 0.0f) + amplitude * (float2(run.x, bend.x) - 0.50f);
                float2 scale = amplitude * frequency;
                float2x2 axes = float2x2(downhill, across);
                float2x2 gradient = float2x2(run.yz * scale.x, bend.yz * scale.y);

                // Estimate patch width along the shoreline. Isolated flecks keep
                // the original drift. Wider patches span neighbouring drainage paths.
                float2 reach = across * (0.18f * _VividOceanShoreFoamGrid.z);
                float overlap = max(foam.SampleLevel(sampler_LinearClamp, uv + reach, 0.0f).r, 0.0f)
                              + max(foam.SampleLevel(sampler_LinearClamp, uv - reach, 0.0f).r, 0.0f);
                widthMask = smoothstep(0.10f, 0.40f, overlap);

                // Differentiate the same smooth step for advection, thinning and
                // texture filtering, treating patch width as locally constant.
                const float channelFrequency = 1.45f;
                const float transition = 0.36f;
                float3 channel = VividOceanGradNoise2D(xz * channelFrequency + phase * float2(-0.84f, 0.49f));
                float u = saturate((channel.x - 0.32f) / transition);
                float lane = u * u * (3.0f - 2.0f * u);
                float2 pull = widthMask * float2(1.85f, 2.05f);
                velocity += pull * float2(lane - 0.24f, lane - 0.50f);
                float2 laneGrad = channel.yz * (channelFrequency * 6.0f / transition * u * (1.0f - u));
                gradient += float2x2(pull.x * laneGrad, pull.y * laneGrad);
                jacobian = travel * mul(transpose(axes), gradient);
                return travel * mul(velocity, axes);
            }

            // Roll the two ends of a short strand at different rates. The turn
            // and its derivative vanish before the edge of each patch.
            float2 OceanFilmTwist(float2 mid, float phase, float strength, out float2x2 jacobian, out float shear)
            {
                const float frequency = 3.1f;
                float2 p = mid * frequency + phase * float2(-0.51f, 0.67f);
                float2 cell = floor(p);
                float2 center = VividWaterHash22(cell + 7.0f);
                float2 spin = VividWaterHash22(cell + 31.0f);
                float2 radius = lerp(0.25f, 0.48f, VividWaterHash22(cell + 17.0f));
                float2 local = (frac(p) - lerp(radius, 1.0f - radius, center)) / radius;
                float falloff = saturate(1.0f - dot(local, local));
                float turn = strength * (spin.y < 0.5f ? -1.0f : 1.0f) * (1.5f + 1.2f * spin.x);
                float s, c;
                sincos(turn * falloff * falloff, s, c);
                float2x2 rotation = float2x2(c, -s, s, c);
                float2 bent = mul(rotation, local);
                // Convert the rotation derivative from unit-circle to world coordinates.
                float2 angleGrad = -4.0f * turn * falloff * local;
                jacobian = rotation + float2x2(-bent.y * angleGrad, bent.x * angleGrad);
                jacobian[0].y *= radius.x / radius.y;
                jacobian[1].x *= radius.y / radius.x;
                shear = abs(dot(angleGrad, local));
                return (bent - local) * (radius / frequency);
            }

            // A local height field in the same advected coordinates as the visible
            // pores. Keep the simulation's coverage independent of the observer.
            struct OceanFoamPatch
            {
                float2 uv;
                float2 poreUV;
                float2x2 uvFromXZ;
                float3 weights;
                float cutoff;
                float opacity;
                float heightM;
            };

            // Freeze the large-scale envelope over a short ray. Only the pore
            // texture needs resampling, including inside the parallax loop.
            OceanFoamPatch OceanMakeFoamPatch(float2 uv, float2x2 uvFromXZ, float3 weights,
                float4 pores, float excess, float opacity, float heightM)
            {
                OceanFoamPatch p;
                p.uv = uv;
                p.poreUV = uv;
                p.uvFromXZ = uvFromXZ;
                p.weights = weights;
                p.cutoff = dot(pores.gba, weights) - excess;
                p.opacity = opacity;
                p.heightM = heightM;
                return p;
            }

            // Reconstruct sub-texel bubbles. Raising the cutoff as a patch thins
            // breaks the connections between bubbles before the last flecks fade.
            float OceanHistoryLace(float2 source, float2 dx, float2 dy, float density, float breakup,
                float2 scaleWeights, out OceanFoamPatch layer)
            {
                layer = (OceanFoamPatch)0;
                if (density < 0.025f)
                    return 0.0f;

                float tile = max(0.015f, _ShoreFoamTileScale) * 5.4f;
                float histMacro;
                float2 histWarp = OceanFoamOrganicWarp(source, float2(0.31f, 0.73f), 0.95f, histMacro);
                const float2x2 kRotPore = float2x2(0.7986355f, -0.6018150f, 0.6018150f, 0.7986355f);
                const float2x2 kRotCluster = float2x2(0.8746197f, 0.4848096f, -0.4848096f, 0.8746197f);
                float4 lace = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap,
                    (source + histWarp) * tile, dx * tile, dy * tile);
                float poreFreq = tile * 2.23f;
                float2 poreUV = mul(kRotPore, source - histWarp * 0.50f) * poreFreq + float2(0.37f, 0.61f);
                float4 pores = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap,
                    poreUV, mul(kRotPore, dx) * poreFreq, mul(kRotPore, dy) * poreFreq);
                float pattern = dot(lace.gba, float3(0.21f, 0.18f, 0.20f)) + dot(pores.gba, float3(0.33f, 0.13f, 0.21f));
                // Keep fine pores inside stretched strands. As they fall below
                // pixel size, blend in the larger outline along the same flow.
                pattern += scaleWeights.y * 0.09f * smoothstep(0.55f, 0.91f, pores.g);
                if (scaleWeights.x > 0.001f)
                {
                    float coarseTile = tile * 0.48f;
                    float4 clusters = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap,
                        mul(kRotCluster, source + histWarp * 0.85f) * coarseTile + float2(0.19f, 0.53f),
                        mul(kRotCluster, dx) * coarseTile, mul(kRotCluster, dy) * coarseTile);
                    float lobes = dot(clusters.gba, float3(0.46f, 0.40f, 0.44f));
                    pattern = lerp(pattern, lobes, 0.47f * scaleWeights.x);
                }
                float cutoff = lerp(0.75f, 0.51f, density) + breakup * (0.22f - 0.19f * pores.a)
                    + (0.50f - histMacro) * 0.24f;
                // Preserve the local pore contrast of the eroding lace.
                float3 weights = float3(0.33f, 0.13f, 0.21f + 0.19f * breakup);
                layer = OceanMakeFoamPatch(poreUV, kRotPore * poreFreq,
                    weights, pores, pattern - cutoff, density, _ShoreFoamHeight * (0.44f * density));
                return smoothstep(cutoff, cutoff + 0.14f, pattern) * density;
            }

            float OceanHistoryBubbles(float2 xz, float2 dx, float2 dy, float2 outflow, bool onBed,
                float phase, out OceanFoamPatch layer)
            {
                layer = (OceanFoamPatch)0;
                float4 grid = _VividOceanShoreFoamGrid;
                float2 uv = (xz - grid.xy) * grid.z;
                if (grid.z <= 0.0f || any(uv <= 0.0f) || any(uv >= 1.0f))
                    return 0.0f;

                float4 history = _VividOceanShoreFoamHistory.SampleLevel(sampler_LinearClamp, uv, 0.0f);
                history.rb = max(history.rb, 0.0f.xx);
                float residue = 0.0f;
                if (onBed && history.r > 0.01f)
                {
                    float drained = 1.0f - history.b;
                    float density = history.r * (1.0f - 0.90f * smoothstep(0.62f, 1.0f, history.b));
                    float2x2 jacobian;
                    float widthMask;
                    float2 drift = OceanFilmTravel(xz, outflow, phase, _VividOceanShoreFoamHistory, uv, jacobian, widthMask);
                    float2 travel = drift * drained;

                    // Trace half the film drift on either side of the turn. Transform
                    // the pixel footprint too, so stretched threads use the right mip level.
                    const float2x2 identity = float2x2(1.0f, 0.0f, 0.0f, 1.0f);
                    float2x2 twist;
                    float shear;
                    float strength = drained * saturate(6.5f * length(drift));
                    float2 offset = OceanFilmTwist(xz - 0.5f * travel, phase, strength, twist, shear);
                    float2x2 halfStep = 0.5f * drained * jacobian;
                    float2x2 mapping = mul(twist, identity - halfStep) - halfStep;
                    float breakup = smoothstep(0.22f, 0.84f, drained) + smoothstep(0.35f, 1.65f, shear);

                    // Use the undeformed footprint to avoid changing scale as a thread twists.
                    float footprintSq = max(dot(dx, dx), dot(dy, dy));
                    float coverage = widthMask * smoothstep(0.005f * 0.005f, 0.015f * 0.015f, footprintSq);
                    // Pure rotation leaves this strain measure at zero. Tear the narrow connections under extension.
                    float2 strain = float2(jacobian[0].x - jacobian[1].y, jacobian[0].y + jacobian[1].x);
                    float split = smoothstep(0.36f, 1.22f, drained * length(strain));
                    breakup += split * widthMask * (0.32f + 0.97f * coverage);
                    residue = OceanHistoryLace(xz - travel + offset, mul(mapping, dx), mul(mapping, dy),
                        saturate(density * (1.90f + 0.24f * widthMask + 0.83f * coverage)),
                        breakup * (1.0f - 0.40f * coverage), float2(coverage, widthMask - coverage), layer);
                    layer.uvFromXZ = mul(layer.uvFromXZ, mapping);
                    layer.heightM *= lerp(1.0f, 0.24f, drained) / (1.0f + breakup);
                    layer.opacity *= 0.62f;
                }
                // The bed supplies a slope. Lifted foam follows its direction at
                // full speed, just like the unit outflow supplied by the sea pass.
                if (onBed)
                    outflow *= rsqrt(max(dot(outflow, outflow), 1e-12f));
                float distanceM = history.a / max(history.g, 0.005f);
                float2 source = xz - outflow * min(distanceM, 3.0f);
                OceanFoamPatch mobile;
                float liftedDensity = smoothstep(0.015f, 0.38f, history.g);
                float liftedBreakup = lerp(0.32f, 0.08f, liftedDensity);
                float lifted = OceanHistoryLace(source, dx, dy, liftedDensity, liftedBreakup, 0.0f.xx, mobile);
                if (0.72f * lifted > 0.62f * residue || (residue == 0.0f && mobile.opacity > layer.opacity))
                {
                    layer = mobile;
                    layer.opacity *= 0.72f;
                }
                float edge = min(min(uv.x, uv.y), min(1.0f - uv.x, 1.0f - uv.y));
                float fade = smoothstep(0.0f, 0.06f, edge);
                layer.opacity *= fade;
                return fade * max(0.62f * residue, 0.72f * lifted);
            }

            // Vertical component of downhill gravity is g * sin(theta)^2. Express
            // sqrt(2 * drop / a) in breaker cycles using T^2 = 2*pi*wavelength/g.
            // Allow for drag and hand the last film to the next incoming swell.
            float OceanDrawdownAge(float drop, float slopeSq)
            {
                float sinSq = slopeSq / (1.0f + slopeSq);
                float wavelength = max(_CoastalBreakerWavelength, 4.0f);
                float cycles = sqrt(max(drop, 0.0f) / (PI * wavelength * max(sinSq, 0.001f)));
                return clamp(1.32f * cycles, 0.26f, 0.60f);
            }

            #if defined(VIVID_OCEAN_SHORE_FIELD)
            // Use the same upper grade for the visible wash and the pore history.
            static const float kMaxBeachSlopeSq = 0.70f * 0.70f;

            // Measure downhill slope across a metre of the signed bed. Both foam
            // coverage and drawdown time need to vary continuously across the mesh.
            float2 OceanSwashSlope(float2 uv, float bedY, float2 localSlope)
            {
                const float radius = 0.50f;
                float2 stepUV = float2(radius * _VividOceanShoreFieldParams.z, 0.0f);
                float2 lo = float2(_OceanSandHeight.SampleLevel(sampler_LinearClamp, uv - stepUV.xy, 0.0f),
                                   _OceanSandHeight.SampleLevel(sampler_LinearClamp, uv - stepUV.yx, 0.0f));
                float2 hi = float2(_OceanSandHeight.SampleLevel(sampler_LinearClamp, uv + stepUV.xy, 0.0f),
                                   _OceanSandHeight.SampleLevel(sampler_LinearClamp, uv + stepUV.yx, 0.0f));
                // The capture also contains pier legs and rocks. Reject a pair
                // when either height departs from the local tangent plane.
                float2 error = max(abs(lo - bedY - localSlope * radius), abs(hi - bedY + localSlope * radius));
                float2 trust = 1.0f - smoothstep(0.035f, 0.095f, error);
                return lerp(localSlope, (lo - hi) * (0.5f / radius), trust);
            }

            // Compare the two banks across the fall line. Height in the distance
            // field is clamped to sea level on land, so read the signed bed here.
            float OceanRivulet(float2 xz, float2 uv, float h, float2 downhill, float invGrade,
                float2 incident, float volume, float2 seed, out float2 steering)
            {
                float2 bank = float2(downhill.y, -downhill.x);
                const float bankDistance = 0.85f;
                float2 offset = bank * (bankDistance * _VividOceanShoreFieldParams.z);
                float center = _OceanSandHeight.SampleLevel(sampler_LinearClamp, uv, 0.0f);
                float2 banks = float2(_OceanSandHeight.SampleLevel(sampler_LinearClamp, uv + offset, 0.0f),
                                     _OceanSandHeight.SampleLevel(sampler_LinearClamp, uv - offset, 0.0f)) - center;
                // Discard height discontinuities from rocks and objects in the capture.
                float valid = 1.0f - smoothstep(0.06f, 0.20f, max(abs(banks.x), abs(banks.y)));
                float hollow = clamp(0.5f * (banks.x + banks.y), -0.012f, 0.012f) * valid;

                // Project to a common contour to keep the fine grooves fixed on the bed.
                float2 foot = xz + downhill * clamp((h - 0.18f) * invGrade * 0.93f, -1.1f, 1.1f);
                float3 bend = VividWaterValueNoiseGrad(xz * 1.12f + float2(3.27f, 4.1f));
                foot += bank * ((bend.x - 0.5f) * 0.42f);

                // Local supply varies by breaker. Bend the same groove into two
                // paths, with zero separation and lateral slope at both ends.
                float feed = VividWaterValueNoiseGrad(foot * 1.19f + seed * 19.0f).x - 0.5f;
                const float forkLength = 1.50f;
                float run = saturate((h + 0.015f) * invGrade / forkLength);
                float arch = 4.0f * run * (1.0f - run);
                float bias = clamp(dot(incident, bank) + feed * 0.36f, -0.52f, 0.52f);
                float span = 0.205f * smoothstep(0.32f, 0.94f, volume + feed * 0.62f);
                float spread = span * arch * arch;
                float2 branches = bias * (forkLength * smoothstep(0.0f, 1.0f, run)) + float2(spread, -spread);
                float2 baseUV = foot * 1.82f + float2(2.51f, 8.35f);
                float3 left = VividOceanGradNoise2D(baseUV + bank * (1.82f * branches.x));
                float3 right = VividOceanGradNoise2D(baseUV + bank * (1.82f * branches.y));

                // Smooth minimum of the two beds, retaining their blended slope.
                const float transition = 0.135f;
                float blend = saturate(0.5f + (left.x - right.x) * (0.5f / transition));
                float3 sand = lerp(left, right, blend);
                sand.x += transition * (blend - 0.5f) * (blend - 0.5f);
                float3 grain = VividOceanGradNoise2D(foot * 3.45f + xz * 0.48f);
                float depression = hollow + (0.5f - sand.x) * 0.085f + (0.5f - grain.x) * 0.026f;
                depression += 0.009f * (volume - 0.55f) * arch - 0.012f * spread;
                float2 gradient = sand.yz * (1.82f * 0.085f) + grain.yz * (3.45f * 0.026f);
                float channel = smoothstep(-0.001f, 0.0155f, depression);
                float2 turn = bend.yz * (1.12f * 0.42f);
                // Follow the derivative of the fork offset as foam drains downhill.
                float heading = arch * (1.5f * bias
                    + (1.0f - 2.0f * blend) * span * (8.0f / forkLength) * (1.0f - 2.0f * run));
                float crossFall = (banks.y - banks.x) * (valid / (2.0f * bankDistance))
                    - dot(gradient, bank) * (1.0f + dot(bank, turn)) - dot(grain.yz, bank) * (0.48f * 0.026f);
                steering = bank * clamp(5.8f * crossFall + channel * (heading - dot(turn, downhill)), -0.6f, 0.6f);
                return channel;
            }
            #endif

            struct OceanSwashSample
            {
                float water;
                float foam;
                float moisture;
                float film;
                float2 bedSlope;
                float grainWeight;
                float2 slope;
                float thickness; // Normalized thickness of the clear sheet.
                float2 returnVelocity; // Horizontal velocity of carried bubbles in metres per simulation second.
                float channel;
                OceanFoamPatch bubbles;
            };

            // Use the same bed coordinates on both sides of the moving waterline.
            OceanSwashSample OceanEvaluateSwash(float3 bed, float seaLevel, float waterY, float trueDepth,
                VividCoastalShoalingSample roller, float2 swellXZ, float2 windDir, float camDist,
                float3 dx, float3 dy, float rockReceiver, bool contactOnly)
            {
                OceanSwashSample wash = (OceanSwashSample)0;
                #if defined(VIVID_OCEAN_SHORE_FIELD)
                float h = bed.y - seaLevel;
                float exposed = h - waterY;
                if (_ShoreFoamMode <= 0.5f || _ShoreFoamLifecycle <= 0.0f || roller.swashRunup <= 0.0f
                    || _ShoreSurfDepth <= 1e-3f || _ShoreSurfIntensity <= 1e-3f || !OceanShoreWetnessEnabled()
                    || (!contactOnly && _WorldSpaceCameraPos.y < seaLevel + 0.04f) || camDist >= 95.0f
                    || exposed < -0.30f || h > 0.65f)
                    return wash;

                // Classify the entire shelf before the local beach slope test. A flat
                // triangle on the rock must not read stranded bubbles or emit swash.
                if (rockReceiver >= 1.0f)
                    return wash;
                float3 n = cross(dx, dy);
                float slopeSq = dot(n.xz, n.xz) / max(n.y * n.y, 1e-12f);
                // Only reject walls here. Classify sloping sand after filtering.
                if (slopeSq >= 1.0f)
                    return wash;
                float beach = (1.0f - rockReceiver) * (1.0f - roller.reefContact.x)
                    * (1.0f - smoothstep(0.39f, 0.62f, abs(h + trueDepth)))
                    * smoothstep(-0.30f, -0.09f, exposed) * (1.0f - smoothstep(50.0f, 95.0f, camDist))
                    * saturate(_ShoreFoamLifecycle);

                wash.bedSlope = n.xz * n.y / max(n.y * n.y, 1e-12f);
                // Fade fine grain when the projected pixel covers most of its wavelength.
                float footprintSq = max(dot(dx.xz, dx.xz), dot(dy.xz, dy.xz));
                wash.grainWeight = 1.0f - smoothstep(0.025f * 0.025f, 0.065f * 0.065f, footprintSq);

                float2 uv = (bed.xz - _VividOceanShoreFieldParams.xy) * _VividOceanShoreFieldParams.z;
                bool onBed = all(uv > 0.02f) && all(uv < 0.98f);
                if (beach > 1e-3f && onBed)
                {
                    wash.bedSlope = OceanSwashSlope(uv, bed.y, wash.bedSlope);
                    slopeSq = dot(wash.bedSlope, wash.bedSlope);
                }
                beach *= 1.0f - smoothstep(0.24f, kMaxBeachSlopeSq, slopeSq);
                if (beach <= 1e-3f)
                    return wash;

                // Sample before testing this breaker's age, including during a dry trough.
                // The history update must only see fresh bubbles, never its own output.
                if (!contactOnly)
                {
                    if (onBed && _SandDryHalfLife > 0.0f)
                        wash.moisture = beach * max(0.0f, _VividOceanSandMoisture.SampleLevel(sampler_LinearRepeat,
                            bed.xz * _VividOceanShoreFieldParams.z, 0.0f));
                    wash.foam = beach * OceanHistoryBubbles(bed.xz, dx.xz, dy.xz, wash.bedSlope, true,
                        OceanFilmPhase(roller), wash.bubbles);
                    wash.bubbles.opacity *= beach;
                }

                // Fourth power gives residual film a quarter of the pore moisture half-life.
                float retained = wash.moisture * wash.moisture;
                wash.film = retained * retained;

                // Change the seed after the short-lived surface film drains.
                float next = step(0.88f, roller.breakerAge);
                float age = roller.breakerAge - next;
                float lift = smoothstep(-0.072f, 0.012f, age);
                // During outflow the lagging surge still indicates the last crest.
                // Discount the trough here so it cannot also cut the supply mid-run.
                float surge = dot(swellXZ, windDir);
                float crest = OceanWashHeight(waterY, surge, age);
                float falling = smoothstep(0.17f, 0.42f, age) * smoothstep(0.015f, 0.14f, -surge);
                crest += falling * clamp(-waterY, 0.0f, 0.22f);
                float supply = smoothstep(-0.13f, 0.12f, crest);
                float strength = beach * lift * supply;
                float runoff = smoothstep(0.035f, 0.185f, age) * smoothstep(0.06f, 0.24f, -surge);
                if (beach * lift * max(supply, runoff) <= 1e-3f)
                    return wash;

                float2 seed = OceanWashSeed(roller.breakerIndex + next);
                float hold = 1.0f - OceanDrainage(bed.xz, seed);
                float swashMacro;
                float2 swashWarp = OceanFoamOrganicWarp(bed.xz, seed, 1.0f, swashMacro);
                float tile = max(_ShoreFoamTileScale, 0.015f) * 2.15f;
                const float2x2 kSheetRot = float2x2(0.9205049f, -0.3907311f, 0.3907311f, 0.9205049f); // 23 deg
                float4 sheet = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap,
                    mul(kSheetRot, bed.xz + swashWarp) * tile + seed,
                    mul(kSheetRot, dx.xz) * tile, mul(kSheetRot, dy.xz) * tile);

                // Advance a clear front from the live waterline. Its high-water mark
                // stays on the bed as the free water drains back down the slope.
                float lobe = saturate(0.46f * hold + 0.24f * sheet.a + 0.30f * swashMacro);
                float turnAge = 0.208f - 0.065f * lobe;
                float advance = smoothstep(-0.028f - 0.060f * lobe, turnAge, age);
                float rise = min(_ShoreWetHeight * 0.30f, _CoastalBreakerAmplitude * 1.42f);
                float crestHeight = rise * 0.64f;
                float reach = rise * lerp(0.44f, 1.22f, lobe);
                float peak = lerp(max(crest, waterY), crestHeight, smoothstep(0.04f, turnAge, age));
                float highWater = lerp(waterY, max(waterY, peak + reach), advance * smoothstep(-0.105f, 0.048f, crest));

                // Start from rest and accelerate down the slope. A deeper trough
                // lengthens the run instead of pulling the sheet down in the same time.
                float trough = min(waterY, 0.0f);
                float duration = OceanDrawdownAge(crestHeight + reach - 0.5f * trough, slopeSq);
                float retreat = saturate((age - turnAge) / duration);
                float ebb = retreat * retreat * (2.0f - retreat);

                float invGrade = rsqrt(max(slopeSq, 0.04f));
                float2 downhill = wash.bedSlope * invGrade;
                float2 steering = 0.0f.xx;
                float gradeWeight = smoothstep(0.004f, 0.04f, slopeSq);
                if (gradeWeight > 0.0f && retreat > 0.0f && retreat < 1.0f
                    && strength > 1e-3f && h < max(highWater, 0.0f) + 0.016f)
                {
                    // Horizontal FFT displacement lags the crest. Use it to estimate the
                    // incoming direction, and the supplied run-up head for relative volume.
                    float2 incident = 0.14f * windDir - swellXZ * (0.95f / max(rise, 0.23f));
                    float head = lerp(1.5f * rise, highWater, 0.58f) * (0.44f + 0.56f * supply);
                    float volume = smoothstep(0.18f, 0.56f, head);
                    wash.channel = gradeWeight * OceanRivulet(bed.xz, uv, h, downhill, invGrade,
                        incident, volume, seed, steering);
                    steering *= gradeWeight;
                }

                // The sheet breaks on high ground first. Keep the time warp
                // monotone and pin both endpoints so no water arrives on dry sand.
                float lag = 0.34f * gradeWeight - (1.03f + 0.24f * hold) * wash.channel;
                float localRetreat = retreat + lag * retreat * (1.0f - retreat);
                float front = localRetreat * localRetreat * (2.0f - localRetreat);
                float tail = waterY - (1.0f - front) * trough;
                float depth = lerp(highWater, tail - 0.025f, front) - h;
                float sheetMask = smoothstep(-0.016f, 0.026f, depth);
                // Over submerged sand the sea takes over even if the bed stays wet.
                wash.water = strength * sheetMask * (1.0f - smoothstep(0.86f, 1.0f, localRetreat));

                // Fast drawdown can empty the swash before the sand loses its moisture.
                float wetted = smoothstep(-0.015f, 0.036f, highWater - h);
                float soak = smoothstep(0.0f, 0.22f, highWater - h);
                float dry = smoothstep(turnAge + 0.06f + 0.12f * soak, 0.65f + hold * 0.11f + 0.11f * soak, age);
                float swept = waterY + min(-surge, 0.32f) + reach * advance - h;
                float drainingBed = 0.76f * runoff * smoothstep(-0.13f, 0.12f, swept);
                float fresh = beach * lift * max(supply * wetted, drainingBed) * (1.0f - dry);
                wash.moisture = max(wash.moisture, fresh);
                wash.film = lerp(wash.film, 1.0f, fresh);
                if (wash.water <= 1e-3f)
                    return wash;

                // While the wet edge lingers, water and bubbles still move through
                // the hollows. Bound the lateral UV displacement across narrow streams.
                float run = min(rise * 3.0f, max(_ShoreFoamFlowSpeed, 0.0f) * 2.8f);
                float backwash = run * 0.74f;
                float period = sqrt(TWO_PI * max(_CoastalBreakerWavelength, 4.0f) / 9.81f);
                float2 stream = downhill * (1.0f + 0.42f * wash.channel) + steering;
                wash.returnVelocity = stream * (backwash * retreat * (4.0f - 3.0f * retreat) / (duration * period));
                float2 transport = downhill + 0.28f * (stream - downhill);
                float2 pos = bed.xz - (downhill * (run * (1.0f - advance)) + transport * (backwash * ebb));
                float2 warpedPos = pos - swashWarp * 0.48f;
                float2 warpedBed = bed.xz - swashWarp * 0.48f;
                float fine = tile * 3.10f;
                const float2x2 rot = float2x2(0.8f, -0.6f, 0.6f, 0.8f);
                float2 poreUV = mul(rot, warpedPos) * fine + seed.yx;
                float4 pores = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap,
                    poreUV, mul(rot, dx.xz) * fine, mul(rot, dy.xz) * fine);

                if (!contactOnly)
                {
                    wash.thickness = smoothstep(-0.016f, 0.115f, depth);
                    float lip = 1.0f - smoothstep(0.0f, 0.065f, depth);

                    // Backtrace both scales up the beach and then out with the ebb. The
                    // short ripples travel less to keep their crests coherent in fast surf.
                    float2 drift = min(run, 1.1f) * (downhill * advance - stream * ebb);
                    float3 ripple = VividOceanGradNoise2D((bed.xz + 0.38f * drift) * 3.40f + seed * 9.0f);
                    float frequency = _CapillaryScale * 3.7f;
                    float detail = 1.0f - smoothstep(0.04f, 0.30f, footprintSq * frequency * frequency);

                    // Bend the crests along the beach contours. Apply the same height
                    // warp to the gradient when converting the slope back to world XZ.
                    const float contour = 1.45f;
                    float2 uvFine = mul(rot, bed.xz + 0.18f * drift);
                    uvFine.y -= contour * h;
                    float crossFlow = (seed.x - 0.5f) * (age * _CapillarySpeed * 6.0f);
                    uvFine = uvFine * frequency + seed.yx * 17.0f + float2(crossFlow, ripple.x);
                    float2 grad = VividOceanGradNoise2D(uvFine).yz;
                    float2 capillary = mul(grad, rot) + wash.bedSlope * (contour * grad.y);
                    float2 slope = ripple.yz * 0.14f + capillary * (1.30f * _CapillaryStrength * detail);
                    wash.slope = downhill * (0.11f - 0.23f * lip) + slope * smoothstep(0.0f, 0.045f, depth);
                }

                // Leave a scalloped strip of transparent water ahead of the bubbles, and wait for
                // the arriving crest bore so fresh swash foam rides up WITH the advancing water
                // instead of popping in prematurely at the sand-water contact line.
                float lead = lerp(0.020f, 0.105f, saturate(sheet.a * 0.55f + swashMacro * 0.45f))
                    * lerp(0.55f, 1.0f, smoothstep(0.012f, 0.34f, advance));
                float foamMask = smoothstep(lead, lead + 0.058f, depth);
                float crestArrival = smoothstep(-0.025f, 0.045f, age);
                float drainage = smoothstep(0.115f, turnAge + duration * (0.37f + 0.43f * hold), age);
                float field = 0.16f * sheet.a + 0.18f * sheet.g + 0.26f * pores.a
                    + 0.41f * pores.g + 0.35f * pores.b + 0.11f * hold;
                float gathered = wash.channel * smoothstep(0.0f, 0.38f, retreat);
                float cutoff = 0.445f + (0.37f - 0.16f * hold - 0.10f * gathered) * drainage
                    + 0.055f * (1.0f - foamMask) + (0.50f - swashMacro) * 0.24f;
                float lace = smoothstep(cutoff, cutoff + 0.14f, field);
                float body = saturate(_ShoreSurfIntensity * 1.24f) * strength * supply * foamMask * crestArrival;
                float thinning = 1.0f - 0.55f * drainage;
                float drainFade = 1.0f - smoothstep(0.48f, 1.0f, localRetreat);
                float freshFoam = body * lace * thinning * drainFade * 0.90f;
                if (!contactOnly)
                {
                    // Impact piles up fresh foam. Drainage collapses it before the last strands fade.
                    float opacity = body * thinning * drainFade * 0.90f;
                    if (freshFoam > wash.foam || (wash.foam == 0.0f && opacity > wash.bubbles.opacity))
                    {
                        float heightM = _ShoreFoamHeight * strength * supply * foamMask * lerp(1.0f, 0.23f, drainage);
                        wash.bubbles = OceanMakeFoamPatch(poreUV, rot * fine,
                            float3(0.41f, 0.35f, 0.26f), pores, field - cutoff, opacity, heightM);
                        // Pores riding the film deform less than the long, draining strands.
                        wash.bubbles.poreUV = mul(rot, lerp(warpedBed, warpedPos, 0.55f)) * fine + seed.yx;
                    }
                }
                wash.foam = max(wash.foam, freshFoam);
                #endif
                return wash;
            }

            OceanSwashSample OceanSandSwash(float3 bed, float seaLevel, float waterY, float trueDepth,
                VividCoastalShoalingSample roller, float2 swellXZ, float2 windDir, float camDist, float rockReceiver)
            {
                return OceanEvaluateSwash(bed, seaLevel, waterY, trueDepth, roller, swellXZ, windDir, camDist,
                    ddx(bed), ddy(bed), rockReceiver, false);
            }

            float OceanCloudOcclusion(float2 worldXZ)
            {
                if (_OceanCloudProjection.w <= 0.0f)
                    return 0.0f;
                float2 uv = worldXZ * _OceanCloudProjection.z + _OceanCloudProjection.xy;
                float coverage = SAMPLE_TEXTURE2D_LOD(_OceanCloudMap, sampler_LinearRepeat, uv, 0.0f).r;
                return saturate(coverage * _OceanCloudProjection.w);
            }

            float3 OceanWetSun(float3 N, float3 V, float3 L, float3 radiance, float visibility, float alpha)
            {
                float NdotL = dot(N, L);
                if (NdotL <= 0.0f || visibility <= 1e-3f)
                    return 0.0f.xxx;

                float3 H = SafeNormalize(V + L);
                float NdotV = max(dot(N, V), 0.04f);
                float F = VividWaterFresnelDielectric(saturate(dot(V, H)), max(_WaterIOR, 1.1f));
                float spec = OceanD_GGX(saturate(dot(N, H)), alpha)
                    * OceanV_SmithGGX(NdotV, NdotL, alpha) * F * NdotL;
                float stormDamp = lerp(1.0f, 0.22f, saturate(max(_StormFoamIntensity, _VividOceanStormParams.x)));
                return VividApplyPreExposure(min(radiance, 4.5f.xxx) * (spec * visibility * stormDamp));
            }

            // Return normalized mound height and lace coverage. The gradual
            // rise inside the edge keeps thin strands lower than packed cores.
            float2 OceanBubbleShape(OceanFoamPatch p, float2 uv, float2 dx, float2 dy)
            {
                float4 mask = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, uv, dx, dy);
                float fill = dot(mask.gba, p.weights) - p.cutoff;
                float height = smoothstep(-0.020f, 0.38f, fill) * (0.58f + 0.42f * mask.b);
                return float2(height, smoothstep(0.0f, 0.14f, fill));
            }

            // Project a ray from the bed towards the eye or sun onto the local
            // tangent plane. Limit the path at grazing angles and steep banks.
            float2 OceanBubbleRay(float3 direction, float3 normal, OceanFoamPatch p)
            {
                float2 slope = (direction / max(0.45f, dot(direction, normal)) - normal).xz;
                return mul(p.uvFromXZ, slope * p.heightM);
            }

            float2 OceanBubbleHit(OceanFoamPatch p, float2 ray, float2 dx, float2 dy, float nearWeight)
            {
                // Filter the profile over a ray step. Unresolved pores otherwise
                // appear repeatedly on neighbouring slices at grazing angles.
                float stepUV = max(length(ray) * 0.21f, 0.005f);
                float footprint = max(stepUV, max(length(dx), length(dy)));
                dx = float2(footprint, 0.0f);
                dy = dx.yx;
                float h0 = nearWeight < 1.0f ? OceanBubbleShape(p, p.uv, dx, dy).x : 0.0f;
                if (nearWeight <= 0.0f)
                    return p.uv + ray * h0;

                // Walk from the highest possible point to the bed. Refine the
                // first crossing within the bracket to avoid visible steps.
                float above = 1.0f;
                float gap = 1.0f - OceanBubbleShape(p, p.uv + ray, dx, dy).x;
                float lower = 0.0f;
                float inside = 0.0f;
                [loop]
                for (int k = 1; k <= 6; ++k)
                {
                    float z = 1.0f - k * (1.0f / 6.0f);
                    float h = OceanBubbleShape(p, p.uv + z * ray, dx, dy).x;
                    if (h >= z)
                    {
                        lower = z;
                        inside = h - z;
                        break;
                    }
                    above = z;
                    gap = z - h;
                }
                // z reaches zero on the final step. Refine once after all hits.
                float mid = 0.5f * (above + lower);
                float g = mid - OceanBubbleShape(p, p.uv + mid * ray, dx, dy).x;
                if (g > 0.0f) { above = mid; gap = g; }
                else { lower = mid; inside = -g; }
                float hit = lerp(above, lower, gap / max(gap + inside, 1e-5f));
                return p.uv + ray * lerp(h0, hit, nearWeight);
            }

            // Jitter the centres and radii in transported pore space. A bubble
            // has a darker well and a thin raised rim. Fade before it aliases.
            float OceanBubblePits(float2 uv, float footprint)
            {
                const float cells = 45.0f;
                float pixel = max(footprint * cells, 0.025f);
                if (pixel >= 0.48f)
                    return 0.0f;

                float2 cell = uv * cells;
                float2 jitter = VividWaterHash22(floor(cell));
                float2 center = lerp(0.31f.xx, 0.69f.xx, jitter);
                float radius = 0.11f + 0.20f * frac(jitter.x * 35.37f + jitter.y * 17.13f);
                float r = length(frac(cell) - center);
                float well = 1.0f - smoothstep(radius - pixel, radius + pixel, r);
                float rim = 1.0f - smoothstep(0.0f, 0.035f + pixel, abs(r - radius));
                return (well - 0.38f * rim) * (1.0f - smoothstep(0.13f, 0.48f, pixel));
            }

            struct OceanBubbleSurface
            {
                float3 normal;
                float relief;
                float cavity;
                float contact;
                float weight;
            };

            OceanBubbleSurface OceanBeachBubblesGrad(inout OceanSwashSample wash, float3 bed,
                float2 dBedXZ_dx, float2 dBedXZ_dy, float3 lightDir)
            {
                OceanBubbleSurface b = (OceanBubbleSurface)0;
                OceanFoamPatch p = wash.bubbles;
                float3 toEye = _WorldSpaceCameraPos - bed;
                float distanceM = length(toEye);
                float detail = 1.0f - smoothstep(8.0f, 30.0f, distanceM);
                if (p.opacity <= 0.004f || p.heightM <= 0.0001f || (detail <= 0.0f && wash.foam <= 0.001f))
                    return b;

                float2 dx = mul(p.uvFromXZ, dBedXZ_dx);
                float2 dy = mul(p.uvFromXZ, dBedXZ_dy);

                float3 N = SafeNormalize(float3(wash.bedSlope.x, 1.0f, wash.bedSlope.y));
                float3 V = toEye / max(distanceM, 1e-4f);
                float nearWeight = 1.0f - smoothstep(3.5f, 7.0f, distanceM);
                float2 ray = OceanBubbleRay(V, N, p) * detail;
                float2 uv = p.uv;
                if (detail > 0.0f)
                    uv = OceanBubbleHit(p, ray, dx * 1.35f, dy * 1.35f, nearWeight);
                float2 center = OceanBubbleShape(p, uv, dx, dy);
                wash.foam = lerp(wash.foam, center.y * p.opacity, detail);

                // A symmetric stencil sees both the mound slope and the hollow
                // between neighbouring bubbles. Convert back through the same
                // rotation/stretch as the advected pores, independent of camera roll.
                float span = max(0.009f, 0.65f * max(length(dx), length(dy)));
                float2 du = float2(span, 0.0f);
                float2 dv = du.yx;
                float2 lo = float2(OceanBubbleShape(p, uv - du, dx, dy).x, OceanBubbleShape(p, uv - dv, dx, dy).x);
                float2 hi = float2(OceanBubbleShape(p, uv + du, dx, dy).x, OceanBubbleShape(p, uv + dv, dx, dy).x);
                float2 slope = mul(hi - lo, p.uvFromXZ) * (0.5f * p.heightM / span);
                float3 grad = float3(slope.x, 0.0f, slope.y);
                grad -= N * dot(grad, N);
                grad *= rsqrt(1.0f + dot(grad, grad));
                b.normal = SafeNormalize(N - grad * 1.08f);
                b.weight = smoothstep(0.0f, 0.003f, p.heightM);
                b.relief = 0.76f * center.x + 0.24f * smoothstep(0.0f, 0.022f, p.heightM);
                float surrounding = dot(lo + hi, 0.25f.xx);
                float2 poreUV = p.poreUV + (uv - p.uv);
                float footprint = max(length(dx), length(dy));
                float pits = OceanBubblePits(poreUV, footprint);
                b.cavity = saturate(max(0.0f, surrounding - center.x) * 2.05f + 0.18f * (1.0f - center.x)
                    + 0.95f * pits);

                // Look towards the sun from the receiving sand, not from the
                // parallax hit. Keep the contact shadow attached as the eye moves.
                float2 lightRay = OceanBubbleRay(lightDir, N, p);
                float heel = OceanBubbleShape(p, p.uv + 0.22f * lightRay, dx, dy).x;
                float tip = OceanBubbleShape(p, p.uv + 0.58f * lightRay, dx, dy).x;
                b.contact = p.opacity * b.weight * (0.6f * smoothstep(0.04f, 0.40f, heel)
                    + 0.4f * smoothstep(0.35f, 0.81f, tip));
                return b;
            }

            float3 OceanBubbleLighting(OceanBubbleSurface b, float3 sun, float3 sky, float3 sunDirection, float shadow, float storm)
            {
                float3 color = OceanWashLighting(sun, sky, dot(b.normal, sunDirection), shadow, storm);
                float3 tint = lerp(float3(0.77f, 0.84f, 0.89f), 1.035f.xxx, b.relief);
                return color * tint * (1.0f - 0.39f * b.cavity);
            }

            float3 OceanWetSand(float3 original, float3 baseColor, OceanSwashSample wash,
                float3 bed, float2 screenUV, float3 lightDir, float3 lightRadiance, float shadow, float transmittance)
            {
                [branch]
                if (max(wash.moisture, max(wash.film, wash.water)) <= 1e-4f)
                    return baseColor;

                float3 soaked = original * max(0.26f, 1.0f - _WetShoreDarkening * 2.72f);
                float3 sand = lerp(baseColor, soaked, wash.moisture);
                float3 V = SafeNormalize(_WorldSpaceCameraPos - bed);
                float ior = max(_WaterIOR, 1.1f);

                // Water in the low spots stays connected longer as the sand drains.
                float gloss = saturate(1.6f * _ShoreWetGlossiness);
                [branch]
                if (wash.film * gloss > 1e-3f && wash.water < 0.999f)
                {
                    const float2x2 rotation = float2x2(0.8f, -0.6f, 0.6f, 0.8f);
                    float3 pores = VividOceanGradNoise2D(mul(rotation, bed.xz) * 3.4f);
                    float3 grain = (wash.grainWeight > 1e-4f)
                        ? VividOceanGradNoise2D(bed.xz * 15.0f + pores.yz * 0.57f)
                        : float3(0.5f, 0.0f, 0.0f);
                    float relief = (pores.x - 0.5f) + (grain.x - 0.5f) * (0.65f * wash.grainWeight);
                    float film = saturate(wash.film * (1.0f - relief * 0.94f));
                    float2 slope = wash.bedSlope * lerp(0.46f, 0.25f, film)
                        + (mul(pores.yz, rotation) * 0.032f + grain.yz * (0.049f * wash.grainWeight)) * (1.3f - 0.3f * film);
                    float3 filmN = SafeNormalize(float3(slope.x, 1.0f, slope.y));
                    float roughness = lerp(0.46f, 0.22f, film);
                    float3 filmR = reflect(-V, filmN);
                    filmR.y = max(filmR.y, 0.02f);
                    float3 filmSky = VividApplyPreExposure(EvaluateOceanSkyEnvironment(
                        normalize(filmR), roughness, lightDir, lightRadiance));
                    // Soften the sky tint as the film breaks up and more diffuse sand shows through.
                    float gray = dot(filmSky, float3(0.2126f, 0.7152f, 0.0722f));
                    filmSky = lerp(gray.xxx, filmSky, lerp(0.36f, 0.68f, film));
                    float filmF = VividWaterFresnelDielectric(saturate(dot(filmN, V)), ior);
                    float3 sun = OceanWetSun(filmN, V, lightDir, lightRadiance, shadow, roughness * roughness);
                    // Compress the highlight without clipping the sand texture or shifting the sun's hue.
                    sun *= rcp(1.0f + 0.60f * max(sun.r, max(sun.g, sun.b)));
                    float3 coated = lerp(sand, filmSky, filmF) + sun;
                    sand = lerp(sand, coated, film * gloss * transmittance);
                }
                if (wash.water <= 1e-3f)
                    return sand;

                float3 N = SafeNormalize(float3(wash.slope.x, 1.0f, wash.slope.y));
                float thicknessM = 0.045f * wash.thickness;
                float3 refracted = original;
                if (_RefractionEnable != 0u && _RefractionStrength > 1e-3f)
                {
                    // Keep the optical path short and reject foreground rocks and pier legs.
                    float3 ray = refract(-V, N, rcp(ior));
                    float rayLength = thicknessM * _RefractionStrength;
                    float tapZ;
                    float2 uv = OceanWorldToScreenUV(bed + ray * rayLength, tapZ);
                    uv = screenUV + clamp(uv - screenUV, -0.0018f.xx, 0.0018f.xx);
                    float raw = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, uv, 0).r;
                    if (raw != UNITY_RAW_FAR_CLIP_VALUE && abs(LinearEyeDepth(raw, _ZBufferParams) - tapZ) < 0.15f)
                        refracted = max(_OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, uv, 0.0f).rgb, 0.0f.xxx);
                }

                float3 R = reflect(-V, N);
                R.y = max(R.y, 0.02f);
                float roughness = lerp(0.34f, 0.21f, wash.grainWeight);
                float3 sky = VividApplyPreExposure(EvaluateOceanSkyEnvironment(normalize(R), roughness, lightDir, lightRadiance));
                // Broaden unresolved highlights and keep the sun dimmer than the foam.
                float3 glint = OceanWetSun(N, V, lightDir, lightRadiance, shadow, roughness * roughness);
                glint *= rcp(1.0f + 2.65f * max(glint.r, max(glint.g, glint.b)));

                // Use Snell's law for the short paths from the sun to the sand and back
                // to the viewer. The reflected sky never passes through the water.
                float2 cosAir = saturate(float2(dot(N, V), dot(N, lightDir)));
                float2 invCosWater = rsqrt(1.0f - (1.0f - cosAir * cosAir) / (ior * ior));
                float3 trans = VividWaterBeerLambert(_AbsorptionColor.rgb, _AbsorptionDepth,
                    thicknessM * (invCosWater.x + invCosWater.y));
                float3 transmitted = refracted * max(0.34f, 1.0f - _WetShoreDarkening * 1.28f) * trans;
                float sheen = saturate(2.0f * _ShoreWetGlossiness);
                float reflection = VividWaterFresnelDielectric(cosAir.x, ior) * sheen;
                float3 water = lerp(transmitted, sky, reflection) + glint * (sheen * transmittance);
                return lerp(sand, water, wash.water);
            }

            bool TryDecodeRefractionGBufferNormal(float2 uv, float3 V, out float3 normalWS)
            {
                normalWS = 0.0f.xxx;
                if (_RefractionHasGBuffer1 == 0)
                    return false;
                float4 gb1 = _RefractionGBuffer1.SampleLevel(sampler_PointClamp, uv, 0);
                // Cleared/sky/black fallback is (0,0,0,0); valid encoded normals sit around [0..1] with non-zero payload.
                if (dot(gb1.xy, gb1.xy) <= 1e-5f && gb1.z <= 1e-4f && gb1.a <= 1e-4f)
                    return false;
                float3 n = DecodeVividNormalOct(gb1.xy);
                if (!all(isfinite(n)) || dot(n, n) < 0.25f)
                    return false;
                if (dot(n, V) < -0.25f)
                    n = -n;
                normalWS = SafeNormalize(n);
                return true;
            }
        ENDHLSL

        // =====================================================================
        // Pass 1: Dynamic Shoreline Rock Wetness Band (WaveWorks P1)
        //   Draws ONLY where the ocean clipmap lies BEHIND opaque cliffs/rocks
        //   (ZTest Greater -> hardware Early-Z skips 95%+ of pixels!).
        //   Applies physically darkened porous albedo + glossy water-film Fresnel
        //   sky/sun reflection from waterline up to windward & wave-swash splash
        //   height, with organic vertical drip streaks & slow drying decay.
        // =====================================================================
        Pass
        {
            Name "VividOceanShoreWetness"
            Tags { "LightMode" = "VividRefractionBack" }

            Cull Back
            ZWrite Off
            ZTest Greater
            Blend SrcAlpha OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma multi_compile _ VIVID_OCEAN_FFT_CASCADES
            #pragma multi_compile _ VIVID_OCEAN_SHORE_FIELD
            #pragma multi_compile _ VIVID_OCEAN_HULL_CUTOUT
            #pragma vertex VertCoastalWetness
            #pragma fragment FragCoastalWetness

            struct WetVaryings
            {
                float4 positionCS : SV_POSITION;
                float seaLevelY : TEXCOORD0;
                nointerpolation float3 windDirSpeed : TEXCOORD1;
                nointerpolation float4 skyAmbAndValid : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            WetVaryings VertCoastalWetness(Attributes input)
            {
                WetVaryings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                float3 basePosWS = TransformObjectToWorld(input.positionOS);
                o.seaLevelY = basePosWS.y;

                float vWindSpeed;
                float2 vWindDir = ResolveOceanWindDirection(basePosWS, vWindSpeed);
                o.windDirSpeed = float3(vWindDir, vWindSpeed);
                o.skyAmbAndValid = VividHasSkyIBL()
                    ? float4(max(VividSampleSkyIBL(float3(0.0f, 1.0f, 0.0f), 0.92f), 0.0f.xxx), 1.0f)
                    : 0.0f.xxxx;

                // Displace the inner 260m Early-Z proxy surface by the live ocean wave elevation (FFT + CoastalShoal),
                // shifted strictly below the live Pass 2 surface by (EdgeFadeDepth + safety margin).
                // Theorem: any above-water ray hitting S1 = S2 - dy before opaque geometry G has already crossed
                // Pass 2's S2 at verticalDepth >= dy > EdgeFadeDepth, where Pass 2 overwrites with edgeAlpha == 1.0.
                // Hardware Early-Z (ZTest Greater) therefore eliminates >1M submerged cove seabed pixels with 0 FS threads!
                float2 relXZ = basePosWS.xz - _WorldSpaceCameraPos.xz;
                float camHorizDist = length(relXZ);
                float3 posWS = basePosWS;
                if (camHorizDist > 260.0f)
                {
                    float2 dirXZ = relXZ * rcp(camHorizDist);
                    float domeR = clamp(_ProjectionParams.z * 0.78f, 280.0f, 900.0f);
                    float t = saturate((camHorizDist - 260.0f) / 600.0f);
                    float theta = t * 1.45f; // 0 -> ~83 deg above horizon
                    float curR = lerp(260.0f, domeR, saturate(t * 2.5f));
                    float baseY = basePosWS.y - (max(_EdgeFadeDepth, 0.05f) + 0.48f);
                    posWS.xz = _WorldSpaceCameraPos.xz + dirXZ * (curR * cos(theta));
                    posWS.y = baseY + curR * sin(theta);
                }
                else
                {
                    float camDist = length(basePosWS - _WorldSpaceCameraPos);
                    float vWindBoost = 1.0f + saturate((vWindSpeed - 2.0f) * 0.06f) * _WindCoupling;
                    float effWaveScale = _WaveHeightScale * vWindBoost;
                    VividOceanWaveSample wave = VividSampleOceanWaves(
                        basePosWS, _Time.y, camDist, vWindDir, effWaveScale,
                        _WaveChoppiness, _WaveSpeed, _WhitecapThreshold, false);
                    float3 disp = wave.displacementWS;

                    #if defined(VIVID_OCEAN_SHORE_FIELD)
                    if (_CoastalRefractionStrength > 1e-3f && _ShoalingDepth > 0.1f && camDist < 220.0f)
                    {
                        float sfDist, sfDepth;
                        float2 sfNormal;
                        if (VividOceanTrySampleShoreField(basePosWS.xz, sfDist, sfDepth, sfNormal))
                        {
                            VividCoastalShoalingSample coastalV = VividEvaluateCoastalShoalingWaves(
                                basePosWS.xz, sfDist, sfDepth, sfNormal, vWindDir, OceanShoreTime(),
                                effWaveScale, _CoastalRefractionStrength, _CoastalBreakerAmplitude,
                                _CoastalBreakerWavelength, _ShoalingDepth, false, wave.displacementWS);
                            disp = float3(
                                wave.displacementWS.x * coastalV.openSeaAttenXZ,
                                wave.displacementWS.y * coastalV.openSeaAttenY,
                                wave.displacementWS.z * coastalV.openSeaAttenXZ) + coastalV.displacementWS;
                        }
                    }
                    #endif

                    // Feather displacement cleanly to 0 near 260m so inner proxy joins the enclosing sky dome seamlessly.
                    float domeJoinFade = 1.0f - smoothstep(220.0f, 260.0f, camHorizDist);
                    float proxyOffset = max(_EdgeFadeDepth, 0.05f) + lerp(0.24f, 0.48f, smoothstep(30.0f, 180.0f, camHorizDist));
                    posWS.xz = basePosWS.xz + disp.xz * domeJoinFade;
                    posWS.y = min(basePosWS.y + disp.y * domeJoinFade - proxyOffset, _WorldSpaceCameraPos.y - 0.15f);
                }

                o.positionCS = TransformWorldToHClip(posWS);
                return o;
            }

            void SampleRockSurfaceGeometry(
                float2 screenUV, float3 centerWS, float centerDepth, float centerLinearZ, float3 V,
                bool needGeometricNormal, bool hasGB1, float3 gbCenterN,
                out float3 geomN, out float3 detailN, out float3 macroN, out float crevice01, out float ridge01)
            {
                float2 texel = _RefractionScreenSize.zw;
                // Only rock-film support and the missing G-buffer fallback need the 1-pixel normal.
                geomN = 0.0f.xxx;
                [branch]
                if (!hasGB1 || needGeometricNormal)
                {
                    float dR = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV + float2(texel.x, 0.0f), 0).r;
                    float dL = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV - float2(texel.x, 0.0f), 0).r;
                    float dU = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV + float2(0.0f, texel.y), 0).r;
                    float dD = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV - float2(0.0f, texel.y), 0).r;

                    // Reconstruct only the closer neighbour on each axis, keeping the original tie break.
                    bool right = abs(dR - centerDepth) < abs(dL - centerDepth);
                    bool up = abs(dU - centerDepth) < abs(dD - centerDepth);
                    float2 uvX = screenUV + float2(right ? texel.x : -texel.x, 0.0f);
                    float2 uvY = screenUV + float2(0.0f, up ? texel.y : -texel.y);
                    float3 posX = ComputeWorldSpacePosition(uvX, right ? dR : dL, UNITY_MATRIX_I_VP);
                    float3 posY = ComputeWorldSpacePosition(uvY, up ? dU : dD, UNITY_MATRIX_I_VP);
                    float3 pX = right ? posX - centerWS : centerWS - posX;
                    float3 pY = up ? posY - centerWS : centerWS - posY;
                    geomN = SafeNormalize(cross(pY, pX));
                    if (dot(geomN, V) < 0.0f)
                        geomN = -geomN;
                }
                detailN = hasGB1 ? gbCenterN : geomN;
                macroN = detailN;

                // Depth-discontinuity-guarded +-2px cross stencil extracts BOTH:
                //   1) Facet-free smooth macro normal (eliminates low-poly triangle specular & wet-band steps)
                //   2) Local rock concavity / crevice mask (from both GBuffer1 normal convergence -div(N)
                //      for Normal Map cracks AND depth tangent-plane offset for geometric rock valleys)
                float2 step2 = texel * 2.0f;
                float zThresh = max(0.09f, 0.018f * centerLinearZ);
                float2 uvR2 = screenUV + float2(step2.x, 0.0f);
                float2 uvL2 = screenUV - float2(step2.x, 0.0f);
                float2 uvU2 = screenUV + float2(0.0f, step2.y);
                float2 uvD2 = screenUV - float2(0.0f, step2.y);

                float rawR2 = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, uvR2, 0).r;
                float rawL2 = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, uvL2, 0).r;
                float rawU2 = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, uvU2, 0).r;
                float rawD2 = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, uvD2, 0).r;

                float wR = (rawR2 != UNITY_RAW_FAR_CLIP_VALUE && abs(LinearEyeDepth(rawR2, _ZBufferParams) - centerLinearZ) < zThresh) ? 1.0f : 0.0f;
                float wL = (rawL2 != UNITY_RAW_FAR_CLIP_VALUE && abs(LinearEyeDepth(rawL2, _ZBufferParams) - centerLinearZ) < zThresh) ? 1.0f : 0.0f;
                float wU = (rawU2 != UNITY_RAW_FAR_CLIP_VALUE && abs(LinearEyeDepth(rawU2, _ZBufferParams) - centerLinearZ) < zThresh) ? 1.0f : 0.0f;
                float wD = (rawD2 != UNITY_RAW_FAR_CLIP_VALUE && abs(LinearEyeDepth(rawD2, _ZBufferParams) - centerLinearZ) < zThresh) ? 1.0f : 0.0f;

                float3 wpR2 = (wR > 0.0f) ? ComputeWorldSpacePosition(uvR2, rawR2, UNITY_MATRIX_I_VP) : centerWS;
                float3 wpL2 = (wL > 0.0f) ? ComputeWorldSpacePosition(uvL2, rawL2, UNITY_MATRIX_I_VP) : centerWS;
                float3 wpU2 = (wU > 0.0f) ? ComputeWorldSpacePosition(uvU2, rawU2, UNITY_MATRIX_I_VP) : centerWS;
                float3 wpD2 = (wD > 0.0f) ? ComputeWorldSpacePosition(uvD2, rawD2, UNITY_MATRIX_I_VP) : centerWS;

                float depthConcavity = 0.0f;
                float depthWeight = 0.0f;
                if (wR > 0.0f && wL > 0.0f)
                {
                    float spanX = max(length(wpR2 - wpL2), 0.03f);
                    float3 midX = 0.5f * (wpR2 + wpL2);
                    depthConcavity += dot(midX - centerWS, detailN) / spanX;
                    depthWeight += 1.0f;
                }
                if (wU > 0.0f && wD > 0.0f)
                {
                    float spanY = max(length(wpU2 - wpD2), 0.03f);
                    float3 midY = 0.5f * (wpU2 + wpD2);
                    depthConcavity += dot(midY - centerWS, detailN) / spanY;
                    depthWeight += 1.0f;
                }
                depthConcavity = (depthWeight > 0.0f) ? (depthConcavity / depthWeight) : 0.0f;

                float normalConcavity = 0.0f;
                if (hasGB1)
                {
                    float3 nR = detailN, nL = detailN, nU = detailN, nD = detailN;
                    bool okR = wR > 0.0f && TryDecodeRefractionGBufferNormal(uvR2, V, nR);
                    bool okL = wL > 0.0f && TryDecodeRefractionGBufferNormal(uvL2, V, nL);
                    bool okU = wU > 0.0f && TryDecodeRefractionGBufferNormal(uvU2, V, nU);
                    bool okD = wD > 0.0f && TryDecodeRefractionGBufferNormal(uvD2, V, nD);

                    float3 smoothAcc = detailN * 1.5f;
                    if (okR) smoothAcc += nR;
                    if (okL) smoothAcc += nL;
                    if (okU) smoothAcc += nU;
                    if (okD) smoothAcc += nD;
                    macroN = SafeNormalize(smoothAcc);

                    // In a concave crack/groove, surrounding normals tilt inward so dot(nR - nL, dirX) < 0.
                    float nWeight = 0.0f;
                    if (okR && okL)
                    {
                        float3 dirX = SafeNormalize(wpR2 - wpL2);
                        normalConcavity -= dot(nR - nL, dirX);
                        nWeight += 1.0f;
                    }
                    if (okU && okD)
                    {
                        float3 dirY = SafeNormalize(wpU2 - wpD2);
                        normalConcavity -= dot(nU - nD, dirY);
                        nWeight += 1.0f;
                    }
                    if (nWeight > 0.0f)
                        normalConcavity /= nWeight;
                }

                float signedConcavity = clamp(normalConcavity * 0.85f + depthConcavity * 2.40f, -1.0f, 1.0f);
                crevice01 = saturate(0.5f + 0.5f * signedConcavity);
                ridge01 = saturate(-signedConcavity);
            }

            [earlydepthstencil]
            float4 FragCoastalWetness(WetVaryings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);

                if (!OceanShoreWetnessEnabled())
                    discard;
                if (_WorldSpaceCameraPos.y < input.seaLevelY + 0.04f)
                    discard;

                uint2 pixelCoord = (uint2)input.positionCS.xy;
                float2 screenUV = (float2(pixelCoord) + 0.5f) * _RefractionScreenSize.zw;
                float rawDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV, 0).r;
                if (rawDepth == UNITY_RAW_FAR_CLIP_VALUE)
                    discard;

                float3 rockWS = ComputeWorldSpacePosition(screenUV, rawDepth, UNITY_MATRIX_I_VP);
                // Capture screen-space bed derivatives uniformly before submerged/dry early discards.
                float3 dRockWS_dx = ddx(rockWS);
                float3 dRockWS_dy = ddy(rockWS);
                #if defined(VIVID_OCEAN_HULL_CUTOUT)
                if (VividIsInsideOceanHullCutout(rockWS))
                    discard;
                #endif
                float heightAboveSea = rockWS.y - input.seaLevelY;
                float maxSplashBand = _ShoreWetHeight * 1.85f + 1.25f;
                if (heightAboveSea < -2.65f || heightAboveSea > maxSplashBand)
                    discard;

                float3 toCam = _WorldSpaceCameraPos - rockWS;
                float camDist = length(toCam);
                float distFade = 1.0f - smoothstep(110.0f, 260.0f, camDist);
                if (distFade <= 1e-3f)
                    discard;

                float2 windDir = input.windDirSpeed.xy;
                float windSpeed = input.windDirSpeed.z;
                float windAmpBoost = 1.0f + saturate((windSpeed - 2.0f) * 0.06f) * _WindCoupling;
                float effWaveScale = _WaveHeightScale * windAmpBoost;

                // World-space 2D JFA coastal shore field gates wetness strictly to coastline rocks & exposed beach seabed:
                //   - Steep coastal rocks/sea stacks stay wet within 2.4m of the JFA shoreline seed
                //   - Gently sloping beach seabed exposed during deep receding wave troughs (even 5-8m seaward of y=0)
                //     sits right on the seabed height (heightAboveSea + sfDepthRock ~= 0), whereas floating vessels in
                //     deeper water sit well above the seabed and remain 100% dry!
                float shoreProximity = 1.0f;
                float sfDistRock = 0.0f;
                float sfDepthRock = 0.0f;
                float2 sfNormalRock = -windDir;
                float shelf = 0.0f;
                float shelfWater = 0.0f;
                float2 bedFacing = -windDir;
                float bedGrade = 0.0f;
                float sandSupport = 0.0f;
                bool hasShoreSample = false;
                #if defined(VIVID_OCEAN_SHORE_FIELD)
                {
                    if (VividOceanTrySampleShoreField(rockWS.xz, sfDistRock, sfDepthRock, sfNormalRock))
                    {
                        hasShoreSample = true;
                        float rockShoreProx = 1.0f - smoothstep(0.65f, 2.4f, sfDistRock);
                        float heightAboveSeabed = abs(heightAboveSea + sfDepthRock);
                        float exposedSeabedProx = (1.0f - smoothstep(0.28f, 0.75f, heightAboveSeabed))
                            * smoothstep(0.35f, -0.05f, heightAboveSea)
                            * (1.0f - smoothstep(2.2f, 2.65f, sfDepthRock));
                        shoreProximity = max(rockShoreProx, exposedSeabedProx);
                        if (shoreProximity <= 1e-3f)
                            discard;
                    }
                }
                #endif

                // Evaluate initial FFT displacement ONCE and reuse it in OceanShoreElevationWithInit.
                // Pass 2 (FragOcean) draws with edgeAlpha == 1.0 whenever verticalDepth >= _EdgeFadeDepth and reads
                // _OpaqueColorPyramid (never Pass 1's output), so deeply submerged cove seabed can early-discard
                // BEFORE OceanShelfDownhill (5 taps), OceanRockReceiver (5 taps), and SampleRockSurfaceGeometry (9+ taps)!
                VividOceanWaveSample wInit = VividSampleOceanWaves(
                    float3(rockWS.x, input.seaLevelY, rockWS.z),
                    _Time.y, camDist, windDir, effWaveScale, _WaveChoppiness, _WaveSpeed, _WhitecapThreshold, false);
                float submergedMargin = max(_EdgeFadeDepth, 0.05f) + 0.25f;
                float conservativeTroughPad = max(_CoastalBreakerAmplitude, 0.0f) * 1.65f + effWaveScale * 0.42f + 0.15f;
                if (heightAboveSea < wInit.displacementWS.y - (submergedMargin + conservativeTroughPad))
                    discard;

                #if defined(VIVID_OCEAN_SHORE_FIELD)
                if (hasShoreSample)
                {
                    // Reject suspended overhead surfaces (wooden pier decks, bridges, railings, overhangs)
                    // that float well above the cleaned grounded seabed/beach surface in _OceanSandHeight.
                    // Using +-0.55m max preserves vertical coastal cliffs & grounded boulders while keeping
                    // suspended planks 100% dry even immediately beside wet pier pilings.
                    float2 sfUV = (rockWS.xz - _VividOceanShoreFieldParams.xy) * _VividOceanShoreFieldParams.z;
                    float gH0 = _OceanSandHeight.SampleLevel(sampler_LinearClamp, sfUV, 0.0f);
                    float highest;
                    float2 downhill = OceanShelfDownhill(sfUV, highest);
                    float maxGroundedH = max(gH0, highest);
                    if (maxGroundedH > -85.0f && rockWS.y > maxGroundedH + 0.48f)
                        discard;

                    shelf = OceanRockReceiver(sfUV, sfDepthRock);
                    bedGrade = length(downhill);
                    bedFacing = OceanShelfFacing(downhill, sfNormalRock);
                    // Wind ripples belong to the shading normal. They must not
                    // raise the splash line like a wall. Keep exposed rocks above
                    // the captured bed and offshore shelves on the rock path.
                    float3 bedN = cross(dRockWS_dx, dRockWS_dy);
                    float gradeSq = dot(bedN.xz, bedN.xz) / max(bedN.y * bedN.y, 1e-12f);
                    sandSupport = (1.0f - shelf) * (1.0f - smoothstep(0.42f, 0.90f, gradeSq))
                        * (1.0f - smoothstep(0.045f, 0.16f, rockWS.y - gH0));
                    // Only the upper surface owns the 2D film. Do not project it up a cliff.
                    [branch]
                    if (shelf > 0.0f)
                    {
                        float grounded = 1.0f - smoothstep(0.10f, 0.27f, abs(gH0 - rockWS.y));
                        shelfWater = shelf * grounded * max(0.0f, -_VividOceanSandMoisture.SampleLevel(
                            sampler_LinearRepeat, rockWS.xz * _VividOceanShoreFieldParams.z, 0.0f));
                    }
                }
                #endif

                float3 V = toCam * rcp(max(camDist, 1e-5f));
                float3 gbCenterN;
                bool hasGB1 = TryDecodeRefractionGBufferNormal(screenUV, V, gbCenterN);

                // Flat sandy beach pixels have surfaceSteepness == 0 and receiver == 0 (never trigger rock runoff
                // or crevice darkening), so they can reject dry upland sand early and skip the +-2px rock stencil bit-identically.
                #if defined(VIVID_OCEAN_SHORE_FIELD)
                bool isFlatBeachSand = hasGB1 && shelf <= 0.0f && bedGrade < 0.25f && length(gbCenterN.xz) < 0.13f;
                #else
                bool isFlatBeachSand = false;
                #endif
                if (isFlatBeachSand)
                {
                    float dryFlatLimit = max(
                        max(wInit.displacementWS.y + max(_CoastalBreakerAmplitude, 0.0f) * 1.6f + effWaveScale * 0.4f + 0.25f, 0.0f) * 0.52f
                        + _ShoreWetHeight * 0.49f + 0.05f,
                        0.68f);
                    if (heightAboveSea > dryFlatLimit)
                        discard;
                }

                // For mid-depth submerged non-flat seabed/rocks well below the feather zone, verify exact live wave height
                // BEFORE paying for the 8-tap +-2px SampleRockSurfaceGeometry stencil.
                [branch]
                if (!isFlatBeachSand && heightAboveSea < wInit.displacementWS.y - (max(_EdgeFadeDepth, 0.05f) + 0.12f))
                {
                    float2 prelimOutwardXZ = bedFacing;
                    if (hasGB1)
                    {
                        float preHorizLen = length(gbCenterN.xz);
                        float preWallW = smoothstep(0.36f, 0.82f, preHorizLen);
                        float2 preFaceDir = gbCenterN.xz * rcp(max(preHorizLen, 1e-4f));
                        prelimOutwardXZ = OceanBlendFacing(bedFacing, preFaceDir, preWallW);
                    }
                    VividCoastalShoalingSample preCShore;
                    float2 preSwellXZ;
                    float preWaveY = OceanShoreElevationWithInit(rockWS.xz, input.seaLevelY, sfDistRock, sfDepthRock,
                        prelimOutwardXZ, windDir, effWaveScale, camDist, wInit, preCShore, preSwellXZ);
                    if (heightAboveSea - preWaveY < -submergedMargin)
                        discard;
                }

                float3 geomN = gbCenterN;
                float3 detailN = gbCenterN;
                float3 macroN = gbCenterN;
                float crevice01 = 0.5f;
                float ridge01 = 0.0f;
                float centerLinearZ = 0.0f;
                [branch]
                if (!isFlatBeachSand)
                {
                    centerLinearZ = LinearEyeDepth(rawDepth, _ZBufferParams);
                    // Match the support of receiver and strength in OceanSampleRockSheet.
                    bool needRockNormal = heightAboveSea > -0.32f && sfDistRock < 2.4f && _RockCrashWashIntensity > 0.0f;
                    #if defined(VIVID_OCEAN_SHORE_FIELD)
                    needRockNormal = needRockNormal && (shelf > 0.0f || bedGrade > 0.30f);
                    #endif
                    SampleRockSurfaceGeometry(screenUV, rockWS, rawDepth, centerLinearZ, V, needRockNormal,
                        hasGB1, gbCenterN, geomN, detailN, macroN, crevice01, ridge01);
                }

                // Small variations in the normal map must not turn a level shelf
                // into a windward wall. Use one facing for run-up and drainage.
                float rockHorizLen = length(macroN.xz);
                float surfaceSteepness = smoothstep(0.15f, 0.62f, rockHorizLen) * (1.0f - sandSupport);
                float2 faceDir = macroN.xz * rcp(max(rockHorizLen, 1e-4f));
                float wallWeight = smoothstep(0.36f, 0.82f, rockHorizLen) * (1.0f - sandSupport);
                float2 rockOutwardXZ = OceanBlendFacing(bedFacing, faceDir, wallWeight);
                float cosHit = dot(-rockOutwardXZ, windDir);
                // Keep flat horizontal surfaces neutral (no phantom windward cliff-splash boost on flat decks/ledges)
                float windwardSplash = lerp(1.0f, lerp(0.72f, 1.38f, smoothstep(-0.45f, 0.65f, cosHit)), surfaceSteepness);

                VividCoastalShoalingSample cShore;
                float2 swellXZ;
                float exactWaveY = OceanShoreElevationWithInit(rockWS.xz, input.seaLevelY, sfDistRock, sfDepthRock,
                    rockOutwardXZ, windDir, effWaveScale, camDist, wInit, cShore, swellXZ);
                float hAboveLiveWater = heightAboveSea - exactWaveY;
                if (hAboveLiveWater < -submergedMargin)
                    discard;

                // Organic vertical drip streaks on cliffs + sweeping curved swash scallops on sandy beaches
                // Evaluate only the active branch (and skip analytic gradients via VividOceanGradNoise2DVal).
                float patternMix;
                if (surfaceSteepness <= 1e-3f)
                {
                    patternMix = VividOceanGradNoise2DVal(rockWS.xz * 0.34f + float2(5.2f, 2.9f)) * 0.65f
                               + VividOceanGradNoise2DVal(rockWS.xz * 0.85f + float2(11.3f, 4.7f)) * 0.35f;
                }
                else if (surfaceSteepness >= 0.999f)
                {
                    patternMix = VividOceanGradNoise2DVal(float2((rockWS.x - rockWS.z) * 1.45f, heightAboveSea * 0.35f)) * 0.52f
                               + VividOceanGradNoise2DVal(rockWS.xz * 2.85f + float2(3.7f, 8.1f)) * 0.32f
                               + VividOceanGradNoise2DVal(rockWS.xz * 6.20f + float2(11.3f, 4.7f)) * 0.16f;
                }
                else
                {
                    float beachScallop = VividOceanGradNoise2DVal(rockWS.xz * 0.34f + float2(5.2f, 2.9f)) * 0.65f
                                       + VividOceanGradNoise2DVal(rockWS.xz * 0.85f + float2(11.3f, 4.7f)) * 0.35f;
                    float dripStreak = VividOceanGradNoise2DVal(float2((rockWS.x - rockWS.z) * 1.45f, heightAboveSea * 0.35f)) * 0.52f
                                     + VividOceanGradNoise2DVal(rockWS.xz * 2.85f + float2(3.7f, 8.1f)) * 0.32f
                                     + VividOceanGradNoise2DVal(rockWS.xz * 6.20f + float2(11.3f, 4.7f)) * 0.16f;
                    patternMix = lerp(beachScallop, dripStreak, surfaceSteepness);
                }

                float creviceSplashBoost = lerp(0.92f, 1.16f, crevice01) * surfaceSteepness + (1.0f - surfaceSteepness);
                float waveHighEnvelope = max(exactWaveY * lerp(0.50f, 0.65f, surfaceSteepness), 0.0f);
                float slopeReachScale = lerp(0.38f, 1.0f, surfaceSteepness);
                float wetTopY = waveHighEnvelope + _ShoreWetHeight * slopeReachScale * windwardSplash
                    * lerp(0.76f, 1.24f, patternMix) * creviceSplashBoost;

                float fadeStartFrac = lerp(-0.18f, 0.62f, surfaceSteepness);
                float upperFade = 1.0f - smoothstep(wetTopY * fadeStartFrac, max(wetTopY, 0.10f), heightAboveSea);
                upperFade = lerp(upperFade * upperFade * (1.35f - 0.35f * upperFade), upperFade, surfaceSteepness);
                float lowerFade = smoothstep(-2.60f, -2.15f, heightAboveSea);
                float wetness = saturate(upperFade * lowerFade * shoreProximity * distFade);

                // Grounded shelves and steep faces can carry a rock sheet. Keep the
                // climbing film off the beach and the adjacent suspended geometry.
                float receiver = max(shelf, smoothstep(0.30f, 0.61f, bedGrade) * surfaceSteepness);
                #if !defined(VIVID_OCEAN_SHORE_FIELD)
                receiver = surfaceSteepness;
                #endif
                float3 downDirWS, acrossDirWS;
                OceanRockSheet sheet = OceanSampleRockSheet(
                    rockWS, heightAboveSea, macroN, detailN, geomN.y, crevice01, ridge01,
                    windDir, sfDistRock, camDist, exactWaveY, cShore.reefContact.y,
                    receiver, shelfWater, rockOutwardXZ, wallWeight, OceanShoreTime(), downDirWS, acrossDirWS);
                wetness = max(wetness, sheet.film * distFade);

                OceanSwashSample swash = OceanEvaluateSwash(rockWS, input.seaLevelY, exactWaveY, sfDepthRock,
                    cShore, swellXZ, windDir, camDist, dRockWS_dx, dRockWS_dy, shelf, false);
                if (max(wetness, max(swash.moisture, swash.foam)) <= 1e-3f)
                    discard;

                // Resolve main directional light & world-space VSM shadow on the wet rock face
                float3 mainLightDirWS = float3(0.35f, 0.65f, 0.67f);
                float3 mainLightRadiance = float3(3.0f, 2.8f, 2.5f);
                VividDirectionalLightRange dirLights = VividLight::Directionals();
                DirectionalLightData dl;
                uint di;
                [loop]
                while (dirLights.Next(dl, di))
                {
                    if (dirLights.IsMain(di))
                    {
                        mainLightDirWS = SafeNormalize(dl.directionWS);
                        mainLightRadiance = max(dl.color, 0.0f.xxx);
                        break;
                    }
                }
                float rockShadow = (_VSMWorldSampleEnabled != 0)
                    ? VividSampleDirectionalVSMWorldSpace(rockWS, macroN, 1.25f)
                    : 1.0f;

                float3 rockBg = max(_OpaqueColorPyramid.SampleLevel(sampler_PointClamp, screenUV, 0).rgb, 0.0f.xxx);
                float fogTrans = VividEvaluateEnvironmentAerialPerspectiveAndFog(rockWS, input.positionCS.xy).a;

                // An exposed face reflects as liquid only while it carries water.
                float liquidMask = saturate(sheet.sheetThickness * distFade);
                float ior = max(_WaterIOR, 1.1f);

                // Controlled depth-guarded micro-refraction through the flowing transparent water film (<= 2.5px)
                float3 refractedBg = rockBg;
                [branch]
                if (_RefractionEnable != 0u && _RefractionStrength > 1e-3f && liquidMask > 0.02f)
                {
                    float3 flowOffsetWS = (acrossDirWS * sheet.flowNormalTS.x + downDirWS * sheet.flowNormalTS.y)
                        * (0.042f * liquidMask * min(_RefractionStrength, 1.5f));
                    float refrTapZ;
                    float2 refrUV = OceanWorldToScreenUV(rockWS + flowOffsetWS, refrTapZ);
                    float2 maxShift = _RefractionScreenSize.zw * 2.5f;
                    refrUV = screenUV + clamp(refrUV - screenUV, -maxShift, maxShift);
                    float tapRaw = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, refrUV, 0).r;
                    float refLinearZ = (centerLinearZ > 0.0f) ? centerLinearZ : LinearEyeDepth(rawDepth, _ZBufferParams);
                    if (tapRaw != UNITY_RAW_FAR_CLIP_VALUE
                        && abs(LinearEyeDepth(tapRaw, _ZBufferParams) - refLinearZ) < 0.12f)
                    {
                        refractedBg = max(_OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, refrUV, 0.0f).rgb, 0.0f.xxx);
                    }
                }
                float3 substrateBg = lerp(rockBg, refractedBg, saturate(liquidMask * 0.90f));

                // 1. Porous wet darkening & chroma-preserving saturation boost (water-filled rock pores trap light)
                //    Give the immediate live waterline band (0..0.55m above water) richer CryENGINE-style glistening
                //    wet-stone contrast so foam-free rock perimeter reads as unmistakable dark wet stone!
                float rockWetSteep = max(surfaceSteepness, sheet.film);
                float waterlineSoak = (1.0f - smoothstep(-0.04f, 0.55f, hAboveLiveWater)) * rockWetSteep;
                float creviceDarkMod = lerp(0.88f, 1.22f, crevice01) * rockWetSteep + (1.0f - rockWetSteep);
                float wetDarkStrength = lerp(1.00f, 2.05f, rockWetSteep) * creviceDarkMod + 0.52f * liquidMask + 0.58f * waterlineSoak;
                float darkFactor = lerp(1.0f, max(1.0f - _WetShoreDarkening * wetDarkStrength, 0.20f), wetness);
                float rockLuma = dot(substrateBg, float3(0.2126f, 0.7152f, 0.0722f));
                float satBoost = lerp(1.0f, lerp(1.22f, 1.52f, rockWetSteep) + 0.18f * max(liquidMask, waterlineSoak), wetness);
                float3 saturatedBg = max(lerp(rockLuma.xxx, substrateBg, satBoost), 0.0f.xxx);
                float3 wetBase = lerp(substrateBg, saturatedBg * darkFactor, wetness);

                // Subtle Beer-Lambert optical clarity tint inside thick flowing water sheets near the waterline
                if (liquidMask > 0.02f)
                {
                    float filmThicknessM = 0.032f * liquidMask;
                    float3 filmTrans = VividWaterBeerLambert(_AbsorptionColor.rgb, max(_AbsorptionDepth, 0.4f), filmThicknessM);
                    wetBase *= lerp(1.0f.xxx, filmTrans, 0.68f * liquidMask);
                }

                // 2a. Damp porous rock sheen (GBuffer1 detailN preserves micro-cracks; Specular AA kills sparkling sub-pixel dots!)
                float3 specDetailDdx = ddx(detailN);
                float3 specDetailDdy = ddy(detailN);
                float detailNormalVar = saturate(max(dot(specDetailDdx, specDetailDdx), dot(specDetailDdy, specDetailDdy)));

                // Compute smooth water-film base normal & its screen-space variance unconditionally before branch
                float3 filmBaseN = SafeNormalize(lerp(detailN, macroN, 0.62f * liquidMask));
                float3 filmN = SafeNormalize(filmBaseN
                    + acrossDirWS * (sheet.flowNormalTS.x * 0.56f)
                    + downDirWS * (sheet.flowNormalTS.y * 0.46f));
                float3 filmNDdx = ddx(filmN);
                float3 filmNDdy = ddy(filmN);
                float filmNormalVar = saturate(max(dot(filmNDdx, filmNDdx), dot(filmNDdy, filmNDdy)));

                float glossControl = saturate(_ShoreWetGlossiness);
                float dampSheenWeight = glossControl * wetness * (1.0f - 0.68f * liquidMask) * fogTrans;
                float3 wetResult = wetBase;
                [branch]
                if (dampSheenWeight > 1e-3f)
                {
                    float dampNdotV = max(dot(detailN, V), 0.04f);
                    float baseDampRough = lerp(0.48f, 0.36f, crevice01 * surfaceSteepness);
                    float dampRough = sqrt(baseDampRough * baseDampRough + detailNormalVar * 0.35f);
                    float dampF = min(VividWaterFresnelDielectric(dampNdotV, ior), 0.28f);
                    float3 dampR = reflect(-V, detailN);
                    dampR.y = max(dampR.y, 0.02f);
                    float3 dampSky = VividApplyPreExposure(EvaluateOceanSkyEnvironment(
                        normalize(dampR), dampRough, mainLightDirWS, mainLightRadiance));
                    float3 dampSpec = OceanWetSun(detailN, V, mainLightDirWS, mainLightRadiance, rockShadow, dampRough * dampRough);
                    dampSpec *= rcp(1.0f + 0.95f * max(dampSpec.r, max(dampSpec.g, dampSpec.b)));
                    wetResult += (dampSky * (dampF * 0.11f) + dampSpec * 0.20f) * dampSheenWeight;
                }

                // 2b. Independent flowing clear water film & crevice rivulets:
                //     Physically restrained dielectric Fresnel + desaturated sky-bounce reflection keeps
                //     shaded wet boulders rich dark brown with silvery liquid glints — NEVER solid steel-blue paint!
                [branch]
                if (liquidMask > 1e-3f && glossControl > 1e-3f)
                {
                    if (dot(filmN, V) < 0.03f)
                        filmN = SafeNormalize(lerp(filmN, V, 0.25f));

                    float filmNdotV = max(dot(filmN, V), 0.04f);
                    float baseFilmRough = lerp(0.145f, 0.085f, saturate(sheet.rivulet * 0.65f + sheet.sheetThickness * 0.35f));
                    float filmRough = sqrt(baseFilmRough * baseFilmRough + filmNormalVar * 0.45f);
                    float filmAlpha = max(filmRough * filmRough, 0.0072f);
                    float filmF = min(VividWaterFresnelDielectric(filmNdotV, ior), 0.38f);

                    float3 filmR = reflect(-V, filmN);
                    filmR.y = max(filmR.y, 0.04f);
                    float3 rawFilmSky = EvaluateOceanSkyEnvironment(
                        normalize(filmR), filmRough, mainLightDirWS, mainLightRadiance);
                    // Compress HDR sky chroma & account for local rock ambient occlusion so clear water
                    // reflects a realistic subtle silvery sky sheen instead of bright baby-blue stickers.
                    float skyLuma = dot(rawFilmSky, float3(0.2126f, 0.7152f, 0.0722f));
                    float3 filmSky = lerp(skyLuma.xxx, rawFilmSky, 0.38f);
                    filmSky *= rcp(1.0f + 0.55f * max(filmSky.r, max(filmSky.g, filmSky.b)));
                    filmSky *= lerp(0.48f, 1.0f, 0.45f + 0.55f * rockShadow);
                    filmSky = VividApplyPreExposure(filmSky);

                    float3 filmSun = OceanWetSun(filmN, V, mainLightDirWS, mainLightRadiance, rockShadow, filmAlpha);
                    filmSun *= rcp(1.0f + 0.72f * max(filmSun.r, max(filmSun.g, filmSun.b)));

                    float filmGloss = saturate(0.40f + 0.75f * glossControl);
                    float skyReflBlend = saturate(filmF * (0.90f + 0.48f * sheet.rivulet) * filmGloss);
                    float glint = saturate(length(sheet.flowNormalTS) * 3.2f);
                    skyReflBlend += (1.0f - skyReflBlend) * (0.04f + 0.13f * glint) * sheet.rivulet * filmGloss;
                    float3 liquidCoated = lerp(wetResult, filmSky, skyReflBlend) + filmSun * filmGloss;
                    wetResult = lerp(wetResult, liquidCoated, liquidMask * fogTrans);
                }

                // Apply just one bubble layer across mixed coastal receivers.
                swash.moisture *= shoreProximity;
                swash.film *= shoreProximity;
                swash.water *= shoreProximity;
                float swashShadow = rockShadow;
                if (max(swash.film, swash.water) > 1e-3f)
                    swashShadow *= 1.0f - OceanCloudOcclusion(rockWS.xz);
                wetResult = OceanWetSand(rockBg, wetResult, swash, rockWS, screenUV,
                    mainLightDirWS, mainLightRadiance, swashShadow, fogTrans);
                OceanBubbleSurface bubbles = OceanBeachBubblesGrad(swash, rockWS, dRockWS_dx.xz, dRockWS_dy.xz, mainLightDirWS);
                wetResult *= 1.0f - 0.36f * bubbles.contact * shoreProximity * rockShadow * fogTrans;
                float washAlpha = swash.foam * shoreProximity;
                float washMottle = 1.0f;
                bool useRockBubbleFoam = false;

                if (sheet.foam > washAlpha)
                {
                    // 3. Soft Frothy 3D Bubble-Lit Runoff Foam
                    float3 foamN = SafeNormalize(detailN
                        - acrossDirWS * (sheet.foamGradTS.x * 0.75f)
                        - downDirWS * (sheet.foamGradTS.y * 0.75f));
                    bubbles.normal = foamN;
                    bubbles.relief = sheet.foamRelief;
                    bubbles.cavity = sheet.foamCavity;
                    bubbles.contact = sheet.foamContact;
                    bubbles.weight = 0.65f;
                    washAlpha = sheet.foam;
                    washMottle = sheet.mottle;
                    useRockBubbleFoam = true;

                    // Subtle grounding shadow strictly beneath dense foam cores (never harsh sticker borders)
                    wetResult *= 1.0f - 0.14f * sheet.foamContact * shoreProximity * (0.45f + 0.55f * rockShadow) * fogTrans;
                }

                [branch]
                if (washAlpha > 1e-3f)
                {
                    float3 rawSkyAmb = (input.skyAmbAndValid.w > 0.5f)
                        ? input.skyAmbAndValid.xyz
                        : EvaluateOceanSkyEnvironment(float3(0.0f, 1.0f, 0.0f), 0.92f, mainLightDirWS, mainLightRadiance);
                    float skyAmbLuma = dot(rawSkyAmb, float3(0.2126f, 0.7152f, 0.0722f));
                    // Multiple scattering inside aerated whitewater desaturates ambient sky light so shaded
                    // seafoam reads as soft cool-white / pale silver froth rather than saturated baby-blue paint.
                    float3 skyAmb = useRockBubbleFoam ? lerp(skyAmbLuma.xxx, rawSkyAmb, 0.28f) : rawSkyAmb;
                    float storm01 = saturate(max(_StormFoamIntensity, _VividOceanStormParams.x));
                    float3 washLit = OceanWashLighting(mainLightRadiance, skyAmb,
                        dot(detailN, mainLightDirWS), rockShadow, storm01);
                    washLit = lerp(washLit, OceanBubbleLighting(bubbles, mainLightRadiance, skyAmb,
                        mainLightDirWS, useRockBubbleFoam ? rockShadow : swashShadow, storm01), bubbles.weight);

                    float3 washPreExposed = VividApplyPreExposure(washLit * washMottle);
                    if (useRockBubbleFoam)
                    {
                        // Keep crisp eroded rock foam clean & luminous like adjacent sea foam (never muddy beige/grey!)
                        float thick01 = smoothstep(0.16f, 0.72f, washAlpha);
                        washPreExposed *= lerp(float3(0.95f, 0.98f, 1.00f), 1.06f.xxx, thick01);
                        float3 bubbleSpec = OceanWetSun(bubbles.normal, V, mainLightDirWS, mainLightRadiance, rockShadow, 0.16f);
                        bubbleSpec *= rcp(1.0f + 1.8f * max(bubbleSpec.r, max(bubbleSpec.g, bubbleSpec.b)));
                        washPreExposed += bubbleSpec * (0.14f * bubbles.relief * thick01);
                    }
                    washAlpha *= fogTrans;
                    wetResult = lerp(wetResult, washPreExposed, washAlpha);
                }

                float coverage = max(max(max(wetness * 0.98f, liquidMask), washAlpha), max(swash.moisture, swash.water));
                return float4(max(wetResult, 0.0f.xxx), saturate(coverage));
            }
            ENDHLSL
        }

        // =====================================================================
        // Pass 2: Forward Physically-Based Ocean (ForwardRefractionPass)
        // =====================================================================
        Pass
        {
            Name "VividRefraction"
            Tags { "LightMode" = "VividRefraction" }

            Cull Off
            ZWrite On
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha, One Zero

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma multi_compile _ VIVID_SHALLOW_WATER_GLOBAL_FIELD
            #pragma multi_compile _ VIVID_OCEAN_FFT_CASCADES
            #pragma multi_compile _ VIVID_OCEAN_KELVIN_WAKE
            #pragma multi_compile _ VIVID_OCEAN_GLOBAL_SDF_SHORE
            #pragma multi_compile _ VIVID_OCEAN_SHORE_FIELD
            #pragma multi_compile _ VIVID_OCEAN_HULL_CUTOUT
            #pragma vertex VertOcean
            #pragma fragment FragOcean

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 undisplacedWS : TEXCOORD1;
                float waveHeight : TEXCOORD2;
                nointerpolation float4 skyAmbAndValid : TEXCOORD3;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            float OceanD_GGX_Aniso(float NdotH, float TdotH, float BdotH, float ax, float ay)
            {
                float tx = TdotH * rcp(max(ax, 1e-4f));
                float by = BdotH * rcp(max(ay, 1e-4f));
                float d = tx * tx + by * by + NdotH * NdotH;
                return rcp(max(PI * ax * ay * d * d, 1e-7f));
            }

            float OceanV_SmithGGX_Aniso(
                float NdotV,
                float NdotL,
                float TdotV,
                float BdotV,
                float TdotL,
                float BdotL,
                float ax,
                float ay)
            {
                float lambdaV = NdotL * length(float3(ax * TdotV, ay * BdotV, NdotV));
                float lambdaL = NdotV * length(float3(ax * TdotL, ay * BdotL, NdotL));
                return 0.5f / max(lambdaV + lambdaL, 1e-6f);
            }

            // Dual-lobe Anisotropic LEADR GGX specular: crisp wave highlight with directional sub-pixel
            // slope-variance elongation + broad sun glitter path stretching smoothly to the horizon.
            float3 EvaluateOceanDualLobeSpecAniso(
                float3 N,
                float3 T,
                float3 B,
                float3 V,
                float3 L,
                float2 alphaPrimaryXZ,
                float alphaGlitter,
                float glitterWeight,
                float ior)
            {
                float NdotL = dot(N, L);
                if (NdotL <= 0.0f)
                    return 0.0f.xxx;

                float NdotV = max(dot(N, V), 1e-4f);
                float3 H = SafeNormalize(V + L);
                float NdotH = saturate(dot(N, H));
                float VdotH = saturate(dot(V, H));
                float F = VividWaterFresnelDielectric(VdotH, ior);

                float TdotH = dot(T, H);
                float BdotH = dot(B, H);
                float TdotV = dot(T, V);
                float BdotV = dot(B, V);
                float TdotL = dot(T, L);
                float BdotL = dot(B, L);

                float spec1 = OceanD_GGX_Aniso(NdotH, TdotH, BdotH, alphaPrimaryXZ.x, alphaPrimaryXZ.y)
                            * OceanV_SmithGGX_Aniso(NdotV, NdotL, TdotV, BdotV, TdotL, BdotL, alphaPrimaryXZ.x, alphaPrimaryXZ.y);
                float spec2 = glitterWeight > 1e-4f
                    ? (OceanD_GGX(NdotH, alphaGlitter) * OceanV_SmithGGX(NdotV, NdotL, alphaGlitter))
                    : 0.0f;

                float combined = lerp(spec1, spec2, saturate(glitterWeight * 0.45f)) + spec2 * (glitterWeight * 0.35f);
                return (combined * F * NdotL).xxx;
            }

            // Lightweight adaptive-step SSR against _OpaqueDepthTexture + _OpaqueColorPyramid for islands, cliffs, and hulls.
            // Pre-projects the ray once in homogeneous UV space and early-culls low-Fresnel steep water & dense opaque foam.
            float4 TraceOceanSSR(
                float3 posWS,
                float3 V,
                float3 R,
                float viewZOrigin,
                float perceptualRoughness,
                float camDist,
                float jitter,
                float fresnelWeight,
                float opaqueFoamCover)
            {
                // P1 Early-Cull: skip all depth taps when SSR is disabled, steep low-Fresnel water,
                // hidden under dense matte foam, grazing downward, too rough, or far open horizon.
                [branch]
                if (_SSRStrength <= 1e-3f || fresnelWeight <= 0.035f || opaqueFoamCover >= 0.90f
                    || R.y < -0.10f || perceptualRoughness > 0.48f || camDist > 125.0f)
                    return 0.0f.xxxx;

                float roughFade = saturate(1.0f - perceptualRoughness * 1.8f);
                float horizonSsrFade = 1.0f - smoothstep(85.0f, 125.0f, camDist);
                float fresnelFade = smoothstep(0.035f, 0.085f, fresnelWeight);
                float baseWeight = roughFade * horizonSsrFade * fresnelFade;
                float facingFade = saturate(1.0f - saturate(dot(R, V) * 1.45f - 0.15f));
                [branch]
                if (baseWeight <= 1e-3f || facingFade <= 1e-3f)
                    return 0.0f.xxxx;

                // Pre-project ray origin & direction once into homogeneous UV space (eliminates per-step NDC->UV ops & ViewZ transform)
                float4 clipOrigin = TransformWorldToHClip(posWS);
                float4 clipDir    = mul(UNITY_MATRIX_VP, float4(R, 0.0f));
                #if UNITY_UV_STARTS_AT_TOP
                    float2 uvScale = float2(0.5f, -0.5f);
                #else
                    float2 uvScale = float2(0.5f, 0.5f);
                #endif
                float2 uvOrigin = clipOrigin.xy * uvScale + clipOrigin.w * 0.5f;
                float2 uvDir    = clipDir.xy * uvScale + clipDir.w * 0.5f;
                float  viewZDir = -mul((float3x3)UNITY_MATRIX_V, R).z;

                // Adaptive step count: 12 crisp steps near vessels/cliffs (<36m), 8 steps mid-field (36..125m)
                int stepCount = (camDist < 36.0f) ? 12 : 8;
                float invSteps = rcp((float)stepCount);
                float maxDist = max(_SSRMaxDistance, 2.0f);
                float thickness = max(_SSRThickness, 0.05f);

                float prevT = 0.0f;
                float hitT = 0.0f;
                float2 hitUV = 0.0f.xx;

                [loop]
                for (int i = 1; i <= stepCount; i++)
                {
                    float fracStep = ((float)i - 0.5f + (jitter - 0.5f) * 0.85f) * invSteps;
                    float t = maxDist * (fracStep * fracStep * 0.78f + fracStep * 0.22f);

                    float clipW = clipOrigin.w + clipDir.w * t;
                    float2 uv = (uvOrigin + uvDir * t) * rcp(max(abs(clipW), 1e-5f));
                    if (any(uv < 0.004f) || any(uv > 0.996f))
                        break;

                    float rawDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, uv, 0).r;
                    if (rawDepth == UNITY_RAW_FAR_CLIP_VALUE)
                    {
                        prevT = t;
                        continue;
                    }

                    float rayViewZ = max(viewZOrigin + viewZDir * t, 1e-4f);
                    float sceneViewZ = LinearEyeDepth(rawDepth, _ZBufferParams);
                    float depthDiff = rayViewZ - sceneViewZ;
                    float adaptiveThickness = thickness + t * 0.055f;

                    if (t > 0.25f && depthDiff > 0.0f && depthDiff < adaptiveThickness)
                    {
                        hitT = t;
                        hitUV = uv;
                        break;
                    }

                    prevT = t;
                }

                // Lanes may hit on different steps. Reconverge before the dependent
                // depth reads and refine the first crossing in 2 clip-space bisections.
                if (hitT == 0.0f)
                    return 0.0f.xxxx;

                float lo = prevT;
                float hi = hitT;
                [unroll]
                for (int r = 0; r < 2; r++)
                {
                    float mid = 0.5f * (lo + hi);
                    float midW = clipOrigin.w + clipDir.w * mid;
                    float2 midUV = (uvOrigin + uvDir * mid) * rcp(max(abs(midW), 1e-5f));
                    float midViewZ = max(viewZOrigin + viewZDir * mid, 1e-4f);
                    float midRaw = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, clamp(midUV, 0.002f.xx, 0.998f.xx), 0).r;
                    float midSceneZ = (midRaw != UNITY_RAW_FAR_CLIP_VALUE)
                        ? LinearEyeDepth(midRaw, _ZBufferParams)
                        : 1e5f;
                    if (midViewZ > midSceneZ)
                    {
                        hi = mid;
                        hitUV = midUV;
                    }
                    else
                    {
                        lo = mid;
                    }
                }

                float2 edgeDist = min(hitUV, 1.0f - hitUV);
                float edgeFade = smoothstep(0.006f, 0.14f, min(edgeDist.x, edgeDist.y));
                float nearFade = smoothstep(0.25f, 0.75f, hi);
                float distFade = saturate(1.0f - hi / maxDist);
                float confidence = edgeFade * nearFade * distFade * facingFade * baseWeight * _SSRStrength;

                float mip = clamp(perceptualRoughness * _OpaqueColorPyramidMaxMip * 0.7f, 0.0f, _OpaqueColorPyramidMaxMip * 0.7f);
                float3 reflColor = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, clamp(hitUV, 0.002f.xx, 0.998f.xx), mip).rgb;
                return float4(max(reflColor, 0.0f.xxx), confidence);
            }

            // World-space directional VSM shadow (adaptive 1->4-tap rotated Vogel-disk PCF directly at 3D water positionWS:
            // unmapped open-ocean tiles early-exit in 1 O(1) lookup, mid-far ocean >110m uses 1-tap, near coastal/vessel shadow zones use 4-tap)
            // + lightweight 2-tap FFT Cascade 0 giant-wave horizon self-shadowing.
            float EvaluateOceanWorldAndWaveShadow(
                float3 posWS,
                float3 undisplacedWS,
                float3 N,
                float3 L,
                float camDist,
                float currWaveH,
                float effectiveAmp,
                float2 screenUV,
                float shallowShadowFade,
                float ign,
                out float outVsmShadow,
                out float outWaveSelfShadow)
            {
                outVsmShadow = 1.0f;
                outWaveSelfShadow = 1.0f;

                // 1. World-space VSM shadow cast by vessels, cliffs, sea stacks, bridges & lighthouses onto open water
                [branch]
                if (_VSMWorldSampleEnabled != 0 && camDist < 360.0f)
                {
                    float filterRadius = clamp(0.14f + camDist * 0.0038f, 0.14f, 0.65f);
                    float baseAngle = ign * 6.2831853f;
                    float3 shadowN = float3(0.0f, 1.0f, 0.0f);

                    // Single-projection 4-tap Vogel-disk PCF with receiver-mask early-exit on sunlit cells:
                    // resolves clipmap hierarchy ONCE and reuses physical page + 8x8 mask across taps 1..3.
                    float avgVis = VividSampleDirectionalVSMWorldSpacePCF4(
                        posWS,
                        shadowN,
                        1.0f,
                        (1.0 / 65536.0),
                        filterRadius,
                        baseAngle,
                        camDist < 110.0f);
                    float vsmDistFade = 1.0f - smoothstep(260.0f, 360.0f, camDist);
                    outVsmShadow = lerp(1.0f, avgVis, vsmDistFade);
                }
                else
                {
                    float rawScreenShadow = saturate(_DirectionalShadowTexture.SampleLevel(sampler_LinearClamp, screenUV, 0).r);
                    outVsmShadow = lerp(1.0f, rawScreenShadow, shallowShadowFade);
                }

                // 2. Lightweight 2-tap FFT Cascade 0 horizon giant-wave self-shadowing (darkens troughs behind steep crests)
                #if defined(VIVID_OCEAN_FFT_CASCADES)
                [branch]
                if (L.y > 0.015f && L.y < 0.80f && camDist < 650.0f && effectiveAmp > 0.15f)
                {
                    float horizLen = length(L.xz);
                    if (horizLen > 1e-4f)
                    {
                        float2 sunDirXZ = L.xz * rcp(horizLen);
                        float tanElev = L.y * rcp(horizLen);
                        float invL0 = rcp(max(_VividOceanCascadePatchSizes.x, 1.0f));

                        // Sample mip 2 of Cascade 0 along solar ray (2 ultra-cheap L1-cached taps)
                        const float d1 = 7.5f;
                        const float d2 = 17.5f;
                        float h1 = _VividOceanDisplacementArray.SampleLevel(
                            sampler_VividOceanDisplacementArray,
                            float3((undisplacedWS.xz + sunDirXZ * d1) * invL0, 0.0f),
                            2.0f).y * effectiveAmp;
                        float h2 = _VividOceanDisplacementArray.SampleLevel(
                            sampler_VividOceanDisplacementArray,
                            float3((undisplacedWS.xz + sunDirXZ * d2) * invL0, 0.0f),
                            2.0f).y * effectiveAmp;

                        float rayH1 = currWaveH + tanElev * (d1 * 0.82f);
                        float rayH2 = currWaveH + tanElev * (d2 * 0.82f);
                        float occ1 = saturate((h1 - rayH1) / max(effectiveAmp * 0.90f, 0.40f));
                        float occ2 = saturate((h2 - rayH2) / max(effectiveAmp * 1.15f, 0.55f));
                        float backFaceOcc = smoothstep(0.16f, -0.32f, dot(N, L)) * saturate(effectiveAmp * 0.55f);

                        float selfDistFade = 1.0f - smoothstep(420.0f, 650.0f, camDist);
                        float occ = saturate(max(max(occ1, occ2) * 0.85f, backFaceOcc * 0.52f)) * selfDistFade;
                        outWaveSelfShadow = lerp(1.0f, 0.28f, occ);
                    }
                }
                #endif

                return outVsmShadow * outWaveSelfShadow;
            }

            void EvaluateOceanDirectLighting(
                float3 posWS,
                float3 undisplacedWS,
                float3 N,
                float3 T,
                float3 B,
                float3 V,
                float2 screenUV,
                uint2 pixelCoord,
                float ign,
                float linearViewZ,
                float camDist,
                float currWaveH,
                float effectiveAmp,
                float shadowFade,
                float2 alphaPrimaryXZ,
                float alphaGlitter,
                float glitterWeight,
                float ior,
                out float3 directSpec,
                out float3 mainLightDirWS,
                out float3 mainLightRadiance,
                out float mainShadow,
                out float cloudOcclusion,
                out float outVsmShadow,
                out float outWaveSelfShadow)
            {
                directSpec = 0.0f.xxx;
                mainLightDirWS = float3(0.35f, 0.65f, 0.67f);
                mainLightRadiance = float3(3.2f, 3.0f, 2.7f);
                mainShadow = 1.0f;
                cloudOcclusion = 0.0f;
                outVsmShadow = 1.0f;
                outWaveSelfShadow = 1.0f;

                // 1. Directional Lights + World-Space VSM Shadow + Giant-Wave Self-Shadow
                VividDirectionalLightRange dirLights = VividLight::Directionals();
                DirectionalLightData dl;
                uint di;
                bool capturedMain = false;
                [loop]
                while (dirLights.Next(dl, di))
                {
                    float3 L = SafeNormalize(dl.directionWS);
                    bool isMain = dirLights.IsMain(di);
                    float shadow = 1.0f;
                    if (isMain)
                    {
                        shadow = EvaluateOceanWorldAndWaveShadow(
                            posWS,
                            undisplacedWS,
                            N,
                            L,
                            camDist,
                            currWaveH,
                            effectiveAmp,
                            screenUV,
                            shadowFade,
                            ign,
                            outVsmShadow,
                            outWaveSelfShadow);
                        cloudOcclusion = OceanCloudOcclusion(posWS.xz);
                        shadow *= 1.0f - cloudOcclusion;
                        mainShadow = shadow;
                    }
                    float3 radiance = max(dl.color, 0.0f.xxx) * shadow;
                    directSpec += EvaluateOceanDualLobeSpecAniso(N, T, B, V, L, alphaPrimaryXZ, alphaGlitter, glitterWeight, ior) * radiance;

                    if (isMain || !capturedMain)
                    {
                        mainLightDirWS = L;
                        mainLightRadiance = max(dl.color, 0.0f.xxx);
                        capturedMain = true;
                    }
                }

                // 2. Clustered Punctual & Area Lights (skip cluster buffer lookup completely when no local lights exist)
                [branch]
                if (_PunctualLightCount > 0u || _AreaLightCount > 0u)
                {
                    VividLightCluster cluster = VividLight::Cluster(pixelCoord, linearViewZ);
                    [branch]
                    if (_PunctualLightCount > 0u)
                    {
                        VividLocalLightRange punctuals = cluster.Punctuals();
                        PunctualLightData pl;
                        [loop]
                        while (punctuals.NextPunctual(pl))
                        {
                            float3 L;
                            float4 distances;
                            GetVividPunctualLightVectors(posWS, pl, L, distances);
                            if (distances.y <= 1e-6f || dot(N, L) <= 0.0f)
                                continue;
                            float atten = VividPunctualLightAttenuationWithDistanceModification(pl, posWS - pl.positionWS, distances);
                            if (atten <= 0.0f)
                                continue;
                            directSpec += EvaluateOceanDualLobeSpecAniso(N, T, B, V, L, alphaPrimaryXZ, alphaGlitter, glitterWeight * 0.4f, ior)
                                        * (max(pl.color, 0.0f.xxx) * atten);
                        }
                    }

                    [branch]
                    if (_AreaLightCount > 0u)
                    {
                        VividLocalLightRange areas = cluster.Areas();
                        if (areas.HasAny())
                        {
                            AreaLightData al;
                            [loop]
                            while (areas.NextArea(al))
                            {
                                float3 toCenter = al.positionWS - posWS;
                                float centerDist = length(toCenter);
                                if (centerDist <= 1e-4f || centerDist > max(al.range, 1e-3f))
                                    continue;
                                float3 L = SafeNormalize(toCenter);
                                float distSq = max(centerDist * centerDist, 1e-4f);
                                float atten = rcp(distSq) * saturate(1.0f - pow(centerDist / max(al.range, 1e-3f), 4.0f));
                                float solidAngle = max(al.width * max(al.height, 0.05f), 0.01f);
                                float3 radiance = max(al.color, 0.0f.xxx) * (atten * min(solidAngle, 4.0f));
                                directSpec += EvaluateOceanDualLobeSpecAniso(N, T, B, V, L, max(alphaPrimaryXZ, 0.03f.xx), alphaGlitter, 0.0f, ior) * radiance;
                            }
                        }
                    }
                }
            }

            // =========================================================================
            // Assassin's Creed III Multi-Ramp Coastal Foam (4 cheap texture taps total)
            //   - _ShoreFoamMaskMap: R = sparse outer wisps, G = medium lacy web,
            //                        B = dense boiling froth, A = organic breakup/relief
            //   - _ShoreFoamRampMap: 1D LUT indexed by organic coastal foamAmount (U),
            //                        RGB = staggered activation ramps, A = subsurface veil
            //   - Driven by world-space 2D JFA shore field (shoreHorizDist, shoreNormalXZ)
            //     for 100% view-independent coastal surf with dual-phase flow advection.
            //   - Coverage is produced by threshold EROSION of the ramp-weighted pattern: strands thin
            //     and break apart toward open water instead of dimming into grey scribbles.
            // =========================================================================

            // Average RGB of the default generated mask (OceanShoreFoamTextureGenerator); used as the
            // histogram pivot for the contrast-preserving dual-phase flow blend.
            static const float3 kShoreFoamMaskMean = float3(0.076f, 0.203f, 0.641f);

            // Single source of truth for the shore-surf evaluation radius (caller gate + apron clamp)
            float OceanShoreFoamMaxZone()
            {
                return max(_ShoreSurfDepth * 8.5f, 8.8f);
            }

                // Unified 1024x1024 BC7 OceanWhitecapMask_1024 coastal/reef sampling (R=filigree, G=micro-pores, B=flecks, A=breakup)
            float4 OceanReefWhitecapSample(float2 p, float2 dx, float2 dy, bool useCustomMask)
            {
                const float2x2 kRotBub = float2x2(0.6018f, -0.7986f, 0.7986f, 0.6018f); // -53 deg
                float scaleNorm = clamp(_ShoreFoamTileScale * (1.0f / 0.27f), 0.45f, 2.2f);
                float invLace = scaleNorm * (1.0f / 4.8f);
                float invBub  = scaleNorm * (1.0f / 2.9f);
                // Smooth low-strain curl perturbation breaks periodic repeat across straight shorelines.
                float3 warpN = VividOceanGradNoise2D(p * 0.17f + float2(4.71f, 9.13f));
                float2 warp = float2(warpN.z, -warpN.y) * 1.35f;
                float4 sLace = OceanSampleWhitecapMaskGradCached((p + warp) * invLace, dx * invLace, dy * invLace, useCustomMask);
                float4 sBub  = OceanSampleWhitecapMaskGradCached(mul(kRotBub, p - warp * 0.60f) * invBub + float2(0.37f, 0.21f),
                    mul(kRotBub, dx) * invBub, mul(kRotBub, dy) * invBub, useCustomMask);
                return float4(sLace.r, sBub.g, sBub.b, saturate(sLace.a * 0.68f + warpN.x * 0.32f));
            }

            // The history already sloshes with the orbital velocity. Shift the sub-texel
            // lace by the same excursion so it rides each wave, and move it with the drift
            // over two staggered short traces to bound stretching.
            // Path A (CryENGINE + Crest restraint): tight reef reach, 60%+ high-contrast
            // pocket breathing space, OceanWhitecapMask_1024 additive erosion & micro-bubble pores.
            void OceanRenderReefFoam(inout VividOceanShoreSurfSample surf, float2 xz, float2 dx, float2 dy,
                float dist, float2 normal, float2 wind, float windSpeed, float depth, float3 paths,
                float tracking, float camDist, bool useCustomMask)
            {
                float4 grid = _VividOceanShoreFoamGrid;
                float2 uv = (xz - grid.xy) * grid.z;
                float2 edge = min(uv, 1.0f - uv);
                float weight = tracking * smoothstep(0.0f, 0.035f, min(edge.x, edge.y));
                if (weight < 0.001f)
                    return;

                float distEnvelope = 1.0f - smoothstep(1.35f, 3.60f, dist);
                if (distEnvelope <= 1e-3f || camDist >= 170.0f)
                    return;

                float2 mass = _VividOceanShoreFoamHistory.SampleLevel(sampler_LinearClamp, uv, 0.0f).ga;
                if (mass.x < 0.004f)
                    return;

                float time = OceanShoreTime();
                float spent = smoothstep(0.85f, 3.40f, mass.y / mass.x);
                float shelter = smoothstep(0.02f, 0.26f, paths.z);
                float visibility = mass.x * distEnvelope * (1.0f + spent * (0.18f + 0.26f * shelter));
                float density = saturate(pow(max(saturate(visibility), 1e-5f), max(_ReefFoamDensityGamma, 0.1f)) * 1.26f);

                // Single coherent CryENGINE/Crest breathing-space breakup: leaves ~55-65% of rock perimeter
                // clean pure water meeting dark wet stone, while active 35-45% impact pockets stay crisp & lively!
                float2 macroUV = (xz - wind * (time * 0.05f)) * (1.0f / 7.8f);
                float macroA = OceanSampleWhitecapMaskGradCached(macroUV, dx * (1.0f / 7.8f), dy * (1.0f / 7.8f), useCustomMask).a;
                float closeContactLift = (1.0f - smoothstep(0.18f, 0.85f, dist)) * 0.14f;
                float pocketGate = smoothstep(0.32f, 0.72f, macroA + density * 0.24f + closeContactLift - spent * 0.14f);
                float effDensity = saturate(density * lerp(0.06f, 1.12f, pocketGate));
                if (effDensity <= 0.02f)
                    return;

                OceanReefFoamFlow flow = OceanEvaluateReefFoamFlow(xz, wind, windSpeed, normal, dist, depth, paths, time);
                float2 laceXZ = xz - flow.orbitalOffset;
                const float traceRate = 0.72f;
                float clock = time * traceRate;
                float2 phase = frac(clock + float2(0.0f, 0.5f));
                float2 trace = (phase - 0.5f) / traceRate;
                float2 seedA = VividWaterHash22(float2(floor(clock), 4.01f));
                float2 seedB = VividWaterHash22(float2(floor(clock + 0.5f), 12.35f));
                float blend = smoothstep(0.16f, 0.84f, abs(phase.x * 2.0f - 1.0f));
                float4 sA = 0.0f.xxxx;
                float4 sB = 0.0f.xxxx;
                if (blend < 1.0f)
                    sA = OceanReefWhitecapSample(laceXZ - flow.drift * trace.x + seedA * 5.0f, dx, dy, useCustomMask);
                if (blend > 0.0f)
                    sB = OceanReefWhitecapSample(laceXZ - flow.drift * trace.y + seedB * 5.0f, dx, dy, useCustomMask);
                float4 sMix = lerp(sA, sB, blend);
                float varBoost = rsqrt(max(1.0f - 2.0f * blend * (1.0f - blend), 0.5f));
                float filigreeR = saturate(0.586f + (sMix.r - 0.586f) * varBoost);
                float macroPocket = saturate(0.479f + (sMix.a - 0.479f) * varBoost);
                float fleckB = saturate(0.462f + (sMix.b - 0.462f) * varBoost);

                // WaveWorks-style additive threshold erosion + jagged pocket carving + 3-scale micro-pores
                float highErode = max(0.0f, filigreeR - 1.0f + effDensity * 1.14f);
                float lowPocket = (macroPocket - 0.56f) + effDensity * 0.58f - spent * 0.12f;
                float impactFlecks = fleckB * pow(effDensity, 1.35f) * (1.0f - spent * 0.65f) * 0.78f;
                float rawSurface = saturate(highErode * 1.56f + lowPocket * 0.64f + impactFlecks);
                float trimmed = rawSurface * smoothstep(0.04f, 0.18f, rawSurface);
                float shaped = pow(max(trimmed, 0.0f), 0.72f);
                float bubbleCut = saturate(4.5f * (sMix.g - 0.76f));
                float flakes = saturate(shaped * lerp(bubbleCut, 1.0f, saturate(impactFlecks * 1.15f) * 0.55f));

                float foam = flakes * smoothstep(0.025f, 0.14f, visibility)
                    * lerp(saturate(_ReefFoamTroughMinOpacity) * 0.78f, 0.98f, smoothstep(0.10f, 0.75f, effDensity));
                foam *= weight * (1.0f - 0.36f * spent) * (1.0f - smoothstep(80.0f, 170.0f, camDist));
                surf.surfaceFoam = max(surf.surfaceFoam, foam);
                // Crisp luminous white on active rock-contact impact cores, thin water-tinted translucent Crest lace on drifting tips
                surf.foamThickness = max(surf.foamThickness, foam * (0.22f + 0.68f * effDensity * (1.0f - 0.54f * spent)));
                surf.foamRelief = max(surf.foamRelief, foam * saturate(filigreeR * 0.62f + fleckB * 0.38f) * 0.68f);
                surf.subsurfaceVeil = max(surf.subsurfaceVeil, foam * effDensity * 0.24f);
            }

            VividOceanShoreSurfSample EvaluateOceanShoreSurfMultiRamp(
                float2 worldXZ,
                float2 dWorldXZ_dx,
                float2 dWorldXZ_dy,
                float verticalDepth,
                float shoreHorizDist,
                float2 shoreNormalXZ,
                float3 swell,
                VividCoastalShoalingSample roller,
                float lifecycle,
                float liveHeight,
                float trueDepth,
                float2 windDir,
                float time,
                float camDist,
                bool useCustomMask)
            {
                VividOceanShoreSurfSample result;
                result.surfaceFoam = 0.0f;
                result.foamThickness = 0.0f;
                result.foamRelief = 0.0f;
                result.subsurfaceVeil = 0.0f;
                result.contactAlpha = 1.0f;

                float distFade = 1.0f - smoothstep(140.0f, 520.0f, camDist);
                if (distFade <= 1e-3f)
                    return result;

                // At full tracking the breaker ends at 4.5 m and the return trail
                // ends by 1.9 + 1.5 * 1.15 + 0.25 m, including its patch offset.
                // The shallow lip still needs its sampled contact alpha for other foam sources.
                float activeBand = VividOceanShoreBreakerWeight(shoreHorizDist);
                [branch]
                if (lifecycle == 1.0f && activeBand == 0.0f && verticalDepth >= 0.095f)
                    return result;

                float2 nShore = (dot(shoreNormalXZ, shoreNormalXZ) > 1e-4f) ? normalize(shoreNormalXZ) : float2(0.0f, 1.0f);
                float2 tShore = float2(-nShore.y, nShore.x);
                float tileScale = max(_ShoreFoamTileScale, 0.015f);
                float flowSpeed = max(_ShoreFoamFlowSpeed, 0.0f);

                // 1. Two-scale organic coastal breakup (coarse bays ~20 m + rotated meso lobes ~6 m)
                //    coupled with non-periodic multi-octave curl warp so long straight shorelines never tile.
                float surfMacro;
                float2 surfWarp = OceanFoamOrganicWarp(worldXZ - windDir * (time * flowSpeed * 0.08f),
                    float2(0.19f, 0.61f), 1.0f, surfMacro);
                float macroScale = tileScale * 0.34f;
                float2 macroUV = (worldXZ + surfWarp) * macroScale - windDir * (time * flowSpeed * 0.10f);
                float4 macroSample = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, macroUV, dWorldXZ_dx * macroScale, dWorldXZ_dy * macroScale);
                const float2x2 kMesoRot = float2x2(0.80f, -0.60f, 0.60f, 0.80f);
                float mesoScale = tileScale * 0.92f;
                float2 mesoUV = mul(kMesoRot, worldXZ - surfWarp * 0.65f) * mesoScale + float2(0.29f, 0.71f) + windDir * (time * flowSpeed * 0.06f);
                float mesoA = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, mesoUV,
                    mul(kMesoRot, dWorldXZ_dx) * mesoScale, mul(kMesoRot, dWorldXZ_dy) * mesoScale).a;
                float texBreakup = saturate((macroSample.a * 0.62f + mesoA * 0.38f - 0.487f) * 1.3f + 0.5f);
                float organicBreakup = saturate(lerp(texBreakup, surfMacro, 0.42f));

                // Directional windward exposure: wave-facing cliff walls build a wider foam apron;
                // sheltered leeward flanks recede into sparse R/G drifting lace with no solid white pancake.
                float windAlign = dot(-nShore, windDir);
                float windward01 = saturate(windAlign * 0.5f + 0.5f);
                float windwardFactor = lerp(0.45f, 1.32f, windward01);
                float maxReach = max(_ShoreSurfDepth * 5.6f, 5.4f) * windwardFactor * lerp(0.42f, 1.48f, organicBreakup);
                // Keep the whole apron (incl. warp) inside the caller's shore zone so it never hard-clips into a circle
                maxReach = min(maxReach, OceanShoreFoamMaxZone() * 0.84f);

                if (shoreHorizDist > maxReach * 1.18f && verticalDepth > _ShoreSurfDepth * 1.45f)
                    return result;

                float contactAlpha = smoothstep(0.012f, 0.14f, max(shoreHorizDist, verticalDepth));
                // Soften the leading lip over the moving intersection, including run-up
                // over pixels classified as dry at mean sea level.
                float lipDepth = lerp(0.045f, 0.095f, organicBreakup);
                contactAlpha = lerp(contactAlpha, smoothstep(0.0f, lipDepth, verticalDepth), lifecycle);
                result.contactAlpha = contactAlpha;

                // 2. Compute concave, organic, swash-modulated foamAmount in [0, 1] (1 = rock impact, 0 = open water)
                //    Concave pow(..., 1.55) keeps 75%+ of the apron in the crisp lacy G/R zone while reserving
                //    dense B froth strictly for narrow irregular impact pockets right against the rock!
                float linearDistGrad = saturate(1.0f - shoreHorizDist / max(maxReach, 0.5f));
                float baseDistGrad = pow(linearDistGrad, 1.40f);
                float shallowDepthGrad = smoothstep(max(_ShoreSurfDepth * 1.15f, 0.30f), 0.0f, verticalDepth) * 0.28f;
                float baseMask = max(baseDistGrad, shallowDepthGrad);

                // Wave-driven shore swash pulse & outgoing crest surge
                float swashWave = sin(time * _ShoreSurfSpeed - shoreHorizDist * 0.52f + organicBreakup * 4.6f);
                float swashSurge = (swashWave * 0.09f + saturate(swell.y * 0.32f) * 0.09f) * smoothstep(0.03f, 0.48f, baseMask);
                float organicWarp = (organicBreakup - 0.50f) * _ShoreFoamDistortion * 1.15f * smoothstep(0.02f, 0.32f, linearDistGrad);

                // Subtle secondary receding surf line ripple in the mid-zone (authentic AC3 wave edge)
                float surfLine = exp(-pow((linearDistGrad - (0.58f + swashWave * 0.08f)) / 0.10f, 2.0f)) * 0.14f * smoothstep(0.20f, 0.85f, windward01);

                // Narrow irregular impact froth collar strictly on windward cliff faces (broken by organicBreakup)
                float impactCollar = smoothstep(1.10f, 0.05f, shoreHorizDist)
                    * lerp(0.35f, 1.0f, smoothstep(0.25f, 0.85f, windward01))
                    * lerp(0.16f, 0.38f, organicBreakup);

                float rawAmount = saturate(baseMask + organicWarp + swashSurge + surfLine + impactCollar);

                // In tracked mode distance shapes the footprint without sustaining foam.
                // The incoming front wraps through age zero into one decaying wash.
                float age = roller.breakerAge;
                float incoming = smoothstep(0.90f, 1.0f, age);
                float drain = (1.0f - smoothstep(0.0f, 0.40f, age)) * exp2(-2.35f * age);
                float front = incoming + drain;
                float runup = smoothstep(-0.19f, 0.19f, liveHeight);
                // Reserve the beach phase for sand. A rock only breaks the
                // incoming wave at contact, even at the edge of the history.
                float wall = max(roller.reefContact.x, OceanReefFoamWeight(trueDepth, shoreHorizDist));
                float beachPulse = front * lerp(0.24f, 1.0f, runup);
                // On sandy beaches, build froth across the approaching shoaling bore rather than
                // adding the cliff-only impactCollar right at shoreHorizDist = 0, so white foam
                // rolls in from the water surface and washes smoothly up onto the sand.
                float beachSurfBand = smoothstep(0.0f, 0.65f, shoreHorizDist) * (1.0f - smoothstep(1.35f, 4.0f, shoreHorizDist));
                float froth = 0.36f * baseMask + 0.22f * beachSurfBand * lerp(0.35f, 1.0f, windward01)
                    + 0.26f * roller.swashRunup + 0.46f * roller.breakingEnergy * _ShoalingSurfBoost + organicWarp * 0.4f;

                // The breaker reaches offshore pixels first. Estimate its age at the
                // beach using the shallow-water wavelength compression (about 1.5x).
                float crestLead = min(shoreHorizDist * 1.5f / max(_CoastalBreakerWavelength, 4.0f), 0.30f);
                float ebbAge = age - crestLead;
                // Start near the beach turn (0.15-0.21 cycles) and let the
                // offshore band trail the sheet as it drains.
                float ebb = smoothstep(0.15f, 0.69f, ebbAge);

                // Broad patches drain at different rates. This curve preserves both
                // endpoints and stays monotonic for any fixed pace in [-1, 1].
                float pace = 2.0f * smoothstep(0.10f, 0.90f, macroSample.a) - 1.0f;
                float localEbb = ebb + (0.95f * pace) * ebb * (1.0f - ebb);

                // Smaller patches break up on their own schedule. Ease the offset
                // back to zero so even the slowest patches clear before the next wave.
                float decayBias = (mesoA - 0.5f) * 0.32f + 0.04f * pace;
                float decayAge = ebbAge + decayBias * (1.0f - smoothstep(0.27f, 0.67f, ebbAge));
                float returning = smoothstep(0.12f, 0.30f, age) * (1.0f - smoothstep(0.72f, 0.86f, age)) * (1.0f - wall);

                // Seed from the local crest. The index changes while returning is zero,
                // keeping the same pattern throughout each wash even on a curved shore.
                float2 waveSeed = 0.0f;
                float returnPatch = organicBreakup;
                if (returning * lifecycle > 0.0f)
                {
                    waveSeed = OceanWashSeed(roller.breakerIndex);
                    returnPatch = lerp(organicBreakup, OceanDrainage(worldXZ, waveSeed), 0.80f);
                }

                // Trace the draining band back to its source on the beach. Its inner
                // edge clears first, and the tail expires before the next crest.
                float reach = min(flowSpeed * 3.35f, 1.50f) * (1.0f + 0.15f * pace);
                float offshore = reach * localEbb;
                float sourceDist = shoreHorizDist - offshore + (returnPatch - 0.5f) * 0.50f;
                float trail = smoothstep(-0.8f, -0.12f, sourceDist) * (1.0f - smoothstep(0.32f, 1.9f, sourceDist));

                float laggedHeight = OceanWashHeight(swell.y, dot(swell.xz, windDir), age);
                float supply = lerp(0.45f, 1.0f, smoothstep(-0.19f, 0.05f, laggedHeight));
                // Patches that drain slowly strand a larger share of foam on the bed.
                float retained = 0.0f;
                #if defined(VIVID_OCEAN_SHORE_FIELD)
                    if (OceanShoreWetnessEnabled())
                        retained = 0.11f * (1.0f - returnPatch);
                #endif
                float remnant = trail * (0.38f + 0.34f * returnPatch - retained)
                    * supply * (1.0f - smoothstep(0.18f, 0.70f, decayAge));
                // A submerged shelf leaves less room for white water than a
                // steep drop. Let the rock wash take over at the flooded edge.
                // Path A CryENGINE restraint on steep coastal rock walls: tighten horizontal reach
                // (< 1.55m) and carve ~60%+ high-contrast open-water pockets so cliffs & headlands
                // show dark wet stone meeting clear refractive water instead of a continuous white ribbon!
                float rockWallReach = 1.0f - smoothstep(0.45f, 1.45f, shoreHorizDist);
                float rockCrevicePocket = 0.0f;
                [branch]
                if (wall > 0.0f && rockWallReach > 0.0f)
                {
                    float rockMacroA = OceanSampleWhitecapMaskGradCached(worldXZ * (1.0f / 8.5f) - windDir * (time * 0.04f),
                        dWorldXZ_dx * (1.0f / 8.5f), dWorldXZ_dy * (1.0f / 8.5f), useCustomMask).a;
                    rockCrevicePocket = smoothstep(0.36f, 0.74f, organicBreakup * 0.52f + rockMacroA * 0.48f);
                }
                float impactFroth = roller.reefContact.y * rockWallReach * rockCrevicePocket
                    * (0.86f + 0.36f * organicWarp)
                    * lerp(0.30f, 1.0f, smoothstep(0.03f, 0.55f, trueDepth));
                float breaking = activeBand * lerp(froth * beachPulse, impactFroth, wall);
                float tracked = lerp(breaking, remnant, returning);
                rawAmount = lerp(rawAmount, saturate(tracked), lifecycle);

                // Even in non-tracked/beach zones, keep rocky cliff perimeters restrained & pocketed
                float wallNonTrackedTrim = lerp(1.0f, rockWallReach * lerp(0.08f, 1.0f, rockCrevicePocket), wall * (1.0f - lifecycle));
                // Scale before the Multi-Ramp lookup so intensity recedes naturally: Dense(B) -> Lace(G) -> Wisps(R)!
                float foamAmount = saturate(rawAmount * wallNonTrackedTrim * _ShoreSurfIntensity * 1.05f);
                if (foamAmount <= 0.02f)
                    return result;

                // 3. AC3 Multi-Ramp 1D LUT lookup: RGB = staggered density weights, A = subsurface aerated veil
                float4 ramp = SAMPLE_TEXTURE2D_LOD(_ShoreFoamRampMap, sampler_ShoreFoamRampMap, float2(foamAmount, 0.5f), 0.0f);

                // 4. Dual-phase flow advection along shore normal + tangential flank shear + wind drift (2 taps total)
                //    Zero static sliding, continuous outward expansion & shearing around sea stacks!
                // Smooth signed flank shear (a hard sign() flip leaves a straight UV seam through the apron)
                float flankSign = clamp(dot(tShore, windDir) * 4.0f, -1.0f, 1.0f);
                float nearRock = smoothstep(0.35f, 0.92f, baseDistGrad);
                float2 rawFlow = nShore * lerp(0.35f, 0.78f, nearRock)
                               + tShore * (flankSign * lerp(0.55f, 0.32f, nearRock))
                               + windDir * lerp(0.45f, 0.15f, nearRock);
                float2 flowDir = rawFlow * rsqrt(max(dot(rawFlow, rawFlow), 1e-6f));

                // Multi-scale organic UV domain distortion breaks tiling across long cliff/beach lines
                // even when material _ShoreFoamDistortion is set low.
                float2 uvWarp = (macroSample.rg - 0.5f) * (0.14f * _ShoreFoamDistortion)
                    + surfWarp * (tileScale * lerp(0.68f, 1.20f, saturate(_ShoreFoamDistortion * 2.0f)));
                // Move the lace in with the crest and ease it back offshore as it drains.
                // The crest weight is continuous across the phase wrap. Near dry sand
                // the distance field has no reliable normal, so use the wind axis.
                float2 washAxis = lerp(-windDir, nShore, smoothstep(0.0f, 0.90f, shoreHorizDist));
                // The fading crest already pulls the foam seaward. Let the fragments
                // lag the draining band and soften local speed changes to limit shear.
                float retreat = 0.68f * lerp(reach * ebb, offshore, 0.55f)
                    * (1.0f - wall) * (1.0f - smoothstep(0.81f, 0.86f, age));
                float2 outflow = lerp(nShore, -windDir, 0.55f * saturate(windAlign * 2.0f));
                // Retain the crest's UV offset until the sheet turns. Its foam
                // density can decay earlier, especially on steep rock faces.
                float carried = incoming + (1.0f - smoothstep(0.15f, 0.55f, age));
                float2 backwash = (washAxis * (lerp(carried, roller.reefContact.y, wall) * min(flowSpeed, 0.60f)) - outflow * retreat) * lifecycle;

                float eddyTravel = lifecycle * returning * reach;
                float2 eddyOffset = 0.0f;
                float erosion = 0.0f;
                if (eddyTravel > 0.0f)
                {
                    // Blend two fixed scales so varying the eddy size cannot shift the field
                    // with distance from the world origin. Small eddies follow the wash more closely.
                    float2 eddyXZ = worldXZ + 8.0f * waveSeed + 0.45f * backwash - windDir * (time * flowSpeed * 0.14f);
                    float3 broad = VividWaterValueNoiseGrad(mul(kMesoRot, eddyXZ) * 0.70f);
                    float3 fine = VividOceanGradNoise2D((eddyXZ + 0.18f * backwash) * 1.55f);
                    float fineWeight = smoothstep(0.22f, 0.78f, lerp(mesoA, broad.x, 0.32f));
                    // Thin and split the strands with the same moving fields that turn them.
                    erosion = returning * (broad.x + fine.x - 1.0f);
                    // Rotate the broad gradient back to world XZ before taking the curl.
                    float2 gradient = lerp(0.13f * mul(broad.yz, kMesoRot), 0.08f * fine.yz, fineWeight);
                    float2 curl = float2(gradient.y, -gradient.x);

                    // Slower patches turn more strongly. Let the broad field set a separate
                    // fade time in wave cycles, independent of the foam's own decay.
                    float strength = 1.0f - 0.25f * pace;
                    float lifetime = lerp(0.40f, 0.74f, smoothstep(0.15f, 0.85f, broad.x));
                    float progress = saturate(ebbAge / lifetime);
                    float activity = smoothstep(0.0f, 0.50f, progress) * (1.0f - smoothstep(0.56f, 1.0f, progress));

                    float turnRate = lerp(9.0f, 15.0f, fineWeight);
                    float turn = sin(turnRate * ebbAge + 2.5f * mesoA + 2.0f * pace + TWO_PI * waveSeed.y);
                    float lateral = 0.15f * (fine.x - 0.5f) + 0.10f * turn;
                    float2 across = float2(-outflow.y, outflow.x);
                    eddyOffset = (curl + across * lateral) * (eddyTravel * strength * activity);
                }

                // The foam sheet turns less than the thin strands and detached bubbles.
                float2 baseUV = (worldXZ + backwash - 0.75f * eddyOffset) * tileScale + uvWarp;

                float flowCycle = time * flowSpeed * 0.24f;
                float phase0 = frac(flowCycle);
                float phase1 = frac(flowCycle + 0.5f);
                float phaseBlend = abs(2.0f * phase0 - 1.0f);
                // Limit shear where adjacent shore normals diverge around rocks.
                float advectAmp = lerp(0.52f, 0.095f, lifecycle);

                float2 uv0 = baseUV - flowDir * (phase0 * advectAmp);
                float2 uv1 = mul(kMesoRot, baseUV) - mul(kMesoRot, flowDir) * (phase1 * advectAmp) + float2(0.37f, 0.61f);
                float2 uvDx = dWorldXZ_dx * tileScale;
                float2 uvDy = dWorldXZ_dy * tileScale;
                float2 uv1Dx = mul(kMesoRot, uvDx);
                float2 uv1Dy = mul(kMesoRot, uvDy);

                // Contrast-preserving dual-phase blend: a sharpened cross-fade window (40% of the cycle) plus
                // variance re-normalization around the layer mean, so two uncorrelated lace webs never average
                // into a doubled, low-contrast scribble while both phases are visible.
                float w1 = smoothstep(0.30f, 0.70f, phaseBlend);
                float w0 = 1.0f - w1;

                // The two phases have flat plateaus. Skip the absent phase, including its veil.
                float4 mask0 = 0.0f.xxxx;
                float4 mask1 = 0.0f.xxxx;
                [branch] if (w0 > 0.0f)
                    mask0 = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, uv0, uvDx, uvDy);
                [branch] if (w1 > 0.0f)
                    mask1 = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, uv1, uv1Dx, uv1Dy);

                // 5. Normalized AC3 Multi-Ramp pattern: ramp RGB acts as per-layer weights, so the pattern stays in
                //    [0, 1] in every zone (R wisps outside -> G lace mid-apron -> B froth at impact).
                float3 layerW = ramp.rgb / max(ramp.r + ramp.g + ramp.b, 1e-3f);
                float p0 = dot(layerW, mask0.rgb);
                float p1 = dot(layerW, mask1.rgb);

                float patternMean = dot(layerW, kShoreFoamMaskMean);
                float pattern = patternMean + (p0 * w0 + p1 * w1 - patternMean) * rsqrt(max(w0 * w0 + w1 * w1, 0.5f));
                float relief01 = mask0.a * w0 + mask1.a * w1;

                // 6. Threshold erosion: dense near the rock (only pores stay open), progressively thinner
                //    strands toward open water that break into isolated wisps instead of fading to grey.
                float contrast = max(_ShoreFoamContrast, 0.35f);
                // Small floor keeps a few dark bubble pores open even in the densest impact froth.
                float erodeThreshold = saturate(0.70f * pow(1.0f - foamAmount, 1.6f) + 0.06f + (0.50f - surfMacro) * 0.14f);
                float softness = (0.22f / contrast) * lerp(1.0f, 2.2f, saturate(camDist / 90.0f));
                float edge = saturate((pattern - erodeThreshold) / softness);
                // Outer wisps are thin, wet and partly translucent; only the inner apron reaches full opacity.
                float outerOpacity = lerp(0.55f, 1.0f, smoothstep(0.10f, 0.55f, foamAmount));
                float surfaceFoam = edge * edge * (3.0f - 2.0f * edge) * smoothstep(0.02f, 0.12f, foamAmount) * outerOpacity;
                if (lifecycle > 0.0f)
                {
                    // Stretch the pores along the outflow about the moving wash centre.
                    // Bound the displacement at both edges of the draining band.
                    float washAge = ebbAge + 0.5f * decayBias + 0.12f * erosion;
                    float stretch = returning * smoothstep(-0.015f, 0.19f, washAge);
                    float alongFlow = clamp(shoreHorizDist - retreat - 0.24f, -0.55f, 0.85f);
                    float pull = alongFlow * stretch * lerp(0.30f, 0.64f, organicBreakup);
                    float2 pulledUV = baseUV - (outflow * pull + 0.25f * eddyOffset + surfWarp * 0.55f) * tileScale;
                    float2 poreUV = mul(kMesoRot, pulledUV) * 3.65f - windDir * (time * flowSpeed * 0.17f);
                    poreUV += returning * (float2(macroSample.a, mesoA) - 0.5f) * 0.24f;
                    poreUV += 0.15f * returning * (waveSeed - 0.5f);
                    float4 pores = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, poreUV,
                        mul(kMesoRot, uvDx) * 3.65f, mul(kMesoRot, uvDy) * 3.65f);
                    float density = saturate(pores.a * 0.46f + pores.b * 0.30f + relief01 * 0.34f);
                    // Erode the sheet into strands and small bright bubbles as it drains.
                    float breakup = returning * smoothstep(0.02f, 0.38f, ebbAge + 0.75f * decayBias);
                    float strands = lerp(mask0.g, mask1.g, w1);
                    float fragments = 0.56f * density + 0.24f * pores.g + 0.15f * pores.r + 0.24f * strands;
                    density = lerp(density, saturate(fragments), breakup);
                    float cutoff = 0.53f - 0.26f * foamAmount + 0.06f * breakup + 0.10f * erosion;
                    float flecks = smoothstep(cutoff, cutoff + 0.20f - 0.12f * breakup, density);
                    float wash = smoothstep(0.08f, 0.62f - 0.27f * breakup, foamAmount) * flecks;
                    float lace = surfaceFoam * saturate(0.16f + flecks * 0.72f + front * activeBand * 0.3f);
                    float lip = 1.0f - smoothstep(0.0f, 0.19f, verticalDepth);
                    float rimCoverage = lerp(1.0f, smoothstep(0.32f, 0.61f, density), lip);

                    float cover = max(lace, wash);
                    if (stretch > 0.0f)
                    {
                        // Small bubbles lag the stretched strands and break their thin
                        // connections. Keep both stages inside the same draining patch.
                        const float kBubbleScale = 9.0f;
                        float2 bubbleUV = (baseUV - (backwash * 0.25f + 0.40f * eddyOffset) * tileScale) * kBubbleScale;
                        bubbleUV += waveSeed.yx + 0.12f * (float2(pores.a, relief01) - 0.5f);
                        float4 bubbles = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, bubbleUV,
                            uvDx * kBubbleScale, uvDy * kBubbleScale);

                        float split = smoothstep(0.12f, 0.33f, washAge);
                        float threadField = 0.50f * pores.g + 0.30f * pores.b + 0.08f * relief01
                            + 0.24f * bubbles.a + 0.12f * bubbles.g;
                        float bubbleField = 0.42f * bubbles.a + 0.38f * bubbles.b + 0.36f * bubbles.g;
                        float threshold = 0.36f + 0.14f * split;
                        float fineMask = smoothstep(threshold, threshold + 0.14f, lerp(threadField, bubbleField, split));
                        float envelope = smoothstep(0.02f, 0.52f - 0.14f * split, cover);
                        cover = lerp(cover, envelope * fineMask, stretch);
                    }
                    surfaceFoam = lerp(surfaceFoam, cover * rimCoverage, lifecycle);
                }

                // Unify coastal shore & rock contact surf with OceanWhitecapMask_1024 additive filigree erosion
                // and 3-scale micro-bubble perforation (skip both BC7 SampleGrad taps when surfaceFoam is already 0).
                float foamThickness = 0.0f;
                float foamRelief = 0.0f;
                if (surfaceFoam > 1e-4f)
                {
                    float4 shoreWc = OceanReefWhitecapSample(worldXZ + backwash - 0.55f * eddyOffset - windDir * (time * 0.08f),
                        dWorldXZ_dx, dWorldXZ_dy, useCustomMask);
                    float shoreBubCut = saturate(4.5f * (shoreWc.g - 0.76f));
                    float shoreFiligreeErode = saturate(shoreWc.r - 1.0f + surfaceFoam * 1.24f + 0.24f);
                    float shoreBreakup = lerp(0.66f, 1.08f, smoothstep(0.18f, 0.78f, organicBreakup * 0.62f + shoreWc.a * 0.38f));
                    float refinedShore = saturate(lerp(surfaceFoam, surfaceFoam * (0.34f + 0.96f * shoreFiligreeErode), 0.76f) * shoreBreakup);
                    surfaceFoam = saturate(refinedShore * lerp(shoreBubCut, 1.0f, saturate(surfaceFoam * foamAmount) * 0.48f));
                    surfaceFoam *= smoothstep(0.04f, 0.16f, surfaceFoam);

                    // Thickness/relief grow with depth inside a strand (soft core) rather than with its hard edge,
                    // so the foam normal sees rounded piles instead of 1-pixel crinkle rims.
                    float coreDensity = saturate((pattern - erodeThreshold) / max(softness * 3.0f, 1e-3f));
                    float impactDense = smoothstep(0.48f, 0.96f, foamAmount);
                    foamThickness = saturate(0.16f + coreDensity * 0.46f + impactDense * 0.42f) * surfaceFoam;
                    foamRelief = saturate(coreDensity * (0.48f + 0.52f * saturate(relief01 * 0.5f + shoreWc.r * 0.5f))) * surfaceFoam;
                }

                // 7. Blurred foam density (coarse-mip taps) drives the aerated bubble cloud, so the turquoise veil
                //    hugs the dense foam body instead of glowing as a uniform disc under the whole apron.
                float veilDensity = 0.0f;
                [branch]
                if (foamAmount > 0.12f && ramp.a > 0.0f)
                {
                    float2 blurDx = float2(max(length(uvDx) * 10.0f, 0.035f), 0.0f);
                    float2 blurDy = float2(0.0f, max(length(uvDy) * 10.0f, 0.035f));
                    float3 blur0 = 0.0f.xxx;
                    float3 blur1 = 0.0f.xxx;
                    [branch] if (w0 > 0.0f)
                        blur0 = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, uv0, blurDx, blurDy).rgb;
                    [branch] if (w1 > 0.0f)
                        blur1 = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, uv1, blurDx, blurDy).rgb;
                    float blurPattern = dot(layerW, blur0 * w0 + blur1 * w1);
                    veilDensity = saturate((blurPattern - erodeThreshold * 0.55f) / 0.30f);
                }

                float fade = contactAlpha * distFade;
                result.surfaceFoam = saturate(surfaceFoam * fade);
                result.foamThickness = saturate(foamThickness * fade);
                result.foamRelief = saturate(foamRelief * fade);
                result.subsurfaceVeil = saturate(ramp.a * lerp(0.20f, 1.0f, veilDensity) * smoothstep(0.12f, 0.70f, foamAmount) * fade);
                return result;
            }

            Varyings VertOcean(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);

                float3 basePosWS = TransformObjectToWorld(input.positionOS);
                float camDist = length(basePosWS - _WorldSpaceCameraPos);

                float windSpeed;
                float2 windDir = ResolveOceanWindDirection(basePosWS, windSpeed);
                float windAmpBoost = 1.0f + saturate((windSpeed - 2.0f) * 0.06f) * _WindCoupling;

                // Multi-band 3D Choppy ocean wave displacement (automatically switches to FFT when enabled)
                VividOceanWaveSample wave = VividSampleOceanWaves(
                    basePosWS,
                    _Time.y,
                    camDist,
                    windDir,
                    _WaveHeightScale * windAmpBoost,
                    _WaveChoppiness,
                    _WaveSpeed,
                    _WhitecapThreshold,
                    false);

                float3 displacedWS = basePosWS + wave.displacementWS;
                float totalH = wave.displacementWS.y;

                // WaveWorks P1: World-space 2D JFA Coastal Snell Wave Refraction & Shoaling Breakers
                #if defined(VIVID_OCEAN_SHORE_FIELD)
                if (_CoastalRefractionStrength > 1e-3f && _ShoalingDepth > 0.1f && camDist < 220.0f)
                {
                    float sfDist, sfDepth;
                    float2 sfNormal;
                    if (VividOceanTrySampleShoreField(basePosWS.xz, sfDist, sfDepth, sfNormal))
                    {
                        VividCoastalShoalingSample coastalV = VividEvaluateCoastalShoalingWaves(
                            basePosWS.xz,
                            sfDist,
                            sfDepth,
                            sfNormal,
                            windDir,
                            OceanShoreTime(),
                            _WaveHeightScale * windAmpBoost,
                            _CoastalRefractionStrength,
                            _CoastalBreakerAmplitude,
                            _CoastalBreakerWavelength,
                            _ShoalingDepth,
                            false, wave.displacementWS);
                        float3 attenWaveDisp = float3(
                            wave.displacementWS.x * coastalV.openSeaAttenXZ,
                            wave.displacementWS.y * coastalV.openSeaAttenY,
                            wave.displacementWS.z * coastalV.openSeaAttenXZ);
                        float3 combinedDisp = attenWaveDisp + coastalV.displacementWS;
                        displacedWS = basePosWS + combinedDisp;
                        totalH = combinedDisp.y;
                    }
                }
                #endif

                // Overlay local high-precision GPU 2D shallow-water wakes (ships, buoys, wading characters)
                #if defined(VIVID_SHALLOW_WATER_GLOBAL_FIELD)
                if (_LocalWakeScale > 1e-4f)
                {
                    VividShallowWaterSample sweVert = VividSampleGlobalShallowWater(displacedWS);
                    float localH = sweVert.heightOffset * _LocalWakeScale;
                    displacedWS.y += localH;
                    totalH += localH;
                }
                #endif

                // Overlay Phase 6 long-range analytical 19.47 deg Kelvin wake height (O(1) AABB early-out)
                #if defined(VIVID_OCEAN_KELVIN_WAKE)
                if (_LocalWakeScale > 1e-4f)
                {
                    VividOceanKelvinWakeSample kelvinVert = VividSampleOceanKelvinWake(displacedWS.xz, false);
                    float kelvinH = kelvinVert.heightOffset * _LocalWakeScale;
                    displacedWS.y += kelvinH;
                    totalH += kelvinH;
                }
                #endif

                o.positionWS = displacedWS;
                o.undisplacedWS = basePosWS;
                o.positionCS = TransformWorldToHClip(displacedWS);
                o.waveHeight = totalH;
                o.skyAmbAndValid = VividHasSkyIBL()
                    ? float4(max(VividSampleSkyIBL(float3(0.0f, 1.0f, 0.0f), 0.92f), 0.0f.xxx), 1.0f)
                    : 0.0f.xxxx;
                return o;
            }

            float4 FragOcean(Varyings input, bool isFrontFace : SV_IsFrontFace) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);

                // WaveWorks P2: 3D Open-Deck Vessel Hull Water-Exclusion (0 false distant-ocean masking!)
                #if defined(VIVID_OCEAN_HULL_CUTOUT)
                if (VividIsInsideOceanHullCutout(input.positionWS))
                    discard;
                #endif

                uint2 pixelCoord = (uint2)input.positionCS.xy;
                float2 screenUV = (float2(pixelCoord) + 0.5f) * _RefractionScreenSize.zw;
                float frontViewZ = max(-TransformWorldToView(input.positionWS).z, 1e-4f);
                float3 toCam = _WorldSpaceCameraPos - input.positionWS;
                float camDist = length(toCam);
                float3 V = toCam * rcp(max(camDist, 1e-5f));
                float time = _Time.y;

                // -----------------------------------------------------------------
                // 1. Reconstruct Seabed / Coastal Geometry Depth (Deep vs Shallow)
                // -----------------------------------------------------------------
                float bgRawDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV, 0).r;
                bool hasOpaqueGround = (bgRawDepth != UNITY_RAW_FAR_CLIP_VALUE);
                float3 seabedWS = hasOpaqueGround
                    ? ComputeWorldSpacePosition(screenUV, bgRawDepth, UNITY_MATRIX_I_VP)
                    : (input.undisplacedWS - float3(0.0f, 40.0f, 0.0f));
                float verticalDepth = hasOpaqueGround
                    ? max(input.positionWS.y - seabedWS.y, 0.0f)
                    : 40.0f;
                float shoreFade = smoothstep(0.0f, max(_EdgeFadeDepth, 0.005f), verticalDepth);
                float shallowBlend = hasOpaqueGround
                    ? saturate(exp(-verticalDepth / max(_ShallowTransitionDepth, 0.25f)))
                    : 0.0f;

                // -----------------------------------------------------------------
                // 1b. Resolve View-Independent World-Space Coastal Shore Field
                //     (2D JFA Shore Map + optional 3D GlobalSDF; eliminates screen-space silhouette clipping!)
                // -----------------------------------------------------------------
                float windSpeed;
                float2 windDir = ResolveOceanWindDirection(input.undisplacedWS, windSpeed);
                uint customMaskW = 0u, customMaskH = 0u;
                _OceanWhitecapMaskMap.GetDimensions(customMaskW, customMaskH);
                bool useCustomWhitecapMask = (customMaskW > 4u);
                float windAmpBoost = 1.0f + saturate((windSpeed - 2.0f) * 0.06f) * _WindCoupling;

                float shoreHorizDist = 100.0f;
                float trueWaterDepth = verticalDepth;
                float2 shoreNormalXZ = -windDir;
                bool hasWorldShoreField = false;
                bool needShoreLookup = (_ShoreSurfDepth > 1e-3f && _ShoreSurfIntensity > 1e-3f) || (_ShoalingDepth > 0.1f);
                if (needShoreLookup && (camDist < 220.0f || (hasOpaqueGround && verticalDepth < max(_ShoreSurfDepth * 5.0f, 14.0f))))
                {
                    VividResolveOceanShoreField(
                        input.positionWS,
                        verticalDepth,
                        camDist,
                        windDir,
                        hasOpaqueGround,
                        shoreHorizDist,
                        trueWaterDepth,
                        shoreNormalXZ,
                        hasWorldShoreField);
                }

                // -----------------------------------------------------------------
                // 2. Multi-Band Waves + Hardware Aniso Mipmaps + LEADR + Specular AA
                // -----------------------------------------------------------------
                // Compute undisplaced worldXZ screen derivatives uniformly before any branch for exact hardware Aniso 8x Mipmaps
                float2 dUndisplacedXZ_dx = ddx(input.undisplacedWS.xz);
                float2 dUndisplacedXZ_dy = ddy(input.undisplacedWS.xz);

                // Evaluate fragment-precision multi-band ocean spectrum with Aniso Trilinear Mipmaps + LEADR moments
                VividOceanWaveSample wave = VividSampleOceanWavesGrad(
                    input.undisplacedWS,
                    time,
                    camDist,
                    windDir,
                    _WaveHeightScale * windAmpBoost,
                    _WaveChoppiness,
                    _WaveSpeed,
                    _WhitecapThreshold,
                    dUndisplacedXZ_dx,
                    dUndisplacedXZ_dy);

                float capVariance;
                float2 capSlope = VividEvaluateOceanCapillaryRipples(
                    input.positionWS.xz,
                    time,
                    camDist,
                    windDir,
                    _CapillaryScale,
                    _CapillarySpeed * (1.0f + saturate(windSpeed * 0.08f) * _WindCoupling),
                    _CapillaryStrength * (1.0f + saturate(windSpeed * 0.10f) * _WindCoupling),
                    capVariance);

                // Optional artist detail normal map (dual-scrolling)
                float2 detailSlope = 0.0f.xx;
                [branch]
                if (_DetailNormalScale > 1e-4f)
                {
                    float detailFade = 1.0f - smoothstep(25.0f, 180.0f, camDist);
                    if (detailFade > 1e-3f)
                    {
                        float2 uv0 = input.positionWS.xz * _DetailNormalTiling + windDir * (time * 0.05f);
                        float2 uv1 = input.positionWS.xz * (_DetailNormalTiling * 1.47f) - float2(windDir.y, -windDir.x) * (time * 0.038f);
                        float3 n0 = UnpackNormalScale(SAMPLE_TEXTURE2D(_DetailNormalMap, sampler_DetailNormalMap, uv0), _DetailNormalScale);
                        float3 n1 = UnpackNormalScale(SAMPLE_TEXTURE2D(_DetailNormalMap, sampler_DetailNormalMap, uv1), _DetailNormalScale * 0.7f);
                        detailSlope = ((n0.xy / max(n0.z, 0.25f)) + (n1.xy / max(n1.z, 0.25f))) * detailFade;
                    }
                }

                // Overlay local GPU 2D shallow water disturbances (ships, buoys, wading characters)
                float2 localWakeSlope = 0.0f.xx;
                float localWakeFoam = 0.0f;
                float propWashTint = 0.0f;
                #if defined(VIVID_SHALLOW_WATER_GLOBAL_FIELD)
                if (_LocalWakeScale > 1e-4f)
                {
                    VividShallowWaterSample swe = VividSampleGlobalShallowWater(input.positionWS);
                    localWakeSlope = swe.slopeXZ * _LocalWakeScale;
                    localWakeFoam = swe.foam * _LocalWakeScale;
                }
                #endif

                // Overlay Phase 6 long-range 19.47 deg Kelvin diverging/transverse slope & turbulent propeller wash
                #if defined(VIVID_OCEAN_KELVIN_WAKE)
                if (_LocalWakeScale > 1e-4f)
                {
                    VividOceanKelvinWakeSample kelvin = VividSampleOceanKelvinWake(input.positionWS.xz, true);
                    localWakeSlope += kelvin.slopeXZ * _LocalWakeScale;
                    localWakeFoam = max(localWakeFoam, kelvin.foamMask * _LocalWakeScale);
                    propWashTint = kelvin.propWashMask * _LocalWakeScale;
                }
                #endif

                // Physical coastal shoaling & Snell-refracted breaking rollers (view-independent 2D JFA Shore Field)
                VividCoastalShoalingSample coastalShoal;
                coastalShoal.displacementWS = 0.0f.xxx;
                coastalShoal.slopeXZ = 0.0f.xx;
                coastalShoal.openSeaAttenY = 1.0f;
                coastalShoal.openSeaAttenXZ = 1.0f;
                coastalShoal.breakingEnergy = 0.0f;
                coastalShoal.swashRunup = 0.0f;
                coastalShoal.reefContact = 0.0f.xx;
                coastalShoal.reefTransport = 0.0f.xxx;
                coastalShoal.breakerAge = 0.0f;
                coastalShoal.breakerIndex = 0.0f;
                [branch]
                if (hasWorldShoreField && _CoastalRefractionStrength > 1e-3f && _ShoalingDepth > 0.1f && camDist < 220.0f
                    && (shoreHorizDist <= VividOceanShoalZoneDistance(_ShoalingDepth) || trueWaterDepth <= max(_ShoalingDepth * 2.2f, 9.0f)))
                {
                    coastalShoal = VividEvaluateCoastalShoalingWaves(
                        input.undisplacedWS.xz,
                        shoreHorizDist,
                        trueWaterDepth,
                        shoreNormalXZ,
                        windDir,
                        OceanShoreTime(),
                        _WaveHeightScale * windAmpBoost,
                        _CoastalRefractionStrength,
                        _CoastalBreakerAmplitude,
                        _CoastalBreakerWavelength,
                        _ShoalingDepth,
                        true, wave.displacementWS);
                }

                float shoalDepthValue = hasWorldShoreField ? min(trueWaterDepth, shoreHorizDist * 1.15f) : verticalDepth;
                float shoalingT = (hasWorldShoreField || hasOpaqueGround) ? saturate(shoalDepthValue / max(_ShoalingDepth, 0.5f)) : 1.0f;
                // When physical per-cascade FFT depth attenuation is active, long swells are already damped
                // by seabed depth while fine ripples remain naturally crisp — lighten the legacy uniform slope damp
                // so shallow lagoons keep Crest/CryENGINE fine wind ripples instead of being double-flattened.
                float depthAttenBlend = 0.0f;
                #if defined(VIVID_OCEAN_SHORE_FIELD)
                    depthAttenBlend = saturate(_VividOceanShoreDepthAttenParams.x);
                #endif
                float effShoalNormalDamp = _ShoalingNormalDamp * lerp(1.0f, 0.42f, depthAttenBlend);
                float shoalingSlopeDamp = lerp(1.0f - saturate(effShoalNormalDamp), 1.0f, smoothstep(0.0f, 1.0f, shoalingT));
                float coastalDamp = lerp(0.28f, 1.0f, shoreFade) * shoalingSlopeDamp;
                // Breaking against a cliff should not inherit the flat beach normal,
                // but fade smoothly away from the rock face so open-cove waves never show a slope contour seam.
                float cliffNormalKeep = coastalShoal.reefContact.x * (1.0f - smoothstep(1.2f, 4.5f, shoreHorizDist));
                coastalDamp = lerp(coastalDamp, 1.0f, cliffNormalKeep);
                float2 totalSlope = (wave.slopeXZ * coastalShoal.openSeaAttenY + capSlope + detailSlope) * coastalDamp
                                  + coastalShoal.slopeXZ * lerp(0.35f, 1.0f, max(shoreFade, cliffNormalKeep))
                                  + localWakeSlope;
                float3 N = SafeNormalize(float3(-totalSlope.x, 1.0f, -totalSlope.y));
                float3 T = SafeNormalize(float3(1.0f, 0.0f, 0.0f) - N * N.x);
                float3 B = cross(N, T);

                // Pre-evaluate open-sea WaveWorks-inspired 4-tap whitecaps & storm braided foam BEFORE LEADR roughness
                // so dense whitecap/storm cores broaden GGX sun glint & sky IBL via pow(foam, 4) while thin wisps keep sparkle.
                float stormIntensity = clamp(max(_StormFoamIntensity, _VividOceanStormParams.x), 0.0f, 1.5f);
                float storm01 = saturate(stormIntensity);
                float distFoamFade = 1.0f - smoothstep(180.0f, 950.0f, camDist);
                // Smoothly retain WaveWorks breaking Wave Hats & diffused trails into storm regimes (zero mid-transition dip!)
                float stormWhitecapAtten = lerp(1.0f, 0.58f, storm01);
                float whitecapTrigger = max(wave.foamEnergy, wave.whitecapMask)
                                      + max(0.0f, wave.foamWaveHats - _WhitecapHatsThreshold);
                bool needWhitecaps = (whitecapTrigger * _WhitecapIntensity * distFoamFade) > 1e-3f;

                VividOceanCrestWhitecapSample crestFoamSample;
                crestFoamSample.surfaceFoam = 0.0f;
                crestFoamSample.foamThickness = 0.0f;
                crestFoamSample.subsurfaceCloud = 0.0f;
                [branch]
                if (needWhitecaps)
                {
                    if (useCustomWhitecapMask)
                    {
                        crestFoamSample = VividEvaluateOceanCrestWhitecaps(
                            input.undisplacedWS.xz,
                            dUndisplacedXZ_dx,
                            dUndisplacedXZ_dy,
                            windDir,
                            time,
                            camDist,
                            _FoamScale,
                            wave.surfaceFolding,
                            wave.foamWaveHats,
                            wave.foamEnergy,
                            _WhitecapHatsThreshold,
                            _WhitecapFoldModulation,
                            _OceanWhitecapMaskMap,
                            sampler_OceanWhitecapMaskMap);
                    }
                    else
                    {
                        crestFoamSample = VividEvaluateOceanCrestWhitecaps(
                            input.undisplacedWS.xz,
                            dUndisplacedXZ_dx,
                            dUndisplacedXZ_dy,
                            windDir,
                            time,
                            camDist,
                            _FoamScale,
                            wave.surfaceFolding,
                            wave.foamWaveHats,
                            wave.foamEnergy,
                            _WhitecapHatsThreshold,
                            _WhitecapFoldModulation,
                            _VividOceanWhitecapMaskMap,
                            sampler_VividOceanWhitecapMaskMap);
                    }
                }
                float crestWhitecapsMask = needWhitecaps
                    ? saturate(crestFoamSample.surfaceFoam * _WhitecapIntensity * distFoamFade * stormWhitecapAtten)
                    : 0.0f;

                // Storm Giant-Wave Braided Foam Network (pre-evaluated before LEADR; zero GPU cost when stormIntensity == 0!)
                VividOceanStormFoamSample stormFoamSample;
                stormFoamSample.surfaceFoam = 0.0f;
                stormFoamSample.foamThickness = 0.0f;
                stormFoamSample.foamRelief = 0.0f;
                stormFoamSample.subsurfaceVeil = 0.0f;
                [branch]
                if (stormIntensity > 1e-3f)
                {
                    float stormWaveAmp = _WaveHeightScale * windAmpBoost * max(_VividOceanStormParams.z, 1.0f);
                    if (useCustomWhitecapMask)
                    {
                        stormFoamSample = VividEvaluateOceanStormFoam(
                            input.undisplacedWS.xz,
                            dUndisplacedXZ_dx,
                            dUndisplacedXZ_dy,
                            input.positionWS.xz,
                            wave.displacementWS,
                            wave.slopeXZ,
                            wave.jacobian,
                            wave.trailingFoam,
                            windDir,
                            time,
                            camDist,
                            _FoamScale,
                            stormWaveAmp,
                            stormIntensity,
                            _WhitecapThreshold,
                            _OceanWhitecapMaskMap,
                            sampler_OceanWhitecapMaskMap);
                    }
                    else
                    {
                        stormFoamSample = VividEvaluateOceanStormFoam(
                            input.undisplacedWS.xz,
                            dUndisplacedXZ_dx,
                            dUndisplacedXZ_dy,
                            input.positionWS.xz,
                            wave.displacementWS,
                            wave.slopeXZ,
                            wave.jacobian,
                            wave.trailingFoam,
                            windDir,
                            time,
                            camDist,
                            _FoamScale,
                            stormWaveAmp,
                            stormIntensity,
                            _WhitecapThreshold,
                            _VividOceanWhitecapMaskMap,
                            sampler_VividOceanWhitecapMaskMap);
                    }
                }

                // WaveWorks-grade LEADR directional slope variance + screen-space curvature Specular Anti-Aliasing
                // + pow(foam, 4) whitecap/storm roughness coupling (suppresses mirror glint through opaque breaking crests)
                float3 dNdx = ddx(N);
                float3 dNdy = ddy(N);
                float screenCurvatureVar = clamp(max(dot(dNdx, dNdx), dot(dNdy, dNdy)) * _SpecularAAStrength, 0.0f, 0.24f);
                float horizonDistT = smoothstep(100.0f, 1600.0f, camDist);
                float baseRoughness = clamp(1.0f - _Smoothness, 0.015f, 0.65f);
                float isoBaseAlphaSq = baseRoughness * baseRoughness
                                     + capVariance
                                     + screenCurvatureVar
                                     + horizonDistT * (_HorizonRoughness * _HorizonRoughness * 0.65f);
                float openSeaFoamMask = saturate(max(crestWhitecapsMask, stormFoamSample.surfaceFoam));
                float openSeaMask2 = openSeaFoamMask * openSeaFoamMask;
                float foamLeadrBoost = min(max(_FoamLeadrRoughnessBoost, 0.0f), 2.5f * (openSeaMask2 * openSeaMask2));
                float2 leadrAlphaSqXZ = isoBaseAlphaSq.xx + wave.leadrSlopeVarXZ * 0.72f + foamLeadrBoost.xx;
                float2 effectiveRoughXZ = clamp(sqrt(leadrAlphaSqXZ), baseRoughness.xx, 0.72f.xx);
                float effectiveRoughness = 0.5f * (effectiveRoughXZ.x + effectiveRoughXZ.y);
                float2 alphaPrimaryXZ = max(effectiveRoughXZ * effectiveRoughXZ, 0.0012f.xx);
                float alphaPrimary = 0.5f * (alphaPrimaryXZ.x + alphaPrimaryXZ.y);
                float alphaGlitter = max(_GlitterRoughness * _GlitterRoughness, alphaPrimary * 2.5f);
                float NdotV = max(dot(N, V), 1e-4f);

                // Debug views 1, 2, 5, 7
                uint debugMode = (uint)round(_DebugMode);
                [branch]
                if (debugMode != 0u)
                {
                    if (debugMode == 1u)
                        return float4(VividApplyPreExposure(saturate(verticalDepth / max(_ShallowTransitionDepth, 0.5f)).xxx), 1.0f);
                    if (debugMode == 2u)
                        return float4(VividApplyPreExposure(N * 0.5f + 0.5f), 1.0f);
                    if (debugMode == 5u)
                        return float4(VividApplyPreExposure(float3(effectiveRoughXZ.x, effectiveRoughXZ.y, sqrt(screenCurvatureVar))), 1.0f);
                    if (debugMode == 7u)
                        return float4(VividApplyPreExposure(saturate(input.waveHeight / max(1.5f * _WaveHeightScale, 0.25f) * 0.5f + 0.5f).xxx), 1.0f);
                }

                // -----------------------------------------------------------------
                // 3. Direct Lighting, Dual-Lobe Aniso LEADR Sun Glint & World Shadow
                // -----------------------------------------------------------------

                // Under heavy overcast storm clouds, the solar disc is diffused rather than a razor-sharp
                // mirror glint highway: broaden the direct specular lobe and dampen glitter cleanly
                // (zero change when storm01 == 0!).
                float2 specAlphaPrimaryXZ = lerp(alphaPrimaryXZ, max(alphaPrimaryXZ, 0.068f.xx), storm01);
                float specAlphaGlitter = lerp(alphaGlitter, max(alphaGlitter, 0.26f), storm01);
                float specGlitterWeight = _GlitterStrength * lerp(1.0f, 0.06f, storm01);

                float ior = max(_WaterIOR, 1.05f);
                float3 directSpec;
                float3 mainLightDirWS;
                float3 mainLightRadiance;
                float mainShadow;
                float cloudOcclusion;
                float vsmWorldShadow;
                float waveSelfShadow;
                float effectiveWaveAmp = max(_WaveHeightScale * windAmpBoost * max(_VividOceanStormParams.z, 1.0f), 0.25f);
                float shadowFade = smoothstep(0.08f, 0.62f, shallowBlend) * exp(-verticalDepth * 1.45f);
                float ign = frac(52.9829189f * frac(dot(float2(pixelCoord), float2(0.06711056f, 0.00583715f))));
                EvaluateOceanDirectLighting(
                    input.positionWS,
                    input.undisplacedWS,
                    N,
                    T,
                    B,
                    V,
                    screenUV,
                    pixelCoord,
                    ign,
                    frontViewZ,
                    camDist,
                    wave.displacementWS.y,
                    effectiveWaveAmp,
                    shadowFade,
                    specAlphaPrimaryXZ,
                    specAlphaGlitter,
                    specGlitterWeight,
                    ior,
                    directSpec,
                    mainLightDirWS,
                    mainLightRadiance,
                    mainShadow,
                    cloudOcclusion,
                    vsmWorldShadow,
                    waveSelfShadow);

                if (debugMode == 8u)
                    return float4(VividApplyPreExposure(float3(vsmWorldShadow, waveSelfShadow, saturate(wave.subpixelSlopeVar * 2.5f))), 1.0f);

                float3 skyAmbient = (input.skyAmbAndValid.w > 0.5f)
                    ? input.skyAmbAndValid.xyz
                    : EvaluateOceanSkyEnvironment(float3(0.0f, 1.0f, 0.0f), 0.92f, mainLightDirWS, mainLightRadiance);
                float sunElevation = saturate(mainLightDirWS.y * 2.6f + 0.08f);
                float3 clampedSunRad = min(mainLightRadiance, 4.5f.xxx);

                // -----------------------------------------------------------------
                // 3b. Underwater Underside: Physical Snell's Window & Total Internal Reflection (TIR)
                // -----------------------------------------------------------------
                [branch]
                if (!isFrontFace)
                {
                    float3 N_under = -N;
                    float NdotV_under = max(dot(N_under, V), 1e-4f);

                    // Snell's Law from water (n1 = ior ~ 1.333) to air (n2 = 1.0): critical angle = asin(1 / ior) ~ 48.6 deg
                    float sinThetaI2 = max(1.0f - NdotV_under * NdotV_under, 0.0f);
                    float sinThetaT2 = ior * ior * sinThetaI2;
                    float tirFactor = smoothstep(0.90f, 1.02f, sinThetaT2);

                    float F_under = 1.0f;
                    float3 transmittedSkyPreExposed = 0.0f.xxx;
                    if (sinThetaT2 < 1.015f)
                    {
                        float cosThetaT = sqrt(max(1.0f - min(sinThetaT2, 0.9995f), 1e-4f));
                        float rs = (ior * NdotV_under - cosThetaT) / max(ior * NdotV_under + cosThetaT, 1e-5f);
                        float rp = (NdotV_under - ior * cosThetaT) / max(NdotV_under + ior * cosThetaT, 1e-5f);
                        F_under = saturate(max(0.5f * (rs * rs + rp * rp), tirFactor));

                        // Refract underwater view ray (-V) out into air
                        float3 refractedAir = refract(-V, N_under, ior);
                        float3 airDir = (dot(refractedAir, refractedAir) > 1e-4f)
                            ? normalize(refractedAir)
                            : SafeNormalize(float3(-V.x, max(abs(V.y), 0.15f), -V.z));
                        airDir.y = max(airDir.y, 0.02f);
                        airDir = normalize(airDir);

                        float3 refractedSky = EvaluateOceanSkyEnvironment(airDir, effectiveRoughness * 0.45f, mainLightDirWS, mainLightRadiance);

                        // Brilliant refracted solar disc + shimmering wave-facet transmission corona inside Snell's Window
                        float sunAlign = saturate(dot(airDir, mainLightDirWS));
                        float sunTransmit = pow(sunAlign, 220.0f) * 6.5f + pow(sunAlign, 18.0f) * 0.72f;
                        float3 transmittedLit = refractedSky * 1.15f + clampedSunRad * (sunTransmit * sunElevation);

                        // Subtle physical dispersion tint right along the critical-angle Snell rim (red refracts slightly wider than blue)
                        float rimBand = smoothstep(0.80f, 0.985f, sinThetaT2) * (1.0f - tirFactor);
                        transmittedLit *= lerp(float3(1.0f, 1.0f, 1.0f), float3(1.12f, 1.03f, 0.88f), rimBand * 0.65f);
                        transmittedSkyPreExposed = VividApplyPreExposure(transmittedLit);
                    }

                    // Total Internal Reflection (TIR) outside Snell's Window: mirrors submerged reef & deep turquoise-cobalt water
                    float3 R_under = reflect(-V, N_under);
                    float downBias = saturate(-R_under.y * 1.5f + 0.25f);
                    float3 tirDeepBase = lerp(_ScatterColor.rgb * 0.85f, _DeepScatterColor.rgb * 0.55f, downBias)
                        * (skyAmbient * 0.65f + clampedSunRad * (0.28f * sunElevation));
                    // Subtle upward backlit wave-crest glow seen from below
                    float crestGlow = pow(saturate(dot(V, -mainLightDirWS) * 0.5f + 0.5f), 2.5f) * sunElevation;
                    tirDeepBase += _CrestScatterColor.rgb * clampedSunRad * (0.22f * crestGlow * _ScatterStrength);
                    float3 tirPreExposed = VividApplyPreExposure(tirDeepBase);

                    // Subtle underwater screen-space reflection of submerged reef/hull on the liquid-mirror underside
                    if (_SSRStrength > 1e-3f && camDist < 45.0f)
                    {
                        float3 reflSampleWS = input.positionWS + R_under * min(camDist * 0.65f, 12.0f);
                        float dummyUnderZ;
                        float2 underReflUV = OceanWorldToScreenUV(reflSampleWS, dummyUnderZ);
                        float edgeMask = smoothstep(0.0f, 0.08f, underReflUV.x) * smoothstep(0.0f, 0.08f, 1.0f - underReflUV.x)
                                       * smoothstep(0.0f, 0.08f, underReflUV.y) * smoothstep(0.0f, 0.08f, 1.0f - underReflUV.y);
                        if (edgeMask > 1e-3f)
                        {
                            float reflDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, underReflUV, 0).r;
                            if (reflDepth != UNITY_RAW_FAR_CLIP_VALUE)
                            {
                                float3 reflScene = max(_OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, underReflUV, 1.5f).rgb, 0.0f.xxx);
                                tirPreExposed = lerp(tirPreExposed, reflScene * _ShallowColor.rgb, edgeMask * 0.35f * saturate(_SSRStrength));
                            }
                        }
                    }

                    // Surface foam viewed from underneath appears as frothy backlit translucent bubbles occluding sky transmission
                    float underFoam = saturate(wave.whitecapMask * _WhitecapIntensity + localWakeFoam * 0.85f);
                    float3 underFinal = lerp(transmittedSkyPreExposed, tirPreExposed, F_under);
                    if (underFoam > 1e-3f)
                    {
                        float3 foamFromBelow = VividApplyPreExposure(_FoamColor.rgb * (clampedSunRad * (0.32f * sunElevation) + skyAmbient * 0.25f) * float3(0.68f, 0.86f, 0.90f));
                        underFinal = lerp(underFinal, foamFromBelow, saturate(underFoam * 0.72f));
                    }

                    // Do NOT apply above-water aerial perspective; VividOceanUnderwaterSystem shades the underwater medium up to this surface.
                    return float4(max(underFinal, 0.0f.xxx), 1.0f);
                }

                // -----------------------------------------------------------------
                // 4. Deep-Ocean Volume Scatter + Backlit Wave-Crest SSS
                // -----------------------------------------------------------------
                // In steep top-down views (high V.y, low Fresnel ~2%), sunlight penetrating the water column
                // creates clear deep marine cobalt-teal volume backscatter so open ocean never crushes to black oil.
                float storm01Body = storm01;
                float topDownView = pow(saturate(V.y), 1.25f);
                float waterSlopeLight = 0.72f + 0.28f * saturate(dot(N, mainLightDirWS));
                float3 clearMarineScatter = lerp(_DeepScatterColor.rgb, _ScatterColor.rgb * 0.62f + float3(0.01f, 0.055f, 0.095f), topDownView * 0.52f);
                // In storm mode, keep deep water dramatic dark Sea-of-Thieves charcoal-teal (never bright baby-blue at steep angles!)
                float3 stormDeepTone = _DeepScatterColor.rgb * 0.85f + float3(0.005f, 0.016f, 0.020f);
                clearMarineScatter = lerp(clearMarineScatter, stormDeepTone, storm01Body * 0.78f);
                float3 bodySkyFlux = lerp(skyAmbient, clamp(skyAmbient, float3(0.09f, 0.13f, 0.16f), 0.90f.xxx), storm01Body);
                float3 deepBodyLit = clearMarineScatter
                    * (bodySkyFlux * (0.85f + 0.35f * topDownView)
                       + clampedSunRad * ((0.22f + 0.16f * topDownView) * waterSlopeLight * sunElevation * (0.42f + 0.58f * mainShadow) * lerp(1.0f, 0.45f, storm01Body)));
                // Aerated micro-bubbles suspended beneath the ship's propeller wash scatter turquoise-cyan light
                if (propWashTint > 1e-3f)
                {
                    float3 aeratedTint = lerp(_ScatterColor.rgb, _ShallowColor.rgb, 0.55f)
                        * (skyAmbient * 0.55f + clampedSunRad * (0.26f * sunElevation));
                    deepBodyLit = lerp(deepBodyLit, aeratedTint, saturate(propWashTint * 0.68f));
                }

                // Pixel-smooth wave-crest subsurface forward scattering (strongest on thin backlit/grazing crests)
                // Plus authentic desaturated sea-glass sage-jade thin-crest translucency for giant storm waves (Sea of Thieves!)
                float3 sss = 0.0f.xxx;
                if (_ScatterStrength > 1e-4f || stormIntensity > 1e-3f)
                {
                    float pixelWaveH = wave.displacementWS.y;
                    float effectiveAmp = max(_WaveHeightScale * windAmpBoost * max(_VividOceanStormParams.z, 1.0f), 0.25f);
                    float crestHeightSpan = max(lerp(0.95f, 2.35f, storm01) * effectiveAmp, 0.25f);
                    float crestHeightNorm = saturate((pixelWaveH - lerp(0.05f, 0.38f, storm01) * effectiveAmp) / crestHeightSpan);
                    float thinFold = saturate((1.05f - wave.jacobian) * 1.15f);
                    float crestThinness = lerp(
                        saturate(crestHeightNorm * 0.72f + thinFold * 0.45f),
                        crestHeightNorm * saturate(0.55f + thinFold * 0.45f),
                        storm01);

                    if (_ScatterStrength > 1e-4f)
                    {
                        float3 sssHalf = SafeNormalize(mainLightDirWS + N * _ScatterDistortion);
                        float backLight = pow(saturate(dot(V, -sssHalf)), max(_ScatterPower, 1.0f));
                        float viewHorizon = pow(saturate(1.0f - V.y), 1.6f);
                        float grazingBoost = pow(1.0f - NdotV, 2.5f) * viewHorizon;

                        float3 scatterTint = lerp(_ScatterColor.rgb, _CrestScatterColor.rgb, crestThinness);
                        float stormSunSssAtten = lerp(1.0f, 0.14f, storm01);
                        float scatterTerm = (backLight * 1.55f + 0.16f * grazingBoost) * (crestThinness * crestThinness * 0.85f + 0.15f * crestThinness) * sunElevation * stormSunSssAtten;
                        sss = scatterTint * clampedSunRad * (scatterTerm * _ScatterStrength * (0.35f + 0.65f * mainShadow));
                    }

                    [branch]
                    if (stormIntensity > 1e-3f)
                    {
                        // Natural desaturated sea-glass bottle-jade strictly on the thin upper crest ridge of giant swells
                        // (multiplicative gating so giant 5m wave faces stay dramatic dark charcoal-teal even when facing the sun!)
                        float stormJadeDistFade = 1.0f - smoothstep(75.0f, 230.0f, camDist);
                        float sceneJadeScale = (_VividOceanStormParams.x > 1e-4f) ? _VividOceanStormParams.y : 1.0f;
                        float stormJadeWeight = storm01 * (_StormCrestJadeGlow * sceneJadeScale) * stormJadeDistFade;
                        float tallCrest = smoothstep(0.52f, 1.12f, pixelWaveH / max(effectiveAmp * 2.55f, 2.15f));
                        float thinPeak = tallCrest * saturate(0.55f + saturate(0.65f - wave.jacobian) * 0.65f);
                        float viewThrough = pow(saturate(1.0f - NdotV * 0.60f), 1.65f);
                        float3 seaGlassJade = float3(0.08f, 0.28f, 0.24f);
                        float3 stormSkyFlux = clamp(skyAmbient, float3(0.14f, 0.20f, 0.24f), 0.90f.xxx)
                            + min(clampedSunRad, 2.2f.xxx) * (0.14f * sunElevation);
                        sss += seaGlassJade * stormSkyFlux * (pow(thinPeak, 2.0f) * viewThrough * stormJadeWeight * 0.44f);
                    }
                }

                if (debugMode == 3u)
                    return float4(VividApplyPreExposure(sss), 1.0f);

                float3 deepWaterPreExposed = VividApplyPreExposure(deepBodyLit + sss);

                // -----------------------------------------------------------------
                // 5. Coastal Shallow Refraction, Beer-Lambert Absorption & Caustics
                // -----------------------------------------------------------------
                float3 underwaterPreExposed = deepWaterPreExposed;
                [branch]
                if (shallowBlend > 1e-3f)
                {
                    float3 refractDir = refract(-V, N, rcp(ior));
                    refractDir = dot(refractDir, refractDir) > 1e-4f ? normalize(refractDir) : -V;

                    float rayPath = verticalDepth / max(abs(refractDir.y), 0.20f);
                    float3 refractedBedWS = input.positionWS + refractDir * (min(rayPath, 5.0f) * _RefractionStrength * shoreFade);
                    float2 rawTapUV = OceanWorldToScreenUVOnly(refractedBedWS);
                    float2 tapEdgeDist = min(rawTapUV, 1.0f - rawTapUV);
                    float tapEdgeFade = smoothstep(0.004f, 0.045f, min(tapEdgeDist.x, tapEdgeDist.y));
                    float2 tapUV = lerp(screenUV, clamp(rawTapUV, 0.002f.xx, 0.998f.xx), tapEdgeFade);

                    // Strict foreground rejection (cliffs, rocks, hulls above the surface never bleed into refraction)
                    // With zero distortion we already have this depth and world-space position.
                    float refractedDepth = verticalDepth;
                    float3 finalBedWS = seabedWS;
                    [branch]
                    if (any(tapUV != screenUV))
                    {
                        float tapRawDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, tapUV, 0).r;
                        if (tapRawDepth != UNITY_RAW_FAR_CLIP_VALUE && LinearEyeDepth(tapRawDepth, _ZBufferParams) >= frontViewZ - 0.02f)
                        {
                            finalBedWS = ComputeWorldSpacePosition(tapUV, tapRawDepth, UNITY_MATRIX_I_VP);
                            refractedDepth = max(input.positionWS.y - finalBedWS.y, 0.0f);
                        }
                        else
                            tapUV = screenUV;
                    }

                    // Keep ultra-shallow submerged rock/sand crisp (mip ~ 0 below 0.25m) so the waterline
                    // never blurs abruptly into a muddy band right beneath sharp wet coastal rock.
                    float turbidityDepthRamp = smoothstep(0.18f, 1.45f, refractedDepth);
                    float turbidityMip = clamp(
                        saturate(_Turbidity) * saturate(refractedDepth / max(_AbsorptionDepth, 0.2f)) * turbidityDepthRamp * _OpaqueColorPyramidMaxMip * 0.6f,
                        0.0f,
                        _OpaqueColorPyramidMaxMip * 0.6f);
                    float2 colorUV = _RefractionEnable != 0u ? tapUV : screenUV;
                    float colorMip = _RefractionEnable != 0u ? turbidityMip : 0.0f;
                    float3 refractedBg = max(_OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, colorUV, colorMip).rgb, 0.0f.xxx);

                    // Match submerged porous rock darkening & saturation smoothly to Pass 1 (VividOceanShoreWetness)
                    // strictly on steep submerged rock faces near the waterline so flat cove seabed & pier sand
                    // never inherit a 2D JFA contour dark band.
                    float wetRimFloor = saturate(_ShoreWetHeight * 4.0f);
                    float wetFactor = lerp(smoothstep(0.0f, max(_EdgeFadeDepth * 0.5f, 0.01f), verticalDepth), 1.0f, wetRimFloor);
                    float nearRockBand = smoothstep(0.12f, 0.72f, coastalShoal.reefContact.x)
                                       * (1.0f - smoothstep(0.8f, 2.8f, shoreHorizDist))
                                       * (1.0f - smoothstep(0.8f, 2.8f, refractedDepth));
                    float submergedRockMask = 0.0f;
                    [branch]
                    if (nearRockBand > 1e-3f)
                    {
                        float3 bedNormalWS;
                        if (TryDecodeRefractionGBufferNormal(colorUV, V, bedNormalWS))
                            submergedRockMask = nearRockBand * smoothstep(0.22f, 0.62f, length(bedNormalWS.xz));
                        else
                            submergedRockMask = nearRockBand * (1.0f - smoothstep(0.35f, 1.45f, shoreHorizDist));
                    }
                    float rockSubmergeScale = lerp(1.18f, 2.08f, submergedRockMask);
                    float wetDarken = lerp(1.0f, max(1.0f - _WetShoreDarkening * rockSubmergeScale, 0.22f), wetFactor);
                    float subLuma = dot(refractedBg, float3(0.2126f, 0.7152f, 0.0722f));
                    float subSatBoost = lerp(1.0f, lerp(1.10f, 1.40f, submergedRockMask), wetFactor);
                    float3 wetRefractedBg = max(lerp(subLuma.xxx, refractedBg, subSatBoost), 0.0f.xxx) * wetDarken;

                    float effectivePath = refractedDepth / max(abs(refractDir.y), 0.22f);
                    float3 coastalTrans = VividWaterBeerLambert(_AbsorptionColor.rgb, _AbsorptionDepth, effectivePath)
                                        * lerp(float3(1.0f, 1.0f, 1.0f), _ShallowColor.rgb, shoreFade);

                    float3 causticsPreExposed = 0.0f.xxx;
                    float causticDepthFade = shoreFade * exp(-refractedDepth / max(_CausticsDepthFade, 0.15f));
                    float maxTrans = max(coastalTrans.r, max(coastalTrans.g, coastalTrans.b));
                    float causticVis = causticDepthFade * maxTrans * mainShadow * sunElevation * _CausticsStrength * shallowBlend;
                    // Skip dual 9-tap Voronoi caustics (36x sin) when Beer-Lambert * depthFade attenuates contribution below ~0.5/255.
                    [branch]
                    if (causticVis > 0.012f && camDist < 85.0f)
                    {
                        float3 lightRefract = refract(-mainLightDirWS, float3(0.0f, 1.0f, 0.0f), rcp(ior));
                        float2 lightOffset = lightRefract.xz / max(abs(lightRefract.y), 0.25f) * refractedDepth;
                        float2 causticXZ = finalBedWS.xz + lightOffset + totalSlope * min(refractedDepth * 0.35f, 0.35f);
                        float rawCaustic = VividEvaluateShallowCaustics(causticXZ, windDir, time, _CausticsScale, _CausticsSpeed);
                        causticsPreExposed = VividApplyPreExposure(clampedSunRad * (rawCaustic * causticDepthFade * mainShadow * sunElevation * _CausticsStrength * 0.14f));
                    }

                    // Opaque sand was lit before the ocean pass. Attenuate only its estimated
                    // sunlit fraction. Caustics already include the same cloud via mainShadow.
                    float bedLight = 1.0f - cloudOcclusion * (0.72f * sunElevation * vsmWorldShadow);
                    float3 shallowLit = (wetRefractedBg * bedLight + causticsPreExposed) * coastalTrans
                                      + deepWaterPreExposed * (1.0f - coastalTrans);

                    underwaterPreExposed = lerp(deepWaterPreExposed, shallowLit, shallowBlend);
                }

                // -----------------------------------------------------------------
                // 6. Coastal Shore Surf & Storm Foam Evaluation
                //    (Open-sea 4-tap crest whitecaps were pre-evaluated before LEADR)
                // -----------------------------------------------------------------
                float shoreMaxZone = OceanShoreFoamMaxZone();
                bool needShoreSurf = _ShoreSurfDepth > 1e-3f
                    && _ShoreSurfIntensity > 1e-3f
                    && (hasWorldShoreField || hasOpaqueGround)
                    && (shoreHorizDist < shoreMaxZone);
                bool needWakeFoam = localWakeFoam > 1e-3f;
                bool needStreaks = (_WindStreakIntensity * distFoamFade) > 1e-3f;

                bool useMultiRampShore = (_ShoreFoamMode > 0.5f);
                // An unevaluated roller has zero run-up and no usable phase. When
                // tracking is active the same foam mask already contains the shoal boost.
                float shoreTracking = useMultiRampShore && coastalShoal.swashRunup > 0.0f
                    ? saturate(_ShoreFoamLifecycle) : 0.0f;
                bool addShoalFoam = (hasWorldShoreField || hasOpaqueGround) && _ShoalingSurfBoost > 1e-3f
                    && shoalingT < 0.85f && shoreTracking < 1.0f;
                bool needProceduralShoreCell = needShoreSurf && (!useMultiRampShore || addShoalFoam);
                bool needCellForSurfOrWake = needProceduralShoreCell || needWakeFoam;
                float foamCell = 0.0f;
                float windStreaks = 0.0f;
                [branch]
                if (needCellForSurfOrWake || needStreaks)
                {
                    foamCell = VividEvaluateOceanWhitecapPatternConditional(
                        input.positionWS.xz,
                        windDir,
                        time,
                        _FoamScale,
                        needStreaks,
                        windStreaks,
                        needCellForSurfOrWake);
                }

                // Precompute screen-space worldXZ derivatives uniformly outside dynamic branches for crisp anisotropic mip filtering
                float2 dWorldXZ_dx = ddx(input.positionWS.xz);
                float2 dWorldXZ_dy = ddy(input.positionWS.xz);
                // Detect steeply tilted ocean triangles straddling a steep boulder silhouette so 2D XZ sea foam
                // never stretches vertically into razor-sharp needles up the rock wall.
                float3 waterGeomN = SafeNormalize(cross(ddy(input.positionWS), ddx(input.positionWS)));
                float flatWaterFoamGate = (hasWorldShoreField && shoreHorizDist < 0.75f)
                    ? smoothstep(0.45f, 0.84f, abs(waterGeomN.y))
                    : 1.0f;

                VividOceanShoreSurfSample shoreSurfSample;
                shoreSurfSample.surfaceFoam = 0.0f;
                shoreSurfSample.foamThickness = 0.0f;
                shoreSurfSample.foamRelief = 0.0f;
                shoreSurfSample.subsurfaceVeil = 0.0f;
                shoreSurfSample.contactAlpha = 1.0f;
                [branch]
                if (needShoreSurf)
                {
                    [branch]
                    if (useMultiRampShore)
                    {
                        shoreSurfSample = EvaluateOceanShoreSurfMultiRamp(
                            input.positionWS.xz,
                            dWorldXZ_dx,
                            dWorldXZ_dy,
                            verticalDepth,
                            shoreHorizDist,
                            shoreNormalXZ,
                            wave.displacementWS,
                            coastalShoal,
                            shoreTracking,
                            input.waveHeight,
                            trueWaterDepth,
                            windDir,
                            OceanShoreTime(),
                            camDist,
                            useCustomWhitecapMask);
                        [branch]
                        if (shoreTracking > 0.0f && hasWorldShoreField && _WorldSpaceCameraPos.y > input.undisplacedWS.y)
                        {
                            // Both paths read the same mobile mass. Retire the beach return
                            // as the current takes over instead of drawing two moving layers.
                            float reef = OceanShoreWetnessEnabled() ? OceanReefFoamWeight(trueWaterDepth, shoreHorizDist) : 0.0f;
                            float beachBubbleWeight = (1.0f - smoothstep(0.0f, 0.18f, reef))
                                * (1.0f - smoothstep(0.15f, 0.55f, coastalShoal.reefContact.x))
                                * (1.0f - smoothstep(0.03f, 0.16f, coastalShoal.reefTransport.z));
                            [branch]
                            if (trueWaterDepth < 1.25f && beachBubbleWeight > 0.001f)
                            {
                                float2 outflow = OceanFoamOutflow(-windDir, shoreHorizDist, shoreNormalXZ);
                                OceanFoamPatch unusedPatch;
                                float lifted = OceanHistoryBubbles(input.positionWS.xz, dWorldXZ_dx, dWorldXZ_dy, outflow, false, 0.0f, unusedPatch)
                                    * shoreTracking * beachBubbleWeight;
                                shoreSurfSample.surfaceFoam = max(shoreSurfSample.surfaceFoam, lifted);
                                shoreSurfSample.foamThickness = max(shoreSurfSample.foamThickness, lifted * 0.38f);
                                shoreSurfSample.foamRelief = max(shoreSurfSample.foamRelief, lifted * 0.21f);
                            }
                            [branch]
                            if (reef > 0.0f)
                            {
                                OceanRenderReefFoam(shoreSurfSample, input.positionWS.xz, dWorldXZ_dx, dWorldXZ_dy,
                                    shoreHorizDist, shoreNormalXZ, windDir, windSpeed, trueWaterDepth,
                                    coastalShoal.reefTransport, reef * shoreTracking, camDist, useCustomWhitecapMask);
                            }
                            shoreSurfSample.surfaceFoam *= flatWaterFoamGate;
                            shoreSurfSample.foamThickness *= flatWaterFoamGate;
                            shoreSurfSample.foamRelief *= flatWaterFoamGate;
                        }
                    }
                    else
                    {
                        shoreSurfSample = VividEvaluateOceanShoreSurfV2(
                            input.positionWS.xz,
                            verticalDepth,
                            shoreHorizDist,
                            shoreNormalXZ,
                            wave.displacementWS.y,
                            windDir,
                            time,
                            _ShoreSurfDepth,
                            _ShoreSurfSpeed,
                            _ShoreSurfIntensity,
                            _FoamScale,
                            camDist,
                            foamCell);
                    }
                }

                // Aerated luminous aquamarine-turquoise / storm-jade micro-bubble cloud churned underneath surf, crests & storm foam
                float combinedSubsurfaceBubble = saturate(
                    shoreSurfSample.subsurfaceVeil * 0.24f
                    + crestFoamSample.subsurfaceCloud * _WhitecapIntensity * distFoamFade * 0.68f * stormWhitecapAtten
                    + stormFoamSample.subsurfaceVeil * 0.16f);
                [branch]
                if (combinedSubsurfaceBubble > 1e-3f)
                {
                    // Clean, luminous marine turquoise / deep storm sea-glass scatter (no muddy gray-green or neon mint!)
                    float3 jadeCrestBubble = lerp(_ScatterColor.rgb * 1.15f, float3(0.22f, 0.74f, 0.80f), 0.64f);
                    float3 stormJadeBubble = lerp(jadeCrestBubble, float3(0.10f, 0.28f, 0.27f), saturate(stormIntensity * 0.85f));
                    float3 surfBubbleBase = lerp(
                        lerp(_ScatterColor.rgb, _ShallowColor.rgb * 1.12f, 0.58f),
                        stormJadeBubble,
                        saturate(max(crestFoamSample.subsurfaceCloud * 1.15f, stormFoamSample.subsurfaceVeil * 1.10f)));
                    float3 bubbleSkyFlux = lerp(min(skyAmbient, 1.25f.xxx), min(skyAmbient, 0.72f.xxx), storm01);
                    float3 bubbleLit = surfBubbleBase
                        * (bubbleSkyFlux * lerp(0.74f, 0.68f, storm01)
                           + clampedSunRad * (0.42f * sunElevation * (0.42f + 0.58f * mainShadow) * lerp(1.0f, 0.32f, storm01)));
                    underwaterPreExposed = lerp(underwaterPreExposed, VividApplyPreExposure(bubbleLit), combinedSubsurfaceBubble);
                }

                // -----------------------------------------------------------------
                // 7. Dielectric Fresnel + Sky IBL + Coastal/Island SSR
                // -----------------------------------------------------------------
                float F = VividWaterFresnelDielectric(NdotV, ior) * shoreFade;
                float3 R = reflect(-V, N);
                R.y = max(R.y, 0.012f);
                R = normalize(R);

                float3 skyReflLinear = EvaluateOceanSkyEnvironment(R, effectiveRoughness, mainLightDirWS, mainLightRadiance);
                float3 skyReflPreExposed = VividApplyPreExposure(skyReflLinear);
                float opaqueFoamCover = max(openSeaFoamMask, shoreSurfSample.surfaceFoam);
                float4 ssr = TraceOceanSSR(input.positionWS, V, R, frontViewZ, effectiveRoughness, camDist, ign, F, opaqueFoamCover);
                float3 envReflPreExposed = lerp(skyReflPreExposed, ssr.rgb, ssr.a) * _ReflectionIntensity;
                // Overcast storm clouds diffuse direct sun glint and soft-compress extreme GGX wave-facet peaks
                float3 stormScopedSpec = directSpec * lerp(1.0f, 0.14f, storm01);
                stormScopedSpec = lerp(stormScopedSpec, stormScopedSpec / (1.0f + stormScopedSpec * 0.35f), storm01);
                float3 directSpecPreExposed = VividApplyPreExposure(stormScopedSpec) * shoreFade;

                if (debugMode == 6u)
                    return float4(envReflPreExposed * F + directSpecPreExposed, 1.0f);

                float3 oceanPreExposed = lerp(underwaterPreExposed, envReflPreExposed, F) + directSpecPreExposed;

                // -----------------------------------------------------------------
                // 8. Three-Layer Physical Foam with Distinct Normal, Roughness & Internal Luminance
                // -----------------------------------------------------------------
                // Layer 1: High-crest boiling whitecaps (pre-evaluated before LEADR; handed off smoothly to braided storm foam when stormIntensity > 0) + Langmuir streaks
                float whitecaps = crestWhitecapsMask;
                float streaks = needStreaks
                    ? windStreaks * _WindStreakIntensity * saturate(0.35f + windSpeed * 0.08f) * distFoamFade * stormWhitecapAtten
                    : 0.0f;

                // Layer 2: Three-scale hydrodynamic / AC3 Multi-Ramp coastal surf
                //          + Snell-refracted Miche (H/d > 0.78) shoaling roller breaking energy
                float shoreSurf = shoreSurfSample.surfaceFoam;
                [branch]
                if (addShoalFoam)
                {
                    float windwardShoal = smoothstep(-0.20f, 0.75f, dot(-shoreNormalXZ, windDir));
                    float surfZoneBand = smoothstep(0.08f, 0.65f, shoalDepthValue) * (1.0f - smoothstep(0.75f, max(_ShoalingDepth * 0.55f, 1.2f), shoalDepthValue));
                    float crestSurge = saturate((wave.displacementWS.y + coastalShoal.displacementWS.y + 0.12f) * 1.55f + 0.18f);
                    float shoalLace = smoothstep(0.42f, 0.64f, foamCell * 0.88f + surfZoneBand * 0.25f + coastalShoal.breakingEnergy * 0.35f);
                    float shoalBreakAdd = max(surfZoneBand * crestSurge * windwardShoal * 0.30f, coastalShoal.breakingEnergy * 0.52f);
                    // Both boost terms use the nearest shore normal, which can flip between a reef
                    // and the beach. Fade the boost across the breaker band only for measured distances.
                    if (hasWorldShoreField)
                        shoalBreakAdd *= VividOceanShoreBreakerWeight(shoreHorizDist);

                    shoreSurf = saturate(shoreSurf + shoalBreakAdd * shoalLace * _ShoalingSurfBoost
                        * shoreSurfSample.contactAlpha * (1.0f - shoreTracking));
                }

                // Layer 3: Local interactive wake foam (VividShallowWaterSystem + Phase 6 Kelvin/prop wash)
                float wakeEnergy = saturate(localWakeFoam * 0.78f);
                float wakeFoam = needWakeFoam
                    ? smoothstep(0.18f, 0.88f, foamCell * 0.92f + wakeEnergy * 0.52f) * wakeEnergy
                    : 0.0f;

                // Layer 4: Storm Giant-Wave Braided Foam (Sea of Thieves style windrows, fibrous lace & crest crowns)
                float stormFoam = stormFoamSample.surfaceFoam;

                float totalFoam = saturate(max(max(shoreSurf, stormFoam), whitecaps + streaks + wakeFoam));
                float crestThicknessScaled = crestFoamSample.foamThickness * _WhitecapIntensity * distFoamFade * stormWhitecapAtten;
                float foamThickness = saturate(max(
                    max(shoreSurfSample.foamThickness, stormFoamSample.foamThickness),
                    crestThicknessScaled * 1.15f
                    + wakeFoam * 0.68f
                    + streaks * 0.22f));
                float foamRelief = saturate(max(
                    max(shoreSurfSample.foamRelief, stormFoamSample.foamRelief),
                    crestThicknessScaled
                    + wakeFoam * 0.55f));

                // Uniform screen-space derivatives of 3D foam pile relief (clamped to prevent 1-pixel rim spikes!)
                float dFoamDx = clamp(ddx(foamRelief), -0.22f, 0.22f);
                float dFoamDy = clamp(ddy(foamRelief), -0.22f, 0.22f);

                if (debugMode == 4u)
                    return float4(VividApplyPreExposure(float3(saturate(1.0f - wave.jacobian), totalFoam, max(shoreSurf, stormFoam))), 1.0f);

                [branch]
                if (totalFoam > 1e-4f)
                {
                    float3 camRight = UNITY_MATRIX_I_V._m00_m10_m20;
                    float3 camUp    = UNITY_MATRIX_I_V._m01_m11_m21;
                    float nearFoamDetail = 1.0f - smoothstep(14.0f, 75.0f, camDist);

                    // Distinct foam normal: combines macro wave normal + clamped 3D clump/pore-rim height relief +
                    // world-space granular micro-bubble bump (smooth sculpted wave-draped foam in storm mode!)
                    // Calm-sea relief bump is kept moderate: strong derivative normals turn thin foam strands into
                    // glossy "crumpled foil" glints instead of soft porous foam.
                    float bumpStrength = saturate(1.0f - camDist * 0.011f) * lerp(1.15f, 1.35f, storm01);
                    float2 foamBumpXZ = lerp(input.positionWS.xz, input.undisplacedWS.xz, storm01 * 0.85f);
                    float3 bubbleGrad = (nearFoamDetail > 1e-3f)
                        ? VividOceanGradNoise2D(foamBumpXZ * (_FoamScale * 6.5f) - windDir * (time * 0.22f))
                        : float3(0.5f, 0.0f, 0.0f);
                    float3 microBubbleN = float3(-bubbleGrad.y, 0.0f, -bubbleGrad.z) * (lerp(0.28f, 0.14f, storm01) * nearFoamDetail * (0.45f + 0.55f * foamThickness));
                    float3 foamN = SafeNormalize(
                        N
                        - camRight * (dFoamDx * bumpStrength)
                        - camUp * (dFoamDy * bumpStrength)
                        + microBubbleN);

                    // Distinct foam roughness: matte porous foam piles (0.80..0.84) vs wet thin filaments (0.58),
                    // contrasting sharply against liquid ocean water's mirror-like roughness (0.03..0.08).
                    float foamRoughness = lerp(0.58f, lerp(0.80f, 0.85f, storm01), foamThickness);
                    float foamAlpha = max(foamRoughness * foamRoughness, 0.16f);

                    // Broad rough GGX sun specular sheen on porous foam micro-bubbles
                    float3 foamH = SafeNormalize(mainLightDirWS + V);
                    float foamNdotV = max(dot(foamN, V), 1e-4f);
                    float foamNdotLSpec = saturate(dot(foamN, mainLightDirWS));
                    float foamNdotH = saturate(dot(foamN, foamH));
                    float foamVdotH = saturate(dot(V, foamH));
                    float foamD = OceanD_GGX(foamNdotH, foamAlpha);
                    float foamG = OceanV_SmithGGX(foamNdotV, foamNdotLSpec, foamAlpha);
                    float foamF = 0.025f + (1.0f - 0.025f) * pow(1.0f - foamVdotH, 5.0f);
                    float3 foamDirectSpec = clampedSunRad * (foamD * foamG * foamF * foamNdotLSpec * mainShadow * 0.42f * lerp(1.0f, 0.28f, storm01));

                    // Broad rough sky IBL grazing reflection on foam (reuse already-fetched skyReflLinear & skyAmbient)
                    float3 foamSkyRefl = lerp(skyReflLinear, skyAmbient, saturate(foamRoughness));
                    float foamEnvF = (0.025f + 0.18f * pow(1.0f - foamNdotV, 4.0f)) * lerp(0.55f, 0.22f, foamThickness);

                    // Non-uniform internal foam luminance + storm-wave slope sculpting:
                    // Raised wave crests & braided foam ridges gleam luminous stormy off-white while foam draped down
                    // shadowed troughs dips into cool storm slate-teal so giant storm billows keep monumental 3D volume!
                    float foamNdotL = saturate(dot(foamN, mainLightDirWS) * 0.76f + 0.24f);
                    float foamWrapBack = pow(saturate(dot(V, -mainLightDirWS) * 0.5f + 0.5f), 2.5f) * 0.10f * sunElevation * lerp(1.0f, 0.25f, storm01);
                    float stormSlopeSculpt = lerp(1.0f, lerp(0.64f, 1.18f, saturate(foamN.y * 0.68f + 0.32f)), storm01);
                    float internalMottle = lerp(0.66f, 1.12f, saturate(foamRelief * 0.62f + bubbleGrad.x * 0.38f));
                    float thick01 = smoothstep(0.08f, 0.68f, foamThickness);
                    float cavityAO = lerp(0.50f, 1.04f, thick01);
                    // Crest-style thin-lace shading: thin floating strands absorb local water color & stay low-luminance
                    // translucent rather than stark chalky white, while dense breaking cores pop luminous snow-white!
                    float3 wetThinTint = lerp(float3(0.24f, 0.44f, 0.50f), _FoamColor.rgb, 0.34f);
                    float3 stormThinTint = lerp(float3(0.26f, 0.40f, 0.38f), _FoamColor.rgb, 0.42f);
                    float3 foamTint = lerp(lerp(wetThinTint, stormThinTint, storm01), _FoamColor.rgb, thick01);
                    float3 creviceTint = lerp(float3(0.56f, 0.74f, 0.84f), float3(1.0f, 1.0f, 1.0f), thick01);
                    float thinLumaScale = lerp(0.68f, 1.04f, thick01);
                    float shadowLift = 0.58f + 0.42f * mainShadow;
                    float3 foamSkyAmbient = lerp(min(skyAmbient, 1.25f.xxx), clamp(skyAmbient, float3(0.24f, 0.30f, 0.34f), 0.78f.xxx), storm01);
                    float3 foamDiffuse = foamTint * (internalMottle * stormSlopeSculpt * thinLumaScale)
                        * (clampedSunRad * ((0.38f * foamNdotL + foamWrapBack) * shadowLift * lerp(1.0f, 0.65f, storm01))
                           + foamSkyAmbient * (0.66f * cavityAO) * creviceTint);
                    float3 foamLit = foamDiffuse + foamDirectSpec + foamSkyRefl * foamEnvF;
                    foamLit = lerp(foamLit, foamLit / (1.0f + foamLit * 0.20f), storm01);

                    // Embed thin lacy filaments into actual underlying water color & lower opacity (Crest aesthetic)
                    // while letting thick breaking wave hats & impact cores fully occlude liquid specular.
                    float3 foamPreExposed = VividApplyPreExposure(foamLit);
                    float3 localWaterEmbed = lerp(underwaterPreExposed, oceanPreExposed, 0.30f);
                    foamPreExposed = lerp(lerp(localWaterEmbed, foamPreExposed, 0.62f), foamPreExposed, thick01);
                    float foamBlend = saturate(totalFoam * lerp(0.36f, 0.98f, thick01));
                    oceanPreExposed = lerp(oceanPreExposed, foamPreExposed, foamBlend);
                }

                // -----------------------------------------------------------------
                // 7. Seamless Waterline Feather Over Pass 1 (VividOceanShoreWetness)
                //    Because Pass 1 already rendered exact full-res glossy wet rock,
                //    wet sand, and runoff foam into the color buffer, alpha-feathering
                //    Pass 2 directly over it eliminates the sharp two-tone seam right
                //    at verticalDepth == 0 without re-evaluating Pass 1 rock wash.
                // -----------------------------------------------------------------
                float edgeAlpha = (hasOpaqueGround && shoreFade < 0.999f)
                    ? saturate(shoreFade + totalFoam * shoreSurfSample.contactAlpha)
                    : 1.0f;

                // -----------------------------------------------------------------
                // 8. UE5 SkyAtmosphere Aerial Perspective, HeightFog & Volumetric Smoke
                // -----------------------------------------------------------------
                float4 envFog = VividEvaluateEnvironmentAerialPerspectiveAndFog(input.positionWS, input.positionCS.xy);
                float opaqueSurfaceWeight = lerp(1.0f, saturate(F + totalFoam + (1.0f - shallowBlend)), shallowBlend);
                float3 finalColor = oceanPreExposed * lerp(1.0f, envFog.a, opaqueSurfaceWeight) + envFog.rgb * opaqueSurfaceWeight;
                finalColor = VividApplyHeterogeneousVolumeToOpaqueRefraction(finalColor, input.positionWS, input.positionCS.xy);

                return float4(max(finalColor, 0.0f.xxx), edgeAlpha);
            }
            ENDHLSL
        }

        // Drawn explicitly at the FFT / refraction boundary, once per simulation interval.
        // Blend R = signed contact + oldR * (1 - contact) * retention.
        Pass
        {
            Name "VividOceanSandMoisture"
            Tags { "LightMode" = "VividOceanSandMoisture" }
            Cull Off
            ZWrite Off
            ZTest Always
            Blend One OneMinusSrcAlpha
            ColorMask R

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile _ VIVID_OCEAN_FFT_CASCADES
            #pragma multi_compile _ VIVID_OCEAN_SHORE_FIELD
            #pragma vertex VertSandMoisture
            #pragma fragment FragSandMoisture

            float4 _OceanSandUpdate; // previous origin XZ, sea level, elapsed ocean seconds

            float4 VertSandMoisture(uint id : SV_VertexID) : SV_POSITION
            {
                return GetFullScreenTriangleVertexPosition(id);
            }

            float4 FragSandMoisture(float4 positionCS : SV_POSITION) : SV_Target
            {
                #if defined(VIVID_OCEAN_SHORE_FIELD) && defined(VIVID_OCEAN_FFT_CASCADES)
                // The capture snaps in whole texels. World XZ wraps at the field size,
                // so a recenter only replaces the newly exposed strips.
                uint width, height;
                _OceanSandHeight.GetDimensions(width, height);
                float4 grid = _VividOceanShoreFieldParams;
                float2 uv = frac(positionCS.xy / float2(width, height) - grid.xy * grid.z);
                float2 xz = grid.xy + uv * grid.w;
                float seaLevel = _OceanSandUpdate.z;
                float h = _OceanSandHeight.SampleLevel(sampler_PointClamp, uv, 0.0f) - seaLevel;
                float3 bed = float3(xz.x, h + seaLevel, xz.y);
                float3 dx = ddx(bed);
                float3 dy = ddy(bed);
                float2 gradient = float2(dx.y, dy.y) * (width * grid.z);
                float2 previousUV = (xz - _OceanSandUpdate.xy) * grid.z;
                if (h < -0.90f || h > 0.65f)
                    return float4(0, 0, 0, 1);

                float4 field = _VividOceanShoreFieldMap.SampleLevel(sampler_PointClamp, uv, 0.0f);
                float rockWeight = OceanRockReceiver(uv, field.y);
                bool shelf = rockWeight > 0.5f;
                if (shelf ? _RockCrashWashIntensity <= 1e-3f : (_SandDryHalfLife <= 0.0f || dot(gradient, gradient) > kMaxBeachSlopeSq))
                    return float4(0, 0, 0, 1);

                float dt = _OceanSandUpdate.w;
                float drainage = OceanDrainage(xz * 0.55f, 0.0f.xx);
                float halfLife = shelf ? lerp(0.83f, 0.42f, drainage) : _SandDryHalfLife * lerp(1.20f, 0.80f, drainage);
                float retain = exp2(-dt / max(halfLife, 0.01f));
                if (any(previousUV < 0.0f) || any(previousUV >= 1.0f))
                    retain = 0.0f;
                float windSpeed;
                float2 wind = ResolveOceanWindDirection(bed, windSpeed);
                float2 outward = dot(gradient, gradient) > 0.015f ? -normalize(gradient) : -wind;
                if (shelf)
                {
                    float highest;
                    float2 downhill = OceanShelfDownhill(uv, highest);
                    outward = OceanShelfFacing(downhill, field.zw);
                }
                VividCoastalShoalingSample roller;
                float2 swellXZ;
                float waterY = OceanShoreElevation(xz, seaLevel, field.x, field.y, outward,
                    wind, windSpeed, 0.0f, roller, swellXZ);
                // Record actual overtopping on low rock, including sheltered ledges
                // with no windward bore. Never seed a shelf from procedural sand run-up.
                if (shelf)
                {
                    float submersion = smoothstep(-0.020f, 0.050f, OceanShelfHead(waterY) - h);
                    float fill = 1.0f - exp2(-10.0f * min(dt, 0.2f) * submersion);
                    return float4(-fill, 0.0f, 0.0f, 1.0f - (1.0f - fill) * retain);
                }
                float water = OceanEvaluateSwash(bed, seaLevel, waterY, field.y, roller, swellXZ, wind,
                    0.0f, dx, dy, rockWeight, true).water;
                // Count actual submersion and the thin advancing film, never the drying stain.
                float contact = max(smoothstep(-0.01f, 0.06f, waterY - h), water);
                // A long rendering gap can dry the bed, but one sampled crest must not
                // masquerade as uninterrupted immersion for the entire gap.
                float soak = 1.0f - exp2(-1.65f * min(dt, 0.2f) * contact);
                return float4(soak, 0.0f, 0.0f, 1.0f - (1.0f - soak) * retain);
                #else
                return float4(0, 0, 0, 1);
                #endif
            }
            ENDHLSL
        }

        // Coarse overtopping history used by coastal foam and distant rocks.
        // Simulates wave bore momentum climbing windward rock faces, overtopping boulder crowns/saddles,
        // branching along rock heightfield topography down leeward chutes, and splashing back into the sea.
        Pass
        {
            Name "VividOceanRockRunoff"
            Tags { "LightMode" = "VividOceanRockRunoff" }
            Cull Off
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile _ VIVID_OCEAN_FFT_CASCADES
            #pragma multi_compile _ VIVID_OCEAN_SHORE_FIELD
            #pragma vertex VertRockRunoff
            #pragma fragment FragRockRunoff

            Texture2D<float4> _OceanRockRunoffPrevious;
            float4 _OceanRockRunoffUpdate; // previous origin XZ, sea level, substep seconds (negative resets)

            float4 VertRockRunoff(uint id : SV_VertexID) : SV_POSITION
            {
                return GetFullScreenTriangleVertexPosition(id);
            }

            float4 SamplePrevRockRunoff(float2 xz)
            {
                float2 uv = (xz - _OceanRockRunoffUpdate.xy) * _VividOceanRockRunoffGrid.z;
                if (any(uv < 0.0f) || any(uv >= 1.0f))
                    return 0.0f.xxxx;
                return _OceanRockRunoffPrevious.SampleLevel(sampler_LinearClamp, uv, 0.0f);
            }

            #if defined(VIVID_OCEAN_SHORE_FIELD) && defined(VIVID_OCEAN_FFT_CASCADES)
            float SampleRockBedHeight(float2 xz)
            {
                float2 uv = (xz - _VividOceanShoreFieldParams.xy) * _VividOceanShoreFieldParams.z;
                return _OceanSandHeight.SampleLevel(sampler_LinearClamp, uv, 0.0f);
            }
            #endif

            float4 FragRockRunoff(float4 positionCS : SV_POSITION) : SV_Target
            {
                #if defined(VIVID_OCEAN_SHORE_FIELD) && defined(VIVID_OCEAN_FFT_CASCADES)
                float dt = _OceanRockRunoffUpdate.w;
                if (dt < 0.0f || _RockCrashWashIntensity <= 1e-3f || !OceanShoreWetnessEnabled())
                    return 0.0f.xxxx;

                uint width, height;
                _OceanRockRunoffPrevious.GetDimensions(width, height);
                float4 grid = _VividOceanRockRunoffGrid;
                float2 xz = grid.xy + positionCS.xy * (grid.w / float2(width, height));
                float2 fieldUV = (xz - _VividOceanShoreFieldParams.xy) * _VividOceanShoreFieldParams.z;
                float seaLevel = _OceanRockRunoffUpdate.z;

                float4 field = _VividOceanShoreFieldMap.SampleLevel(sampler_LinearClamp, fieldUV, 0.0f);
                float yC = _OceanSandHeight.SampleLevel(sampler_LinearClamp, fieldUV, 0.0f);
                float hC = yC - seaLevel;
                float maxRockY = _ShoreWetHeight * 1.55f + 0.40f;
                // Fast early-out on open ocean and high dry inland hills / sheer upper cliffs
                if (field.x > 3.6f || hC > maxRockY || hC < -4.5f)
                    return 0.0f.xxxx;

                float4 cur = SamplePrevRockRunoff(xz);
                if (dt == 0.0f)
                    return cur;

                // Smooth macro rock topography (+-0.55m matching _OceanSandHeight's 0.5m texels)
                float hR = SampleRockBedHeight(xz + float2(0.55f, 0.0f)) - seaLevel;
                float hL = SampleRockBedHeight(xz - float2(0.55f, 0.0f)) - seaLevel;
                float hU = SampleRockBedHeight(xz + float2(0.0f, 0.55f)) - seaLevel;
                float hD = SampleRockBedHeight(xz - float2(0.0f, 0.55f)) - seaLevel;
                float2 gradMacroB = float2(hR - hL, hU - hD) * (1.0f / 1.10f);
                float slopeMag = length(gradMacroB);

                // Wider +-1.65m neighborhood distinguishes steep coastal reefs/boulders from gentle flat sandy beaches.
                // NOTE: Only gate wave-bore INJECTION on rock relief (never hard-kill advected water on lower leeward
                // rock shelves whose height drops through 0.0..0.5m as overtopped water drains back into the sea!).
                float hR2 = SampleRockBedHeight(xz + float2(1.65f, 0.0f)) - seaLevel;
                float hL2 = SampleRockBedHeight(xz - float2(1.65f, 0.0f)) - seaLevel;
                float hU2 = SampleRockBedHeight(xz + float2(0.0f, 1.65f)) - seaLevel;
                float hD2 = SampleRockBedHeight(xz - float2(0.0f, 1.65f)) - seaLevel;
                float maxH2 = max(hC, max(max(hR2, hL2), max(hU2, hD2)));
                float minH2 = min(hC, min(min(hR2, hL2), min(hU2, hD2)));
                float localRelief = maxH2 - minH2;
                bool isGentleBeach = (hC > -0.45f && hC < 0.68f && localRelief < 0.62f && dot(gradMacroB, gradMacroB) < 0.14f);

                // Static world-space rock micro-topography carves realistic sub-metre chutes so overtopping water
                // naturally splits around rock knobs and converges into braided leeward drainage channels!
                float3 n1 = VividOceanGradNoise2D(xz * 0.95f + float2(3.7f, 8.1f));
                float3 n2 = VividOceanGradNoise2D(xz * 2.25f + float2(11.3f, 2.9f));
                float2 gradMicroB = n1.yz * (0.95f * 0.22f) + n2.yz * (2.25f * 0.085f);
                float2 gradB = gradMacroB + gradMicroB;

                // Sample 4 immediate neighbors first (used for BOTH wetting-front upwind velocity AND pressure/spread!)
                float4 nR = SamplePrevRockRunoff(xz + float2(0.22f, 0.0f));
                float4 nL = SamplePrevRockRunoff(xz - float2(0.22f, 0.0f));
                float4 nU = SamplePrevRockRunoff(xz + float2(0.0f, 0.22f));
                float4 nD = SamplePrevRockRunoff(xz - float2(0.0f, 0.22f));

                // Upwind wetting-front velocity: dry cells ahead of an advancing overtopping bore must pull the
                // incoming neighbor velocity, otherwise cur.ba == 0 stalls the semi-Lagrangian wetting front!
                float wInR = max(-nR.b, 0.0f) * smoothstep(0.005f, 0.04f, nR.r);
                float wInL = max( nL.b, 0.0f) * smoothstep(0.005f, 0.04f, nL.r);
                float wInU = max(-nU.a, 0.0f) * smoothstep(0.005f, 0.04f, nU.r);
                float wInD = max( nD.a, 0.0f) * smoothstep(0.005f, 0.04f, nD.r);
                float wInSum = wInR + wInL + wInU + wInD;
                float2 inflowVel = (wInSum > 1e-4f)
                    ? ((nR.ba * wInR + nL.ba * wInL + nU.ba * wInU + nD.ba * wInD) * rcp(wInSum))
                    : 0.0f.xx;
                float wetSelf = smoothstep(0.015f, 0.08f, cur.r);
                float2 traceVel = (wInSum > 1e-4f) ? lerp(inflowVel, cur.ba, wetSelf) : cur.ba;

                // 1. RK2 midpoint semi-Lagrangian advection along wetting-front-aware rock velocity field
                float stepDt = min(dt, 0.065f);
                float2 midXZ = xz - traceVel * (0.5f * stepDt);
                float4 midSample = SamplePrevRockRunoff(midXZ);
                float2 midVel = (midSample.r > 0.015f) ? midSample.ba : traceVel;
                float2 srcXZ = xz - midVel * stepDt;
                float4 adv = SamplePrevRockRunoff(srcXZ);

                // Prevent water from teleporting vertically onto elevated pier decks (~1.5m sheer jump)
                // while letting surging wave bores smoothly climb rounded 0.4..0.55m reef boulder ledges!
                float hSrc = SampleRockBedHeight(srcXZ) - seaLevel;
                float stepUp = hC - hSrc;
                float wallGate = 1.0f - smoothstep(0.58f, 1.05f, stepUp);
                adv.rg *= wallGate;

                // 2. Free-surface water pressure gradient + subtle lateral spread
                float2 gradW = float2(nR.r - nL.r, nU.r - nD.r) * (1.0f / 0.44f);
                float wLap = 0.25f * (nR.r + nL.r + nU.r + nD.r) - adv.r;
                float fLap = 0.25f * (nR.g + nL.g + nU.g + nD.g) - adv.g;
                float water = max(0.0f, adv.r + wLap * saturate(stepDt * 2.4f));
                float foam = max(0.0f, adv.g + fLap * saturate(stepDt * 1.8f));

                // 3. Shallow-film gravity + free-surface pressure acceleration + anisotropic orthogonal bed drag.
                //    Decompose velocity into downhill gravity-aligned drainage (vDown) vs parallel-to-rock / uphill
                //    wave momentum (vCrossUp). Parallel/uphill velocity experiences strong viscous bed shear drag
                //    so sideways flow halts within ~0.25-0.4s after a wave leaves, while downhill drainage continues
                //    smoothly under realistic gravity down chutes and crevices!
                float2 totalSlope = clamp(gradB + 0.42f * gradW, -2.2f.xx, 2.2f.xx);
                float uphillClimb = smoothstep(-0.06f, 0.22f, dot(adv.ba, gradMacroB));
                float effGravity = lerp(5.60f, 2.65f, uphillClimb);
                float2 slopeAccel = -effGravity * totalSlope;
                float2 velRaw = adv.ba + slopeAccel * stepDt;

                float hasSlope = smoothstep(0.06f, 0.22f, slopeMag);
                float2 downSlopeDir = (slopeMag > 1e-4f) ? (-gradMacroB * rcp(slopeMag)) : 0.0f.xx;
                float vDownScalar = max(dot(velRaw, downSlopeDir), 0.0f) * hasSlope;
                float2 vDown = downSlopeDir * vDownScalar;
                float2 vCrossUp = velRaw - vDown;

                float downFriction = lerp(2.25f, 0.95f, smoothstep(0.06f, 0.62f, water));
                float crossFriction = lerp(7.60f, 4.10f, smoothstep(0.08f, 0.75f, water));
                float2 vel = vDown * exp2(-downFriction * stepDt) + vCrossUp * exp2(-crossFriction * stepDt);
                float spd = length(vel);
                if (spd > 6.0f)
                {
                    vel *= (6.0f / spd);
                    spd = 6.0f;
                }

                // 4. Windward reef wave-bore injection (strictly when a live wave crest is physically touching the rock!)
                float3 bedWS = float3(xz.x, yC, xz.y);
                float windSpeed;
                float2 wind = ResolveOceanWindDirection(bedWS, windSpeed);
                float sheerWallMask = 1.0f - smoothstep(1.35f, 2.25f, slopeMag);
                float maxInjectY = min(1.38f, _ShoreWetHeight * 1.28f);
                [branch]
                if (!isGentleBeach && hC >= -0.35f && hC <= maxInjectY && minH2 < -0.05f && sheerWallMask > 0.02f)
                {
                    // Tight probe (0.55m..1.35m) reads the live wave right against the boulder edge rather than
                    // distant swells 3m away, preventing phantom parallel re-injection after the wave departs.
                    float2 seaXZ1 = xz - wind * 0.55f;
                    float2 seaXZ2 = xz - wind * 1.35f;
                    float4 fieldSea1 = _VividOceanShoreFieldMap.SampleLevel(sampler_LinearClamp,
                        (seaXZ1 - _VividOceanShoreFieldParams.xy) * _VividOceanShoreFieldParams.z, 0.0f);
                    float4 fieldSea2 = _VividOceanShoreFieldMap.SampleLevel(sampler_LinearClamp,
                        (seaXZ2 - _VividOceanShoreFieldParams.xy) * _VividOceanShoreFieldParams.z, 0.0f);
                    bool useFarSea = fieldSea2.y > fieldSea1.y + 0.18f;
                    float2 seaXZ = useFarSea ? seaXZ2 : seaXZ1;
                    float4 fieldSea = useFarSea ? fieldSea2 : fieldSea1;
                    float reefSea = (_CoastalRefractionStrength > 1e-3f && _CoastalBreakerAmplitude > 1e-4f && _ShoalingDepth > 0.1f)
                        ? OceanReefFoamWeight(fieldSea.y, fieldSea.x)
                        : smoothstep(0.35f, 1.0f, fieldSea.y);

                    if (reefSea > 0.04f)
                    {
                        // Require a genuine sloping windward rock ramp (never teleport-inject wave bores onto flat decks)
                        float rampSlopeGate = smoothstep(0.12f, 0.28f, slopeMag);
                        float2 uphillDir = (slopeMag > 0.12f) ? (gradMacroB * rcp(slopeMag)) : 0.0f.xx;
                        // Strictly windward & rounded windward shoulders (zero injection on leeward back slope!)
                        float windwardFacing = smoothstep(-0.05f, 0.42f, dot(uphillDir, wind)) * rampSlopeGate;

                        if (windwardFacing > 0.01f)
                        {
                            VividCoastalShoalingSample roller;
                            float2 swellXZ;
                            float2 seaOutward = (dot(fieldSea.zw, fieldSea.zw) > 1e-4f)
                                ? normalize(fieldSea.zw)
                                : -wind;
                            float waveY = OceanShoreElevation(seaXZ, seaLevel, fieldSea.x, fieldSea.y, seaOutward,
                                wind, windSpeed, 0.0f, roller, swellXZ);

                            // Remove broad static offset when reefContact.y == 0 so injection shuts off cleanly once crest passes
                            float surgeReach = max(waveY, 0.0f) + (0.16f + 0.96f * roller.reefContact.y) * _ShoreWetHeight;
                            float submerge = smoothstep(-0.14f, 0.24f, surgeReach - hC);
                            float liveCrest = smoothstep(-0.04f, 0.36f, waveY - hC * 0.65f) * smoothstep(0.05f, 0.35f, waveY);
                            float strike = saturate(max(roller.reefContact.y * 1.35f, liveCrest * 0.85f));
                            float injectMask = submerge * strike * windwardFacing * sheerWallMask
                                * smoothstep(0.04f, 0.28f, reefSea) * saturate(_RockCrashWashIntensity);

                            if (injectMask > 0.01f)
                            {
                                float targetWater = (0.42f + 1.32f * injectMask) * (0.76f + 0.48f * n1.x);
                                // Keep entrained foam airy (clear glossy water carries lacy white foam veins, not opaque snow)
                                float targetFoam = saturate(injectMask * (0.46f + 0.42f * n2.x));
                                float boreSpeed = lerp(2.4f, 4.8f, saturate(strike * 0.80f + 0.22f * _WaveHeightScale));
                                // Blend incident wave push toward local uphill ramp direction so flanks don't receive pure sideways jets
                                float2 rawPush = lerp(wind, uphillDir, 0.35f * rampSlopeGate);
                                float pushLen = length(rawPush);
                                float2 pushDir = (pushLen > 1e-4f) ? (rawPush * rcp(pushLen)) : wind;
                                float2 boreVel = pushDir * boreSpeed;
                                float injectRate = 1.0f - exp2(-stepDt * 20.0f * injectMask);

                                water = max(water, lerp(water, targetWater, injectRate));
                                foam = max(foam, lerp(foam, targetFoam, injectRate));
                                vel = lerp(vel, boreVel, injectRate * 0.90f);
                                spd = length(vel);
                            }
                        }
                    }
                }

                // 5. Cascade aeration on steep draining chutes + drainage/splashdown absorption
                if (hC >= -0.12f)
                {
                    float cascade = smoothstep(0.28f, 0.78f, slopeMag) * smoothstep(0.95f, 2.40f, spd)
                        * smoothstep(0.10f, 0.50f, water);
                    foam = max(foam, saturate(foam + cascade * stepDt * 0.72f));

                    float waterDecay = lerp(0.68f, 0.28f, smoothstep(0.07f, 0.62f, water));
                    float foamDecay = lerp(0.95f, 0.45f, smoothstep(0.09f, 0.62f, foam)) * max(_RockRunoffFoamDecayScale, 0.1f);
                    water *= exp2(-stepDt * waterDecay);
                    foam *= exp2(-stepDt * foamDecay);
                }
                else
                {
                    // Waterline splashdown skirt: carries outgoing flux ~1m into adjacent sea cells for FragShoreFoam
                    water *= exp2(-stepDt * 3.4f);
                    foam *= exp2(-stepDt * 2.4f);
                }

                if (water < 0.002f && foam < 0.002f)
                    return 0.0f.xxxx;

                return float4(min(water, 2.5f), min(foam, 1.5f), vel.x, vel.y);
                #else
                return 0.0f.xxxx;
                #endif
            }
            ENDHLSL
        }

        Pass
        {
            Name "VividOceanRockFilm"
            Tags { "LightMode" = "VividOceanRockFilm" }
            Cull Off
            ZWrite Off
            ZTest Always

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile _ VIVID_OCEAN_FFT_CASCADES
            #pragma multi_compile _ VIVID_OCEAN_SHORE_FIELD
            #pragma vertex VertRockFilm
            #pragma fragment FragRockFilm

            Texture2D<float4> _OceanRockFilmPrevious;
            float4 _OceanRockFilmUpdate; // offset into previous grid (texels), sea level, dt

            float4 VertRockFilm(uint id : SV_VertexID) : SV_POSITION
            {
                return GetFullScreenTriangleVertexPosition(id);
            }

            float4 RockFilmCell(int2 p, int2 size)
            {
                if (any(p < 0) || any(p >= size))
                    return 0.0f.xxxx;
                return _OceanRockFilmPrevious.Load(int3(p, 0));
            }

            // An edge uses the same donor fraction on either side. A thin film
            // cannot cross a step unless its depth or kinetic head clears it.
            float RockFilmOut(float4 donor, float rise, float speed, float headDrop, float dtOverDx)
            {
                float forward = max(speed, 0.0f);
                float head = donor.r + forward * forward * (0.5f / 9.81f);
                float passable = 1.0f - smoothstep(head, head + 0.028f, rise);
                float spill = min(0.24f, 2.0f * sqrt(max(headDrop, 0.0f)));
                // Limit all four outgoing faces together, including the worst
                // case spill on every face. Never drain more than the donor owns.
                float courant = min(dtOverDx, 0.96f / (dot(abs(donor.ba), 1.0f.xx) + 4.0f * 0.24f));
                return (forward + spill) * courant * passable;
            }

            float4 RockFilmFlux(float4 a, float4 b, float rise, float2 n, float dtOverDx)
            {
                float drop = a.r - b.r - rise;
                float fromA = RockFilmOut(a, rise, dot(a.ba, n), drop, dtOverDx);
                float fromB = RockFilmOut(b, -rise, -dot(b.ba, n), -drop, dtOverDx);
                return float4(b.rg, b.ba * b.r) * fromB - float4(a.rg, a.ba * a.r) * fromA;
            }

            float4 FragRockFilm(float4 positionCS : SV_POSITION) : SV_Target
            {
                #if defined(VIVID_OCEAN_SHORE_FIELD) && defined(VIVID_OCEAN_FFT_CASCADES)
                if (!OceanShoreWetnessEnabled() || _RockCrashWashIntensity <= 1e-3f)
                    return 0.0f.xxxx;

                uint width, height;
                _OceanRockBed.GetDimensions(width, height);
                int2 size = int2(width, height);
                int2 p = int2(positionCS.xy);
                int2 old = p + int2(_OceanRockFilmUpdate.xy);
                float sea = _OceanRockFilmUpdate.z;
                float dt = _OceanRockFilmUpdate.w;
                float dx = _OceanRockFilmGrid.w / width;
                float2 xz = _OceanRockFilmGrid.xy + positionCS.xy * dx;
                float bed = _OceanRockBed.Load(int3(p, 0));
                float h = bed - sea;
                if (h < -0.32f || h > 1.55f * _ShoreWetHeight + 0.35f || any(p < 1) || any(p >= size - 1))
                    return 0.0f.xxxx;
                float2 uv = (xz - _VividOceanShoreFieldParams.xy) * _VividOceanShoreFieldParams.z;
                float4 field = _VividOceanShoreFieldMap.SampleLevel(sampler_LinearClamp, uv, 0.0f);
                if (field.x > 3.5f)
                    return 0.0f.xxxx;
                float4 c = RockFilmCell(old, size);
                if (dt <= 0.0f)
                    return c;

                const int2 x = int2(1, 0), z = int2(0, 1);
                float4 r = RockFilmCell(old + x, size);
                float4 l = RockFilmCell(old - x, size);
                float4 u = RockFilmCell(old + z, size);
                float4 d = RockFilmCell(old - z, size);
                float4 rise = float4(_OceanRockBed.Load(int3(p + x, 0)), _OceanRockBed.Load(int3(p - x, 0)),
                                     _OceanRockBed.Load(int3(p + z, 0)), _OceanRockBed.Load(int3(p - z, 0))) - bed;
                float4 q = float4(c.rg, c.ba * c.r);
                q += RockFilmFlux(c, r, rise.x,  x, dt / dx);
                q += RockFilmFlux(c, l, rise.y, -x, dt / dx);
                q += RockFilmFlux(c, u, rise.z,  z, dt / dx);
                q += RockFilmFlux(c, d, rise.w, -z, dt / dx);

                // Free-surface pressure and gravity along the actual mesh. Limit
                // the slope contribution of a drop into open sea or a high step.
                float4 surface = clamp(rise + float4(r.r, l.r, u.r, d.r) - c.r, -dx, dx);
                float2 slope = (surface.xz - surface.yw) * (0.5f / dx);
                float2 v = q.ba / max(q.r, 0.0001f);
                v -= (9.81f * dt) * slope / (1.0f + dot(slope, slope));
                v *= exp2(-dt * lerp(2.65f, 0.62f, smoothstep(0.001f, 0.035f, q.r)));
                q.ba = q.r * v;

                // Only the shore-facing toe admits new water. Higher cells must
                // receive it across an edge, even at the peak of the breaker.
                [branch]
                if (h < 0.27f && h > -0.24f && _WaveHeightScale > 1e-4f)
                {
                    float highest;
                    float2 downhill = OceanShelfDownhill(uv, highest);
                    float2 outward = OceanShelfFacing(downhill, field.zw);
                    float windSpeed;
                    float2 wind = ResolveOceanWindDirection(float3(xz.x, bed, xz.y), windSpeed);
                    float front = smoothstep(-0.15f, 0.65f, -dot(outward, wind));
                    float rock = max(OceanRockReceiver(uv, field.y), smoothstep(0.30f, 0.68f, length(downhill)));
                    float2 toe = xz + outward * 0.48f;
                    float seaBed = _OceanRockBed.SampleLevel(sampler_LinearClamp, (toe - _OceanRockFilmGrid.xy) * _OceanRockFilmGrid.z, 0);
                    // Water wrapping round a boulder can still push up the lee
                    // side of a low lip. It has less head and follows the toe.
                    float inlet = lerp(0.44f, 1.0f, front) * rock * (1.0f - smoothstep(-0.12f, 0.045f, seaBed - sea))
                        * smoothstep(-0.24f, -0.035f, h) * (1.0f - smoothstep(0.04f, lerp(0.12f, 0.27f, front), h));
                    [branch]
                    if (inlet > 1e-3f && bed <= highest + 0.48f)
                    {
                        VividCoastalShoalingSample roller;
                        float2 swell;
                        float wave = OceanShoreElevation(xz, sea, field.x, field.y, outward, wind, windSpeed, 0.0f, roller, swell);
                        float head = OceanShelfHead(wave) - h;
                        float wet = smoothstep(0.0f, 0.09f, head) * smoothstep(0.015f, 0.18f, wave);
                        float impact = saturate(roller.reefContact.y + max(wave, 0.0f) * 1.5f);
                        float fill = 1.0f - exp2(-dt * 28.0f * wet * inlet * _RockCrashWashIntensity);
                        float incoming = max(min(head * 0.48f, 0.065f + 0.075f * impact) - q.r, 0.0f) * fill;
                        float2 push = normalize(front * wind - outward * lerp(1.0f, 0.75f, front));
                        float runup = lerp(0.09f, 0.55f, front) * impact * _ShoreWetHeight;
                        float speed = min(4.65f, sqrt(19.62f * max(0.0f, head + runup)));
                        q += float4(1.0f, 0.36f + 0.50f * impact, push * speed) * incoming;
                    }
                }

                if (q.r < 0.00008f)
                    return 0.0f.xxxx;
                v = q.ba / q.r;
                v *= min(1.0f, 4.8f / max(length(v), 1e-4f));
                // Water returning below the tide line leaves this solver. The
                // separate surface simulation already owns splashback there.
                float sink = 1.0f - smoothstep(-0.26f, -0.025f, h);
                float drain = lerp(1.65f, 0.34f, smoothstep(0.001f, 0.015f, q.r)) + 18.0f * sink;
                float water = min(q.r, 0.30f) * exp2(-dt * drain);
                // Small falls keep bubbles alive in moving channels. No new
                // source on dry cells or in pools after the current stalls.
                float fall = smoothstep(0.08f, 0.70f, -dot(v, slope)) * smoothstep(0.001f, 0.009f, water);
                float air = saturate(q.g / q.r);
                air += (1.0f - air) * (1.0f - exp2(-dt * fall * 0.72f));
                float decay = lerp(0.94f, 0.57f, fall) * max(_RockRunoffFoamDecayScale, 0.1f);
                float foam = air * water * exp2(-dt * decay);
                return float4(water, foam, v);
                #else
                return 0.0f.xxxx;
                #endif
            }
            ENDHLSL
        }
    }

    FallBack Off
}
