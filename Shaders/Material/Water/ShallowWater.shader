// VividRP Physically-Based Forward Shallow Water Shader
//   - Designed as a forward-rendered water plane overlaid directly onto ground / terrain / courtyard meshes.
//   - Runs in ForwardRefractionPass (LightMode = "VividRefraction") directly after OpaqueColorPyramidPass:
//       * Exact world-space ground reconstruction via _OpaqueDepthTexture + UNITY_MATRIX_I_VP -> true vertical depth
//       * Seamless soft shoreline feathering (_EdgeFadeDepth) + subtle wet-shore darkening (zero hard seam)
//       * Physical Snell refraction onto _OpaqueColorPyramid with turbidity-depth mip blur & foreground rejection
//       * Beer-Lambert spectral absorption (_ShallowColor -> _DeepColor) + backlit underwater subsurface scattering
//       * Projected animated dual-Voronoi underwater caustics on reconstructed seabed (shadow-aware & ripple-coupled)
//       * Shoreline + wave-crest + disturbance contact foam
//       * Dielectric water Fresnel (IOR 1.333) + GGX specular (Directional/CSM + Clustered Punctual & Area Lights)
//       * Lightweight 16-step Screen-Space Local Reflection (SSR) on _OpaqueDepthTexture + _OpaqueColorPyramid
//         with smooth edge/angle fallback to Sky IBL (_SkyTexture)
//       * Live VividWindSystem surface ripple coupling (VividSampleWindVelocityResponsiveWS)
//       * Ready-to-plug 2D Shallow Water Equation (SWE) / Heightfield ripple interface (_RippleFieldMap + global hook)
Shader "VividRP/Material/Water/ShallowWater"
{
    Properties
    {
        [Header(Water Optics and Absorption)]
        _ShallowColor ("Shallow Absorption Tint", Color) = (0.86, 0.96, 0.94, 1.0)
        _DeepColor ("Deep Absorption Color", Color) = (0.04, 0.20, 0.24, 1.0)
        _AbsorptionDepth ("Absorption Depth (m)", Range(0.05, 8.0)) = 1.45
        _Turbidity ("Water Turbidity (Scatter / Blur)", Range(0.0, 1.0)) = 0.14
        _WaterIOR ("Water IOR", Range(1.05, 1.6)) = 1.333
        _Smoothness ("Surface Smoothness", Range(0.5, 0.998)) = 0.975
        _EdgeFadeDepth ("Shoreline Soft Fade Depth (m)", Range(0.005, 0.5)) = 0.055
        _WetShoreDarkening ("Submerged Wet Ground Darkening", Range(0.0, 0.65)) = 0.34

        [Header(Refraction and Underwater Scattering)]
        _RefractionStrength ("Refraction Strength", Range(0.0, 2.0)) = 1.0
        _ChromaticDispersion ("Underwater Dispersion", Range(0.0, 0.02)) = 0.002
        _SubsurfaceScatterColor ("Subsurface Scatter Color", Color) = (0.08, 0.52, 0.48, 1.0)
        _SubsurfaceScatterStrength ("Subsurface Scatter Strength", Range(0.0, 2.0)) = 0.45
        _SubsurfaceAnisotropy ("Subsurface Forward Focus", Range(0.0, 0.85)) = 0.55

        [Header(Reflections and Local SSR)]
        _ReflectionIntensity ("Reflection Intensity", Range(0.0, 2.0)) = 1.0
        _SSRStrength ("Screen-Space Reflection Weight", Range(0.0, 1.0)) = 0.78
        _SSRMaxDistance ("SSR Trace Distance (m)", Range(1.0, 24.0)) = 10.0
        _SSRThickness ("SSR Hit Thickness (m)", Range(0.04, 1.0)) = 0.22

        [Header(Waves, Wind Coupling and Micro Ripples)]
        _SwellAmplitude ("Vertex Swell Amplitude (m)", Range(0.0, 0.12)) = 0.008
        _SwellFrequency ("Swell Frequency", Range(0.2, 6.0)) = 1.45
        _RippleScale ("Procedural Ripple Scale", Range(0.2, 12.0)) = 2.6
        _RippleSpeed ("Procedural Ripple Speed", Range(0.0, 3.0)) = 0.65
        _RippleStrength ("Procedural Ripple Normal Strength", Range(0.0, 0.6)) = 0.11
        _WindRippleCoupling ("VividWind Ripple Coupling", Range(0.0, 2.0)) = 0.85
        _FlowDirection ("Base Flow Direction (XZ)", Vector) = (0.85, 0.0, 0.52, 0.0)
        [Normal] _RippleNormalMap ("Optional Ripple Normal Map", 2D) = "bump" {}
        _RippleNormalMapScale ("Normal Map Strength", Range(0.0, 2.0)) = 0.0
        _RippleNormalMapTiling ("Normal Map World Tiling", Range(0.05, 4.0)) = 0.35

        [Header(Underwater Caustics)]
        _CausticsStrength ("Caustics Intensity", Range(0.0, 2.5)) = 0.48
        _CausticsColor ("Caustics Tint", Color) = (0.94, 0.99, 0.92, 1.0)
        _CausticsScale ("Caustics World Scale", Range(0.2, 8.0)) = 2.35
        _CausticsSpeed ("Caustics Speed", Range(0.0, 3.0)) = 0.85
        _CausticsDepthFade ("Caustics Max Depth (m)", Range(0.1, 6.0)) = 1.8

        [Header(Shoreline and Disturbance Foam)]
        _FoamColor ("Foam Color", Color) = (0.90, 0.94, 0.95, 1.0)
        _FoamDepth ("Shoreline Foam Depth (m)", Range(0.0, 0.6)) = 0.035
        _FoamScale ("Foam Noise Scale", Range(0.5, 16.0)) = 7.5
        _FoamIntensity ("Shoreline Foam Intensity", Range(0.0, 2.0)) = 0.28
        _DisturbanceFoamBoost ("Disturbance Foam Boost", Range(0.0, 3.0)) = 0.55

        [Header(Interactive Shallow Water Simulation Hook)]
        _RippleFieldMap ("Interactive Ripple Heightfield (R:h, A:foam)", 2D) = "black" {}
        _RippleFieldBounds ("Ripple Bounds (minX, minZ, invSizeX, invSizeZ)", Vector) = (0, 0, 0, 0)
        _RippleFieldTexel ("Ripple Texel (du, dv, cellX, cellZ)", Vector) = (0.0039, 0.0039, 0.05, 0.05)
        _RippleHeightScale ("Interactive Height Scale (m)", Range(0.0, 0.5)) = 0.06
        _RippleNormalScale ("Interactive Normal Scale", Range(0.0, 4.0)) = 1.25
        _RipplePackedGradient ("Use Packed G,B Gradient (0=Auto FiniteDiff)", Range(0.0, 1.0)) = 0.0

        [Header(Debug)]
        [Enum(Final, 0, WaterDepth, 1, WorldNormal, 2, RefractionOnly, 3, ReflectionOnly, 4, CausticsAndFoam, 5, ShallowWaterField, 6)]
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

        // =====================================================================
        // Pass 1: Forward Physically-Based Shallow Water (ForwardRefractionPass)
        // =====================================================================
        Pass
        {
            Name "VividRefraction"
            Tags { "LightMode" = "VividRefraction" }

            Cull Back
            ZWrite On
            ZTest LEqual
            Blend One Zero

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma multi_compile _ VIVID_SHALLOW_WATER_GLOBAL_FIELD
            #pragma vertex VertWater
            #pragma fragment FragWater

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

            CBUFFER_START(UnityPerMaterial)
                float4 _ShallowColor;
                float4 _DeepColor;
                float4 _SubsurfaceScatterColor;
                float4 _FlowDirection;
                float4 _CausticsColor;
                float4 _FoamColor;
                float4 _RippleFieldBounds;
                float4 _RippleFieldTexel;

                float _AbsorptionDepth;
                float _Turbidity;
                float _WaterIOR;
                float _Smoothness;
                float _EdgeFadeDepth;
                float _WetShoreDarkening;

                float _RefractionStrength;
                float _ChromaticDispersion;
                float _SubsurfaceScatterStrength;
                float _SubsurfaceAnisotropy;

                float _ReflectionIntensity;
                float _SSRStrength;
                float _SSRMaxDistance;
                float _SSRThickness;

                float _SwellAmplitude;
                float _SwellFrequency;
                float _RippleScale;
                float _RippleSpeed;
                float _RippleStrength;
                float _WindRippleCoupling;
                float _RippleNormalMapScale;
                float _RippleNormalMapTiling;

                float _CausticsStrength;
                float _CausticsScale;
                float _CausticsSpeed;
                float _CausticsDepthFade;

                float _FoamDepth;
                float _FoamScale;
                float _FoamIntensity;
                float _DisturbanceFoamBoost;

                float _RippleHeightScale;
                float _RippleNormalScale;
                float _RipplePackedGradient;
                float _DebugMode;
            CBUFFER_END

            TEXTURE2D(_RippleNormalMap);
            SAMPLER(sampler_RippleNormalMap);
            Texture2D<float4> _RippleFieldMap;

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
                float4 tangentOS : TANGENT;
                float2 uv0 : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float4 tangentWS : TEXCOORD2;
                float2 uv0 : TEXCOORD3;
                float waveHeight : TEXCOORD4;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            // Combine per-material interactive ripple field with optional global SWE simulation field.
            VividShallowWaterSample SampleCombinedInteractiveField(float3 worldPos)
            {
                VividShallowWaterSample s = VividSampleHeightFieldRT(
                    _RippleFieldMap,
                    _RippleFieldBounds,
                    _RippleFieldTexel,
                    worldPos,
                    _RippleHeightScale,
                    _RippleNormalScale,
                    1.0f,
                    _RipplePackedGradient);

                #if defined(VIVID_SHALLOW_WATER_GLOBAL_FIELD)
                VividShallowWaterSample g = VividSampleGlobalShallowWater(worldPos);
                s.heightOffset += g.heightOffset;
                s.slopeXZ += g.slopeXZ;
                s.foam = saturate(s.foam + g.foam);
                s.mask = saturate(max(s.mask, g.mask));
                #endif

                return s;
            }

            float2 WorldPosToScreenUV(float3 posWS, out float linearViewZ)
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

            float WaterD_GGX(float NdotH, float alpha)
            {
                float a2 = alpha * alpha;
                float d = (NdotH * a2 - NdotH) * NdotH + 1.0f;
                return a2 / max(PI * d * d, 1e-7f);
            }

            float WaterV_SmithGGX(float NdotV, float NdotL, float alpha)
            {
                float a2 = alpha * alpha;
                float lambdaV = NdotL * sqrt((NdotV - NdotV * a2) * NdotV + a2);
                float lambdaL = NdotV * sqrt((NdotL - NdotL * a2) * NdotL + a2);
                return 0.5f / max(lambdaV + lambdaL, 1e-6f);
            }

            float3 EvaluateWaterSpecBRDF(float3 N, float3 V, float3 L, float alpha, float ior)
            {
                float NdotL = dot(N, L);
                if (NdotL <= 0.0f)
                    return 0.0f.xxx;
                float NdotV = max(dot(N, V), 1e-4f);
                float3 H = SafeNormalize(V + L);
                float NdotH = saturate(dot(N, H));
                float VdotH = saturate(dot(V, H));
                float D = WaterD_GGX(NdotH, alpha);
                float Vis = WaterV_SmithGGX(NdotV, NdotL, alpha);
                float F = VividWaterFresnelDielectric(VdotH, ior);
                return (D * Vis * F * NdotL).xxx;
            }

            float3 EvaluateWaterSkyEnvironment(float3 R, float perceptualRoughness)
            {
                if (VividHasSkyIBL())
                    return max(VividSampleSkyIBL(R, perceptualRoughness), 0.0f.xxx);

                // Calibrated outdoor daylight sky dome fallback when SkyType == None
                float3 dir = SafeNormalize(R);
                float up = saturate(dir.y);
                float3 horizonColor = float3(0.58f, 0.68f, 0.78f);
                float3 zenithColor = float3(0.16f, 0.34f, 0.62f);
                float3 groundColor = float3(0.10f, 0.11f, 0.12f);
                float3 skyGrad = lerp(horizonColor, zenithColor, pow(up, 0.55f));
                return dir.y >= 0.0f ? skyGrad : lerp(horizonColor * 0.5f, groundColor, saturate(-dir.y * 3.0f));
            }

            // Lightweight 16-step screen-space local reflection against same-frame _OpaqueDepthTexture + _OpaqueColorPyramid.
            // Returns pre-exposed RGB in .rgb and confidence mask in .a.
            float4 TraceWaterSSR(
                float3 posWS,
                float3 R,
                float perceptualRoughness,
                uint2 pixelCoord)
            {
                if (_SSRStrength <= 1e-3f || R.y < -0.15f)
                    return 0.0f.xxxx;

                // Fade rays pointing back toward the camera (off-screen behind viewer)
                float3 V = SafeNormalize(GetWorldSpaceCameraViewDir(posWS));
                float facingFade = saturate(1.0f - saturate(dot(R, V) * 1.45f - 0.15f));
                if (facingFade <= 1e-3f)
                    return 0.0f.xxxx;

                const int kSteps = 24;
                float maxDist = max(_SSRMaxDistance, 1.0f);
                float thickness = max(_SSRThickness, 0.03f);

                // Interleaved gradient noise jitter eliminates banding between discrete march steps
                float jitter = frac(52.9829189f * frac(dot(float2(pixelCoord), float2(0.06711056f, 0.00583715f))));

                float prevT = 0.0f;
                float prevDiff = 0.0f;

                [loop]
                for (int i = 1; i <= kSteps; i++)
                {
                    float fracStep = ((float)i - 0.5f + (jitter - 0.5f) * 0.85f) / (float)kSteps;
                    // Quadratic step distribution gives high precision near contacts (pillars/feet) and long reach far away
                    float t = maxDist * (fracStep * fracStep * 0.75f + fracStep * 0.25f);
                    float3 sampleWS = posWS + R * t;

                    float rayViewZ;
                    float2 uv = WorldPosToScreenUV(sampleWS, rayViewZ);
                    if (any(uv < 0.004f) || any(uv > 0.996f))
                        break;

                    float rawDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, uv, 0).r;
                    if (rawDepth == UNITY_RAW_FAR_CLIP_VALUE)
                    {
                        prevT = t;
                        prevDiff = -1.0f;
                        continue;
                    }

                    float sceneViewZ = LinearEyeDepth(rawDepth, _ZBufferParams);
                    float depthDiff = rayViewZ - sceneViewZ;
                    float adaptiveThickness = thickness + t * 0.045f;

                    // Ignore grazing self-hits on the shallow basin directly beneath the water plane
                    if (t > 0.14f && depthDiff > 0.0f && depthDiff < adaptiveThickness)
                    {
                        // Binary refinement (3 steps) between prevT and t for crisp shoreline/pillar contact reflections
                        float lo = prevT;
                        float hi = t;
                        float2 hitUV = uv;
                        [unroll]
                        for (int r = 0; r < 3; r++)
                        {
                            float mid = 0.5f * (lo + hi);
                            float midViewZ;
                            float2 midUV = WorldPosToScreenUV(posWS + R * mid, midViewZ);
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
                        float edgeFade = smoothstep(0.005f, 0.12f, min(edgeDist.x, edgeDist.y));
                        float nearFade = smoothstep(0.14f, 0.42f, hi);
                        float distFade = saturate(1.0f - hi / maxDist);
                        float roughFade = saturate(1.0f - perceptualRoughness * 1.6f);
                        float confidence = edgeFade * nearFade * distFade * facingFade * roughFade * _SSRStrength;

                        float mip = clamp(perceptualRoughness * _OpaqueColorPyramidMaxMip * 0.65f, 0.0f, _OpaqueColorPyramidMaxMip * 0.65f);
                        float3 reflColor = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, clamp(hitUV, 0.002f.xx, 0.998f.xx), mip).rgb;
                        return float4(max(reflColor, 0.0f.xxx), confidence);
                    }

                    prevT = t;
                    prevDiff = depthDiff;
                }

                return 0.0f.xxxx;
            }

            void EvaluateWaterDirectLighting(
                float3 posWS,
                float3 N,
                float3 V,
                float2 screenUV,
                uint2 pixelCoord,
                float linearViewZ,
                float alpha,
                float ior,
                out float3 directSpec,
                out float3 mainLightDirWS,
                out float3 mainLightRadiance,
                out float mainShadow)
            {
                directSpec = 0.0f.xxx;
                mainLightDirWS = float3(0.35f, 0.85f, 0.40f);
                mainLightRadiance = float3(2.0f, 1.95f, 1.85f);
                mainShadow = saturate(_DirectionalShadowTexture.SampleLevel(sampler_PointClamp, screenUV, 0).r);

                // 1. Directional Lights + CSM/VSM Shadow
                VividDirectionalLightRange dirLights = VividLight::Directionals();
                DirectionalLightData dl;
                uint di;
                bool capturedMain = false;
                [loop]
                while (dirLights.Next(dl, di))
                {
                    float3 L = SafeNormalize(dl.directionWS);
                    bool isMain = dirLights.IsMain(di);
                    float shadow = isMain ? mainShadow : 1.0f;
                    float3 radiance = max(dl.color, 0.0f.xxx) * shadow;
                    directSpec += EvaluateWaterSpecBRDF(N, V, L, alpha, ior) * radiance;

                    if (isMain || !capturedMain)
                    {
                        mainLightDirWS = L;
                        mainLightRadiance = max(dl.color, 0.0f.xxx);
                        capturedMain = true;
                    }
                }

                VividLightCluster cluster = VividLight::Cluster(pixelCoord, linearViewZ);

                // 2. Clustered Punctual Lights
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
                    directSpec += EvaluateWaterSpecBRDF(N, V, L, alpha, ior) * (max(pl.color, 0.0f.xxx) * atten);
                }

                // 3. Clustered Area Lights (representative-point specular)
                VividLocalLightRange areas = cluster.Areas();
                if (areas.HasAny())
                {
                    float3 R = reflect(-V, N);
                    AreaLightData al;
                    [loop]
                    while (areas.NextArea(al))
                    {
                        float3 toCenter = al.positionWS - posWS;
                        float centerDist = length(toCenter);
                        if (centerDist <= 1e-4f || centerDist > max(al.range, 1e-3f))
                            continue;
                        float3 planeN = SafeNormalize(al.forwardWS);
                        float denom = dot(R, planeN);
                        float3 closest = al.positionWS;
                        if (abs(denom) > 1e-4f)
                        {
                            float tHit = dot(toCenter, planeN) / denom;
                            if (tHit > 0.0f)
                            {
                                float3 hitOffset = (posWS + R * tHit) - al.positionWS;
                                float halfW = max(al.width * 0.5f, 1e-3f);
                                float halfH = max(al.height * 0.5f, 1e-3f);
                                float px = clamp(dot(hitOffset, al.rightWS), -halfW, halfW);
                                float py = al.lightType == VIVID_AREA_LIGHT_TYPE_RECTANGLE
                                    ? clamp(dot(hitOffset, al.upWS), -halfH, halfH)
                                    : 0.0f;
                                closest = al.positionWS + al.rightWS * px + al.upWS * py;
                            }
                        }
                        float3 L = SafeNormalize(closest - posWS);
                        float distSq = max(dot(closest - posWS, closest - posWS), 1e-4f);
                        float atten = rcp(distSq) * saturate(1.0f - pow(centerDist / max(al.range, 1e-3f), 4.0f));
                        float solidAngle = max(al.width * max(al.height, 0.05f), 0.01f);
                        float3 radiance = max(al.color, 0.0f.xxx) * (atten * min(solidAngle, 4.0f));
                        directSpec += EvaluateWaterSpecBRDF(N, V, L, max(alpha, 0.03f), ior) * radiance;
                    }
                }
            }

            Varyings VertWater(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);

                float3 posWS = TransformObjectToWorld(input.positionOS);
                float2 flowDirXZ = length(_FlowDirection.xz) > 1e-4f
                    ? normalize(_FlowDirection.xz)
                    : float2(0.85f, 0.52f);

                // Gentle Gerstner swell + interactive SWE vertex displacement
                float swellH;
                float2 swellSlope;
                VividEvaluateShallowSwell(
                    posWS.xz,
                    _Time.y * max(_RippleSpeed, 0.1f),
                    flowDirXZ,
                    _SwellAmplitude,
                    _SwellFrequency,
                    swellH,
                    swellSlope);

                VividShallowWaterSample sweVert = SampleCombinedInteractiveField(posWS);
                float totalH = swellH + sweVert.heightOffset;
                posWS.y += totalH;

                o.positionWS = posWS;
                o.positionCS = TransformWorldToHClip(posWS);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.tangentWS = float4(
                    TransformObjectToWorldDir(input.tangentOS.xyz),
                    input.tangentOS.w * GetOddNegativeScale());
                o.uv0 = input.uv0;
                o.waveHeight = totalH;
                return o;
            }

            float4 FragWater(Varyings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);

                uint2 pixelCoord = (uint2)input.positionCS.xy;
                float2 screenUV = (float2(pixelCoord) + 0.5f) * _RefractionScreenSize.zw;
                float frontViewZ = max(-TransformWorldToView(input.positionWS).z, 1e-4f);
                float3 V = SafeNormalize(GetWorldSpaceCameraViewDir(input.positionWS));
                float time = _Time.y;

                // -----------------------------------------------------------------
                // 1. Reconstruct Opaque Ground Beneath Water -> True Vertical Depth
                // Use resting water plane Y for shoreline/wet fade so wave troughs never cause dark depth-ring artifacts.
                // -----------------------------------------------------------------
                float bgRawDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, screenUV, 0).r;
                bool hasOpaqueGround = (bgRawDepth != UNITY_RAW_FAR_CLIP_VALUE);
                float3 seabedWS = hasOpaqueGround
                    ? ComputeWorldSpacePosition(screenUV, bgRawDepth, UNITY_MATRIX_I_VP)
                    : (input.positionWS - float3(0.0f, 8.0f, 0.0f));
                float restWaterY = input.positionWS.y - input.waveHeight;
                float restDepth = hasOpaqueGround
                    ? max(restWaterY - seabedWS.y, 0.0f)
                    : 8.0f;
                float verticalDepth = hasOpaqueGround
                    ? max(input.positionWS.y - seabedWS.y, 0.0f)
                    : 8.0f;
                float shoreFade = smoothstep(0.0f, max(_EdgeFadeDepth, 0.002f), restDepth);

                // -----------------------------------------------------------------
                // 2. Wind Coupling, Multi-Scale Ripples & Interactive SWE Field
                // -----------------------------------------------------------------
                float2 baseFlowDir = length(_FlowDirection.xz) > 1e-4f
                    ? normalize(_FlowDirection.xz)
                    : float2(0.85f, 0.52f);

                float2 windXZ = 0.0f.xx;
                float windSpeed = 0.0f;
                if (_WindRippleCoupling > 1e-4f)
                {
                    float3 windWS = VividSampleWindVelocityResponsiveWS(input.positionWS);
                    windXZ = windWS.xz;
                    windSpeed = length(windXZ);
                }

                float2 effectiveFlowDir = windSpeed > 0.25f
                    ? normalize(lerp(baseFlowDir, windXZ / max(windSpeed, 1e-4f), saturate(windSpeed * 0.18f * _WindRippleCoupling)))
                    : baseFlowDir;
                float windRippleBoost = 1.0f + saturate(windSpeed * 0.14f) * _WindRippleCoupling;

                // Analytical swell slope + capillary slope
                float swellH;
                float2 swellSlope;
                VividEvaluateShallowSwell(
                    input.positionWS.xz,
                    time * max(_RippleSpeed, 0.1f),
                    effectiveFlowDir,
                    _SwellAmplitude,
                    _SwellFrequency,
                    swellH,
                    swellSlope);

                float2 capillarySlope = VividEvaluateProceduralCapillarySlope(
                    input.positionWS.xz,
                    time,
                    effectiveFlowDir,
                    _RippleScale,
                    _RippleSpeed * (1.0f + saturate(windSpeed * 0.08f) * _WindRippleCoupling));

                // Optional artist normal map (dual-scrolling in world XZ)
                float2 mapSlope = 0.0f.xx;
                if (_RippleNormalMapScale > 1e-4f)
                {
                    float2 mapUV0 = input.positionWS.xz * _RippleNormalMapTiling + effectiveFlowDir * (time * _RippleSpeed * 0.06f);
                    float2 mapUV1 = input.positionWS.xz * (_RippleNormalMapTiling * 1.43f) - float2(effectiveFlowDir.y, -effectiveFlowDir.x) * (time * _RippleSpeed * 0.045f);
                    float3 nMap0 = UnpackNormalScale(SAMPLE_TEXTURE2D(_RippleNormalMap, sampler_RippleNormalMap, mapUV0), _RippleNormalMapScale);
                    float3 nMap1 = UnpackNormalScale(SAMPLE_TEXTURE2D(_RippleNormalMap, sampler_RippleNormalMap, mapUV1), _RippleNormalMapScale * 0.75f);
                    mapSlope = (nMap0.xy / max(nMap0.z, 0.2f)) + (nMap1.xy / max(nMap1.z, 0.2f));
                }

                // Interactive Shallow Water Equation (SWE) / Heightfield Disturbance
                VividShallowWaterSample swe = SampleCombinedInteractiveField(input.positionWS);

                // Dampen micro-wave slope gently at ultra-thin shoreline edge so water merges smoothly onto dry floor
                float waveDamp = lerp(0.25f, 1.0f, shoreFade);
                float2 totalSlope = (swellSlope + capillarySlope * (_RippleStrength * windRippleBoost) + mapSlope) * waveDamp
                                  + swe.slopeXZ;

                float3 geomN = SafeNormalize(input.normalWS);
                float3 N = SafeNormalize(float3(-totalSlope.x, 1.0f, -totalSlope.y) + (geomN - float3(0.0f, 1.0f, 0.0f)));
                float NdotV = max(dot(N, V), 1e-4f);

                // Debug modes 1, 2, 6
                uint debugMode = (uint)round(_DebugMode);
                if (debugMode == 1u)
                    return float4(VividApplyPreExposure(saturate(verticalDepth / max(_AbsorptionDepth, 0.1f)).xxx), 1.0f);
                if (debugMode == 2u)
                    return float4(VividApplyPreExposure(N * 0.5f + 0.5f), 1.0f);
                if (debugMode == 6u)
                    return float4(VividApplyPreExposure(float3(saturate(swe.heightOffset * 8.0f + 0.5f), saturate(length(swe.slopeXZ)), swe.foam)), 1.0f);

                // -----------------------------------------------------------------
                // 3. Physical Snell Refraction onto Reconstructed Seabed
                // -----------------------------------------------------------------
                float ior = max(_WaterIOR, 1.02f);
                float3 refractDir = refract(-V, N, rcp(ior));
                if (dot(refractDir, refractDir) < 1e-4f)
                    refractDir = -V;
                refractDir = normalize(refractDir);

                float rayPathLength = verticalDepth / max(abs(refractDir.y), 0.18f);
                float3 refractedBedWS = input.positionWS + refractDir * (min(rayPathLength, 4.0f) * _RefractionStrength * shoreFade);
                float tapDummyZ;
                float2 tapUV = WorldPosToScreenUV(refractedBedWS, tapDummyZ);
                tapUV = clamp(tapUV, 0.002f.xx, 0.998f.xx);

                // Strict foreground rejection: never pull objects above the water (legs, pillars, leaves) into refraction
                float tapRawDepth = _OpaqueDepthTexture.SampleLevel(sampler_PointClamp, tapUV, 0).r;
                float refractedDepth = verticalDepth;
                float3 finalBedWS = seabedWS;
                if (tapRawDepth != UNITY_RAW_FAR_CLIP_VALUE)
                {
                    float tapLinearZ = LinearEyeDepth(tapRawDepth, _ZBufferParams);
                    if (tapLinearZ < frontViewZ - 0.01f)
                    {
                        tapUV = screenUV;
                    }
                    else
                    {
                        finalBedWS = ComputeWorldSpacePosition(tapUV, tapRawDepth, UNITY_MATRIX_I_VP);
                        refractedDepth = max(input.positionWS.y - finalBedWS.y, 0.0f);
                    }
                }
                else if (hasOpaqueGround)
                {
                    tapUV = screenUV;
                }

                float turbidityMip = clamp(
                    saturate(_Turbidity) * saturate(refractedDepth / max(_AbsorptionDepth, 0.1f)) * _OpaqueColorPyramidMaxMip * 0.65f,
                    0.0f,
                    _OpaqueColorPyramidMaxMip * 0.65f);

                float3 refractedBgPreExposed;
                if (_RefractionEnable != 0u)
                {
                    if (_ChromaticDispersion > 1e-5f)
                    {
                        float2 dispVec = (tapUV - screenUV) * (_ChromaticDispersion * 60.0f);
                        float rCh = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, clamp(tapUV + dispVec, 0.002f.xx, 0.998f.xx), turbidityMip).r;
                        float gCh = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, tapUV, turbidityMip).g;
                        float bCh = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, clamp(tapUV - dispVec, 0.002f.xx, 0.998f.xx), turbidityMip).b;
                        refractedBgPreExposed = float3(rCh, gCh, bCh);
                    }
                    else
                    {
                        refractedBgPreExposed = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, tapUV, turbidityMip).rgb;
                    }
                }
                else
                {
                    refractedBgPreExposed = _OpaqueColorPyramid.SampleLevel(sampler_LinearClamp, screenUV, 0).rgb;
                }
                refractedBgPreExposed = max(refractedBgPreExposed, 0.0f.xxx);

                // -----------------------------------------------------------------
                // 4. Direct Lighting, Shadows, Underwater Caustics & Beer-Lambert
                // -----------------------------------------------------------------
                float perceptualRoughness = clamp(1.0f - _Smoothness, 0.015f, 0.85f);
                float alpha = max(perceptualRoughness * perceptualRoughness, 0.001f);

                float3 directSpec;
                float3 mainLightDirWS;
                float3 mainLightRadiance;
                float mainShadow;
                EvaluateWaterDirectLighting(
                    input.positionWS,
                    N,
                    V,
                    screenUV,
                    pixelCoord,
                    frontViewZ,
                    alpha,
                    ior,
                    directSpec,
                    mainLightDirWS,
                    mainLightRadiance,
                    mainShadow);

                // Physical submerged wet-ground darkening (water index-matches porous stone/soil, darkening albedo ~30%)
                float wetFactor = smoothstep(0.0f, max(_EdgeFadeDepth * 0.45f, 0.008f), restDepth);
                float wetDarken = lerp(1.0f, 1.0f - _WetShoreDarkening, wetFactor);

                // Projected animated underwater caustics on reconstructed seabedWS
                float3 causticsPreExposed = 0.0f.xxx;
                float causticsMask = 0.0f;
                if (_CausticsStrength > 1e-4f && hasOpaqueGround)
                {
                    float3 lightRefract = refract(-mainLightDirWS, float3(0.0f, 1.0f, 0.0f), rcp(ior));
                    float2 lightProjOffset = lightRefract.xz / max(abs(lightRefract.y), 0.25f) * refractedDepth;
                    float2 causticPosXZ = finalBedWS.xz + lightProjOffset + totalSlope * min(refractedDepth * 0.45f, 0.35f);
                    float rawCaustic = VividEvaluateShallowCaustics(causticPosXZ, effectiveFlowDir, time, _CausticsScale, _CausticsSpeed);

                    // Interactive ripples gently focus light rays into brighter local caustic filaments
                    float rippleFocus = 1.0f + saturate(length(swe.slopeXZ) * 0.95f) * 0.65f;
                    float depthFade = smoothstep(0.0f, max(_EdgeFadeDepth * 1.4f, 0.02f), refractedDepth)
                                    * exp(-refractedDepth / max(_CausticsDepthFade, 0.1f));
                    float sunElevation = saturate(mainLightDirWS.y * 2.5f);
                    causticsMask = rawCaustic * rippleFocus * depthFade * mainShadow * sunElevation;
                    // Modulate caustics proportionally to refracted seabed luminance so bright stone never clips
                    float3 causticTint = min(mainLightRadiance, 3.5f.xxx) * _CausticsColor.rgb;
                    causticsPreExposed = VividApplyPreExposure(causticTint * (causticsMask * _CausticsStrength * 0.14f));
                }

                // Beer-Lambert spectral absorption + turbid water body tint
                float effectivePath = refractedDepth / max(abs(refractDir.y), 0.2f);
                float3 shallowTint = lerp(float3(1.0f, 1.0f, 1.0f), _ShallowColor.rgb, shoreFade);
                float3 transmittance = VividWaterBeerLambert(_DeepColor.rgb, _AbsorptionDepth, effectivePath) * shallowTint;
                float depthRatio = saturate(1.0f - exp(-effectivePath / max(_AbsorptionDepth, 0.05f)));

                float3 skyAmbient = EvaluateWaterSkyEnvironment(float3(0.0f, 1.0f, 0.0f), 0.9f);
                float3 volumeLit = _DeepColor.rgb * (skyAmbient * 0.45f + min(mainLightRadiance, 3.5f.xxx) * (0.16f * mainShadow + 0.04f));

                // Backlit forward subsurface scattering through wave crests and shallow sunlit water
                float3 sss = 0.0f.xxx;
                if (_SubsurfaceScatterStrength > 1e-4f)
                {
                    float phase = VividWaterHenyeyGreenstein(dot(-V, mainLightDirWS), _SubsurfaceAnisotropy);
                    float crestFactor = saturate(0.25f + max(input.waveHeight, 0.0f) * 10.0f + saturate(length(swe.slopeXZ)) * 0.55f);
                    float sssDepthWeight = saturate(effectivePath * 1.1f) * exp(-effectivePath * 0.45f);
                    sss = _SubsurfaceScatterColor.rgb * min(mainLightRadiance, 3.5f.xxx)
                        * (phase * crestFactor * sssDepthWeight * _SubsurfaceScatterStrength * 0.35f * (0.35f + 0.65f * mainShadow));
                }

                float3 underwaterPreExposed =
                    (refractedBgPreExposed * wetDarken + causticsPreExposed) * transmittance
                    + VividApplyPreExposure(volumeLit * lerp(depthRatio * 0.30f, 0.85f, _Turbidity * depthRatio) + sss)
                      * (1.0f - transmittance * (1.0f - _Turbidity * 0.55f));

                if (debugMode == 3u)
                    return float4(underwaterPreExposed, 1.0f);

                // -----------------------------------------------------------------
                // 5. Dielectric Fresnel + Sky IBL + Lightweight Screen-Space Reflection
                // -----------------------------------------------------------------
                float F = VividWaterFresnelDielectric(NdotV, ior) * shoreFade;
                float3 R = reflect(-V, N);
                // Prevent reflection ray from dipping into the ground below horizon on steep ripples
                R.y = max(R.y, 0.015f);
                R = normalize(R);

                float3 skyReflPreExposed = VividApplyPreExposure(EvaluateWaterSkyEnvironment(R, perceptualRoughness));
                float4 ssr = TraceWaterSSR(input.positionWS, R, perceptualRoughness, pixelCoord);
                float3 envReflPreExposed = lerp(skyReflPreExposed, ssr.rgb, ssr.a) * _ReflectionIntensity;
                float3 directSpecPreExposed = VividApplyPreExposure(directSpec) * shoreFade;

                if (debugMode == 4u)
                    return float4(envReflPreExposed * F + directSpecPreExposed, 1.0f);

                float3 waterPreExposed = lerp(underwaterPreExposed, envReflPreExposed, F) + directSpecPreExposed;

                // -----------------------------------------------------------------
                // 6. Shoreline & Interactive Disturbance Contact Foam
                // -----------------------------------------------------------------
                float foamNoise = VividEvaluateWaterFoamNoise(input.positionWS.xz, effectiveFlowDir, time, _FoamScale);
                float foamDetail = VividEvaluateWaterFoamNoise(input.positionWS.xz, -effectiveFlowDir, time * 0.7f, _FoamScale * 2.15f);
                float organicFoamMask = saturate(foamNoise * 0.65f + foamDetail * 0.35f);

                float shoreBand = (1.0f - smoothstep(0.0f, max(_FoamDepth, 0.002f), restDepth))
                                * smoothstep(0.0f, max(_EdgeFadeDepth * 0.25f, 0.002f), restDepth);
                float shoreFoam = smoothstep(0.56f, 0.86f, organicFoamMask + shoreBand * 0.32f) * shoreBand * _FoamIntensity;

                // Softly noise-broken disturbance foam so wakes look like airy sea-foam rather than solid white ribbons
                float slopeCrest = saturate((length(swe.slopeXZ) - 0.95f) * 0.65f);
                float disturbEnergy = saturate((swe.foam * 0.48f + slopeCrest * 0.40f) * _DisturbanceFoamBoost);
                float disturbFoam = smoothstep(0.32f, 0.88f, organicFoamMask * 0.85f + disturbEnergy * 0.55f) * disturbEnergy;
                float totalFoam = saturate(shoreFoam + disturbFoam);

                if (debugMode == 5u)
                    return float4(VividApplyPreExposure(float3(causticsMask, totalFoam, shoreFade)), 1.0f);

                if (totalFoam > 1e-4f)
                {
                    float foamNdotL = saturate(dot(N, mainLightDirWS) * 0.65f + 0.35f);
                    float3 foamLit = _FoamColor.rgb * (min(mainLightRadiance, 2.2f.xxx) * (0.38f * foamNdotL * mainShadow) + min(skyAmbient, 1.2f.xxx) * 0.42f);
                    waterPreExposed = lerp(waterPreExposed, VividApplyPreExposure(foamLit), totalFoam);
                }

                // Seamless blend to untouched background at zero-depth shoreline contact
                float3 untouchedBg = _OpaqueColorPyramid.SampleLevel(sampler_PointClamp, screenUV, 0).rgb;
                waterPreExposed = lerp(untouchedBg * wetDarken, waterPreExposed, saturate(shoreFade + totalFoam));

                // -----------------------------------------------------------------
                // 7. Aerial Perspective / Environment Fog & Volumetric Smoke
                // -----------------------------------------------------------------
                float4 envFog = VividEvaluateEnvironmentAerialPerspectiveAndFog(input.positionWS, input.positionCS.xy);
                float opaqueSurfaceWeight = saturate(F + totalFoam + (1.0f - dot(transmittance, float3(0.333333f, 0.333333f, 0.333333f))) * shoreFade);
                float3 finalColor = waterPreExposed * lerp(1.0f, envFog.a, opaqueSurfaceWeight) + envFog.rgb * opaqueSurfaceWeight;
                finalColor = VividApplyHeterogeneousVolumeToOpaqueRefraction(finalColor, input.positionWS, input.positionCS.xy);

                return float4(max(finalColor, 0.0f.xxx), 1.0f);
            }
            ENDHLSL
        }
    }

    FallBack Off
}
