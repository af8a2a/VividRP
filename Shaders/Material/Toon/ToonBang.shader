// VividRP Route A Stylized Character Front Bangs Material
//   - Shares 100% of shading logic with ToonHair.shader via VividToonHairCore.hlsl.
//   - Includes VividToonBangDepth pass for pixel-sharp screen-space bang shadows on faces/sclera.
//   - Writes stencil 192 for visible bangs. VividCharHairShadow draws offset geometry only into skin stencil.
Shader "VividRP/Material/Toon/ToonBang"
{
    Properties
    {
        [Main(SurfaceOptions, _, on, off)] _SurfaceOptions("Surface Options", Float) = 1
        [SubEnum(SurfaceOptions, Back, 2, Front, 1, Off, 0)] _Cull("Cull Mode", Float) = 2
        [SubToggle(SurfaceOptions, _ALPHATEST_ON)] _AlphaClip("Alpha Clipping", Float) = 0
        [Sub(SurfaceOptions)] _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        [SubToggle(SurfaceOptions, _)] _ReceiveDecals("Receive Decals", Float) = 0

        [Main(BaseInputs, _, on, off)] _BaseInputs("Bang Albedo & Hair Maps", Float) = 1
        [MainTexture] [Tex(BaseInputs, _BaseColor)] _BaseMap("Hair Base Map (sRGB)", 2D) = "white" {}
        [HideInInspector] [MainColor] _BaseColor("Hair Tint", Color) = (1, 1, 1, 1)
        [TilingOffset(BaseInputs)] _BaseMap_ST("Base UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Tex(BaseInputs)] _HairMaskMap("Hair Mask (R:ShiftNoise G:AO B:AngelRingMask A:TipBlend)", 2D) = "white" {}
        [SubToggle(BaseInputs, _)] _HairMaskUseUV1("Sample Hair Mask With UV1", Float) = 0
        [Tex(BaseInputs, _BumpScale)] [Normal] _BumpMap("Hair Normal Map", 2D) = "bump" {}
        [HideInInspector] _BumpScale("Normal Scale", Range(0.0, 2.0)) = 0.65
        [Sub(BaseInputs)] _HairTipTintColor("Bang Tip Forehead Soften Tint", Color) = (0.95, 0.78, 0.70, 1.0)
        [Sub(BaseInputs)] _HairShadowX("Hair Shadow X (World)", Range(-0.01, 0.01)) = 0.0045
        [Sub(BaseInputs)] _HairShadowY("Hair Shadow Y (World)", Range(0, 0.01)) = 0.0075
        [Sub(BaseInputs)] _HairTipTintStrength("Bang Tip Tint Strength", Range(0.0, 1.0)) = 0.18

        [Main(ToonShading, _, on, off)] _ToonShading("Hair Ramp & Shadow", Float) = 1
        [VividToonRamp(ToonShading, _RampRowIndex)] _RampAtlas("Ramp Atlas (sRGB 256xN)", 2D) = "white" {}
        [SubToggle(ToonShading, _)] _UseRampAtlas("Use Ramp Atlas", Float) = 0
        [Sub(ToonShading)] _RampRowIndex("Hair Ramp Row (0..1)", Range(0.0, 1.0)) = 0.35
        [Sub(ToonShading)] _ShadowTint("Hair Shadow Tint", Color) = (0.58, 0.52, 0.68, 1.0)
        [Sub(ToonShading)] _RampOffset("Terminator Offset", Range(-0.5, 0.5)) = 0.0
        [Sub(ToonShading)] _RampSoftness("Terminator Softness", Range(0.004, 0.5)) = 0.07
        [Sub(ToonShading)] _EnvShadowWeight("Scene Shadow Weight", Range(0.0, 1.0)) = 0.70
        [Sub(ToonShading)] _DirShadowLightOffset("Shadow Light-Dir Offset (m, GFL2=0.10)", Range(0.0, 0.35)) = 0.0
        [Sub(ToonShading)] _HairSphereCenterOS("Diffuse Sphere Center (OS)", Vector) = (0.0, 1.0, 0.0, 0.0)
        [Sub(ToonShading)] _HairSphereNormalBlend("Diffuse Sphere Normal Blend", Range(0.0, 1.0)) = 0.0
        [Sub(ToonShading)] _HairContactShadowStrength("Hair Lock Contact Shadow", Range(0.0, 1.0)) = 0.50
        [Sub(ToonShading)] _HairContactShadowLength("Contact Shadow Reach (m)", Range(0.005, 0.12)) = 0.035
        [Sub(ToonShading)] _HairCreviceColor("Strand Crevice Line Tint", Color) = (0.42, 0.30, 0.58, 1.0)
        [Sub(ToonShading)] _HairCreviceStrength("Strand Crevice Line Strength", Range(0.0, 1.0)) = 0.30
        [Sub(ToonShading)] _HairCreviceThreshold("Strand Crevice Threshold", Range(0.05, 0.85)) = 0.32
        [Sub(ToonShading)] _AmbientWeight("Sky Ambient Weight", Range(0.0, 1.5)) = 0.85
        [Sub(ToonShading)] _MinAmbientFloor("Min Ambient Floor", Range(0.0, 0.5)) = 0.04
        [Sub(ToonShading)] _FogWeight("Environment Fog Weight", Range(0.0, 1.0)) = 1.0

        [Main(StylizedPBR, _, on, off)] _StylizedPBRGroup("Stylized PBR & Global Illumination", Float) = 1
        [Tex(StylizedPBR)] _RMOMap("RMO Map (R:Rough G:Metal B:AO A:Reserved)", 2D) = "white" {}
        [Sub(StylizedPBR)] _Roughness("Hair Roughness (Fallback Without RMO)", Range(0.12, 0.90)) = 0.36
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _RoughnessRemapMin, _RoughnessRemapMax)] _RoughnessRemap("RMO Roughness Remap", Range(0.06, 0.98)) = 1.0
        [HideInInspector] _RoughnessRemapMin("Roughness Remap Min", Range(0.06, 0.98)) = 0.12
        [HideInInspector] _RoughnessRemapMax("Roughness Remap Max", Range(0.06, 0.98)) = 0.85
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _MetallicRemapMin, _MetallicRemapMax)] _MetallicRemap("RMO Metallic Remap (Hairclips)", Range(0.0, 1.0)) = 1.0
        [HideInInspector] _MetallicRemapMin("Metallic Remap Min", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _MetallicRemapMax("Metallic Remap Max", Range(0.0, 1.0)) = 1.0
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _AORemapMin, _AORemapMax)] _AORemap("RMO AO Remap", Range(0.0, 1.0)) = 1.0
        [HideInInspector] _AORemapMin("AO Remap Min", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _AORemapMax("AO Remap Max", Range(0.0, 1.0)) = 1.0
        [Sub(StylizedPBR)] _CelDiffuseBlend("Cel Ramp Blend (0:PBR 1:Cel)", Range(0.0, 1.0)) = 0.52
        [Sub(StylizedPBR)] _PbrDiffuseWrap("Hair Diffuse Wrap", Range(0.0, 1.0)) = 0.38
        [Sub(StylizedPBR)] _PbrSpecularIntensity("Hair GGX Sheen Intensity", Range(0.0, 1.5)) = 0.22
        [Sub(StylizedPBR)] _SpecularStylize("GGX Anime Focus", Range(0.0, 1.0)) = 0.28
        [Sub(StylizedPBR)] _EnvSpecIntensity("Sky / Probe IBL Specular", Range(0.0, 2.0)) = 0.42
        [Sub(StylizedPBR)] _GTAOWeight("GTAO Strand Depth Weight", Range(0.0, 1.0)) = 0.45
        [Sub(StylizedPBR)] _LumenGIWeight("Lumen Real-Time GI Weight", Range(0.0, 1.0)) = 0.85
        [Sub(StylizedPBR)] _IndirectChromaPreserve("GI Shadow Chroma Preserve", Range(0.0, 1.0)) = 0.70
        [Sub(StylizedPBR)] _AmbientShDcLock("SH-DC Ambient Luminance Lock (GFL2)", Range(0.0, 1.0)) = 0.0

        [Main(AngelRing, _, on, off)] _AngelRingGroup("Angel Ring Dual-Lobe Specular", Float) = 1
        [SubEnum(AngelRing, UV_Y_Bitangent, 0, UV_X_Tangent, 1, HeadUp_Projected, 2)] _HairStrandAxis("Strand Direction Axis", Float) = 0
        [Sub(AngelRing)] _HairSpecularColor("Primary Angel Ring Color", Color) = (1.0, 0.96, 0.94, 1.0)
        [Sub(AngelRing)] _HairPrimaryIntensity("Primary Intensity", Range(0.0, 3.0)) = 0.85
        [Sub(AngelRing)] _HairPrimaryPower("Primary Sharpness", Range(8.0, 256.0)) = 64.0
        [Sub(AngelRing)] _HairPrimaryShift("Primary Tangent Shift", Range(-1.0, 1.0)) = -0.15
        [Sub(AngelRing)] _HairSecondarySpecColor("Secondary Specular Color", Color) = (0.95, 0.78, 0.88, 1.0)
        [Sub(AngelRing)] _HairSecondaryIntensity("Secondary Intensity", Range(0.0, 2.0)) = 0.35
        [Sub(AngelRing)] _HairSecondaryPower("Secondary Sharpness", Range(4.0, 128.0)) = 20.0
        [Sub(AngelRing)] _HairSecondaryShift("Secondary Tangent Shift", Range(-1.0, 1.0)) = 0.20
        [Sub(AngelRing)] _HairShiftNoiseScale("Strand Shift Noise Scale", Range(0.0, 1.5)) = 0.45
        [Sub(AngelRing)] _HairStrandFreq("Combed Strand Frequency", Range(8.0, 96.0)) = 36.0
        [Sub(AngelRing)] _HairStrandCarve("Silk Strand Breakup Carve", Range(0.0, 1.0)) = 0.55
        [Sub(AngelRing)] _HairSilkSheenWeight("Continuous Silk Sheen Blend", Range(0.0, 1.0)) = 0.45
        [Sub(AngelRing)] _HairSpecShadowSuppress("Shadow & Crevice Spec Suppress", Range(0.0, 1.0)) = 0.78
        [Sub(AngelRing)] _HairSpecThreshold("Angel Ring Step Threshold", Range(0.05, 0.95)) = 0.52
        [Sub(AngelRing)] _HairSpecSoftness("Angel Ring Step Softness", Range(0.01, 0.4)) = 0.10
        [Tex(AngelRing)] _HairSpecMap("GFL2 Sliding Spec Map (UV1 hair_spc)", 2D) = "black" {}
        [SubToggle(AngelRing, _)] _HairSpecMapUseUV1("Sample Spec Map With UV1", Float) = 1
        [Sub(AngelRing)] _HairSpecMapIntensity("Spec Map Intensity", Range(0.0, 3.0)) = 0.0
        [Sub(AngelRing)] _HairSpecMapSlideV("Spec Map Pitch Slide (V, GFL2=0.05)", Range(-0.35, 0.35)) = 0.06
        [Sub(AngelRing)] _HairSpecMapSlideU("Spec Map Azimuth Slide (U, GFL2=0)", Range(-0.20, 0.20)) = 0.0
        [Sub(AngelRing)] _HairSpecMapOffsetV("Spec Map Vertical Offset (V)", Range(-0.5, 0.5)) = 0.0
        [Sub(AngelRing)] _HairSpecMapSphereNormalBlend("Spec Map Crown Normal Blend", Range(0.0, 1.0)) = 0.75
        [Sub(AngelRing)] _HairSpecMapViewPower("Spec Map View Sweep Focus", Range(0.5, 6.0)) = 1.6
        [Sub(AngelRing)] _HairSpecMapColorPreserve("Spec Map Multi-Color Preserve", Range(0.0, 1.0)) = 0.85
        [Tex(AngelRing)] _HairMatCapMap("Hair Studio MatCap (Optional)", 2D) = "black" {}
        [Sub(AngelRing)] _HairMatCapIntensity("Hair MatCap Intensity", Range(0.0, 1.5)) = 0.0
        [Sub(AngelRing)] _HairMatCapTintBlend("Hair MatCap Albedo Tint Blend", Range(0.0, 1.0)) = 0.45

        [Main(RimLight, _, on, off)] _RimGroup("Rim Light", Float) = 1
        [Sub(RimLight)] _RimColor("Rim Color", Color) = (1.0, 0.96, 0.94, 1.0)
        [Sub(RimLight)] _RimIntensity("Rim Intensity", Range(0.0, 3.0)) = 0.55
        [Sub(RimLight)] _RimWidthPx("Depth Rim Width (px)", Range(0.0, 8.0)) = 1.6
        [Sub(RimLight)] _RimDepthThreshold("Depth Rim Threshold (m)", Range(0.01, 0.5)) = 0.08
        [Sub(RimLight)] _RimDistanceFalloff("Rim Distance Falloff", Range(0.0, 1.0)) = 0.65
        [Sub(RimLight)] _RimLightDirMask("Light Dir Mask", Range(-1.0, 1.0)) = 0.5
        [Sub(RimLight)] _FresnelRimPower("Fresnel Rim Power", Range(1.0, 10.0)) = 4.0
        [Sub(RimLight)] _FresnelRimWeight("Fresnel Rim Blend", Range(0.0, 1.0)) = 0.25

        [Main(SurfaceInk, _, off, off)] _InkGroup("Surface Ink (UV5)", Float) = 0
        [SubToggle(SurfaceInk, _TOON_SURFACE_INK)] _SurfaceInk("Enable Surface Ink", Float) = 0
        [Sub(SurfaceInk)] _InkColor("Ink Tint and Opacity", Color) = (0.14, 0.10, 0.18, 0.93)
        [Sub(SurfaceInk)] _InkWidth("Ink Width (px)", Range(0, 6)) = 1.6
        [Sub(SurfaceInk)] _InkVertexWidth("Vertex R Width Influence", Range(0, 1)) = 0
        [Sub(SurfaceInk)] _InkDistanceFalloff("Distance Falloff", Range(0, 1.5)) = 0
        [Sub(SurfaceInk)] _InkMotionStability("Close-up Pan Stability", Range(0, 1)) = 0
        [SubToggle(SurfaceInk, _)] _InkCurveFit("Curved Strips (UV6)", Float) = 0
        [Sub(SurfaceInk)] _InkTaperStart("Start Taper", Range(0, 1)) = 0.16
        [Sub(SurfaceInk)] _InkTaperEnd("End Taper", Range(0, 1)) = 0.32
        [Tex(SurfaceInk)] [NoScaleOffset] _InkProfile("Stroke Profile (R Width G Flow B Dry Mask)", 2D) = "white" {}
        [Sub(SurfaceInk)] _InkDryness("Dry Brush", Range(0, 1)) = 0

        [Main(Outline, _, on, off)] _OutlineGroup("Inverted Hull Outline", Float) = 1
        [Sub(Outline)] _OutlineColor("Outline Tint (Shadow Side)", Color) = (0.20, 0.15, 0.24, 1.0)
        [Sub(Outline)] _OutlineLitColor("Lit-Side Outline Tint", Color) = (0.70, 0.58, 0.64, 1.0)
        [Sub(Outline)] _OutlineLightInfluence("Main Light Dual-Tint Influence", Range(0.0, 1.0)) = 0.0
        [Sub(Outline)] _OutlineWidth("Outline Width at Vertex R = 1 (px)", Range(0.0, 6.0)) = 1.15
        [Sub(Outline)] _OutlineThinLineWidth("Thin Line Raster Width (px)", Range(0.0, 1.5)) = 1.08
        [Sub(Outline)] _OutlineZOffset("Outline Z-Offset", Range(0.0, 10.0)) = 0.8
        [Sub(Outline)] _OutlineColorBlend("Base Color Darken Blend", Range(0.0, 1.0)) = 0.80
        [Sub(Outline)] _OutlineDistanceScale("Distance Attenuation", Range(0.0, 1.0)) = 0.75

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
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _BaseMap_ST;
                float _Cutoff;
                float _AlphaClip;
                float _ReceiveDecals;
                float _BumpScale;
                float _HairMaskUseUV1;
                float4 _HairTipTintColor;
                float _HairTipTintStrength;
                float _HairShadowX;
                float _HairShadowY;
                float _UseRampAtlas;
                float _RampRowIndex;
                float4 _ShadowTint;
                float _RampOffset;
                float _RampSoftness;
                float _EnvShadowWeight;
                float _DirShadowLightOffset;
                float4 _HairSphereCenterOS;
                float _HairSphereNormalBlend;
                float _HairContactShadowStrength;
                float _HairContactShadowLength;
                float4 _HairCreviceColor;
                float _HairCreviceStrength;
                float _HairCreviceThreshold;
                float _AmbientWeight;
                float _MinAmbientFloor;
                float _FogWeight;
                float _Roughness;
                float _RoughnessRemapMin;
                float _RoughnessRemapMax;
                float _MetallicRemapMin;
                float _MetallicRemapMax;
                float _AORemapMin;
                float _AORemapMax;
                float _CelDiffuseBlend;
                float _PbrDiffuseWrap;
                float _PbrSpecularIntensity;
                float _SpecularStylize;
                float _EnvSpecIntensity;
                float _GTAOWeight;
                float _LumenGIWeight;
                float _IndirectChromaPreserve;
                float _AmbientShDcLock;
                float _HairStrandAxis;
                float4 _HairSpecularColor;
                float _HairPrimaryIntensity;
                float _HairPrimaryPower;
                float _HairPrimaryShift;
                float4 _HairSecondarySpecColor;
                float _HairSecondaryIntensity;
                float _HairSecondaryPower;
                float _HairSecondaryShift;
                float _HairShiftNoiseScale;
                float _HairStrandFreq;
                float _HairStrandCarve;
                float _HairSilkSheenWeight;
                float _HairSpecShadowSuppress;
                float _HairSpecThreshold;
                float _HairSpecSoftness;
                float _HairSpecMapUseUV1;
                float _HairSpecMapIntensity;
                float _HairSpecMapSlideV;
                float _HairSpecMapSlideU;
                float _HairSpecMapOffsetV;
                float _HairSpecMapSphereNormalBlend;
                float _HairSpecMapViewPower;
                float _HairSpecMapColorPreserve;
                float _HairMatCapIntensity;
                float _HairMatCapTintBlend;
                float4 _RimColor;
                float _RimIntensity;
                float _RimWidthPx;
                float _RimDepthThreshold;
                float _RimDistanceFalloff;
                float _RimLightDirMask;
                float _FresnelRimPower;
                float _FresnelRimWeight;
                float4 _InkColor;
                float _InkWidth;
                float _InkTaperStart;
                float _InkTaperEnd;
                float _InkDryness;
                float _InkDistanceFalloff;
                float _InkCurveFit;
                float _InkMotionStability;
                float _InkVertexWidth;
                float4 _OutlineColor;
                float4 _OutlineLitColor;
                float _OutlineLightInfluence;
                float _OutlineWidth;
                float _OutlineZOffset;
                float _OutlineColorBlend;
                float _OutlineDistanceScale;
                float _OutlineThinLineWidth;
            CBUFFER_END

            TEXTURE2D(_BaseMap);       SAMPLER(sampler_BaseMap);
            TEXTURE2D(_RMOMap);        SAMPLER(sampler_RMOMap);
            TEXTURE2D(_HairMaskMap);   SAMPLER(sampler_HairMaskMap);
            TEXTURE2D(_HairSpecMap);   SAMPLER(sampler_HairSpecMap);
            TEXTURE2D(_HairMatCapMap); SAMPLER(sampler_HairMatCapMap);
            TEXTURE2D(_BumpMap);       SAMPLER(sampler_BumpMap);
            TEXTURE2D(_RampAtlas);     SAMPLER(sampler_RampAtlas);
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
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" "VividVSMCaster" = "2" "VividVSMConservativeBounds" = "1" }

            ZWrite On
            ZTest LEqual
            Cull [_Cull]
            ColorMask 0

            HLSLPROGRAM
                #pragma target 4.5
                #pragma multi_compile_instancing
                #pragma multi_compile_fragment _ VIVID_VSM_CASTER
                #pragma require randomwrite : VIVID_VSM_CASTER
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex VertToonDepth
                #pragma fragment FragToonDepth

                #define VIVIDRP_SHADERPASS_SHADOW_CASTER 1
                #define VIVID_TOON_PASS_SHADOW_CASTER 1
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonUtilityPasses.hlsl"
            ENDHLSL
        }

        // Dedicated Bang Depth pass consumed by ToonBangDepthPass -> ToonSkin/ToonEye bang shadow.
        Pass
        {
            Name "VividToonBangDepth"
            Tags { "LightMode" = "VividToonBangDepth" }

            ZWrite On
            ZTest LEqual
            Cull [_Cull]
            ColorMask 0

            HLSLPROGRAM
                #pragma target 4.5
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex VertToonDepth
                #pragma fragment FragToonDepth

                #define VIVID_TOON_PASS_BANG_DEPTH 1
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

            Blend One Zero
            ZWrite Off
            ZTest Equal
            Cull [_Cull]
            // The eye overlay requires both bits on the frontmost fragment.
            Stencil
            {
                WriteMask 192
                Ref 192
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local_fragment _RMOMAP
                #pragma shader_feature_local _TOON_SURFACE_INK
                #pragma vertex VertToonHair
                #pragma fragment FragToonHair

                #define VIVID_BANG_MASK_UV1
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonHairCore.hlsl"
            ENDHLSL
        }

        // VividCharHairShadow writes no color or depth. Exchange only the two Toon
        // bits (64 -> 128) so overlapping strands consume each receiver once.
        Pass
        {
            Name "VividCharHairShadow"
            Tags { "LightMode" = "VividCharHairShadow" }

            Stencil
            {
                Ref 64
                ReadMask 192
                WriteMask 192
                Comp Equal
                Pass Invert
            }
            ColorMask 0
            ZWrite Off
            ZTest LEqual
            Cull [_Cull]

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma vertex HairShadowVert
                #pragma fragment HairShadowFrag

                #define VIVID_TOON_PASS_HAIR_SHADOW 1
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonUtilityPasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "VividToonOutline"
            Tags { "LightMode" = "VividToonOutline" }

            // Only scene color is coverage blended. The motion target still stores a full vector.
            Blend 0 SrcAlpha OneMinusSrcAlpha, One OneMinusSrcAlpha
            Blend 1 One Zero
            Blend 2 One Zero
            ZWrite On
            ZTest LEqual
            Cull Front
            // Avoid drawing bang outlines across ALL exposed Eyes / Sclera / Brows / Lashes (Bit 4 = 16, whether 80 or 144).
            // Ref 48 = 16 (tested under ReadMask 16: fails whenever Bit 4 == 1) | 32 (written to Bit 5 MV under WriteMask 32).
            Stencil
            {
                ReadMask 16
                WriteMask 32
                Ref 48
                Comp NotEqual
                Pass Replace
            }

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma multi_compile _ VIVID_TOON_OUTLINE_MOTION_VECTORS
                #pragma multi_compile_fragment _ VIVID_TOON_OUTLINE_TSR_COVERAGE
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex VertToonOutline
                #pragma fragment FragToonOutline

                #define VIVID_TOON_HAIR_OUTLINE
                #define VIVID_TOON_THIN_OUTLINE
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonOutlinePass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "VividToonSurfaceInkDebug"
            Tags { "LightMode" = "VividToonSurfaceInkDebug" }
            ZWrite Off
            ZTest Equal
            Cull [_Cull]
            ColorMask G

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local _TOON_SURFACE_INK
                #pragma vertex VertToonHair
                #pragma fragment FragToonHair
                #define VIVID_TOON_SURFACE_INK_DEBUG
                #define VIVID_BANG_MASK_UV1
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonHairCore.hlsl"
            ENDHLSL
        }

        // Only submitted by the outline debugger. Test the depth actually written by the hull.
        Pass
        {
            Name "VividToonOutlineDebug"
            Tags { "LightMode" = "VividToonOutlineDebug" }
            ZWrite Off
            ZTest Equal
            Cull Front
            ColorMask RG
            Stencil
            {
                ReadMask 16
                WriteMask 0
                Ref 16
                Comp NotEqual
            }

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex VertToonOutline
                #pragma fragment FragToonOutline
                #define VIVID_TOON_OUTLINE_DEBUG
                #define VIVID_TOON_THIN_OUTLINE
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonOutlinePass.hlsl"
            ENDHLSL
        }
    }

    CustomEditor "VividRP.Editor.ToonShaderGUI"
    FallBack Off
}
