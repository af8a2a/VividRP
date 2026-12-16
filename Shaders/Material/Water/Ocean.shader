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
        _WhitecapThreshold ("Whitecap Jacobian Threshold", Range(-0.5, 1.0)) = 0.38
        _WhitecapIntensity ("Deep-Sea Whitecaps Intensity", Range(0.0, 2.5)) = 0.88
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
        _LocalWakeScale ("VividShallowWater Wake Coupling", Range(0.0, 2.0)) = 1.0
        _StormFoamIntensity ("Storm Giant-Wave Foam Boost", Range(0.0, 1.5)) = 0.0
        _StormCrestJadeGlow ("Storm Thin-Crest Jade Glow", Range(0.0, 2.0)) = 1.0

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
                float _WindStreakIntensity;
                float _ShoreSurfDepth;
                float _ShoreSurfSpeed;
                float _ShoreSurfIntensity;
                float _ShoreFoamMode;
                float _ShoreFoamTileScale;
                float _ShoreFoamFlowSpeed;
                float _ShoreFoamDistortion;
                float _ShoreFoamContrast;
                float _LocalWakeScale;
                float _StormFoamIntensity;
                float _StormCrestJadeGlow;
                float _DebugMode;
            CBUFFER_END

            TEXTURE2D(_DetailNormalMap);
            SAMPLER(sampler_DetailNormalMap);
            TEXTURE2D(_ShoreFoamMaskMap);
            SAMPLER(sampler_ShoreFoamMaskMap);
            TEXTURE2D(_ShoreFoamRampMap);
            SAMPLER(sampler_ShoreFoamRampMap);

            // Global resources bound by ForwardRefractionPass
            Texture2D<float4> _OpaqueColorPyramid;
            Texture2D<float> _OpaqueDepthTexture;
            Texture2D<float> _DirectionalShadowTexture;

            float4 _RefractionScreenSize; // (width, height, 1/width, 1/height)
            float _OpaqueColorPyramidMaxMip;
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
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            WetVaryings VertCoastalWetness(Attributes input)
            {
                WetVaryings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                float3 posWS = TransformObjectToWorld(input.positionOS);
                o.seaLevelY = posWS.y;
                // Offset proxy surface well below lowest wave trough so ZTest Greater covers wet rock & exposed beach troughs
                posWS.y -= 2.8f;
                o.positionCS = TransformWorldToHClip(posWS);
                return o;
            }

            float3 ReconstructRockNormalFromDepth(float2 screenUV, float3 centerWS, float centerDepth, float3 V)
            {
                float2 texel = _RefractionScreenSize.zw;
                float dR = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV + float2(texel.x, 0.0f), 0).r;
                float dL = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV - float2(texel.x, 0.0f), 0).r;
                float dU = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV + float2(0.0f, texel.y), 0).r;
                float dD = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV - float2(0.0f, texel.y), 0).r;

                float3 pX = (abs(dR - centerDepth) < abs(dL - centerDepth))
                    ? (ComputeWorldSpacePosition(screenUV + float2(texel.x, 0.0f), dR, UNITY_MATRIX_I_VP) - centerWS)
                    : (centerWS - ComputeWorldSpacePosition(screenUV - float2(texel.x, 0.0f), dL, UNITY_MATRIX_I_VP));
                float3 pY = (abs(dU - centerDepth) < abs(dD - centerDepth))
                    ? (ComputeWorldSpacePosition(screenUV + float2(0.0f, texel.y), dU, UNITY_MATRIX_I_VP) - centerWS)
                    : (centerWS - ComputeWorldSpacePosition(screenUV - float2(0.0f, texel.y), dD, UNITY_MATRIX_I_VP));

                float3 n = SafeNormalize(cross(pY, pX));
                if (dot(n, V) < 0.0f)
                    n = -n;
                return n;
            }

            float4 FragCoastalWetness(WetVaryings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);

                if (_ShoreWetHeight <= 1e-3f || (_WetShoreDarkening <= 1e-3f && _ShoreWetGlossiness <= 1e-3f))
                    discard;
                if (_WorldSpaceCameraPos.y < input.seaLevelY + 0.04f)
                    discard;

                uint2 pixelCoord = (uint2)input.positionCS.xy;
                float2 screenUV = (float2(pixelCoord) + 0.5f) * _RefractionScreenSize.zw;
                float rawDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV, 0).r;
                if (rawDepth == UNITY_RAW_FAR_CLIP_VALUE)
                    discard;

                float3 rockWS = ComputeWorldSpacePosition(screenUV, rawDepth, UNITY_MATRIX_I_VP);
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

                float windSpeed;
                float2 windDir = ResolveOceanWindDirection(rockWS, windSpeed);

                // World-space 2D JFA coastal shore field gates wetness strictly to coastline rocks & exposed beach seabed:
                //   - Steep coastal rocks/sea stacks stay wet within 2.4m of the JFA shoreline seed
                //   - Gently sloping beach seabed exposed during deep receding wave troughs (even 5-8m seaward of y=0)
                //     sits right on the seabed height (heightAboveSea + sfDepthRock ~= 0), whereas floating vessels in
                //     deeper water sit well above the seabed and remain 100% dry!
                float shoreProximity = 1.0f;
                float sfDistRock = 0.0f;
                float sfDepthRock = 0.0f;
                float2 sfNormalRock = -windDir;
                #if defined(VIVID_OCEAN_SHORE_FIELD)
                {
                    if (VividOceanTrySampleShoreField(rockWS.xz, sfDistRock, sfDepthRock, sfNormalRock))
                    {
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

                float3 V = toCam * rcp(max(camDist, 1e-5f));
                float3 rockN = ReconstructRockNormalFromDepth(screenUV, rockWS, rawDepth, V);
                float NdotV = max(dot(rockN, V), 0.04f);

                // Use pixel-accurate horizontal rock face normal for windward vs leeward wave-splash reach!
                // (Inside dry land the JFA gradient is zero, whereas rockN.xz gives the true 3D cliff orientation.)
                float rockHorizLen = length(rockN.xz);
                float2 rockOutwardXZ = (rockHorizLen > 0.12f) ? (rockN.xz * rcp(rockHorizLen)) : -windDir;
                float cosHit = dot(-rockOutwardXZ, windDir);
                float windwardSplash = lerp(0.72f, 1.38f, smoothstep(-0.45f, 0.65f, cosHit));

                // Exact live ocean surface elevation at rockWS.xz (identical to Pass 2 VertOcean + 1-step Lagrangian
                // horizontal chop inversion + coastal shoaling) so rock-face foam & wetness lock 1-to-1 to live waves!
                float windAmpBoost = 1.0f + saturate((windSpeed - 2.0f) * 0.06f) * _WindCoupling;
                float effWaveScale = _WaveHeightScale * windAmpBoost;
                float3 seaPlanePos = float3(rockWS.x, input.seaLevelY, rockWS.z);

                VividOceanWaveSample wInit = VividSampleOceanWaves(
                    seaPlanePos, _Time.y, camDist, windDir, effWaveScale, _WaveChoppiness, _WaveSpeed, _WhitecapThreshold, false);

                VividCoastalShoalingSample cShore;
                cShore.displacementWS = 0.0f.xxx;
                cShore.slopeXZ = 0.0f.xx;
                cShore.openSeaAttenY = 1.0f;
                cShore.openSeaAttenXZ = 1.0f;
                cShore.breakingEnergy = 0.0f;
                cShore.swashRunup = 0.0f;
                #if defined(VIVID_OCEAN_SHORE_FIELD)
                if (_CoastalRefractionStrength > 1e-3f && _ShoalingDepth > 0.1f)
                {
                    cShore = VividEvaluateCoastalShoalingWaves(
                        rockWS.xz, sfDistRock, sfDepthRock, rockOutwardXZ, windDir, _Time.y,
                        effWaveScale, _CoastalRefractionStrength, _CoastalBreakerAmplitude, _CoastalBreakerWavelength, _ShoalingDepth, false);
                }
                #endif

                float2 invXZ = rockWS.xz - wInit.displacementWS.xz * cShore.openSeaAttenXZ - cShore.displacementWS.xz;
                VividOceanWaveSample wExact = VividSampleOceanWaves(
                    float3(invXZ.x, input.seaLevelY, invXZ.y), _Time.y, camDist, windDir, effWaveScale, _WaveChoppiness, _WaveSpeed, _WhitecapThreshold, false);

                float exactWaveY = wExact.displacementWS.y * cShore.openSeaAttenY + cShore.displacementWS.y;
                float hAboveLiveWater = heightAboveSea - exactWaveY;

                // Organic vertical drip streaks on cliffs + sweeping curved swash scallops on sandy beaches
                float macroCoast = VividOceanGradNoise2D(rockWS.xz * 0.14f).x;
                float beachScallop = VividOceanGradNoise2D(rockWS.xz * 0.34f + float2(5.2f, 2.9f)).x * 0.65f
                                   + VividOceanGradNoise2D(rockWS.xz * 0.85f + float2(11.3f, 4.7f)).x * 0.35f;
                float dripStreak = VividOceanGradNoise2D(float2((rockWS.x - rockWS.z) * 1.45f, heightAboveSea * 0.35f)).x * 0.52f
                                 + VividOceanGradNoise2D(rockWS.xz * 2.85f + float2(3.7f, 8.1f)).x * 0.32f
                                 + VividOceanGradNoise2D(rockWS.xz * 6.20f + float2(11.3f, 4.7f)).x * 0.16f;

                // Adapt tidal envelope & drying transition continuously between gentle sandy beaches (steepness ~ 0)
                // and steep coastal basalt cliffs/boulders (steepness ~ 1):
                //   - Steep cliffs keep dramatic splash height & crisp capillary tide-line
                //   - Gentle sandy beaches get a realistic swash run-up height with a wide, silky-smooth drying gradient!
                float surfaceSteepness = smoothstep(0.15f, 0.62f, rockHorizLen);
                float patternMix = lerp(beachScallop, dripStreak, surfaceSteepness);
                float waveHighEnvelope = max(exactWaveY * lerp(0.55f, 0.65f, surfaceSteepness), 0.0f);
                float slopeReachScale = lerp(0.54f, 1.0f, surfaceSteepness);
                float wetTopY = waveHighEnvelope + _ShoreWetHeight * slopeReachScale * windwardSplash * lerp(0.76f, 1.24f, patternMix);

                // On beaches, fade smoothly across the full swash width (zero abrupt tide step);
                // on vertical cliffs, keep a crisper capillary meniscus near the upper splash line.
                float fadeStartFrac = lerp(-0.18f, 0.66f, surfaceSteepness);
                float upperFade = 1.0f - smoothstep(wetTopY * fadeStartFrac, max(wetTopY, 0.10f), heightAboveSea);
                upperFade = lerp(upperFade * upperFade * (1.35f - 0.35f * upperFade), upperFade, surfaceSteepness);
                float lowerFade = smoothstep(-2.60f, -2.15f, heightAboveSea);
                float wetness = saturate(upperFade * lowerFade * shoreProximity * distFade);
                if (wetness <= 1e-3f)
                    discard;

                // Active glistening water film is thickest right behind the live receding wave edge (hAboveLiveWater <= 0..0.35m)
                float filmReach = max(_ShoreWetHeight * lerp(0.42f, 0.95f, surfaceSteepness), 0.14f);
                float activeFilm = saturate(1.0f - smoothstep(-0.08f, filmReach, hAboveLiveWater));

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
                    ? VividSampleDirectionalVSMWorldSpace(rockWS, rockN, 1.25f)
                    : 1.0f;

                float3 rockBg = max(_OpaqueColorPyramid.SampleLevel(sampler_PointClamp, screenUV, 0).rgb, 0.0f.xxx);

                // 1. Porous wet darkening & exposure-invariant saturation boost (water-filled pores increase light trapping)
                //    Gentle porous coral sand darkens softly (~32-38%) to match Pass 2 waterline continuously; steep wet basalt deepens further.
                float wetDarkStrength = lerp(1.00f, 1.62f, surfaceSteepness);
                float darkFactor = lerp(1.0f, max(1.0f - _WetShoreDarkening * wetDarkStrength, 0.28f), wetness);
                float rockLuma = dot(rockBg, float3(0.2126f, 0.7152f, 0.0722f));
                float3 saturatedBg = max(lerp(rockLuma.xxx, rockBg, lerp(1.0f, lerp(1.18f, 1.38f, surfaceSteepness), wetness)), 0.0f.xxx);
                float3 wetBase = lerp(rockBg, saturatedBg * darkFactor, wetness);

                // 2. Glossy thin-water-film dielectric Fresnel sky reflection & sparkling sun specular sheen
                float wetRough = lerp(0.40f, 0.16f, activeFilm);
                float wetAlpha = max(wetRough * wetRough, 0.022f);
                float wetF = min(VividWaterFresnelDielectric(NdotV, max(_WaterIOR, 1.1f)), 0.62f);

                float3 wetR = reflect(-V, rockN);
                wetR.y = max(wetR.y, 0.02f);
                float3 skyReflPreExposed = VividApplyPreExposure(EvaluateOceanSkyEnvironment(normalize(wetR), wetRough, mainLightDirWS, mainLightRadiance));

                float3 wetSpecPreExposed = 0.0f.xxx;
                float NdotL = dot(rockN, mainLightDirWS);
                if (NdotL > 0.0f && rockShadow > 1e-3f)
                {
                    float3 H = SafeNormalize(V + mainLightDirWS);
                    float NdotH = saturate(dot(rockN, H));
                    float VdotH = saturate(dot(V, H));
                    float Fspec = VividWaterFresnelDielectric(VdotH, max(_WaterIOR, 1.1f));
                    float specVal = OceanD_GGX(NdotH, wetAlpha) * OceanV_SmithGGX(NdotV, NdotL, wetAlpha) * Fspec * NdotL;
                    float stormDamp = lerp(1.0f, 0.22f, saturate(max(_StormFoamIntensity, _VividOceanStormParams.x)));
                    wetSpecPreExposed = VividApplyPreExposure(min(mainLightRadiance, 4.5f.xxx) * (specVal * rockShadow * stormDamp));
                }

                // Attenuate added wet reflection by atmospheric transmittance (rockBg already includes aerial perspective)
                float fogTrans = VividEvaluateEnvironmentAerialPerspectiveAndFog(rockWS, input.positionCS.xy).a;
                float sheenWeight = saturate(_ShoreWetGlossiness) * wetness * (0.40f + 0.60f * activeFilm) * fogTrans;
                float3 wetResult = wetBase + (skyReflPreExposed * (wetF * 0.42f) + wetSpecPreExposed * 0.55f) * sheenWeight;

                // 3. Distance-Field Rock-Face Wave-Crash Up-Wash & Gravity Backwash Foam Veins
                //    Synchronizes with live FFT swell crests arriving at the rock wall:
                //      - Up-Wash: frothy white surf surges up windward cliff walls as wave crests slam in
                //      - Backwash: gravity-draining lacy foam veins stream downward along -Y as waves recede
                float rockWashAlpha = 0.0f;
                if (_RockCrashWashIntensity > 1e-3f && camDist < 140.0f)
                {
                    float windwardFace = smoothstep(-0.32f, 0.72f, cosHit);
                    float rockSteepness = smoothstep(0.18f, 0.85f, rockHorizLen);
                    // Real wave-crest surge factor from exact live ocean elevation + coastal run-up (no fake sine clock!)
                    float liveCrestEnergy = saturate((exactWaveY + 0.25f) * 0.95f + cShore.swashRunup * 0.35f);
                    float lobeBreakup = VividOceanGradNoise2D(rockWS.xz * 0.72f + float2(2.3f, 7.1f)).x;

                    // Tight surge reach right above exactWaveY: taller during high crests, low delicate lace on troughs
                    float washReachY = _ShoreWetHeight * lerp(0.22f, 0.68f, windwardFace)
                        * lerp(0.62f, 1.15f, rockSteepness)
                        * lerp(0.32f, 1.05f, liveCrestEnergy)
                        * lerp(0.45f, 1.38f, dripStreak * 0.60f + lobeBreakup * 0.40f);

                    if (hAboveLiveWater < washReachY && washReachY > 0.05f)
                    {
                        float hNorm = saturate(hAboveLiveWater / max(washReachY, 0.05f));

                        // Distortion-free cylindrical/triplanar wrap coordinate along rock contour + gravity-draining Y
                        float2 rockTangentXZ = float2(-rockOutwardXZ.y, rockOutwardXZ.x);
                        float wrapArc = dot(rockWS.xz, rockTangentXZ) + macroCoast * 2.4f;
                        // Positive +time on heightAboveSea visually streams foam DOWNWARD (-Y) under gravity!
                        float drainScroll = _Time.y * (0.48f + 0.32f * rockSteepness);

                        float2 washUV0 = float2(wrapArc * 0.42f, heightAboveSea * 0.68f + drainScroll * 0.42f);
                        float2 washUV1 = float2(wrapArc * 0.96f + 1.7f, heightAboveSea * 0.46f + drainScroll * 0.78f);
                        float4 texMask0 = SAMPLE_TEXTURE2D_LOD(_ShoreFoamMaskMap, sampler_LinearRepeat, washUV0, 0.0f);
                        float4 texMask1 = SAMPLE_TEXTURE2D_LOD(_ShoreFoamMaskMap, sampler_LinearRepeat, washUV1, 0.0f);

                        // Procedural lacy rock-wash veins guarantee crisp bubbly filaments even without mask texture
                        float nMacro = VividOceanGradNoise2D(float2(wrapArc * 1.35f, heightAboveSea * 1.65f + drainScroll * 0.95f)).x;
                        float nFine  = VividOceanGradNoise2D(float2(wrapArc * 3.30f + nMacro * 1.25f, heightAboveSea * 2.05f + drainScroll * 1.50f)).x;
                        float procRunnel = saturate(1.0f - abs(nFine * 2.0f - 1.0f) * 2.6f) * smoothstep(0.28f, 0.78f, nMacro);
                        float texRunnel = max(texMask0.g * 0.88f + texMask1.r * 0.68f, texMask0.b * 0.52f);
                        float lacePattern = saturate(max(texRunnel * 1.15f, procRunnel * 0.94f));

                        // Layer A: Delicate porous waterline lip (strictly 0..24cm above exactWaveY; NO solid opaque white block!)
                        float lipHeight = clamp(washReachY * 0.32f, 0.06f, 0.24f);
                        float lipBand = 1.0f - smoothstep(0.0f, lipHeight, max(hAboveLiveWater, 0.0f));
                        float lipCov = smoothstep(0.46f, 0.80f, lacePattern * 1.04f + lipBand * 0.22f + nMacro * 0.14f)
                            * lipBand * (0.42f + 0.58f * liveCrestEnergy);

                        // Layer B: Lacy gravity-draining backwash veins streaming down wet rock toward exactWaveY
                        float veinBand = 1.0f - smoothstep(0.08f, 0.98f, hNorm);
                        float veinCov = smoothstep(0.46f, 0.78f, lacePattern * 1.02f + (1.0f - hNorm) * 0.16f)
                            * veinBand * (0.38f + 0.62f * liveCrestEnergy);

                        float washDistFade = 1.0f - smoothstep(75.0f, 140.0f, camDist);
                        float washDensity = saturate(max(lipCov * 0.88f, veinCov * 0.78f) * _RockCrashWashIntensity * shoreProximity * washDistFade * lerp(0.32f, 1.0f, windwardFace));

                        if (washDensity > 1e-3f)
                        {
                            // Match Pass 2 Ocean.shader porous foam lighting so sea-surface foam & rock-face foam blend seamlessly
                            float3 skyAmb = EvaluateOceanSkyEnvironment(float3(0.0f, 1.0f, 0.0f), 0.92f, mainLightDirWS, mainLightRadiance);
                            float foamNdotL = saturate(dot(rockN, mainLightDirWS) * 0.76f + 0.24f);
                            float3 clampedSun = min(mainLightRadiance, 4.5f.xxx);
                            float storm01 = saturate(max(_StormFoamIntensity, _VividOceanStormParams.x));
                            float shadowLift = 0.54f + 0.46f * rockShadow;
                            float internalMottle = lerp(0.72f, 1.08f, saturate(lacePattern * 0.65f + nFine * 0.35f));
                            float3 washFoamLit = _FoamColor.rgb * internalMottle
                                * (clampedSun * (0.36f * foamNdotL * shadowLift * lerp(1.0f, 0.62f, storm01))
                                   + min(skyAmb, 1.25f.xxx) * 0.62f);
                            float3 washPreExposed = VividApplyPreExposure(washFoamLit);
                            float washBlend = saturate(washDensity * 0.86f) * fogTrans;
                            wetResult = lerp(wetResult, washPreExposed, washBlend);
                            rockWashAlpha = washBlend;
                        }
                    }
                }

                return float4(max(wetResult, 0.0f.xxx), saturate(max(wetness * 0.98f, rockWashAlpha)));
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
            Blend One Zero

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
            float4 TraceOceanSSR(
                float3 posWS,
                float3 R,
                float perceptualRoughness,
                float camDist,
                uint2 pixelCoord)
            {
                // P0 Early-Cull: skip all depth taps when SSR is disabled, grazing downward, too rough, or far open horizon
                if (_SSRStrength <= 1e-3f || R.y < -0.10f || perceptualRoughness > 0.48f || camDist > 135.0f)
                    return 0.0f.xxxx;

                float roughFade = saturate(1.0f - perceptualRoughness * 1.8f);
                float horizonSsrFade = 1.0f - smoothstep(95.0f, 135.0f, camDist);
                if (roughFade * horizonSsrFade <= 1e-3f)
                    return 0.0f.xxxx;

                float3 V = SafeNormalize(GetWorldSpaceCameraViewDir(posWS));
                float facingFade = saturate(1.0f - saturate(dot(R, V) * 1.45f - 0.15f));
                if (facingFade <= 1e-3f)
                    return 0.0f.xxxx;

                // Adaptive step count: 16 crisp steps near vessels/cliffs (<42m), 10 steps mid-field (42..135m)
                int stepCount = (camDist < 42.0f) ? 16 : 10;
                float invSteps = rcp((float)stepCount);
                float maxDist = max(_SSRMaxDistance, 2.0f);
                float thickness = max(_SSRThickness, 0.05f);
                float jitter = frac(52.9829189f * frac(dot(float2(pixelCoord), float2(0.06711056f, 0.00583715f))));

                float prevT = 0.0f;

                [loop]
                for (int i = 1; i <= stepCount; i++)
                {
                    float fracStep = ((float)i - 0.5f + (jitter - 0.5f) * 0.85f) * invSteps;
                    float t = maxDist * (fracStep * fracStep * 0.78f + fracStep * 0.22f);
                    float3 sampleWS = posWS + R * t;

                    float rayViewZ;
                    float2 uv = OceanWorldToScreenUV(sampleWS, rayViewZ);
                    if (any(uv < 0.004f) || any(uv > 0.996f))
                        break;

                    float rawDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, uv, 0).r;
                    if (rawDepth == UNITY_RAW_FAR_CLIP_VALUE)
                    {
                        prevT = t;
                        continue;
                    }

                    float sceneViewZ = LinearEyeDepth(rawDepth, _ZBufferParams);
                    float depthDiff = rayViewZ - sceneViewZ;
                    float adaptiveThickness = thickness + t * 0.055f;

                    if (t > 0.25f && depthDiff > 0.0f && depthDiff < adaptiveThickness)
                    {
                        float lo = prevT;
                        float hi = t;
                        float2 hitUV = uv;
                        [unroll]
                        for (int r = 0; r < 3; r++)
                        {
                            float mid = 0.5f * (lo + hi);
                            float midViewZ;
                            float2 midUV = OceanWorldToScreenUV(posWS + R * mid, midViewZ);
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
                        float confidence = edgeFade * nearFade * distFade * facingFade * roughFade * horizonSsrFade * _SSRStrength;

                        float mip = clamp(perceptualRoughness * _OpaqueColorPyramidMaxMip * 0.7f, 0.0f, _OpaqueColorPyramidMaxMip * 0.7f);
                        float3 reflColor = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, clamp(hitUV, 0.002f.xx, 0.998f.xx), mip).rgb;
                        return float4(max(reflColor, 0.0f.xxx), confidence);
                    }

                    prevT = t;
                }

                return 0.0f.xxxx;
            }

            // World-space directional VSM shadow (4-tap rotated Vogel-disk PCF directly at 3D water positionWS,
            // zero seabed depth-buffer mismatch!) + lightweight 2-tap FFT Cascade 0 giant-wave horizon self-shadowing.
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
                uint2 pixelCoord,
                out float outVsmShadow,
                out float outWaveSelfShadow)
            {
                outVsmShadow = 1.0f;
                outWaveSelfShadow = 1.0f;

                // 1. World-space VSM shadow cast by vessels, cliffs, sea stacks, bridges & lighthouses onto open water
                if (_VSMWorldSampleEnabled != 0 && camDist < 360.0f)
                {
                    float filterRadius = clamp(0.14f + camDist * 0.0038f, 0.14f, 0.65f);
                    float ign = frac(52.9829189f * frac(dot(float2(pixelCoord), float2(0.06711056f, 0.00583715f))));
                    float baseAngle = ign * 6.2831853f;

                    float3 shadowN = float3(0.0f, 1.0f, 0.0f);
                    float sumVis = 0.0f;
                    [unroll]
                    for (int s = 0; s < 4; s++)
                    {
                        float r = sqrt(((float)s + 0.5f) * 0.25f) * filterRadius;
                        float ang = baseAngle + (float)s * 2.3999632f;
                        float sa, ca;
                        sincos(ang, sa, ca);
                        float3 samplePos = posWS + float3(ca * r, 0.0f, sa * r);
                        sumVis += VividSampleDirectionalVSMWorldSpace(samplePos, shadowN, 1.0f);
                    }
                    float vsmDistFade = 1.0f - smoothstep(260.0f, 360.0f, camDist);
                    outVsmShadow = lerp(1.0f, sumVis * 0.25f, vsmDistFade);
                }
                else
                {
                    float rawScreenShadow = saturate(_DirectionalShadowTexture.SampleLevel(sampler_LinearClamp, screenUV, 0).r);
                    outVsmShadow = lerp(1.0f, rawScreenShadow, shallowShadowFade);
                }

                // 2. Lightweight 2-tap FFT Cascade 0 horizon giant-wave self-shadowing (darkens troughs behind steep crests)
                #if defined(VIVID_OCEAN_FFT_CASCADES)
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
                out float outVsmShadow,
                out float outWaveSelfShadow)
            {
                directSpec = 0.0f.xxx;
                mainLightDirWS = float3(0.35f, 0.65f, 0.67f);
                mainLightRadiance = float3(3.2f, 3.0f, 2.7f);
                mainShadow = 1.0f;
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
                            pixelCoord,
                            outVsmShadow,
                            outWaveSelfShadow);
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

                // 2. Clustered Punctual Lights (harbor lanterns, beacons, ship lamps)
                VividLightCluster cluster = VividLight::Cluster(pixelCoord, linearViewZ);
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

                // 3. Clustered Area Lights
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

            VividOceanShoreSurfSample EvaluateOceanShoreSurfMultiRamp(
                float2 worldXZ,
                float2 dWorldXZ_dx,
                float2 dWorldXZ_dy,
                float verticalDepth,
                float shoreHorizDist,
                float2 shoreNormalXZ,
                float waveHeight,
                float2 windDir,
                float time,
                float camDist)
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

                float2 nShore = (dot(shoreNormalXZ, shoreNormalXZ) > 1e-4f) ? normalize(shoreNormalXZ) : float2(0.0f, 1.0f);
                float2 tShore = float2(-nShore.y, nShore.x);
                float tileScale = max(_ShoreFoamTileScale, 0.015f);
                float flowSpeed = max(_ShoreFoamFlowSpeed, 0.0f);

                // 1. Two-scale organic coastal breakup (coarse bays ~20 m + rotated meso lobes ~6 m).
                //    The generated A channel is already high-contrast (mean ~0.49, std ~0.27); the blend of two
                //    taps loses some variance, so re-center and expand it slightly so the apron reach varies
                //    enough to never collapse into a concentric disc around the rock.
                float macroScale = tileScale * 0.34f;
                float2 macroUV = worldXZ * macroScale - windDir * (time * flowSpeed * 0.10f);
                float4 macroSample = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, macroUV, dWorldXZ_dx * macroScale, dWorldXZ_dy * macroScale);
                const float2x2 kMesoRot = float2x2(0.80f, -0.60f, 0.60f, 0.80f);
                float mesoScale = tileScale * 0.92f;
                float2 mesoUV = mul(kMesoRot, worldXZ) * mesoScale + float2(0.29f, 0.71f) + windDir * (time * flowSpeed * 0.06f);
                float mesoA = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, mesoUV,
                    mul(kMesoRot, dWorldXZ_dx) * mesoScale, mul(kMesoRot, dWorldXZ_dy) * mesoScale).a;
                float organicBreakup = saturate((macroSample.a * 0.62f + mesoA * 0.38f - 0.487f) * 1.3f + 0.5f);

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

                // Smooth contact fade at 0m waterline so geometry never hard-clips
                float contactAlpha = smoothstep(0.012f, 0.14f, max(shoreHorizDist, verticalDepth));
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
                float swashSurge = (swashWave * 0.09f + saturate(waveHeight * 0.32f) * 0.09f) * smoothstep(0.03f, 0.48f, baseMask);
                float organicWarp = (organicBreakup - 0.50f) * _ShoreFoamDistortion * 1.15f * smoothstep(0.02f, 0.32f, linearDistGrad);

                // Subtle secondary receding surf line ripple in the mid-zone (authentic AC3 wave edge)
                float surfLine = exp(-pow((linearDistGrad - (0.58f + swashWave * 0.08f)) / 0.10f, 2.0f)) * 0.14f * smoothstep(0.20f, 0.85f, windward01);

                // Narrow irregular impact froth collar strictly on windward cliff faces (broken by organicBreakup)
                float impactCollar = smoothstep(1.10f, 0.05f, shoreHorizDist)
                    * lerp(0.35f, 1.0f, smoothstep(0.25f, 0.85f, windward01))
                    * lerp(0.16f, 0.38f, organicBreakup);

                float rawAmount = saturate(baseMask + organicWarp + swashSurge + surfLine + impactCollar);
                // Scale before the Multi-Ramp lookup so intensity recedes naturally: Dense(B) -> Lace(G) -> Wisps(R)!
                // (x1.15 lets default intensities (~0.9) still reach the dense B froth band at the rock contact.)
                float foamAmount = saturate(rawAmount * _ShoreSurfIntensity * 1.15f);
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

                // Subtle organic UV domain distortion breaks tiling across long cliff lines
                float2 uvWarp = (macroSample.rg - 0.5f) * (0.14f * _ShoreFoamDistortion);
                float2 baseUV = worldXZ * tileScale + uvWarp;

                float flowCycle = time * flowSpeed * 0.24f;
                float phase0 = frac(flowCycle);
                float phase1 = frac(flowCycle + 0.5f);
                float phaseBlend = abs(2.0f * phase0 - 1.0f);
                float advectAmp = 0.52f;

                float2 uv0 = baseUV - flowDir * (phase0 * advectAmp);
                float2 uv1 = baseUV - flowDir * (phase1 * advectAmp) + float2(0.37f, 0.61f);
                float2 uvDx = dWorldXZ_dx * tileScale;
                float2 uvDy = dWorldXZ_dy * tileScale;

                float4 mask0 = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, uv0, uvDx, uvDy);
                float4 mask1 = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, uv1, uvDx, uvDy);

                // 5. Normalized AC3 Multi-Ramp pattern: ramp RGB acts as per-layer weights, so the pattern stays in
                //    [0, 1] in every zone (R wisps outside -> G lace mid-apron -> B froth at impact).
                float3 layerW = ramp.rgb / max(ramp.r + ramp.g + ramp.b, 1e-3f);
                float p0 = dot(layerW, mask0.rgb);
                float p1 = dot(layerW, mask1.rgb);

                // Contrast-preserving dual-phase blend: a sharpened cross-fade window (40% of the cycle) plus
                // variance re-normalization around the layer mean, so two uncorrelated lace webs never average
                // into a doubled, low-contrast scribble while both phases are visible.
                float w1 = smoothstep(0.30f, 0.70f, phaseBlend);
                float w0 = 1.0f - w1;
                float patternMean = dot(layerW, kShoreFoamMaskMean);
                float pattern = patternMean + (p0 * w0 + p1 * w1 - patternMean) * rsqrt(max(w0 * w0 + w1 * w1, 0.5f));
                float relief01 = mask0.a * w0 + mask1.a * w1;

                // 6. Threshold erosion: dense near the rock (only pores stay open), progressively thinner
                //    strands toward open water that break into isolated wisps instead of fading to grey.
                float contrast = max(_ShoreFoamContrast, 0.35f);
                // Small floor keeps a few dark bubble pores open even in the densest impact froth.
                float erodeThreshold = 0.70f * pow(1.0f - foamAmount, 1.6f) + 0.06f;
                float softness = (0.22f / contrast) * lerp(1.0f, 2.2f, saturate(camDist / 90.0f));
                float edge = saturate((pattern - erodeThreshold) / softness);
                // Outer wisps are thin, wet and partly translucent; only the inner apron reaches full opacity.
                float outerOpacity = lerp(0.55f, 1.0f, smoothstep(0.10f, 0.55f, foamAmount));
                float surfaceFoam = edge * edge * (3.0f - 2.0f * edge) * smoothstep(0.02f, 0.12f, foamAmount) * outerOpacity;

                // Thickness/relief grow with depth inside a strand (soft core) rather than with its hard edge,
                // so the foam normal sees rounded piles instead of 1-pixel crinkle rims.
                float coreDensity = saturate((pattern - erodeThreshold) / max(softness * 3.0f, 1e-3f));
                float impactDense = smoothstep(0.55f, 1.0f, foamAmount);
                float foamThickness = saturate(0.20f + coreDensity * 0.45f + impactDense * 0.40f) * surfaceFoam;
                float foamRelief = saturate(coreDensity * (0.55f + 0.45f * relief01)) * surfaceFoam;

                // 7. Blurred foam density (coarse-mip taps) drives the aerated bubble cloud, so the turquoise veil
                //    hugs the dense foam body instead of glowing as a uniform disc under the whole apron.
                float2 blurDx = float2(max(length(uvDx) * 10.0f, 0.035f), 0.0f);
                float2 blurDy = float2(0.0f, max(length(uvDy) * 10.0f, 0.035f));
                float3 blur0 = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, uv0, blurDx, blurDy).rgb;
                float3 blur1 = SAMPLE_TEXTURE2D_GRAD(_ShoreFoamMaskMap, sampler_ShoreFoamMaskMap, uv1, blurDx, blurDy).rgb;
                float blurPattern = dot(layerW, blur0 * w0 + blur1 * w1);
                float veilDensity = saturate((blurPattern - erodeThreshold * 0.55f) / 0.30f);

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
                            _Time.y,
                            _WaveHeightScale * windAmpBoost,
                            _CoastalRefractionStrength,
                            _CoastalBreakerAmplitude,
                            _CoastalBreakerWavelength,
                            _ShoalingDepth,
                            false);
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
                if (hasWorldShoreField && _CoastalRefractionStrength > 1e-3f && _ShoalingDepth > 0.1f && camDist < 220.0f)
                {
                    coastalShoal = VividEvaluateCoastalShoalingWaves(
                        input.undisplacedWS.xz,
                        shoreHorizDist,
                        trueWaterDepth,
                        shoreNormalXZ,
                        windDir,
                        time,
                        _WaveHeightScale * windAmpBoost,
                        _CoastalRefractionStrength,
                        _CoastalBreakerAmplitude,
                        _CoastalBreakerWavelength,
                        _ShoalingDepth,
                        true);
                }

                float shoalDepthValue = hasWorldShoreField ? min(trueWaterDepth, shoreHorizDist * 1.15f) : verticalDepth;
                float shoalingT = (hasWorldShoreField || hasOpaqueGround) ? saturate(shoalDepthValue / max(_ShoalingDepth, 0.5f)) : 1.0f;
                float shoalingSlopeDamp = lerp(1.0f - saturate(_ShoalingNormalDamp), 1.0f, smoothstep(0.0f, 1.0f, shoalingT));
                float coastalDamp = lerp(0.28f, 1.0f, shoreFade) * shoalingSlopeDamp;
                float2 totalSlope = (wave.slopeXZ * coastalShoal.openSeaAttenY + capSlope + detailSlope) * coastalDamp
                                  + coastalShoal.slopeXZ * lerp(0.35f, 1.0f, shoreFade)
                                  + localWakeSlope;
                float3 N = SafeNormalize(float3(-totalSlope.x, 1.0f, -totalSlope.y));
                float3 T = SafeNormalize(float3(1.0f, 0.0f, 0.0f) - N * N.x);
                float3 B = cross(N, T);

                // WaveWorks-grade LEADR directional slope variance + screen-space curvature Specular Anti-Aliasing
                float3 dNdx = ddx(N);
                float3 dNdy = ddy(N);
                float screenCurvatureVar = clamp(max(dot(dNdx, dNdx), dot(dNdy, dNdy)) * _SpecularAAStrength, 0.0f, 0.24f);
                float horizonDistT = smoothstep(100.0f, 1600.0f, camDist);
                float baseRoughness = clamp(1.0f - _Smoothness, 0.015f, 0.65f);
                float isoBaseAlphaSq = baseRoughness * baseRoughness
                                     + capVariance
                                     + screenCurvatureVar
                                     + horizonDistT * (_HorizonRoughness * _HorizonRoughness * 0.65f);
                float2 leadrAlphaSqXZ = isoBaseAlphaSq.xx + wave.leadrSlopeVarXZ * 0.72f;
                float2 effectiveRoughXZ = clamp(sqrt(leadrAlphaSqXZ), baseRoughness.xx, 0.72f.xx);
                float effectiveRoughness = 0.5f * (effectiveRoughXZ.x + effectiveRoughXZ.y);
                float2 alphaPrimaryXZ = max(effectiveRoughXZ * effectiveRoughXZ, 0.0012f.xx);
                float alphaPrimary = 0.5f * (alphaPrimaryXZ.x + alphaPrimaryXZ.y);
                float alphaGlitter = max(_GlitterRoughness * _GlitterRoughness, alphaPrimary * 2.5f);
                float NdotV = max(dot(N, V), 1e-4f);

                // Debug views 1, 2, 5, 7
                uint debugMode = (uint)round(_DebugMode);
                if (debugMode == 1u)
                    return float4(VividApplyPreExposure(saturate(verticalDepth / max(_ShallowTransitionDepth, 0.5f)).xxx), 1.0f);
                if (debugMode == 2u)
                    return float4(VividApplyPreExposure(N * 0.5f + 0.5f), 1.0f);
                if (debugMode == 5u)
                    return float4(VividApplyPreExposure(float3(effectiveRoughXZ.x, effectiveRoughXZ.y, sqrt(screenCurvatureVar))), 1.0f);
                if (debugMode == 7u)
                    return float4(VividApplyPreExposure(saturate(input.waveHeight / max(1.5f * _WaveHeightScale, 0.25f) * 0.5f + 0.5f).xxx), 1.0f);

                // -----------------------------------------------------------------
                // 3. Direct Lighting, Dual-Lobe Aniso LEADR Sun Glint & World Shadow
                // -----------------------------------------------------------------
                float stormIntensity = clamp(max(_StormFoamIntensity, _VividOceanStormParams.x), 0.0f, 1.5f);
                float storm01 = saturate(stormIntensity);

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
                float vsmWorldShadow;
                float waveSelfShadow;
                float effectiveWaveAmp = max(_WaveHeightScale * windAmpBoost * max(_VividOceanStormParams.z, 1.0f), 0.25f);
                float shadowFade = smoothstep(0.08f, 0.62f, shallowBlend) * exp(-verticalDepth * 1.45f);
                EvaluateOceanDirectLighting(
                    input.positionWS,
                    input.undisplacedWS,
                    N,
                    T,
                    B,
                    V,
                    screenUV,
                    pixelCoord,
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
                    vsmWorldShadow,
                    waveSelfShadow);

                if (debugMode == 8u)
                    return float4(VividApplyPreExposure(float3(vsmWorldShadow, waveSelfShadow, saturate(wave.subpixelSlopeVar * 2.5f))), 1.0f);

                float3 skyAmbient = EvaluateOceanSkyEnvironment(float3(0.0f, 1.0f, 0.0f), 0.92f, mainLightDirWS, mainLightRadiance);
                float sunElevation = saturate(mainLightDirWS.y * 2.6f + 0.08f);
                float3 clampedSunRad = min(mainLightRadiance, 4.5f.xxx);

                // -----------------------------------------------------------------
                // 3b. Underwater Underside: Physical Snell's Window & Total Internal Reflection (TIR)
                // -----------------------------------------------------------------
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
                if (shallowBlend > 1e-3f)
                {
                    float3 refractDir = refract(-V, N, rcp(ior));
                    refractDir = dot(refractDir, refractDir) > 1e-4f ? normalize(refractDir) : -V;

                    float rayPath = verticalDepth / max(abs(refractDir.y), 0.20f);
                    float3 refractedBedWS = input.positionWS + refractDir * (min(rayPath, 5.0f) * _RefractionStrength * shoreFade);
                    float dummyZ;
                    float2 tapUV = clamp(OceanWorldToScreenUV(refractedBedWS, dummyZ), 0.002f.xx, 0.998f.xx);

                    // Strict foreground rejection (cliffs, rocks, hulls above the surface never bleed into refraction)
                    float tapRawDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, tapUV, 0).r;
                    float refractedDepth = verticalDepth;
                    float3 finalBedWS = seabedWS;
                    if (tapRawDepth != UNITY_RAW_FAR_CLIP_VALUE)
                    {
                        float tapLinearZ = LinearEyeDepth(tapRawDepth, _ZBufferParams);
                        if (tapLinearZ < frontViewZ - 0.02f)
                        {
                            tapUV = screenUV;
                        }
                        else
                        {
                            finalBedWS = ComputeWorldSpacePosition(tapUV, tapRawDepth, UNITY_MATRIX_I_VP);
                            refractedDepth = max(input.positionWS.y - finalBedWS.y, 0.0f);
                        }
                    }
                    else
                    {
                        tapUV = screenUV;
                    }

                    float turbidityMip = clamp(
                        saturate(_Turbidity) * saturate(refractedDepth / max(_AbsorptionDepth, 0.2f)) * _OpaqueColorPyramidMaxMip * 0.6f,
                        0.0f,
                        _OpaqueColorPyramidMaxMip * 0.6f);
                    float3 refractedBg = _RefractionEnable != 0u
                        ? max(_OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, tapUV, turbidityMip).rgb, 0.0f.xxx)
                        : max(_OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, screenUV, 0).rgb, 0.0f.xxx);

                    float wetRimFloor = saturate(_ShoreWetHeight * 4.0f);
                    float wetFactor = lerp(smoothstep(0.0f, max(_EdgeFadeDepth * 0.5f, 0.01f), verticalDepth), 1.0f, wetRimFloor);
                    float wetDarken = lerp(1.0f, 1.0f - _WetShoreDarkening, wetFactor);

                    float3 causticsPreExposed = 0.0f.xxx;
                    if (_CausticsStrength > 1e-4f)
                    {
                        float3 lightRefract = refract(-mainLightDirWS, float3(0.0f, 1.0f, 0.0f), rcp(ior));
                        float2 lightOffset = lightRefract.xz / max(abs(lightRefract.y), 0.25f) * refractedDepth;
                        float2 causticXZ = finalBedWS.xz + lightOffset + totalSlope * min(refractedDepth * 0.35f, 0.35f);
                        float rawCaustic = VividEvaluateShallowCaustics(causticXZ, windDir, time, _CausticsScale, _CausticsSpeed);
                        float depthFade = shoreFade * exp(-refractedDepth / max(_CausticsDepthFade, 0.15f));
                        causticsPreExposed = VividApplyPreExposure(clampedSunRad * (rawCaustic * depthFade * mainShadow * sunElevation * _CausticsStrength * 0.14f));
                    }

                    float effectivePath = refractedDepth / max(abs(refractDir.y), 0.22f);
                    float3 coastalTrans = VividWaterBeerLambert(_AbsorptionColor.rgb, _AbsorptionDepth, effectivePath)
                                        * lerp(float3(1.0f, 1.0f, 1.0f), _ShallowColor.rgb, shoreFade);
                    float3 shallowLit = (refractedBg * wetDarken + causticsPreExposed) * coastalTrans
                                      + deepWaterPreExposed * (1.0f - coastalTrans);

                    underwaterPreExposed = lerp(deepWaterPreExposed, shallowLit, shallowBlend);
                }

                // -----------------------------------------------------------------
                // 6. Coastal Shore Surf & High-Crest Boiling Whitecap Evaluation
                // -----------------------------------------------------------------
                float distFoamFade = 1.0f - smoothstep(180.0f, 950.0f, camDist);
                float shoreMaxZone = OceanShoreFoamMaxZone();
                bool needShoreSurf = _ShoreSurfDepth > 1e-3f
                    && _ShoreSurfIntensity > 1e-3f
                    && (hasWorldShoreField || hasOpaqueGround)
                    && (shoreHorizDist < shoreMaxZone);
                bool needWhitecaps = (wave.whitecapMask * _WhitecapIntensity * distFoamFade) > 1e-3f;
                bool needWakeFoam = localWakeFoam > 1e-3f;
                bool needStreaks = (_WindStreakIntensity * distFoamFade) > 1e-3f;

                bool useMultiRampShore = (_ShoreFoamMode > 0.5f);
                bool needProceduralShoreCell = needShoreSurf && (!useMultiRampShore || ((hasWorldShoreField || hasOpaqueGround) && _ShoalingSurfBoost > 1e-3f && shoalingT < 0.85f));
                float foamCell = 0.0f;
                float windStreaks = 0.0f;
                if (needProceduralShoreCell || needWhitecaps || needWakeFoam || needStreaks)
                {
                    foamCell = VividEvaluateOceanWhitecapPatternConditional(
                        input.positionWS.xz,
                        windDir,
                        time,
                        _FoamScale,
                        needStreaks,
                        windStreaks);
                }

                // Precompute screen-space worldXZ derivatives uniformly outside dynamic branches for crisp anisotropic mip filtering
                float2 dWorldXZ_dx = ddx(input.positionWS.xz);
                float2 dWorldXZ_dy = ddy(input.positionWS.xz);

                VividOceanShoreSurfSample shoreSurfSample;
                shoreSurfSample.surfaceFoam = 0.0f;
                shoreSurfSample.foamThickness = 0.0f;
                shoreSurfSample.foamRelief = 0.0f;
                shoreSurfSample.subsurfaceVeil = 0.0f;
                shoreSurfSample.contactAlpha = 1.0f;
                if (needShoreSurf)
                {
                    if (useMultiRampShore)
                    {
                        shoreSurfSample = EvaluateOceanShoreSurfMultiRamp(
                            input.positionWS.xz,
                            dWorldXZ_dx,
                            dWorldXZ_dy,
                            verticalDepth,
                            shoreHorizDist,
                            shoreNormalXZ,
                            wave.displacementWS.y,
                            windDir,
                            time,
                            camDist);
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

                // High-crest boiling ocean whitecaps (4-layer curl-swirled filigree, billowing cap & jade bubble cloud)
                VividOceanCrestWhitecapSample crestFoamSample;
                crestFoamSample.surfaceFoam = 0.0f;
                crestFoamSample.foamThickness = 0.0f;
                crestFoamSample.subsurfaceCloud = 0.0f;
                if (needWhitecaps)
                {
                    crestFoamSample = VividEvaluateOceanCrestWhitecaps(
                        input.undisplacedWS.xz,
                        windDir,
                        time,
                        camDist,
                        _FoamScale,
                        wave.displacementWS.y,
                        _WaveHeightScale * windAmpBoost,
                        wave.whitecapMask,
                        foamCell);
                }

                // Storm Giant-Wave Braided Foam Network (Sea of Thieves style; zero GPU cost when stormIntensity == 0!)
                VividOceanStormFoamSample stormFoamSample;
                stormFoamSample.surfaceFoam = 0.0f;
                stormFoamSample.foamThickness = 0.0f;
                stormFoamSample.foamRelief = 0.0f;
                stormFoamSample.subsurfaceVeil = 0.0f;
                if (stormIntensity > 1e-3f)
                {
                    stormFoamSample = VividEvaluateOceanStormFoam(
                        input.undisplacedWS.xz,
                        input.positionWS.xz,
                        wave.displacementWS,
                        wave.slopeXZ,
                        wave.jacobian,
                        wave.trailingFoam,
                        windDir,
                        time,
                        camDist,
                        _FoamScale,
                        _WaveHeightScale * windAmpBoost * max(_VividOceanStormParams.z, 1.0f),
                        stormIntensity,
                        _WhitecapThreshold);
                }

                // Aerated luminous aquamarine-turquoise / storm-jade micro-bubble cloud churned underneath surf, crests & storm foam
                float stormWhitecapAtten = 1.0f - saturate(stormIntensity) * 0.82f;
                float combinedSubsurfaceBubble = saturate(
                    shoreSurfSample.subsurfaceVeil * 0.24f
                    + crestFoamSample.subsurfaceCloud * _WhitecapIntensity * distFoamFade * 0.68f * stormWhitecapAtten
                    + stormFoamSample.subsurfaceVeil * 0.16f);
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

                float3 skyReflPreExposed = VividApplyPreExposure(EvaluateOceanSkyEnvironment(R, effectiveRoughness, mainLightDirWS, mainLightRadiance));
                float4 ssr = TraceOceanSSR(input.positionWS, R, effectiveRoughness, camDist, pixelCoord);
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
                // Layer 1: High-crest boiling whitecaps (handed off smoothly to braided storm foam when stormIntensity > 0) + Langmuir streaks
                float whitecaps = needWhitecaps
                    ? saturate(crestFoamSample.surfaceFoam * _WhitecapIntensity * distFoamFade * stormWhitecapAtten)
                    : 0.0f;
                float streaks = needStreaks
                    ? windStreaks * _WindStreakIntensity * saturate(0.35f + windSpeed * 0.08f) * distFoamFade * stormWhitecapAtten
                    : 0.0f;

                // Layer 2: Three-scale hydrodynamic / AC3 Multi-Ramp coastal surf
                //          + Snell-refracted Miche (H/d > 0.78) shoaling roller breaking energy
                float shoreSurf = shoreSurfSample.surfaceFoam;
                if ((hasWorldShoreField || hasOpaqueGround) && _ShoalingSurfBoost > 1e-3f && shoalingT < 0.85f)
                {
                    float windwardShoal = smoothstep(-0.20f, 0.75f, dot(-shoreNormalXZ, windDir));
                    float surfZoneBand = smoothstep(0.08f, 0.65f, shoalDepthValue) * (1.0f - smoothstep(0.75f, max(_ShoalingDepth * 0.55f, 1.2f), shoalDepthValue));
                    float crestSurge = saturate((wave.displacementWS.y + coastalShoal.displacementWS.y + 0.12f) * 1.55f + 0.18f);
                    float shoalLace = smoothstep(0.42f, 0.64f, foamCell * 0.88f + surfZoneBand * 0.25f + coastalShoal.breakingEnergy * 0.35f);
                    float shoalBreakAdd = max(surfZoneBand * crestSurge * windwardShoal * 0.30f, coastalShoal.breakingEnergy * 0.52f);
                    shoreSurf = saturate(shoreSurf + shoalBreakAdd * shoalLace * _ShoalingSurfBoost * shoreSurfSample.contactAlpha);
                }

                // Layer 3: Local interactive wake foam (VividShallowWaterSystem + Phase 6 Kelvin/prop wash)
                float wakeEnergy = saturate(localWakeFoam * 0.78f);
                float wakeFoam = needWakeFoam
                    ? smoothstep(0.18f, 0.88f, foamCell * 0.92f + wakeEnergy * 0.52f) * wakeEnergy
                    : 0.0f;

                // Layer 4: Storm Giant-Wave Braided Foam (Sea of Thieves style windrows, fibrous lace & crest crowns)
                float stormFoam = stormFoamSample.surfaceFoam;

                float totalFoam = saturate(max(max(shoreSurf, stormFoam), whitecaps + streaks + wakeFoam));
                float foamThickness = saturate(max(
                    max(shoreSurfSample.foamThickness, stormFoamSample.foamThickness),
                    crestFoamSample.foamThickness * _WhitecapIntensity * distFoamFade * 1.15f
                    + wakeFoam * 0.68f
                    + streaks * 0.22f));
                float foamRelief = saturate(max(
                    max(shoreSurfSample.foamRelief, stormFoamSample.foamRelief),
                    crestFoamSample.foamThickness * _WhitecapIntensity * distFoamFade
                    + wakeFoam * 0.55f));

                // Uniform screen-space derivatives of 3D foam pile relief (clamped to prevent 1-pixel rim spikes!)
                float dFoamDx = clamp(ddx(foamRelief), -0.22f, 0.22f);
                float dFoamDy = clamp(ddy(foamRelief), -0.22f, 0.22f);

                if (debugMode == 4u)
                    return float4(VividApplyPreExposure(float3(saturate(1.0f - wave.jacobian), totalFoam, max(shoreSurf, stormFoam))), 1.0f);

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

                    // Broad rough sky IBL grazing reflection on foam (matte, no mirror SSR)
                    float3 foamR = reflect(-V, foamN);
                    foamR.y = max(foamR.y, 0.05f);
                    float3 foamSkyRefl = EvaluateOceanSkyEnvironment(normalize(foamR), foamRoughness, mainLightDirWS, mainLightRadiance);
                    float foamEnvF = (0.025f + 0.18f * pow(1.0f - foamNdotV, 4.0f)) * lerp(0.55f, 0.22f, foamThickness);

                    // Non-uniform internal foam luminance + storm-wave slope sculpting:
                    // Raised wave crests & braided foam ridges gleam luminous stormy off-white while foam draped down
                    // shadowed troughs dips into cool storm slate-teal so giant storm billows keep monumental 3D volume!
                    float foamNdotL = saturate(dot(foamN, mainLightDirWS) * 0.76f + 0.24f);
                    float foamWrapBack = pow(saturate(dot(V, -mainLightDirWS) * 0.5f + 0.5f), 2.5f) * 0.10f * sunElevation * lerp(1.0f, 0.25f, storm01);
                    float stormSlopeSculpt = lerp(1.0f, lerp(0.64f, 1.18f, saturate(foamN.y * 0.68f + 0.32f)), storm01);
                    float internalMottle = lerp(0.66f, 1.12f, saturate(foamRelief * 0.62f + bubbleGrad.x * 0.38f));
                    float cavityAO = lerp(0.56f, 1.04f, foamThickness);
                    float3 wetThinTint = lerp(float3(0.42f, 0.72f, 0.82f), _FoamColor.rgb, 0.48f);
                    float3 stormThinTint = lerp(float3(0.42f, 0.62f, 0.60f), _FoamColor.rgb, 0.56f);
                    float3 foamTint = lerp(lerp(wetThinTint, stormThinTint, storm01), _FoamColor.rgb, saturate(foamThickness * 1.18f));
                    float3 creviceTint = lerp(float3(0.64f, 0.82f, 0.94f), float3(1.0f, 1.0f, 1.0f), foamThickness);
                    float shadowLift = 0.58f + 0.42f * mainShadow;
                    float3 foamSkyAmbient = lerp(min(skyAmbient, 1.25f.xxx), clamp(skyAmbient, float3(0.24f, 0.30f, 0.34f), 0.78f.xxx), storm01);
                    float3 foamDiffuse = foamTint * (internalMottle * stormSlopeSculpt)
                        * (clampedSunRad * ((0.38f * foamNdotL + foamWrapBack) * shadowLift * lerp(1.0f, 0.65f, storm01))
                           + foamSkyAmbient * (0.66f * cavityAO) * creviceTint);
                    float3 foamLit = foamDiffuse + foamDirectSpec + foamSkyRefl * foamEnvF;
                    foamLit = lerp(foamLit, foamLit / (1.0f + foamLit * 0.20f), storm01);

                    // Crisp coverage blend: thick collar/crest crowns fully occlude liquid specular; thin webs & trough veils stay airy
                    float foamBlend = saturate(totalFoam * lerp(0.74f, 1.0f, foamThickness));
                    oceanPreExposed = lerp(oceanPreExposed, VividApplyPreExposure(foamLit), foamBlend);
                }

                // Seamless noise-feathered blend into wet shoreline rock/sand (zero triangle intersection or dry-rim step!)
                if (hasOpaqueGround && shoreFade < 0.999f)
                {
                    float3 untouchedBg = _OpaqueColorPyramid.SampleLevel(sampler_PointClamp, screenUV, 0).rgb;
                    float wetRimFloor = saturate(_ShoreWetHeight * 4.0f);
                    float wetRim = lerp(smoothstep(0.0f, max(_EdgeFadeDepth * 0.45f, 0.01f), verticalDepth), 1.0f, wetRimFloor);
                    float edgeAlpha = saturate(shoreFade + totalFoam * shoreSurfSample.contactAlpha);
                    oceanPreExposed = lerp(untouchedBg * lerp(1.0f, 1.0f - _WetShoreDarkening, wetRim), oceanPreExposed, edgeAlpha);
                }

                // -----------------------------------------------------------------
                // 8. UE5 SkyAtmosphere Aerial Perspective, HeightFog & Volumetric Smoke
                // -----------------------------------------------------------------
                float4 envFog = VividEvaluateEnvironmentAerialPerspectiveAndFog(input.positionWS, input.positionCS.xy);
                float opaqueSurfaceWeight = lerp(1.0f, saturate(F + totalFoam + (1.0f - shallowBlend)), shallowBlend);
                float3 finalColor = oceanPreExposed * lerp(1.0f, envFog.a, opaqueSurfaceWeight) + envFog.rgb * opaqueSurfaceWeight;
                finalColor = VividApplyHeterogeneousVolumeToOpaqueRefraction(finalColor, input.positionWS, input.positionCS.xy);

                return float4(max(finalColor, 0.0f.xxx), 1.0f);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
