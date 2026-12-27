// VividRP Route A Stylized Character Eye Material (Sclera / Iris / Brow & Eyelash)
//   - Sclera   : Soft upper-eyelid socket gradient + attenuated bang shadow (never crushes to black).
//   - Iris     : Concave tangent-space parallax + reversed crescent caustic glow + dual dynamic catchlights
//                + optional MatCap reflection + minimum luminance floor for vivid eyes in dark interiors.
//   - BrowLash : Crisp anime eyebrow / upper eyelash shading with AlphaClip support.
//   - Hair-Over-Eye Transparency (VividToonEyeOverlay pass):
//       ZTest Greater + ZWrite Off + Stencil Equal 192 (visible bangs) + _OpaqueDepthTexture depth-window check
//       so brows/lashes/irises softly show through the character's own bangs with layered opacity.
Shader "VividRP/Material/Toon/ToonEye"
{
    Properties
    {
        [Main(SurfaceOptions, _, on, off)] _SurfaceOptions("Surface Options", Float) = 1
        [SubKeywordEnum(SurfaceOptions, Iris, Sclera, BrowLash, CorneaBlend, EyeShadow)] _ToonEyePart("Eye Component", Float) = 0
        [SubEnum(SurfaceOptions, AlphaBlend, 0, Additive, 1, Multiply, 2)] _EyeBlendMode("Overlay Blend Mode (CorneaBlend/EyeShadow)", Float) = 0
        [Sub(SurfaceOptions)] _EyeBlendOpacity("Overlay Opacity (CorneaBlend/EyeShadow)", Range(0.0, 2.0)) = 1.0
        [SubEnum(SurfaceOptions, Back, 2, Front, 1, Off, 0)] _Cull("Cull Mode", Float) = 2
        [SubToggle(SurfaceOptions, _ALPHATEST_ON)] _AlphaClip("Alpha Clipping", Float) = 0
        [Sub(SurfaceOptions)] _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        [SubToggle(SurfaceOptions, _)] _ReceiveDecals("Receive Decals", Float) = 0
        [HideInInspector] _SrcBlend("Src Blend", Float) = 1
        [HideInInspector] _DstBlend("Dst Blend", Float) = 0
        [HideInInspector] _ZTest("ZTest Mode", Float) = 3
        [HideInInspector] _StencilRef("Stencil Ref", Float) = 144
        [HideInInspector] _StencilWriteMask("Stencil Write Mask", Float) = 208

        [Main(BaseInputs, _, on, off)] _BaseInputs("Eye Albedo & Masks", Float) = 1
        [MainTexture] [Tex(BaseInputs, _BaseColor)] _BaseMap("Eye Base Map (sRGB)", 2D) = "white" {}
        [HideInInspector] [MainColor] _BaseColor("Base Tint", Color) = (1, 1, 1, 1)
        [TilingOffset(BaseInputs)] _BaseMap_ST("Base UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Tex(BaseInputs)] _MatCapMap("Eye Reflection MatCap (Optional)", 2D) = "black" {}
        [Sub(BaseInputs)] _MatCapIntensity("MatCap Reflection Intensity", Range(0.0, 2.0)) = 0.25

        [Main(IrisAndSclera, _, on, off)] _EyeDetailGroup("Iris Parallax, Caustics & Catchlights", Float) = 1
        [Sub(IrisAndSclera)] _IrisParallaxDepth("Concave Iris Parallax Depth", Range(0.0, 0.35)) = 0.08
        [Sub(IrisAndSclera)] _PupilParallaxDepth("Deep Pupil Extra Parallax Depth", Range(0.0, 0.35)) = 0.09
        [Sub(IrisAndSclera)] _PupilRadius("Deep Pupil Radius (Norm 0..1)", Range(0.05, 0.65)) = 0.28
        [Sub(IrisAndSclera)] _PupilSoftness("Deep Pupil Edge Softness", Range(0.005, 0.25)) = 0.07
        [Sub(IrisAndSclera)] _PupilColor("Deep Pupil Core Tint", Color) = (0.14, 0.05, 0.28, 1.0)
        [Sub(IrisAndSclera)] _IrisCenterUV("Iris Center UV", Vector) = (0.5, 0.5, 0, 0)
        [Sub(IrisAndSclera)] _IrisRadiusUV("Iris Radius UV", Range(0.05, 0.65)) = 0.48
        [Sub(IrisAndSclera)] _CorneaIOR("Cornea Refraction IOR", Range(1.0, 1.8)) = 1.336
        [Sub(IrisAndSclera)] _CorneaCurvature("Cornea Dome Curvature", Range(0.0, 1.0)) = 0.42
        [Sub(IrisAndSclera)] _CorneaFresnelStrength("Cornea Liquid Sheen Strength", Range(0.0, 2.0)) = 0.40
        [Sub(IrisAndSclera)] _IrisCausticColor("Lower Crescent Caustic Color", Color) = (0.92, 0.96, 1.0, 1.0)
        [Sub(IrisAndSclera)] _IrisCausticStrength("Crescent Caustic Strength", Range(0.0, 2.5)) = 0.65
        [Sub(IrisAndSclera)] _CatchlightColor("Catchlight Color", Color) = (1.0, 1.0, 1.0, 1.0)
        [Sub(IrisAndSclera)] _CatchlightIntensity("Procedural Catchlight Intensity", Range(0.0, 3.0)) = 1.05
        [Sub(IrisAndSclera)] _CatchlightPrimary("Primary Catchlight (XY:UV, Z:Radius, W:Soft)", Vector) = (0.64, 0.66, 0.075, 0.018)
        [Sub(IrisAndSclera)] _CatchlightSecondary("Secondary Catchlight (XY:UV, Z:Radius, W:Soft)", Vector) = (0.36, 0.36, 0.038, 0.014)
        [Sub(IrisAndSclera)] _CatchlightParallax("Catchlight View Shift", Range(0.0, 0.25)) = 0.055
        [Sub(IrisAndSclera)] _EyeHighlightShadowWeight("Catchlight Shadow Attenuation (0.8*sh+0.2)", Range(0.0, 1.0)) = 1.0
        [Sub(IrisAndSclera)] _IrisMinBrightness("Iris Minimum Emissive Floor", Range(0.0, 1.0)) = 0.24
        [Sub(IrisAndSclera)] _EyelidShadowStrength("Sclera Upper Lid Gradient AO", Range(0.0, 1.0)) = 0.35
        [Sub(IrisAndSclera)] _EyelidShadowColor("Sclera Lid Shadow Tint", Color) = (0.68, 0.66, 0.78, 1.0)

        [Main(BangShadow, _, on, off)] _BangShadowGroup("Bang Shadow Reception (Sclera / Iris)", Float) = 1
        [Sub(BangShadow)] _BangShadowOffset("Bang Shadow Offset Scale", Range(0.0, 3.0)) = 1.0
        [Sub(BangShadow)] _BangShadowDepthBias("Bang Shadow Depth Bias (m)", Range(0.001, 0.05)) = 0.004
        [Sub(BangShadow)] _BangShadowMaxThickness("Bang Shadow Max Thickness (m)", Range(0.04, 0.45)) = 0.16
        [Sub(BangShadow)] _BangShadowFilterRadius("Bang Shadow Soft Edge (px)", Range(0.0, 3.0)) = 1.15
        [Sub(BangShadow)] _BangShadowMaxElevation("Bang Shadow Max Pitch Sin", Range(0.2, 0.95)) = 0.65
        [Sub(BangShadow)] _BangShadowStrength("Eye Bang Shadow Strength (Soft)", Range(0.0, 1.0)) = 0.45
        [Sub(BangShadow)] _BangShadowTint("Eye Bang Shadow Tint", Color) = (0.72, 0.70, 0.80, 1.0)

        [Main(FaceSDFSync, _, on, off)] _FaceSdfSyncGroup("Shared Face SDF Shadow Sync (UV1)", Float) = 1
        [Tex(FaceSDFSync)] _FaceSDFMap("Shared Face SDF Map (Linear RGBA)", 2D) = "white" {}
        [NoScaleOffset] [Tex(FaceSDFSync)] _FaceSDFOmniMap("Shared Face SDF Omni Map (R:Top G:Bot BA:BentN, Linear)", 2D) = "gray" {}
        [SubToggle(FaceSDFSync, _)] _UseFaceSDF("Sync Shadow With Face SDF", Float) = 0
        [SubToggle(FaceSDFSync, _)] _FaceSDFUseUV1("Sample Face SDF With UV1", Float) = 1
        [SubToggle(FaceSDFSync, _)] _FaceSDFFlipX("Flip Face SDF Left/Right", Float) = 0
        [Sub(FaceSDFSync)] _FaceSDFSoftness("Face SDF Softness", Range(0.004, 0.25)) = 0.06
        [Sub(FaceSDFSync)] _FaceSDFPitchStrength("Omnidirectional Pitch Strength", Range(0.0, 1.0)) = 1.0
        [Sub(FaceSDFSync)] _FaceSDFMaxUpSin("Pitch Soft-Knee Max Up Sin", Range(0.15, 1.0)) = 1.0
        [Sub(FaceSDFSync)] _FaceSDFMaxDownSin("Pitch Soft-Knee Max Down Sin", Range(0.15, 1.0)) = 1.0
        [HideInInspector] _FaceSDFPitchFade("Overhead Pitch Fade Start (Legacy)", Range(0.5, 0.98)) = 0.85
        [Sub(FaceSDFSync)] _FaceSDFShadowWeight("Eye Face SDF Influence", Range(0.0, 1.0)) = 0.72

        [Main(ToonShading, _, on, off)] _ToonShading("Shading & Lighting", Float) = 1
        [VividToonRamp(ToonShading, _RampRowIndex)] _RampAtlas("Ramp Atlas (Optional)", 2D) = "white" {}
        [SubToggle(ToonShading, _)] _UseRampAtlas("Use Ramp Atlas", Float) = 0
        [Sub(ToonShading)] _RampRowIndex("Ramp Row (0..1)", Range(0.0, 1.0)) = 0.5
        [Sub(ToonShading)] _ShadowTint("Shadow Tint", Color) = (0.74, 0.70, 0.82, 1.0)
        [Sub(ToonShading)] _RampOffset("Terminator Offset", Range(-0.5, 0.5)) = 0.12
        [Sub(ToonShading)] _RampSoftness("Terminator Softness", Range(0.004, 0.5)) = 0.15
        [Sub(ToonShading)] _EnvShadowWeight("Scene Shadow Weight", Range(0.0, 1.0)) = 0.20
        [Sub(ToonShading)] _DirShadowLightOffset("Shadow Light-Dir Offset (m, GFL2=0.10)", Range(0.0, 0.35)) = 0.0
        [Sub(ToonShading)] _AmbientWeight("Sky Ambient Weight", Range(0.0, 1.5)) = 0.80
        [Sub(ToonShading)] _MinAmbientFloor("Min Ambient Floor", Range(0.0, 0.5)) = 0.12
        [Sub(ToonShading)] _FogWeight("Environment Fog Weight", Range(0.0, 1.0)) = 1.0

        [Main(StylizedPBR, _, on, off)] _StylizedPBRGroup("Cornea IBL & Global Illumination", Float) = 1
        [Tex(StylizedPBR)] _RMOMap("RMO Map (R:Rough G:Metal B:AO A:Reserved)", 2D) = "white" {}
        [Sub(StylizedPBR)] _CorneaRoughness("Cornea Roughness (Fallback Without RMO)", Range(0.06, 0.55)) = 0.08
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _RoughnessRemapMin, _RoughnessRemapMax)] _RoughnessRemap("RMO Roughness Remap", Range(0.06, 0.98)) = 1.0
        [HideInInspector] _RoughnessRemapMin("Roughness Remap Min", Range(0.06, 0.98)) = 0.06
        [HideInInspector] _RoughnessRemapMax("Roughness Remap Max", Range(0.06, 0.98)) = 0.55
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _MetallicRemapMin, _MetallicRemapMax)] _MetallicRemap("RMO Metallic Remap", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _MetallicRemapMin("Metallic Remap Min", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _MetallicRemapMax("Metallic Remap Max", Range(0.0, 1.0)) = 0.0
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _AORemapMin, _AORemapMax)] _AORemap("RMO AO Remap", Range(0.0, 1.0)) = 1.0
        [HideInInspector] _AORemapMin("AO Remap Min", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _AORemapMax("AO Remap Max", Range(0.0, 1.0)) = 1.0
        [Sub(StylizedPBR)] _CorneaIBLIntensity("Cornea Sky / Probe IBL", Range(0.0, 2.5)) = 0.72
        [Sub(StylizedPBR)] _CelDiffuseBlend("Cel Ramp Blend (0:PBR 1:Cel)", Range(0.0, 1.0)) = 0.35
        [Sub(StylizedPBR)] _EyeGTAOWeight("Sclera / Socket GTAO Weight", Range(0.0, 1.0)) = 0.25
        [Sub(StylizedPBR)] _EyeLumenGIWeight("Lumen Real-Time GI Weight", Range(0.0, 1.0)) = 0.75
        [Sub(StylizedPBR)] _IndirectChromaPreserve("GI Shadow Chroma Preserve", Range(0.0, 1.0)) = 0.75

        [Main(HairOverEye, _, on, off)] _EyeOverlayGroup("Hair-Over-Eye Transparency (Through Bangs)", Float) = 1
        [Sub(HairOverEye)] _EyeOverlayAlpha("Through-Bang Opacity (Brow~0.75 Iris~0.30 Sclera~0)", Range(0.0, 1.0)) = 0.35
        [Sub(HairOverEye)] _EyeOverlayTint("Through-Bang Color Tint", Color) = (0.95, 0.92, 0.96, 1.0)
        [Sub(HairOverEye)] _EyeOverlayBrightness("Through-Bang Brightness", Range(0.2, 1.5)) = 0.92

        [HideInInspector] _MainTex("Base Map", 2D) = "white" {}
        [HideInInspector] _Color("Base Color", Color) = (1, 1, 1, 1)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
            "RenderPipeline" = "VividRenderPipeline"
        }

        HLSLINCLUDE
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _BaseMap_ST;
                float _Cutoff;
                float _AlphaClip;
                float _ReceiveDecals;
                float _EyeBlendMode;
                float _EyeBlendOpacity;
                float _MatCapIntensity;
                float _IrisParallaxDepth;
                float _PupilParallaxDepth;
                float _PupilRadius;
                float _PupilSoftness;
                float4 _PupilColor;
                float4 _IrisCenterUV;
                float _IrisRadiusUV;
                float _CorneaIOR;
                float _CorneaCurvature;
                float _CorneaFresnelStrength;
                float4 _IrisCausticColor;
                float _IrisCausticStrength;
                float4 _CatchlightColor;
                float _CatchlightIntensity;
                float4 _CatchlightPrimary;
                float4 _CatchlightSecondary;
                float _CatchlightParallax;
                float _EyeHighlightShadowWeight;
                float _IrisMinBrightness;
                float _EyelidShadowStrength;
                float4 _EyelidShadowColor;
                float _BangShadowOffset;
                float _BangShadowDepthBias;
                float _BangShadowMaxThickness;
                float _BangShadowFilterRadius;
                float _BangShadowMaxElevation;
                float _BangShadowStrength;
                float4 _BangShadowTint;
                float _UseFaceSDF;
                float _FaceSDFUseUV1;
                float _FaceSDFFlipX;
                float _FaceSDFSoftness;
                float _FaceSDFPitchStrength;
                float _FaceSDFMaxUpSin;
                float _FaceSDFMaxDownSin;
                float _FaceSDFPitchFade;
                float _FaceSDFShadowWeight;
                float _UseRampAtlas;
                float _RampRowIndex;
                float4 _ShadowTint;
                float _RampOffset;
                float _RampSoftness;
                float _EnvShadowWeight;
                float _DirShadowLightOffset;
                float _AmbientWeight;
                float _MinAmbientFloor;
                float _FogWeight;
                float _CorneaRoughness;
                float _RoughnessRemapMin;
                float _RoughnessRemapMax;
                float _MetallicRemapMin;
                float _MetallicRemapMax;
                float _AORemapMin;
                float _AORemapMax;
                float _CorneaIBLIntensity;
                float _CelDiffuseBlend;
                float _EyeGTAOWeight;
                float _EyeLumenGIWeight;
                float _IndirectChromaPreserve;
                float _EyeOverlayAlpha;
                float4 _EyeOverlayTint;
                float _EyeOverlayBrightness;
            CBUFFER_END

            TEXTURE2D(_BaseMap);    SAMPLER(sampler_BaseMap);
            TEXTURE2D(_RMOMap);     SAMPLER(sampler_RMOMap);
            TEXTURE2D(_MatCapMap);  SAMPLER(sampler_MatCapMap);
            TEXTURE2D(_FaceSDFMap); SAMPLER(sampler_FaceSDFMap);
            TEXTURE2D(_FaceSDFOmniMap);
            TEXTURE2D(_RampAtlas);  SAMPLER(sampler_RampAtlas);

            // Multi-layer Snell-refracted concave iris bowl POM + extra deep pupil layer parallax.
            // Keeps outer limbus (r >= 1) anchored at height 0 while recessing stroma & deep pupil smoothly.
            void VividToonEvaluateEyeParallax(
                float2 baseUV,
                float3 viewTS,
                out float2 irisUV,
                out float2 pupilUV,
                out float3 corneaNormalTS,
                out float normalizedIrisR)
            {
                float2 irisCenter = _IrisCenterUV.xy;
                float irisRad = max(_IrisRadiusUV, 0.05f);
                float2 localNorm = (baseUV - irisCenter) * rcp(irisRad);
                float r2 = dot(localNorm, localNorm);
                normalizedIrisR = sqrt(r2);

                // Smooth convex cornea dome normal in tangent space
                float2 domeXY = localNorm * saturate(_CorneaCurvature) * saturate(1.15f - r2 * 0.30f);
                float domeZ = sqrt(max(1.0f - min(dot(domeXY, domeXY), 0.85f), 0.15f));
                corneaNormalTS = SafeNormalize(float3(domeXY, domeZ));

                irisUV = baseUV;
                pupilUV = baseUV;

                float irisDepth = max(_IrisParallaxDepth, 0.0f);
                float pupilExtraDepth = max(_PupilParallaxDepth, 0.0f);
                if (irisDepth <= 1e-5f && pupilExtraDepth <= 1e-5f)
                    return;

                float invIOR = rcp(max(_CorneaIOR, 1.0f));
                float3 refractedDir = refract(-SafeNormalize(viewTS), corneaNormalTS, invIOR);
                float refrZ = max(-refractedDir.z, 0.28f);
                float2 raySlopeUV = (refractedDir.xy * rcp(refrZ)) * irisRad;

                // 4-step iterative concave bowl intersection: height(r) = irisDepth * (1 - r^2)^1.35
                float2 currUV = baseUV;
                [unroll]
                for (int i = 0; i < 4; i++)
                {
                    float2 loc = (currUV - irisCenter) * rcp(irisRad);
                    float radSq = saturate(dot(loc, loc));
                    float bowlProfile = pow(saturate(1.0f - radSq), 1.35f);
                    float2 targetUV = baseUV + raySlopeUV * (irisDepth * bowlProfile);
                    currUV = lerp(currUV, targetUV, 0.65f);
                }

                float2 finalLoc = (currUV - irisCenter) * rcp(irisRad);
                float finalLen = length(finalLoc);
                if (finalLen > 0.995f)
                    currUV = irisCenter + finalLoc * (0.995f * rcp(finalLen) * irisRad);
                irisUV = currUV;

                // Layer-2 deep pupil slides further inward along the refracted ray inside the iris aperture
                float pupilProfile = pow(saturate(1.0f - min(r2, 1.0f)), 0.85f);
                pupilUV = irisUV + raySlopeUV * (pupilExtraDepth * pupilProfile);
            }
        ENDHLSL

        Pass
        {
            Name "VividPreDepth"
            Tags { "LightMode" = "VividPreDepth" }

            ZWrite On
            ZTest LEqual
            Cull [_Cull]
            ColorMask 0

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex VertToonDepth
                #pragma fragment FragToonDepth

                #define VIVID_TOON_PASS_PREDEPTH 1
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonUtilityPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "VividGBuffer"
            Tags { "LightMode" = "VividGBuffer" }

            ZWrite Off
            ZTest Equal
            Cull [_Cull]

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex VertToonGBufferUnlit
                #pragma fragment FragToonGBufferUnlit

                #define VIVID_TOON_PASS_GBUFFER_UNLIT 1
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonUtilityPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }

            ColorMask RGBA
            ZWrite Off
            ZTest LEqual
            Cull [_Cull]
            Stencil
            {
                WriteMask 32
                Ref 32
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex VertToonMotionVectors
                #pragma fragment FragToonMotionVectors

                #define VIVID_TOON_PASS_MOTION_VECTORS 1
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonUtilityPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "VividToonForward"
            Tags { "LightMode" = "VividToonForward" }

            Blend [_SrcBlend] [_DstBlend]
            ZWrite Off
            ZTest [_ZTest]
            Cull [_Cull]
            Stencil
            {
                WriteMask [_StencilWriteMask]
                Ref [_StencilRef]
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local_fragment _RMOMAP
                #pragma shader_feature_local_fragment _FACE_SDF_OMNI
                #pragma shader_feature_local_fragment _TOONEYEPART_IRIS _TOONEYEPART_SCLERA _TOONEYEPART_BROWLASH _TOONEYEPART_CORNEABLEND _TOONEYEPART_EYESHADOW
                #pragma vertex VertToonEye
                #pragma fragment FragToonEyeForward

                #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonLighting.hlsl"
                #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonBangShadow.hlsl"
                #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Texture.hlsl"

                struct ToonEyeAttributes
                {
                    float3 positionOS : POSITION;
                    float3 normalOS   : NORMAL;
                    float4 tangentOS  : TANGENT;
                    float2 uv0        : TEXCOORD0;
                    float2 uv1        : TEXCOORD1; // Shared FaceSDF UV1 (Kuro / GFL2 eye-face shadow sync)
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };

                struct ToonEyeVaryings
                {
                    float4 positionCS : SV_POSITION;
                    float3 positionWS : TEXCOORD0;
                    float3 normalWS   : TEXCOORD1;
                    float4 tangentWS  : TEXCOORD2;
                    float4 uv01       : TEXCOORD3; // xy = UV0, zw = UV1 (FaceSDF)
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                    UNITY_VERTEX_OUTPUT_STEREO
                };

                ToonEyeVaryings VertToonEye(ToonEyeAttributes input)
                {
                    ToonEyeVaryings o = (ToonEyeVaryings)0;
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_TRANSFER_INSTANCE_ID(input, o);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                    o.positionWS = TransformObjectToWorld(input.positionOS);
                    o.positionCS = TransformWorldToHClip(o.positionWS);
                    o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                    o.tangentWS = float4(
                        TransformObjectToWorldDir(input.tangentOS.xyz),
                        input.tangentOS.w * GetOddNegativeScale());
                    o.uv01 = float4(input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw, input.uv1);
                    return o;
                }

                float VividToonEvalCatchlightDot(float2 uv, float4 params)
                {
                    float radius = max(params.z, 1e-4f);
                    float soft = max(params.w, 1e-4f);
                    float d = length(uv - params.xy);
                    return 1.0f - smoothstep(radius - soft, radius + soft, d);
                }

                float4 FragToonEyeForward(ToonEyeVaryings input) : SV_Target
                {
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                    VividToonSetupPerObject();

                    float2 uv0 = input.uv01.xy;
                    float2 uv1 = input.uv01.zw;

                    float3 N = SafeNormalize(input.normalWS);
                    float3 T = SafeNormalize(input.tangentWS.xyz);
                    float3 B = SafeNormalize(cross(N, T) * input.tangentWS.w);
                    float3 V = SafeNormalize(GetWorldSpaceCameraViewDir(input.positionWS));

                    float2 sampleUV = uv0;
                    float2 pupilUV = uv0;
                    float3 corneaNormalTS = float3(0.0f, 0.0f, 1.0f);
                    float normalizedIrisR = 0.0f;
                    float3 viewTS = SafeNormalize(float3(dot(V, T), dot(V, B), max(dot(V, N), 0.15f)));

                #if defined(_TOONEYEPART_CORNEABLEND) || defined(_TOONEYEPART_EYESHADOW)
                    // GFL2 transparent eye overlay layers (Eyes+ corneal catchlight / EyeShadow translucent lid shadow).
                    // Renders at queue 2488/2490 with ZTest LEqual + ZWrite Off + Stencil WriteMask 0 right after opaque eyes.
                    float2 overlayUV = uv0;
                #if defined(_TOONEYEPART_CORNEABLEND)
                    overlayUV += viewTS.xy * (_CatchlightParallax * 0.5f);
                #endif
                    float4 overlaySample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, overlayUV) * _BaseColor;
                    float overlayAlpha = saturate(overlaySample.a * max(_EyeBlendOpacity, 0.0f));
                    if (overlayAlpha <= 1e-4f)
                        discard;

                #if defined(_TOONEYEPART_EYESHADOW)
                    if (_EyeBlendMode > 1.5f)
                    {
                        // Pure hardware Multiply (Blend DstColor Zero, matching GFL2 EID 3203 BrowsOverlay):
                        // Output dimensionless [0..1] tint multiplier (pre-exposure factors out algebraically).
                        // Tint strictly scales authored shadow darkness so pure-white fade rims stay 1.0 (zero quad seam).
                        float shadowMask = saturate(1.0f - min(overlaySample.r, min(overlaySample.g, overlaySample.b)));
                        float3 tintedMul = lerp(overlaySample.rgb, overlaySample.rgb * _EyelidShadowColor.rgb, saturate(shadowMask * 2.5f));
                        float3 mulFactor = lerp(1.0f.xxx, saturate(tintedMul), overlayAlpha);
                        return float4(mulFactor, 1.0f);
                    }
                #endif

                    float2 ovScreenUV = VividToonComputeScreenUV(input.positionCS.xy);
                    float ovLinearEyeZ = max(-TransformWorldToView(input.positionWS).z, 1e-4f);

                    float3 ovMainL, ovMainLCol;
                    float ovUnusedShadow;
                    VividToonGetMainDirectionalLight(ovMainL, ovMainLCol, ovUnusedShadow);
                    float3 ovClampedLCol = VividToonSoftClampRadiance(ovMainLCol, _ToonGlobalParams0.x);

                    float3 ovHeadF, ovHeadR, ovHeadU;
                    VividToonGetHeadBasisWS(ovHeadF, ovHeadR, ovHeadU);

                    float ovLit = dot(ovHeadF, ovMainL) * 0.35f + 0.65f;
                    if (_UseFaceSDF > 0.5f)
                    {
                        float2 ovFaceUV = (_FaceSDFUseUV1 > 0.5f) ? uv1 : uv0;
                    #if defined(_FACE_SDF_OMNI)
                        float ovSdfLit = VividToonEvaluateFaceSDFOmni(
                            ovFaceUV, ovMainL, ovHeadF, ovHeadR, ovHeadU,
                            _FaceSDFSoftness, _FaceSDFFlipX,
                            _FaceSDFPitchStrength, _FaceSDFMaxUpSin, _FaceSDFMaxDownSin,
                            TEXTURE2D_ARGS(_FaceSDFMap, sampler_FaceSDFMap),
                            _FaceSDFOmniMap);
                    #else
                        float ovSdfLit = VividToonEvaluateFaceSDF(
                            ovFaceUV, ovMainL, ovHeadF, ovHeadR, ovHeadU,
                            _FaceSDFSoftness, _FaceSDFFlipX,
                            _FaceSDFPitchStrength, _FaceSDFMaxUpSin, _FaceSDFMaxDownSin,
                            TEXTURE2D_ARGS(_FaceSDFMap, sampler_FaceSDFMap));
                    #endif
                        ovLit = lerp(ovLit, ovSdfLit, saturate(_FaceSDFShadowWeight));
                    }

                    float3 ovSkyAmbient = VividToonSoftClampRadiance(
                        max(VividSampleAmbientProbe(ovHeadF), 0.0f.xxx) * INV_PI,
                        max(_ToonGlobalParams0.x * 0.6f, 1.0f));
                    float3 ovLightRamp = lerp(_ShadowTint.rgb, 1.0f.xxx, saturate(ovLit));
                    float3 ovLighting = max(ovClampedLCol * ovLightRamp * INV_PI + ovSkyAmbient * _AmbientWeight, max(_MinAmbientFloor, _ToonGlobalParams0.y).xxx);

                #if defined(_TOONEYEPART_EYESHADOW)
                    float3 overlayLinear = saturate(overlaySample.rgb) * _EyelidShadowColor.rgb * ovLighting;
                #else
                    // GFL2 EID 3180 EyesPlus directional shadow attenuation: saturate(NdotL) * dirShadow * 0.8 + 0.2
                    // Keeps corneal catchlights sparkling in direct light while dimming smoothly to 20% in shadow.
                    // Weight VSM cast shadow by _EnvShadowWeight so hat brims harmonize with Face instead of killing one eye.
                    uint2 ovPixelCoord = (uint2)clamp(input.positionCS.xy, 0.0f.xx, VividToonGetScreenDimensions() - 1.0f.xx);
                    float ovRawDirShadow = smoothstep(0.18f, 0.82f, VividToonSampleDirectionalShadow(
                        ovScreenUV, ovLinearEyeZ, input.positionWS, ovMainL, ovPixelCoord, _EnvShadowWeight, _DirShadowLightOffset));
                    float ovDirShadow = lerp(1.0f, ovRawDirShadow, saturate(_EnvShadowWeight));
                    float ovBangVis = lerp(1.0f, VividToonEvaluateScreenSpaceBangShadow(
                        ovScreenUV, ovLinearEyeZ, ovMainL, ovHeadU,
                        _BangShadowOffset, _BangShadowDepthBias, _BangShadowMaxThickness,
                        _BangShadowFilterRadius, _BangShadowMaxElevation), saturate(_BangShadowStrength * 0.65f));
                    float ovFrontLit = saturate(dot(ovHeadF, ovMainL) * 1.15f + 0.15f);
                    float ovShadowAtten = lerp(1.0f, saturate(ovFrontLit * ovDirShadow * ovBangVis) * 0.80f + 0.20f, saturate(_EyeHighlightShadowWeight));

                    float3 corneaOverlayNVS = TransformWorldToViewDir(N, true);
                    float2 corneaMatCapUV = clamp(corneaOverlayNVS.xy * 0.48f + 0.5f, 0.01f.xx, 0.99f.xx);
                    float3 corneaMatCap = SAMPLE_TEXTURE2D(_MatCapMap, sampler_MatCapMap, corneaMatCapUV).rgb * _MatCapIntensity;
                    float3 catchlightLight = lerp(ovLighting, max(ovClampedLCol * INV_PI, 0.65f.xxx), 0.55f);
                    float3 overlayLinear = (saturate(overlaySample.rgb) * catchlightLight
                        + corneaMatCap * ovClampedLCol * INV_PI) * ovShadowAtten;
                #endif

                    overlayLinear *= VividToonGetOverrideTint().rgb;
                    overlayLinear = VividToonApplyHitFlash(overlayLinear, VividToonGetDynamicParams().z);
                    float3 ovPreExposed = VividApplyPreExposure(max(overlayLinear, 0.0f.xxx));
                    if (_FogWeight > 1e-4f && _EyeBlendMode < 0.5f)
                    {
                        float4 ovFog = VividEvaluateEnvironmentAerialPerspectiveAndFog(input.positionWS, input.positionCS.xy);
                        ovPreExposed = lerp(ovPreExposed, ovPreExposed * ovFog.a + ovFog.rgb, saturate(_FogWeight));
                    }
                    return float4(ovPreExposed, overlayAlpha);
                #endif

                #if !defined(_TOONEYEPART_SCLERA) && !defined(_TOONEYEPART_BROWLASH)
                    // Multi-layer Snell-refracted concave iris bowl + deeper recessed pupil parallax
                    VividToonEvaluateEyeParallax(uv0, viewTS, sampleUV, pupilUV, corneaNormalTS, normalizedIrisR);
                #endif

                    float4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, sampleUV) * _BaseColor;
                #if defined(_ALPHATEST_ON)
                    clip(baseSample.a - _Cutoff);
                #else
                    if (_AlphaClip > 0.5f)
                        clip(baseSample.a - _Cutoff);
                #endif

                    float3 albedo = saturate(baseSample.rgb);
                #if !defined(_TOONEYEPART_SCLERA) && !defined(_TOONEYEPART_BROWLASH)
                    // Deep Layer-2 pupil core sliding independently behind the iris stroma aperture
                    if (_PupilParallaxDepth > 1e-4f)
                    {
                        float irisRad = max(_IrisRadiusUV, 0.05f);
                        float pupilR = length((pupilUV - _IrisCenterUV.xy) * rcp(irisRad));
                        float pSoft = max(_PupilSoftness, 0.005f);
                        float pupilDisk = 1.0f - smoothstep(_PupilRadius - pSoft, _PupilRadius + pSoft, pupilR);
                        float apertureGuard = 1.0f - smoothstep(0.74f, 0.92f, normalizedIrisR);
                        float pupilMask = pupilDisk * apertureGuard;
                        albedo = lerp(albedo, albedo * 0.35f + _PupilColor.rgb * 0.65f, pupilMask * 0.82f);
                    }
                #endif
                    float2 screenUV = VividToonComputeScreenUV(input.positionCS.xy);
                    float linearEyeZ = max(-TransformWorldToView(input.positionWS).z, 1e-4f);

                    float3 mainL, mainLCol;
                    float unusedShadow;
                    VividToonGetMainDirectionalLight(mainL, mainLCol, unusedShadow);
                    float3 clampedMainLCol = VividToonSoftClampRadiance(mainLCol, _ToonGlobalParams0.x);

                    float3 headF, headR, headU;
                    VividToonGetHeadBasisWS(headF, headR, headU);

                    float bangVis = 1.0f;
                #if !defined(_TOONEYEPART_BROWLASH)
                    float rawBangVis = VividToonEvaluateScreenSpaceBangShadow(
                        screenUV,
                        linearEyeZ,
                        mainL,
                        headU,
                        _BangShadowOffset,
                        _BangShadowDepthBias,
                        _BangShadowMaxThickness,
                        _BangShadowFilterRadius,
                        _BangShadowMaxElevation);
                    bangVis = lerp(1.0f, rawBangVis, saturate(_BangShadowStrength));
                #endif

                    float3 eyeSpecular = 0.0f.xxx;
                    float3 eyeEmission = 0.0f.xxx;
                    float3 corneaNWS = N;

                #if defined(_TOONEYEPART_SCLERA)
                    // Soft upper-eyelid socket gradient prevents flat white eyeballs while staying crisp.
                    float upperLidMask = smoothstep(0.55f, 0.96f, uv0.y) * saturate(_EyelidShadowStrength);
                    albedo = lerp(albedo, albedo * _EyelidShadowColor.rgb, upperLidMask);
                #elif !defined(_TOONEYEPART_BROWLASH)
                    // Iris mode: reversed crescent caustic + convex cornea MatCap/Fresnel + dual floating catchlights.
                    float irisRad = max(_IrisRadiusUV, 0.05f);
                    float2 localIris = (sampleUV - _IrisCenterUV.xy) * rcp(irisRad);
                    float irisR = length(localIris);
                    float2 rawLightTS = float2(dot(mainL, T), dot(mainL, B));
                    float2 lightDirTS = rawLightTS * rsqrt(max(dot(rawLightTS, rawLightTS), 1e-6f));
                    // Caustic glows on the concave bowl rim opposite the incoming light.
                    float2 localIrisDir = localIris * rsqrt(max(dot(localIris, localIris), 1e-6f));
                    float causticDir = saturate(dot(localIrisDir, -lightDirTS) * 0.7f + 0.3f);
                    float causticRing = smoothstep(0.28f, 0.58f, irisR) * (1.0f - smoothstep(0.72f, 0.96f, irisR));
                    float3 causticGlow = albedo * _IrisCausticColor.rgb * (causticDir * causticRing * _IrisCausticStrength);

                    corneaNWS = SafeNormalize(T * corneaNormalTS.x + B * corneaNormalTS.y + N * corneaNormalTS.z);
                    float3 corneaNormalVS = TransformWorldToViewDir(corneaNWS, true);
                    float2 matCapUV = corneaNormalVS.xy * 0.48f + 0.5f;
                    float3 matCap = SAMPLE_TEXTURE2D(_MatCapMap, sampler_MatCapMap, matCapUV).rgb * _MatCapIntensity;

                    // Glossy wet cornea Fresnel + sharp directional glint floating on top of the convex dome
                    float corneaNdotV = saturate(dot(corneaNWS, V));
                    float corneaFresnel = pow(1.0f - corneaNdotV, 3.2f) * _CorneaFresnelStrength * saturate(1.05f - normalizedIrisR);
                    float3 halfCornea = SafeNormalize(mainL + V);
                    float corneaGlint = pow(saturate(dot(corneaNWS, halfCornea)), 96.0f) * (_CorneaFresnelStrength * 1.4f);
                    float3 corneaSheen = _CatchlightColor.rgb * (corneaFresnel * 0.45f + corneaGlint);

                    float2 catchUV = uv0 + viewTS.xy * _CatchlightParallax;
                    float c1 = VividToonEvalCatchlightDot(catchUV, _CatchlightPrimary);
                    float c2 = VividToonEvalCatchlightDot(catchUV, _CatchlightSecondary);
                    float3 catchlights = _CatchlightColor.rgb * (saturate(c1 + c2 * 0.75f) * _CatchlightIntensity);

                    uint2 irisPixelCoord = (uint2)clamp(input.positionCS.xy, 0.0f.xx, VividToonGetScreenDimensions() - 1.0f.xx);
                    float irisRawDirShadow = smoothstep(0.18f, 0.82f, VividToonSampleDirectionalShadow(
                        screenUV, linearEyeZ, input.positionWS, mainL, irisPixelCoord, _EnvShadowWeight, _DirShadowLightOffset));
                    float irisDirShadow = lerp(1.0f, irisRawDirShadow, saturate(_EnvShadowWeight));
                    float irisFrontLit = saturate(dot(headF, mainL) * 1.15f + 0.15f);
                    float irisCatchAtten = lerp(1.0f, saturate(irisFrontLit * irisDirShadow * bangVis) * 0.80f + 0.20f, saturate(_EyeHighlightShadowWeight));

                    eyeSpecular = (causticGlow + matCap + corneaSheen) * clampedMainLCol;
                    eyeEmission = catchlights * irisCatchAtten + albedo * _IrisMinBrightness;
                #endif

                    float eyeRoughness = clamp(_CorneaRoughness, 0.06f, 0.55f);
                    float eyeMetallic = 0.0f;
                    float eyeRmoAO = 1.0f;
                #if defined(_RMOMAP)
                    float4 rmoSample = SAMPLE_TEXTURE2D(_RMOMap, sampler_RMOMap, sampleUV);
                    VividToonRMOData rmo = VividToonUnpackRMO(
                        rmoSample,
                        _RoughnessRemapMin, _RoughnessRemapMax,
                        _MetallicRemapMin, _MetallicRemapMax,
                        _AORemapMin, _AORemapMax);
                    eyeRoughness = rmo.perceptualRoughness;
                    eyeMetallic = rmo.metallic;
                    eyeRmoAO = rmo.occlusion;
                    // rmo.reservedAlpha is intentionally reserved for future channel expansion.
                #endif

                    VividToonSurfaceData s = VividCreateDefaultToonSurfaceData();
                    s.baseColor = albedo;
                    s.shadowTint = _ShadowTint.rgb;
                    s.normalWS = N;
                    s.viewDirWS = V;
                    s.positionWS = input.positionWS;
                    s.screenUV = screenUV;
                    s.pixelCoord = (uint2)clamp(input.positionCS.xy, 0.0f.xx, VividToonGetScreenDimensions() - 1.0f.xx);
                    s.linearEyeZ = linearEyeZ;
                    s.metallic = eyeMetallic;
                    s.occlusion = eyeRmoAO;
                    s.celDiffuseBlend = _CelDiffuseBlend;
                    s.pbrDiffuseWrap = 0.50f;
                    s.lumenGiWeight = _EyeLumenGIWeight;
                    s.indirectChromaPreserve = _IndirectChromaPreserve;
                #if defined(_TOONEYEPART_SCLERA)
                    s.perceptualRoughness = max(eyeRoughness * 2.0f, 0.16f);
                    s.envSpecIntensity = _CorneaIBLIntensity * 0.28f;
                    s.pbrSpecularIntensity = 0.12f;
                    s.specularStylize = 0.15f;
                    s.gtaoWeight = _EyeGTAOWeight;
                #elif defined(_TOONEYEPART_BROWLASH)
                    s.perceptualRoughness = max(eyeRoughness, 0.55f);
                    s.envSpecIntensity = 0.08f;
                    s.pbrSpecularIntensity = 0.0f;
                    s.gtaoWeight = _EyeGTAOWeight * 0.35f;
                #else
                    s.envNormalWS = corneaNWS;
                    s.perceptualRoughness = eyeRoughness;
                    s.envSpecIntensity = _CorneaIBLIntensity;
                    s.pbrSpecularIntensity = 0.28f;
                    s.specularStylize = 0.20f;
                    s.gtaoWeight = _EyeGTAOWeight * 0.20f;
                #endif
                    s.useRampAtlas = _UseRampAtlas;
                    s.rampRowUV = _RampRowIndex;
                    s.rampOffset = _RampOffset;
                    s.rampSoftness = _RampSoftness;
                    // Eyes ignore harsh geometric self-shadowing; lit smoothly by head orientation,
                    // optional shared UV1 FaceSDF shadow sync (Kuro / GFL2 sclera/lash/brow synchronization), and soft bang shadow.
                    float baseEyeLit = dot(headF, mainL) * 0.35f + 0.65f;
                    if (_UseFaceSDF > 0.5f)
                    {
                        float2 faceSdfUV = (_FaceSDFUseUV1 > 0.5f) ? uv1 : uv0;
                    #if defined(_FACE_SDF_OMNI)
                        float faceSdfLit = VividToonEvaluateFaceSDFOmni(
                            faceSdfUV,
                            mainL,
                            headF,
                            headR,
                            headU,
                            _FaceSDFSoftness,
                            _FaceSDFFlipX,
                            _FaceSDFPitchStrength,
                            _FaceSDFMaxUpSin,
                            _FaceSDFMaxDownSin,
                            TEXTURE2D_ARGS(_FaceSDFMap, sampler_FaceSDFMap),
                            _FaceSDFOmniMap);
                    #else
                        float faceSdfLit = VividToonEvaluateFaceSDF(
                            faceSdfUV,
                            mainL,
                            headF,
                            headR,
                            headU,
                            _FaceSDFSoftness,
                            _FaceSDFFlipX,
                            _FaceSDFPitchStrength,
                            _FaceSDFMaxUpSin,
                            _FaceSDFMaxDownSin,
                            TEXTURE2D_ARGS(_FaceSDFMap, sampler_FaceSDFMap));
                    #endif
                        baseEyeLit = lerp(baseEyeLit, faceSdfLit, saturate(_FaceSDFShadowWeight));
                    }
                    s.customMainShadow = saturate(baseEyeLit * bangVis);
                    s.customShadowTint = _BangShadowTint.rgb;
                    s.customShadowTintWeight = saturate(1.0f - bangVis);
                    s.envShadowWeight = _EnvShadowWeight;
                    s.dirShadowLightOffset = _DirShadowLightOffset;
                    s.directSpecular = eyeSpecular;
                    s.rimIntensity = 0.0f;
                    s.emission = eyeEmission;
                    s.minAmbientFloor = _MinAmbientFloor;
                    s.ambientWeight = _AmbientWeight;
                    s.fogWeight = _FogWeight;

                    float3 finalColor = VividToonEvaluateLighting(s, TEXTURE2D_ARGS(_RampAtlas, sampler_RampAtlas));
                    return float4(finalColor, 1.0f);
                }
            ENDHLSL
        }

        // Stencil Bang Shadow receiver pass for Sclera (seamless with Face) and optional soft Iris shading.
        // Executes inside ToonBangProjection after VividCharHairShadow flips Bit6/Bit7 (80 -> 144 while keeping Bit 4).
        // Uses pure hardware Multiply (Blend DstColor Zero) with ZTest Equal so pre-rendered EyeShadow & EyesPlus
        // overlays are preserved and naturally attenuated without overwriting or double-exposing.
        Pass
        {
            Name "VividCharFaceShadow"
            Tags { "LightMode" = "VividCharFaceShadow" }

            Blend DstColor Zero
            ZWrite Off
            ZTest Equal
            Cull [_Cull]
            Stencil
            {
                Ref 144
                ReadMask 208
                WriteMask 192
                Comp Equal
                Pass Invert
            }

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex VertToonEyeBangShadow
                #pragma fragment FragToonEyeBangShadow

                #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonLighting.hlsl"

                struct ToonEyeShadowAttributes
                {
                    float3 positionOS : POSITION;
                    float2 uv0        : TEXCOORD0;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };

                struct ToonEyeShadowVaryings
                {
                    float4 positionCS : SV_POSITION;
                    float2 uv0        : TEXCOORD0;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                    UNITY_VERTEX_OUTPUT_STEREO
                };

                ToonEyeShadowVaryings VertToonEyeBangShadow(ToonEyeShadowAttributes input)
                {
                    ToonEyeShadowVaryings o = (ToonEyeShadowVaryings)0;
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_TRANSFER_INSTANCE_ID(input, o);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                    o.positionCS = TransformWorldToHClip(TransformObjectToWorld(input.positionOS));
                    o.uv0 = input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
                    return o;
                }

                float4 FragToonEyeBangShadow(ToonEyeShadowVaryings input) : SV_Target
                {
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                    VividToonSetupPerObject();

                #if defined(_ALPHATEST_ON)
                    float baseAlpha = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv0).a * _BaseColor.a;
                    clip(baseAlpha - _Cutoff);
                #else
                    if (_AlphaClip > 0.5f)
                    {
                        float baseAlpha = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv0).a * _BaseColor.a;
                        clip(baseAlpha - _Cutoff);
                    }
                #endif

                    float3 headF, headR, headU;
                    VividToonGetHeadBasisWS(headF, headR, headU);
                    float3 mainL, mainLCol;
                    float unusedShadow;
                    VividToonGetMainDirectionalLight(mainL, mainLCol, unusedShadow);

                    // Gate by front-facing key light & non-uplight so backlit/shadowed eyes are not double-darkened.
                    float litGate = smoothstep(-0.20f, 0.35f, dot(headF, mainL));
                    float uplightFade = smoothstep(-0.30f, -0.05f, dot(mainL, headU));
                    float shadowWeight = saturate(_BangShadowStrength) * saturate(VividToonGetBangShadowScale()) * litGate * uplightFade;
                    float3 mulFactor = lerp(1.0f.xxx, saturate(_BangShadowTint.rgb), shadowWeight);
                    return float4(mulFactor, 1.0f);
                }
            ENDHLSL
        }

        // Hair-Over-Eye Stylized Transparency Pass (executed by ToonEyeOverlayPass)
        Pass
        {
            Name "VividToonEyeOverlay"
            Tags { "LightMode" = "VividToonEyeOverlay" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Greater
            // Always backface-cull eye/brow/lash overlays so double-sided eye materials never ghost through
            // bangs from behind the head (matching GFL2 D3D11_CULL_BACK on Eyes/Brows/Lashes/Bangs).
            Cull Back
            // Only visible bangs have both Toon bits. Skin also uses bit 6.
            Stencil
            {
                ReadMask 192
                Ref 192
                Comp Equal
            }

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local_fragment _RMOMAP
                #pragma shader_feature_local_fragment _TOONEYEPART_IRIS _TOONEYEPART_SCLERA _TOONEYEPART_BROWLASH _TOONEYEPART_CORNEABLEND _TOONEYEPART_EYESHADOW
                #pragma vertex VertToonEyeOverlay
                #pragma fragment FragToonEyeOverlay

                #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonCommon.hlsl"
                #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/BakedGI.hlsl"
                #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividEnvironmentFogSampling.hlsl"
                #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Texture.hlsl"

                float4 _ToonOverlayLightColor;

                struct ToonEyeOverlayAttributes
                {
                    float3 positionOS : POSITION;
                    float3 normalOS   : NORMAL;
                    float4 tangentOS  : TANGENT;
                    float2 uv0        : TEXCOORD0;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };

                struct ToonEyeOverlayVaryings
                {
                    float4 positionCS : SV_POSITION;
                    float3 positionWS : TEXCOORD0;
                    float3 normalWS   : TEXCOORD1;
                    float4 tangentWS  : TEXCOORD2;
                    float2 uv0        : TEXCOORD3;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                    UNITY_VERTEX_OUTPUT_STEREO
                };

                ToonEyeOverlayVaryings VertToonEyeOverlay(ToonEyeOverlayAttributes input)
                {
                    ToonEyeOverlayVaryings o = (ToonEyeOverlayVaryings)0;
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_TRANSFER_INSTANCE_ID(input, o);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                    o.positionWS = TransformObjectToWorld(input.positionOS);
                    o.positionCS = TransformWorldToHClip(o.positionWS);
                    o.normalWS = TransformObjectToWorldNormal(input.normalOS);
                    o.tangentWS = float4(
                        TransformObjectToWorldDir(input.tangentOS.xyz),
                        input.tangentOS.w * GetOddNegativeScale());
                    o.uv0 = input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
                    return o;
                }

                float4 FragToonEyeOverlay(ToonEyeOverlayVaryings input) : SV_Target
                {
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                    VividToonSetupPerObject();

                    float overlayAlphaBase = _EyeOverlayAlpha * _ToonGlobalParams1.y;
                    if (overlayAlphaBase <= 1e-4f)
                        discard;

                    float3 headF, headR, headU;
                    VividToonGetHeadBasisWS(headF, headR, headU);
                    float3 V = SafeNormalize(GetWorldSpaceCameraViewDir(input.positionWS));
                    float3 N = SafeNormalize(input.normalWS);

                    // Gate hair-over-eye overlay to the front/3-4 viewing cone (full <= ~53 deg, smoothly zero by ~73 deg)
                    // so eyes/brows never ghost through temple side-locks, behind-the-head views, or steep overhead angles.
                    float headFrontFade = smoothstep(0.30f, 0.60f, dot(headF, V));
                #if !defined(_TOONEYEPART_BROWLASH)
                    // Non-lash parts (Iris/CorneaBlend/Sclera) also fade smoothly as their surface turns edge-on.
                    float viewAngleGate = headFrontFade * smoothstep(0.18f, 0.45f, dot(N, V));
                #else
                    float viewAngleGate = headFrontFade;
                #endif
                    if (viewAngleGate <= 1e-4f)
                        discard;

                    float2 sampleUV = input.uv0;
                #if !defined(_TOONEYEPART_SCLERA) && !defined(_TOONEYEPART_BROWLASH) && !defined(_TOONEYEPART_CORNEABLEND) && !defined(_TOONEYEPART_EYESHADOW)
                    float3 T = SafeNormalize(input.tangentWS.xyz);
                    float3 B = SafeNormalize(cross(N, T) * input.tangentWS.w);
                    float3 viewTS = SafeNormalize(float3(dot(V, T), dot(V, B), max(dot(V, N), 0.15f)));
                    float2 unusedPupilUV;
                    float3 unusedCorneaN;
                    float unusedR;
                    VividToonEvaluateEyeParallax(input.uv0, viewTS, sampleUV, unusedPupilUV, unusedCorneaN, unusedR);
                #endif

                    float4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, sampleUV) * _BaseColor;
                #if defined(_ALPHATEST_ON)
                    clip(baseSample.a - _Cutoff);
                #else
                    if (_AlphaClip > 0.5f)
                        clip(baseSample.a - _Cutoff);
                #endif

                    // Multi-character depth window check against pre-outline _OpaqueDepthTexture (bang surface depth).
                    // Prevents character A's bangs from revealing character B's eyes behind them.
                    float2 screenUV = VividToonComputeScreenUV(input.positionCS.xy);
                    float eyeLinearZ = max(-TransformWorldToView(input.positionWS).z, 1e-4f);
                    float depthWindow = 1.0f;
                    if (_ToonHasOpaqueDepth != 0u)
                    {
                        float bangLinearZ = VividToonSampleOpaqueLinearEyeDepth(screenUV);
                        float depthGap = eyeLinearZ - bangLinearZ;
                        float maxGap = max(_ToonGlobalParams1.z, 0.02f);
                        depthWindow = step(-0.002f, depthGap) * (1.0f - smoothstep(maxGap * 0.65f, maxGap, depthGap));
                    }

                    float alpha = saturate(overlayAlphaBase * viewAngleGate * depthWindow * baseSample.a);
                    if (alpha <= 1e-4f)
                        discard;

                    float3 sceneLight = VividToonSoftClampRadiance(_ToonOverlayLightColor.rgb, _ToonGlobalParams0.x);
                    float3 skyAmbient = VividToonSoftClampRadiance(
                        max(VividSampleAmbientProbe(headF), 0.0f.xxx) * INV_PI,
                        max(_ToonGlobalParams0.x * 0.6f, 1.0f));
                    float ambientFloor = max(_MinAmbientFloor, _ToonGlobalParams0.y);
                    float3 lightingScale = max(sceneLight * 0.72f + skyAmbient * _AmbientWeight, ambientFloor.xxx);

                    float3 overlayLinear = saturate(baseSample.rgb) * _EyeOverlayTint.rgb * _EyeOverlayBrightness * lightingScale;
                    overlayLinear *= VividToonGetOverrideTint().rgb;
                    overlayLinear = VividToonApplyHitFlash(overlayLinear, VividToonGetDynamicParams().z);

                    float3 preExposed = VividApplyPreExposure(max(overlayLinear, 0.0f.xxx));
                    float4 envFog = VividEvaluateEnvironmentAerialPerspectiveAndFog(input.positionWS, input.positionCS.xy);
                    preExposed = preExposed * envFog.a + envFog.rgb;

                    return float4(preExposed, alpha);
                }
            ENDHLSL
        }
    }

    CustomEditor "VividRP.Editor.ToonShaderGUI"
    FallBack Off
}
