// Physically-Based Native Substrate Eye Shader (UE5 Substrate EyeBxDF + HDRP Cornea Refraction + Burley Sclera SSS)
//   - Pass 1 (VividPreDepth):            Depth prepass for early-Z Substrate GBuffer export
//   - Pass 2 (ShadowCaster):             Standard shadow caster
//   - Pass 3 (VividGBuffer):             Cornea Snell refraction + iris parallax + dynamic pupil dilation +
//                                        hybrid texture/procedural anatomical iris stroma & sclera capillaries +
//                                        direct 9-slice Substrate Eye Closure write (VIVID_SUBSTRATE_MODE_EYE)
//                                        with inline sclera Christensen-Burley SSS for SubsurfaceScatteringPass
//   - Pass 4 (MotionVectors):            Standard object motion vectors
//   - Pass 5 (ReferencedPathtracingDXR): Reference Path Tracing DXR compatibility
//   - 100% SRP Batcher compatible across all passes via shared HLSLINCLUDE UnityPerMaterial CBuffer.
Shader "VividRP/Material/Eye/SubstrateEye"
{
    Properties
    {
        [Header(Anatomical Geometry)]
        _EyeRadius ("Eyeball Radius (Local Units)", Float) = 0.5
        _IrisRadius ("Iris Normalized Radius (r / R)", Range(0.25, 0.70)) = 0.48
        _LimbusWidth ("Limbus Transition Width", Range(0.01, 0.14)) = 0.055
        _IrisDepthOffset ("Iris Recessed Depth Ratio", Range(0.0, 0.35)) = 0.14
        _RefractionDepthScale ("Cornea Parallax Depth Scale", Range(0.0, 2.5)) = 1.25
        _IrisConcavity ("Iris Concave Bowl Slope", Range(0.0, 1.5)) = 0.72
        _PupilRadius ("Base Pupil Radius (Iris Ratio)", Range(0.10, 0.60)) = 0.30
        _PupilScale ("Dynamic Pupil Dilation", Range(0.35, 1.85)) = 1.0

        [Header(Cornea and Caustics)]
        _CorneaIOR ("Cornea Index of Refraction", Range(1.10, 1.80)) = 1.376
        _CorneaRoughness ("Cornea Roughness", Range(0.01, 0.35)) = 0.025
        _ScleraRoughness ("Sclera Wet Roughness", Range(0.04, 0.60)) = 0.12
        _CausticStrength ("Cornea-to-Iris Caustic Strength", Range(0.0, 4.0)) = 1.85
        _LimbusDarkening ("Limbal Ring Darkening", Range(0.0, 1.0)) = 0.72
        _EyelidShadowStrength ("Upper Socket AO Strength", Range(0.0, 1.0)) = 0.32

        [Header(Iris Appearance and Procedural Stroma)]
        _IrisMap ("Iris Texture (Optional, White = Procedural)", 2D) = "white" {}
        [Normal] _IrisNormalMap ("Iris Normal Map (Optional)", 2D) = "bump" {}
        _IrisNormalScale ("Iris Normal / Fiber Bump Scale", Range(0.0, 2.0)) = 0.85
        _IrisOuterColor ("Iris Outer Stroma Color", Color) = (0.14, 0.38, 0.56, 1.0)
        _IrisInnerColor ("Iris Collarette / Inner Ring Color", Color) = (0.62, 0.42, 0.16, 1.0)
        _LimbusColor ("Limbal Ring Color", Color) = (0.04, 0.07, 0.11, 1.0)
        _IrisBrightness ("Iris Albedo Multiplier", Range(0.2, 2.5)) = 1.20
        _ProceduralDetailStrength ("Procedural Fiber & Vein Strength", Range(0.0, 1.0)) = 1.0
        _IrisFiberScale ("Procedural Iris Fiber Frequency", Range(8.0, 96.0)) = 42.0
        _IrisSeed ("Procedural Pattern Seed", Float) = 1.0

        [Header(Sclera and Subsurface Scattering)]
        _ScleraMap ("Sclera Texture (Optional, White = Procedural)", 2D) = "white" {}
        [Normal] _ScleraNormalMap ("Sclera Normal Map (Optional)", 2D) = "bump" {}
        _ScleraNormalScale ("Sclera Micro-Bump Scale", Range(0.0, 2.0)) = 0.35
        _ScleraColor ("Sclera Base Color", Color) = (0.93, 0.89, 0.85, 1.0)
        _ScleraCornerTint ("Sclera Peripheral Vascular Tint", Color) = (0.76, 0.34, 0.30, 1.0)
        _ScleraVeinStrength ("Procedural Capillary Vein Strength", Range(0.0, 1.0)) = 0.42
        _ScleraSubsurfaceWeight ("Sclera Burley SSS Weight", Range(0.0, 1.0)) = 0.85
        _ScleraSubsurfaceColor ("Sclera SSS Tint", Color) = (0.92, 0.44, 0.36, 1.0)
        _ScleraSubsurfaceRadius ("Sclera SSS Radius (m)", Range(0.0005, 0.03)) = 0.008
        _ScleraSubsurfaceRadiusScale ("Sclera SSS MFP RGB Scale", Vector) = (1.0, 0.42, 0.28, 0.0)

        // Hidden StandardLitInput compatibility properties for SRP Batcher & ReferencedPathtracingDXR parity
        [HideInInspector] [MainTexture] _BaseMap ("Base Map", 2D) = "white" {}
        [HideInInspector] [MainColor] _BaseColor ("Base Color", Color) = (1.0, 1.0, 1.0, 1.0)
        [HideInInspector] _EmissionColor ("Emission Color", Color) = (0.0, 0.0, 0.0, 1.0)
        [HideInInspector] _TransmissionColor ("Transmission Color", Color) = (1.0, 1.0, 1.0, 1.0)
        [HideInInspector] _TransmissionScatter ("Transmission Scatter", Color) = (0.0, 0.0, 0.0, 1.0)
        [HideInInspector] _SubsurfaceColor ("Subsurface Color", Color) = (0.92, 0.44, 0.36, 1.0)
        [HideInInspector] _SubsurfaceRadiusScale ("Subsurface Radius Scale", Vector) = (1.0, 0.42, 0.28, 0.0)
        [HideInInspector] _Cutoff ("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        [HideInInspector] _Smoothness ("Smoothness", Range(0.0, 1.0)) = 0.96
        [HideInInspector] _SmoothnessTextureChannel ("Smoothness Channel", Float) = 0.0
        [HideInInspector] _Metallic ("Metallic", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _MetallicRemapMin ("Metallic Remap Min", Float) = 0.0
        [HideInInspector] _MetallicRemapMax ("Metallic Remap Max", Float) = 1.0
        [HideInInspector] _SmoothnessRemapMin ("Smoothness Remap Min", Float) = 0.0
        [HideInInspector] _SmoothnessRemapMax ("Smoothness Remap Max", Float) = 1.0
        [HideInInspector] _AORemapMin ("AO Remap Min", Float) = 0.0
        [HideInInspector] _AORemapMax ("AO Remap Max", Float) = 1.0
        [HideInInspector] _BumpScale ("Normal Scale", Float) = 1.0
        [HideInInspector] _OcclusionStrength ("Occlusion Strength", Range(0.0, 1.0)) = 1.0
        [HideInInspector] _ClearCoatMask ("Clear Coat Mask", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _ClearCoatSmoothness ("Clear Coat Smoothness", Range(0.0, 1.0)) = 0.97
        [HideInInspector] _AlphaClip ("Alpha Clip", Float) = 0.0
        [HideInInspector] _WorkflowMode ("Workflow Mode", Float) = 0.0
        [HideInInspector] _ReceiveSSR ("Receive SSR", Float) = 1.0
        [HideInInspector] _ReceiveDecals ("Receive Decals", Float) = 0.0
        [HideInInspector] _ThinWalledTransmission ("Thin Walled", Float) = 0.0
        [HideInInspector] _TransmissionWeight ("Transmission Weight", Float) = 0.0
        [HideInInspector] _TransmissionDepth ("Transmission Depth", Float) = 0.0
        [HideInInspector] _TransmissionScatterAnisotropy ("Transmission Anisotropy", Float) = 0.0
        [HideInInspector] _SpecularIOR ("Specular IOR", Float) = 1.376
        [HideInInspector] _SubsurfaceWeight ("Subsurface Weight", Float) = 0.0
        [HideInInspector] _SubsurfaceRadius ("Subsurface Radius", Float) = 0.008
        [HideInInspector] _SubsurfaceScatterAnisotropy ("Subsurface Anisotropy", Float) = 0.0
        [HideInInspector] _SubsurfaceTransmissionWeight ("Subsurface Transmission", Float) = 0.0
        [HideInInspector] _OpacityMap ("Opacity Map", 2D) = "white" {}
        [HideInInspector] _TransmissionMap ("Transmission Map", 2D) = "white" {}
        [HideInInspector] _RMOMap ("RMO Map", 2D) = "white" {}
        [HideInInspector] _MetallicGlossMap ("Metallic Map", 2D) = "white" {}
        [HideInInspector] _RoughnessMap ("Roughness Map", 2D) = "white" {}
        [HideInInspector] _BumpMap ("Bump Map", 2D) = "bump" {}
        [HideInInspector] _OcclusionMap ("Occlusion Map", 2D) = "white" {}
        [HideInInspector] _EmissionMap ("Emission Map", 2D) = "black" {}
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "RenderPipeline" = "VividRenderPipeline"
        }

        // Unified SRP Batcher UnityPerMaterial extension + declaration shared by all raster & DXR passes.
        HLSLINCLUDE
            #define VIVIDRP_STANDARD_LIT_UNITY_PER_MATERIAL_EXTENSION \
                float4 _IrisOuterColor; \
                float4 _IrisInnerColor; \
                float4 _LimbusColor; \
                float4 _ScleraColor; \
                float4 _ScleraCornerTint; \
                float4 _ScleraSubsurfaceColor; \
                float4 _ScleraSubsurfaceRadiusScale; \
                float _EyeRadius; \
                float _IrisRadius; \
                float _LimbusWidth; \
                float _IrisDepthOffset; \
                float _RefractionDepthScale; \
                float _IrisConcavity; \
                float _PupilRadius; \
                float _PupilScale; \
                float _CorneaIOR; \
                float _CorneaRoughness; \
                float _ScleraRoughness; \
                float _CausticStrength; \
                float _LimbusDarkening; \
                float _EyelidShadowStrength; \
                float _IrisNormalScale; \
                float _IrisBrightness; \
                float _ProceduralDetailStrength; \
                float _IrisFiberScale; \
                float _IrisSeed; \
                float _ScleraNormalScale; \
                float _ScleraVeinStrength; \
                float _ScleraSubsurfaceWeight; \
                float _ScleraSubsurfaceRadius;

            #define VIVIDRP_EYE_DECLARE_UNITY_PER_MATERIAL_CBUFFER \
                CBUFFER_START(UnityPerMaterial) \
                    float4 _BaseColor; \
                    float4 _BaseMap_ST; \
                    float4 _EmissionColor; \
                    float4 _TransmissionColor; \
                    float4 _TransmissionScatter; \
                    float4 _SubsurfaceColor; \
                    float4 _SubsurfaceRadiusScale; \
                    float _Cutoff; \
                    float _Smoothness; \
                    float _SmoothnessTextureChannel; \
                    float _Metallic; \
                    float _MetallicRemapMin; \
                    float _MetallicRemapMax; \
                    float _SmoothnessRemapMin; \
                    float _SmoothnessRemapMax; \
                    float _AORemapMin; \
                    float _AORemapMax; \
                    float _BumpScale; \
                    float _OcclusionStrength; \
                    float _ClearCoatMask; \
                    float _ClearCoatSmoothness; \
                    float _AlphaClip; \
                    float _WorkflowMode; \
                    float _ReceiveSSR; \
                    float _ReceiveDecals; \
                    float _ThinWalledTransmission; \
                    float _TransmissionWeight; \
                    float _TransmissionDepth; \
                    float _TransmissionScatterAnisotropy; \
                    float _SpecularIOR; \
                    float _SubsurfaceWeight; \
                    float _SubsurfaceRadius; \
                    float _SubsurfaceScatterAnisotropy; \
                    float _SubsurfaceTransmissionWeight; \
                    VIVIDRP_STANDARD_LIT_UNITY_PER_MATERIAL_EXTENSION \
                CBUFFER_END
        ENDHLSL

        // =========================================================================
        // Pass 1: VividPreDepth
        // =========================================================================
        Pass
        {
            Name "VividPreDepth"
            Tags { "LightMode" = "VividPreDepth" }

            Blend One Zero
            ZWrite On
            ZTest LEqual
            Cull Back
            ColorMask 0

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #pragma vertex VertDepth
            #pragma fragment FragDepth

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"

            VIVIDRP_EYE_DECLARE_UNITY_PER_MATERIAL_CBUFFER

            struct Attributes
            {
                float3 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings VertDepth(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                o.positionCS = TransformObjectToHClip(input.positionOS);
                return o;
            }

            void FragDepth(Varyings input)
            {
            }
            ENDHLSL
        }

        // =========================================================================
        // Pass 2: ShadowCaster
        // =========================================================================
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" "VividVSMCaster" = "2" "VividVSMConservativeBounds" = "1" }

            ZWrite On
            ZTest LEqual
            Cull Back
            ColorMask 0

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #pragma multi_compile_fragment _ VIVID_VSM_CASTER
            #pragma require randomwrite : VIVID_VSM_CASTER
            #pragma vertex VertShadow
            #pragma fragment FragShadow

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapCaster.hlsl"

            VIVIDRP_EYE_DECLARE_UNITY_PER_MATERIAL_CBUFFER

            float4 _ShadowBias;

            struct Attributes
            {
                float3 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings VertShadow(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                float4 posCS = TransformObjectToHClip(input.positionOS);
            #if UNITY_REVERSED_Z
                float clampedZ = min(posCS.z, posCS.w * UNITY_NEAR_CLIP_VALUE);
            #else
                float clampedZ = max(posCS.z, posCS.w * UNITY_NEAR_CLIP_VALUE);
            #endif
                posCS.z = lerp(posCS.z, clampedZ, round(_ShadowBias.z) == 1.0 ? 1.0 : 0.0);
                o.positionCS = posCS;
                return o;
            }

            void FragShadow(Varyings input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
            #if defined(VIVID_VSM_CASTER)
                VividWriteVSMDepth(input.positionCS);
            #endif
            }
            ENDHLSL
        }

        // =========================================================================
        // Pass 3: VividGBuffer (Native Substrate Eye Closure Writer)
        // =========================================================================
        Pass
        {
            Name "VividGBuffer"
            Tags { "LightMode" = "VividGBuffer" }

            Blend One Zero
            ZWrite Off
            ZTest Equal
            Cull Back

            HLSLPROGRAM
            #pragma target 5.0
            #pragma require randomwrite
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #pragma vertex VertEye
            #pragma fragment FragEyeGBuffer

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/SurfaceSummaryGBuffer.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividSubstrateBuffer.hlsl"

            VIVIDRP_EYE_DECLARE_UNITY_PER_MATERIAL_CBUFFER

            TEXTURE2D(_IrisMap);
            SAMPLER(sampler_IrisMap);
            TEXTURE2D(_IrisNormalMap);
            SAMPLER(sampler_IrisNormalMap);
            TEXTURE2D(_ScleraMap);
            SAMPLER(sampler_ScleraMap);
            TEXTURE2D(_ScleraNormalMap);
            SAMPLER(sampler_ScleraNormalMap);

            uint _WriteSubstrateClosureBuffer;
            RWTexture2DArray<uint> _OutSubstrateClosureBuffer : register(u5);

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
                float3 positionOS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
                float3 normalOS : TEXCOORD3;
                float4 tangentWS : TEXCOORD4;
                float2 uv0 : TEXCOORD5;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            // Fast periodic value noise for procedural iris stroma fibers & sclera capillaries
            float EyeHash21(float2 p)
            {
                p = frac(p * float2(123.34f, 456.21f));
                p += dot(p, p + 45.32f);
                return frac(p.x * p.y);
            }

            float EyeValueNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0f - 2.0f * f);
                float a = EyeHash21(i);
                float b = EyeHash21(i + float2(1.0f, 0.0f));
                float c = EyeHash21(i + float2(0.0f, 1.0f));
                float d = EyeHash21(i + float2(1.0f, 1.0f));
                return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
            }

            float EyeFbm(float2 p)
            {
                float sum = 0.0f;
                float amp = 0.5f;
                [unroll]
                for (int i = 0; i < 4; ++i)
                {
                    sum += amp * EyeValueNoise(p);
                    p = p * 2.07f + float2(13.7f, 7.3f);
                    amp *= 0.5f;
                }
                return sum;
            }

            // Periodic angular noise (seamless at -pi / +pi)
            float EyeAngularNoise(float angle, float radial, float freqAngle, float freqRadial, float seed)
            {
                float2 ring = float2(cos(angle), sin(angle)) * (freqAngle * 0.25f);
                return EyeValueNoise(ring + float2(radial * freqRadial + seed * 17.3f, seed * 9.1f));
            }

            // Evaluates anatomical procedural iris stroma (fibers, collarette, crypts, limbus) and height for micro-bump
            void EvaluateProceduralIris(
                float2 irisDisk,
                float rPupil,
                float fiberScale,
                float seed,
                out float3 irisAlbedo,
                out float stromaHeight,
                out float pupilMask)
            {
                float r = length(irisDisk);
                float angle = atan2(irisDisk.y, irisDisk.x);

                // Smooth antialiased pupil edge (slight organic scalloped pupil ruff)
                float ruff = (EyeAngularNoise(angle, 0.0f, 18.0f, 1.0f, seed) - 0.5f) * 0.012f;
                float effPupil = clamp(rPupil + ruff, 0.06f, 0.78f);
                pupilMask = 1.0f - smoothstep(effPupil - 0.018f, effPupil + 0.022f, r);

                // Remap radial coordinate from pupil edge (0) to limbus (1)
                float u = saturate((r - effPupil) / max(1.0f - effPupil, 1e-3f));

                // Organic angular domain warp for intertwined fibrous trabeculae
                float warp1 = EyeAngularNoise(angle, u, 14.0f, 3.5f, seed + 1.1f) - 0.5f;
                float warp2 = EyeAngularNoise(angle + warp1 * 0.35f, u, 28.0f, 6.0f, seed + 3.7f) - 0.5f;
                float warpedAngle = angle + warp1 * 0.14f + warp2 * 0.06f;

                // Multi-frequency radial fibers (integer angular harmonics for zero -pi/+pi seam)
                float fScale1 = max(round(fiberScale), 8.0f);
                float fScale2 = fScale1 * 2.0f;
                float f1 = sin(warpedAngle * fScale1 + u * 2.5f) * 0.5f + 0.5f;
                float f2 = sin((warpedAngle - warp1 * 0.22f) * fScale2 - u * 4.0f) * 0.5f + 0.5f;
                float f3 = EyeAngularNoise(warpedAngle, u * 0.65f, fScale1 * 0.85f, 5.5f, seed + 5.2f);
                float fibers = saturate(f1 * 0.45f + f2 * 0.30f + f3 * 0.45f);

                // Collarette zigzag ridge around u ~ 0.32 (classic anatomical iris feature)
                float collarettePos = 0.30f + 0.06f * (EyeAngularNoise(angle, 0.3f, 11.0f, 1.0f, seed + 8.4f) - 0.5f);
                float collaretteDist = abs(u - collarettePos);
                float collaretteRidge = exp(-collaretteDist * collaretteDist * 110.0f);

                // Fuchs' crypts (dark cavities near collarette) & concentric contraction furrows near outer iris
                float cryptNoise = EyeAngularNoise(warpedAngle, u, 16.0f, 4.0f, seed + 11.9f);
                float crypts = smoothstep(0.62f, 0.86f, cryptNoise) * exp(-collaretteDist * 5.0f);
                float furrows = pow(saturate(sin(u * 26.0f + warp1 * 3.0f) * 0.5f + 0.5f), 5.0f) * smoothstep(0.45f, 0.85f, u);

                // Color layering: outer stroma -> radial fiber highlights -> golden-amber collarette -> dark limbus
                float3 outerCol = _IrisOuterColor.rgb;
                float3 innerCol = _IrisInnerColor.rgb;
                float3 limbusCol = _LimbusColor.rgb;

                float innerBlend = smoothstep(collarettePos + 0.18f, max(collarettePos - 0.14f, 0.0f), u);
                float3 baseCol = lerp(outerCol, innerCol, innerBlend * 0.88f);
                baseCol = lerp(baseCol * 0.62f, baseCol * 1.42f + innerCol * 0.12f, fibers);
                baseCol += innerCol * (collaretteRidge * 0.42f);
                baseCol *= (1.0f - crypts * 0.62f) * (1.0f - furrows * 0.28f);

                // Dark pigmented limbal ring near outer edge of iris
                float limbusRing = smoothstep(0.76f, 0.99f, u);
                baseCol = lerp(baseCol, limbusCol, limbusRing * saturate(_LimbusDarkening));

                // Deep jet-black pupil cavity
                irisAlbedo = lerp(baseCol * _IrisBrightness, float3(0.0012f, 0.0012f, 0.0015f), pupilMask);
                stromaHeight = (fibers * 0.55f + collaretteRidge * 0.65f - crypts * 0.55f - furrows * 0.25f) * (1.0f - pupilMask);
            }

            // Evaluates anatomical procedural sclera (ivory base + peripheral vascular redness + branching capillary veins)
            void EvaluateProceduralSclera(
                float3 pOS,
                float irisRadius,
                float seed,
                out float3 scleraAlbedo,
                out float veinHeight)
            {
                float radialDist = length(pOS.xy);
                float fromLimbus = saturate((radialDist - irisRadius) / max(1.0f - irisRadius, 1e-3f));
                float angle = atan2(pOS.y, pOS.x);

                // Subtle organic warm-pink peripheral vascular blush away from the limbus
                float blushNoise = EyeFbm(pOS.xy * 4.5f + seed * 3.1f);
                float cornerMask = smoothstep(0.18f, 0.92f, fromLimbus) * lerp(0.65f, 1.25f, blushNoise);
                // Slightly stronger redness along horizontal medial/lateral sides (y near 0)
                float horizWeight = lerp(0.55f, 1.0f, pow(abs(cos(angle)), 1.6f));
                float3 baseSclera = lerp(_ScleraColor.rgb, _ScleraCornerTint.rgb, saturate(cornerMask * horizWeight * 0.48f));

                // Delicate branching capillary veins via ridged domain-warped fBm
                float2 vp = pOS.xy * 6.5f + float2(seed * 4.3f, seed * 2.7f);
                float2 warp = float2(EyeFbm(vp * 1.4f), EyeFbm(vp * 1.4f + float2(5.2f, 1.3f))) - 0.5f;
                float n1 = EyeFbm(vp + warp * 1.85f);
                float n2 = EyeFbm(vp * 2.3f - warp * 1.45f + float2(2.7f, 6.1f));
                float ridge1 = pow(saturate(1.0f - abs(n1 * 2.0f - 1.0f)), 9.0f);
                float ridge2 = pow(saturate(1.0f - abs(n2 * 2.0f - 1.0f)), 11.0f);
                float veinFade = smoothstep(0.08f, 0.48f, fromLimbus) * horizWeight;
                float veins = saturate((ridge1 * 0.75f + ridge2 * 0.55f) * veinFade * _ScleraVeinStrength);

                float3 veinColor = float3(0.58f, 0.11f, 0.10f);
                scleraAlbedo = lerp(baseSclera, veinColor, veins * 0.72f);
                veinHeight = veins;
            }

            Varyings VertEye(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);

                float3 posWS = TransformObjectToWorld(input.positionOS);
                o.positionWS = posWS;
                o.positionOS = input.positionOS;
                o.positionCS = TransformWorldToHClip(posWS);
                o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                o.normalOS = SafeNormalize(input.normalOS);
                o.tangentWS = float4(
                    TransformObjectToWorldDir(input.tangentOS.xyz),
                    input.tangentOS.w * GetOddNegativeScale());
                o.uv0 = input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
                return o;
            }

            [earlydepthstencil]
            VividSurfaceSummaryGBufferOutput FragEyeGBuffer(Varyings input)
            {
                UNITY_SETUP_INSTANCE_ID(input);

                uint2 pixelCoord = (uint2)input.positionCS.xy;
                float3 V_ws = SafeNormalize(GetWorldSpaceCameraViewDir(input.positionWS));
                float3 geomN_ws = SafeNormalize(input.normalWS);

                // Normalized object-space coordinates (eyeball visual axis = +Z)
                float invRadius = rcp(max(_EyeRadius, 1e-4f));
                float3 pOS = input.positionOS * invRadius;
                float3 corneaN_os = SafeNormalize(input.normalOS);
                float radialDist = length(pOS.xy);
                float frontHemisphere = smoothstep(-0.05f, 0.15f, pOS.z);

                // Smooth limbus transition mask (1 = inside iris/cornea, 0 = sclera)
                float irisR = clamp(_IrisRadius, 0.15f, 0.80f);
                float limbusW = max(_LimbusWidth, 0.005f);
                float irisMask = (1.0f - smoothstep(irisR - limbusW, irisR + limbusW * 0.55f, radialDist)) * frontHemisphere;

                // -------------------------------------------------------------------------
                // 1. Physical Cornea Snell Refraction & Iris Parallax (Object Space)
                // -------------------------------------------------------------------------
                float3 V_os = SafeNormalize(TransformWorldToObjectDir(V_ws));
                float corneaIor = clamp(_CorneaIOR, 1.05f, 2.0f);
                float3 T_os = refract(-V_os, corneaN_os, rcp(corneaIor));
                if (dot(T_os, T_os) < 1e-4f)
                    T_os = -V_os;
                else
                    T_os = normalize(T_os);

                float irisPlaneZ = sqrt(max(1.0f - irisR * irisR, 0.01f)) - _IrisDepthOffset;
                float heightAboveIris = max(pOS.z - irisPlaneZ, 0.0f) * _RefractionDepthScale;
                float tHit = heightAboveIris / max(-T_os.z, 0.22f);
                float2 refractedXY = pOS.xy + T_os.xy * tHit;
                float2 irisDisk = refractedXY / irisR;
                float2 irisUV = saturate(irisDisk * 0.5f + 0.5f);

                // -------------------------------------------------------------------------
                // 2. Hybrid Procedural + Artist Texture Iris & Sclera Albedo + Micro-Bump
                // -------------------------------------------------------------------------
                float rPupil = clamp(_PupilRadius * _PupilScale, 0.08f, 0.72f);
                float3 procIrisColor;
                float stromaHeight;
                float pupilMask;
                EvaluateProceduralIris(irisDisk, rPupil, _IrisFiberScale, _IrisSeed, procIrisColor, stromaHeight, pupilMask);

                float3 texIrisColor = SAMPLE_TEXTURE2D(_IrisMap, sampler_IrisMap, irisUV).rgb;
                float3 irisColor = lerp(texIrisColor * _IrisOuterColor.rgb * _IrisBrightness, procIrisColor * texIrisColor, saturate(_ProceduralDetailStrength));

                float3 procScleraColor;
                float veinHeight;
                EvaluateProceduralSclera(pOS, irisR, _IrisSeed, procScleraColor, veinHeight);
                float3 texScleraColor = SAMPLE_TEXTURE2D(_ScleraMap, sampler_ScleraMap, input.uv0).rgb;
                float3 scleraColor = lerp(texScleraColor * _ScleraColor.rgb, procScleraColor * texScleraColor, saturate(_ProceduralDetailStrength));

                // Subtle anatomical limbus ring darkening across the transition zone
                float limbusBand = 4.0f * irisMask * (1.0f - irisMask);
                float3 combinedDiffuse = lerp(scleraColor, irisColor, irisMask);
                combinedDiffuse = lerp(combinedDiffuse, _LimbusColor.rgb * 0.65f, limbusBand * saturate(_LimbusDarkening) * 0.45f);

                // -------------------------------------------------------------------------
                // 3. Dual-Normal Construction:
                //    - corneaNormalWS: glossy wet cornea dome (smooth) / sclera micro-bump
                //    - irisNormalWS:   concave iris bowl + stroma radial fiber micro-bump
                //    - irisPlaneNormalWS: eye forward axis (+Z in object space -> world space)
                // -------------------------------------------------------------------------
                float3 T_ws = input.tangentWS.xyz - geomN_ws * dot(input.tangentWS.xyz, geomN_ws);
                float tLenSq = dot(T_ws, T_ws);
                T_ws = tLenSq > 1e-8f ? T_ws * rsqrt(tLenSq) : float3(1.0f, 0.0f, 0.0f);
                float3 B_ws = cross(geomN_ws, T_ws) * (input.tangentWS.w < 0.0f ? -1.0f : 1.0f);

                // Sclera normal map + procedural capillary micro-bump (suppressed inside smooth cornea!)
                float3 scleraNormalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_ScleraNormalMap, sampler_ScleraNormalMap, input.uv0), _ScleraNormalScale);
                float2 veinGrad = float2(ddx(veinHeight), ddy(veinHeight)) * (1.8f * _ScleraNormalScale * saturate(_ProceduralDetailStrength));
                scleraNormalTS = SafeNormalize(scleraNormalTS + float3(-veinGrad.x, -veinGrad.y, 0.0f));
                float3 scleraN_ws = SafeNormalize(T_ws * scleraNormalTS.x + B_ws * scleraNormalTS.y + geomN_ws * scleraNormalTS.z);
                float3 corneaN_ws = SafeNormalize(lerp(scleraN_ws, geomN_ws, irisMask));

                // Concave iris bowl normal in Object Space: slopes INWARD so oblique light illuminates opposite side!
                float2 clampedDisk = irisDisk / max(length(irisDisk), 1.0f);
                float3 concaveIrisN_os = SafeNormalize(float3(-clampedDisk * _IrisConcavity * (1.0f - pupilMask * 0.85f), 1.0f));
                float3 irisN_base_ws = SafeNormalize(TransformObjectToWorldNormal(concaveIrisN_os));

                // Add iris normal map + procedural stroma fiber height derivatives
                float3 irisNormalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_IrisNormalMap, sampler_IrisNormalMap, irisUV), _IrisNormalScale);
                float3 eyeRightWS = SafeNormalize(TransformObjectToWorldDir(float3(1.0f, 0.0f, 0.0f)));
                float3 eyeUpWS = SafeNormalize(TransformObjectToWorldDir(float3(0.0f, 1.0f, 0.0f)));
                float3 irisPlaneN_ws = SafeNormalize(TransformObjectToWorldNormal(float3(0.0f, 0.0f, 1.0f)));

                // Analytical screen-space gradient of procedural stroma height projected onto iris plane
                float hDx = ddx(stromaHeight);
                float hDy = ddy(stromaHeight);
                float3 dPdx = ddx(input.positionWS);
                float3 dPdy = ddy(input.positionWS);
                float3 surfGrad = cross(dPdy, irisN_base_ws) * hDx + cross(irisN_base_ws, dPdx) * hDy;
                float det = dot(dPdx, cross(dPdy, irisN_base_ws));
                float3 stromaBumpWS = (abs(det) > 1e-8f) ? (surfGrad / det) * (0.008f * _IrisNormalScale * saturate(_ProceduralDetailStrength)) : 0.0f.xxx;
                stromaBumpWS = clamp(stromaBumpWS, -0.35f.xxx, 0.35f.xxx);

                float3 irisN_ws = SafeNormalize(
                    irisN_base_ws
                    + eyeRightWS * (irisNormalTS.x * 0.45f)
                    + eyeUpWS * (irisNormalTS.y * 0.45f)
                    - stromaBumpWS);

                // Subtle macro socket / upper eyelid soft ambient occlusion
                float upperLidAo = lerp(1.0f, 1.0f - saturate(pOS.y * 1.15f + 0.12f) * _EyelidShadowStrength, 1.0f);
                float rearFadeAo = lerp(0.55f, 1.0f, smoothstep(-0.35f, 0.25f, pOS.z));
                float ao = saturate(upperLidAo * rearFadeAo * _OcclusionStrength);
                float irisShadow = saturate(lerp(1.0f, 1.0f - smoothstep(0.75f, 1.02f, length(irisDisk)) * 0.32f, irisMask));

                // -------------------------------------------------------------------------
                // 4. Pack & Write Native 9-Slice Substrate Eye Closure (36 B/px)
                // -------------------------------------------------------------------------
                VividSubstrateEyeInputs eyeInputs;
                eyeInputs.diffuseColor = saturate(combinedDiffuse);
                eyeInputs.corneaNormalWS = corneaN_ws;
                eyeInputs.irisNormalWS = irisN_ws;
                eyeInputs.irisPlaneNormalWS = irisPlaneN_ws;
                eyeInputs.irisMask = irisMask;
                eyeInputs.corneaRoughness = clamp(_CorneaRoughness, 0.015f, 1.0f);
                eyeInputs.scleraRoughness = clamp(_ScleraRoughness, 0.04f, 1.0f);
                eyeInputs.corneaIor = corneaIor;
                eyeInputs.causticStrength = clamp(_CausticStrength, 0.0f, VIVID_SUBSTRATE_EYE_MAX_CAUSTIC_STRENGTH);
                eyeInputs.irisShadow = irisShadow;
                eyeInputs.ambientOcclusion = ao;
                eyeInputs.scleraSubsurfaceWeight = saturate(_ScleraSubsurfaceWeight);
                eyeInputs.scleraSubsurfaceColor = saturate(_ScleraSubsurfaceColor.rgb);
                eyeInputs.scleraSubsurfaceMfp = max(_ScleraSubsurfaceRadius * max(_ScleraSubsurfaceRadiusScale.rgb, 0.05f.xxx), VIVID_SUBSTRATE_SSS_MFP_MIN_METERS.xxx);
                eyeInputs.scleraTransmissionScale = 0.20f;

                if (_WriteSubstrateClosureBuffer != 0u)
                {
                    uint headerFlags = 0u;
                    if (_ReceiveDecals > 0.5f)
                        headerFlags |= VIVID_SUBSTRATE_FLAG_RECEIVE_DECALS;
                    VividWriteSubstrateEye(
                        _OutSubstrateClosureBuffer,
                        pixelCoord,
                        eyeInputs,
                        headerFlags);
                }

                VividSurfaceSummaryData summary = VividBuildEyeSubstrateTopLayerSummary(
                    eyeInputs,
                    _ReceiveSSR > 0.5f,
                    _ReceiveDecals > 0.5f);
                return VividPackSurfaceSummaryGBuffer(summary);
            }
            ENDHLSL
        }

        // =========================================================================
        // Pass 4: MotionVectors
        // =========================================================================
        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }

            ColorMask RGBA
            ZWrite Off
            ZTest LEqual
            Cull Back
            Stencil
            {
                WriteMask 32
                Ref 32
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
            #pragma target 5.0
            #pragma use_dxc
            #pragma multi_compile_instancing
            #pragma instancing_options renderinglayer
            #pragma vertex VertMotion
            #pragma fragment FragMotion

            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/MotionVectorsCommon.hlsl"

            VIVIDRP_EYE_DECLARE_UNITY_PER_MATERIAL_CBUFFER

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 previousPositionOS : TEXCOORD4;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 currClipPos : TEXCOORD0;
                float4 prevClipPos : TEXCOORD1;
                float moved : TEXCOORD2;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            Varyings VertMotion(Attributes input)
            {
                Varyings o;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, o);
                float3 currWS = TransformObjectToWorld(input.positionOS);
                float3 prevOS = unity_MotionVectorsParams.x > 0.0f ? input.previousPositionOS : input.positionOS;
                float3 prevWS = mul(UNITY_PREV_MATRIX_M, float4(prevOS, 1.0f)).xyz;
                o.positionCS = TransformWorldToHClip(currWS);
                o.currClipPos = mul(_NonJitteredViewProjMatrix, float4(currWS, 1.0f));
                o.prevClipPos = mul(_PrevViewProjMatrix, float4(prevWS, 1.0f));
                o.moved = any(abs(currWS - prevWS) > 1e-5f) ? 1.0f : 0.0f;
                return o;
            }

            VividMotionVectorOutput FragMotion(Varyings input)
            {
                UNITY_SETUP_INSTANCE_ID(input);
                if (input.moved > 0.0f)
                    return EncodeMotionVectorFromCsPositions(input.currClipPos, input.prevClipPos);
                return EncodeCameraMotionVectorFromCsPositions(input.currClipPos, input.prevClipPos);
            }
            ENDHLSL
        }

        // =========================================================================
        // Pass 5: Reference Path Tracing Compatibility
        // =========================================================================
        Pass
        {
            Name "ReferencedPathtracingDXR"
            Tags { "LightMode" = "ReferencedPathtracingDXR" }

            HLSLPROGRAM
            #pragma only_renderers d3d11 xboxseries ps5 switch2
            #pragma raytracing surface_shader
            #pragma multi_compile_raytracing _ VIVIDRP_REFERENCE_PT_FP16
            #pragma multi_compile _ INSTANCING_ON
            #pragma shader_feature_local_raytracing _NORMALMAP
            #pragma shader_feature_local_raytracing _CLEARCOAT

            #include "Packages/com.vivid.render-pipelines/Shaders/Material/ShaderPass/ReferencedPathtracing.hlsl"
            ENDHLSL
        }
    }

    FallBack Off
}
