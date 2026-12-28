// VividRP Route A Stylized Character General Material (Clothes / Metal / Silk / Stocking)
//   - Pass 1 (VividPreDepth)    : Early-Z depth prepass
//   - Pass 2 (ShadowCaster)     : CSM + VirtualShadowMap (VSM) compatible shadow caster
//   - Pass 3 (VividGBuffer)     : Lightweight UNLIT SurfaceSummary stub (0 Substrate UAV writes)
//   - Pass 4 (MotionVectors)    : SkinnedMesh / Rigid object motion vectors (TEXCOORD4)
//   - Pass 5 (VividToonForward) : ZTest Equal + ZWrite Off forward toon shading (Stencil Ref 128)
//   - Pass 6 (VividToonOutline) : UV7 tangent-space smooth-normal inverted hull + optional MRT MV
Shader "VividRP/Material/Toon/ToonLit"
{
    Properties
    {
        [Main(SurfaceOptions, _, on, off)] _SurfaceOptions("Surface Options", Float) = 1
        [SubKeywordEnum(SurfaceOptions, Cloth, Metal, Silk, Stocking)] _ToonMaterialType("Material Preset", Float) = 0
        [SubEnum(SurfaceOptions, Back, 2, Front, 1, Off, 0)] _Cull("Cull Mode", Float) = 2
        [SubToggle(SurfaceOptions, _ALPHATEST_ON)] _AlphaClip("Alpha Clipping", Float) = 0
        [Sub(SurfaceOptions)] [ShowIf(_AlphaClip, Equal, 1)] _Cutoff("Alpha Cutoff (Core Depth Cutoff)", Range(0.0, 1.0)) = 0.5
        [SubEnum(SurfaceOptions, Off, 0, DualPassFringe, 1, FullTranslucent, 2)] _SoftAlphaFringe("Post-Outline Translucent / Soft Fringe", Float) = 0
        [Sub(SurfaceOptions)] [ShowIf(_SoftAlphaFringe, Greater, 0.5)] _AlphaFringePower("Translucent Alpha Curve", Range(0.25, 2.5)) = 1.0
        [Sub(SurfaceOptions)] [ShowIf(_SoftAlphaFringe, Greater, 0.5)] _AlphaFringeBoost("Translucent Opacity Gain", Range(0.25, 2.5)) = 1.15
        [Sub(SurfaceOptions)] [ShowIf(_SoftAlphaFringe, Greater, 0.5)] _AlphaFringeBacklit("Translucent Backlit Fuzz Lift", Range(0.0, 1.5)) = 0.35
        [Sub(SurfaceOptions)] [ShowIf(_SoftAlphaFringe, Greater, 0.5)] _AlphaFringeShDcLock("SH Ambient DC Lum Lock", Range(0.0, 1.0)) = 1.0
        [Sub(SurfaceOptions)] [ShowIf(_SoftAlphaFringe, Greater, 0.5)] _AlphaFringeLitGrazingIbl("Lit-Side Grazing IBL Rim", Range(0.0, 2.5)) = 0.85
        [Sub(SurfaceOptions)] [ShowIf(_SoftAlphaFringe, Greater, 0.5)] _AlphaFringeSpecPreserve("Translucent Specular Preserve", Range(0.0, 1.0)) = 0.85
        [Sub(SurfaceOptions)] [ShowIf(_AlphaClip, Equal, 1)] [ShowIf(_SoftAlphaFringe, Greater, 0.5)] _ShadowCutoff("Shadow Alpha Cutoff", Range(0.05, 0.95)) = 0.42
        [SubToggle(SurfaceOptions, _)] _ReceiveDecals("Receive Decals", Float) = 0

        [Main(BaseInputs, _, on, off)] _BaseInputs("Base Albedo & ILM Maps", Float) = 1
        [MainTexture] [Tex(BaseInputs, _BaseColor)] _BaseMap("Base Map (sRGB)", 2D) = "white" {}
        [HideInInspector] [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        [TilingOffset(BaseInputs)] _BaseMap_ST("Base UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [SubToggle(BaseInputs, _USE_ILM_MAP)] [ShowIf(_ToonMaterialType, NotEqual, 3)] _UseLightMap("Use ILM / Light Map", Float) = 0
        [Tex(BaseInputs)] [ShowIf(_ToonMaterialType, NotEqual, 3)] [ShowIf(_UseLightMap, Equal, 1)] _LightMap("ILM / Light Map (R:Spec/Metal G:AO B:Thresh A:RampID)", 2D) = "gray" {}
        [Tex(BaseInputs, _BumpScale)] [Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        [HideInInspector] _BumpScale("Normal Scale", Range(0.0, 2.0)) = 1.0
        [Tex(BaseInputs, _DetailNormalScale)] [Normal] [ShowIf(_ToonMaterialType, NotEqual, 3)] _DetailNormalMap("Fabric / Knit Detail Normal (Tileable)", 2D) = "bump" {}
        [HideInInspector] _DetailNormalScale("Detail Normal Scale", Range(0.0, 2.0)) = 0.0
        [Sub(BaseInputs)] [ShowIf(_ToonMaterialType, NotEqual, 3)] _DetailNormalTiling("Detail Normal Tiling", Range(1.0, 64.0)) = 18.0

        [Main(ToonShading, _, on, off)] _ToonShading("Cel Ramp & Shadow", Float) = 1
        [VividToonRamp(ToonShading, _RampRowIndex)] _RampAtlas("Ramp Atlas (sRGB 256xN)", 2D) = "white" {}
        [SubToggle(ToonShading, _)] _UseRampAtlas("Use Ramp Atlas", Float) = 0
        [Sub(ToonShading)] _RampRowIndex("Default Ramp Row (0..1)", Range(0.0, 1.0)) = 0.5
        [Sub(ToonShading)] _ShadowTint("Shadow Tint", Color) = (0.62, 0.56, 0.68, 1.0)
        [Sub(ToonShading)] _RampOffset("Terminator Offset", Range(-0.5, 0.5)) = 0.0
        [Sub(ToonShading)] _RampSoftness("Terminator Softness", Range(0.004, 0.5)) = 0.06
        [Sub(ToonShading)] _EnvShadowWeight("Scene Shadow Weight", Range(0.0, 1.0)) = 0.85
        [Sub(ToonShading)] _DirShadowLightOffset("Shadow Light-Dir Offset (m, GFL2=0.10)", Range(0.0, 0.35)) = 0.0
        [Sub(ToonShading)] _AmbientWeight("Sky Ambient Weight", Range(0.0, 1.5)) = 0.85
        [Sub(ToonShading)] _MinAmbientFloor("Min Ambient Floor", Range(0.0, 0.5)) = 0.03
        [Sub(ToonShading)] _FogWeight("Environment Fog Weight", Range(0.0, 1.0)) = 1.0

        [Main(StylizedPBR, _, on, off)] _StylizedPBRGroup("Stylized PBR & Global Illumination", Float) = 1
        [Tex(StylizedPBR)] _RMOMap("RMO Map (R:Rough G:Metal B:AO A:Sheer/MatCapMask)", 2D) = "white" {}
        [SubToggle(StylizedPBR, _)] _UseRmoAlphaMask("Use RMO.A Mask (Stocking Sheer / MatCap)", Float) = 0
        [Sub(StylizedPBR)] [ShowIf(_ToonMaterialType, NotEqual, 3)] _Metallic("Metallic (Fallback Without RMO)", Range(0.0, 1.0)) = 0.0
        [Sub(StylizedPBR)] _Roughness("Roughness (Fallback Without RMO)", Range(0.06, 0.98)) = 0.52
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _RoughnessRemapMin, _RoughnessRemapMax)] _RoughnessRemap("RMO Roughness Remap", Range(0.06, 0.98)) = 1.0
        [HideInInspector] _RoughnessRemapMin("Roughness Remap Min", Range(0.06, 0.98)) = 0.06
        [HideInInspector] _RoughnessRemapMax("Roughness Remap Max", Range(0.06, 0.98)) = 0.98
        [Sub(StylizedPBR)] [ShowIf(_ToonMaterialType, NotEqual, 3)] [MinMaxSlider(StylizedPBR, _MetallicRemapMin, _MetallicRemapMax)] _MetallicRemap("RMO Metallic Remap", Range(0.0, 1.0)) = 1.0
        [HideInInspector] _MetallicRemapMin("Metallic Remap Min", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _MetallicRemapMax("Metallic Remap Max", Range(0.0, 1.0)) = 1.0
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _AORemapMin, _AORemapMax)] _AORemap("RMO AO Remap", Range(0.0, 1.0)) = 1.0
        [HideInInspector] _AORemapMin("AO Remap Min", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _AORemapMax("AO Remap Max", Range(0.0, 1.0)) = 1.0
        [Sub(StylizedPBR)] _CelDiffuseBlend("Cel Ramp Blend (0:PBR 1:Cel)", Range(0.0, 1.0)) = 0.35
        [Sub(StylizedPBR)] _PbrDiffuseWrap("PBR Diffuse Wrap", Range(0.0, 1.0)) = 0.28
        [Sub(StylizedPBR)] _PbrSpecularIntensity("PBR GGX Specular Intensity", Range(0.0, 2.5)) = 0.85
        [Sub(StylizedPBR)] _SpecularStylize("GGX Anime Focus", Range(0.0, 1.0)) = 0.30
        [Sub(StylizedPBR)] _SpecularAnisotropy("GGX Specular Anisotropy (-T / +B)", Range(-0.9, 0.9)) = 0.0
        [Sub(StylizedPBR)] [ShowIf(_ToonMaterialType, Equal, 0)] [ShowIf(Or, _ToonMaterialType, Equal, 2)] _SheenColor("Fabric Charlie Sheen Tint", Color) = (0.95, 0.92, 1.0, 1.0)
        [Sub(StylizedPBR)] [ShowIf(_ToonMaterialType, Equal, 0)] [ShowIf(Or, _ToonMaterialType, Equal, 2)] _SheenWeight("Fabric Charlie Sheen Weight", Range(0.0, 2.0)) = 0.40
        [Sub(StylizedPBR)] _EnvSpecIntensity("Sky / Probe IBL Specular", Range(0.0, 2.5)) = 0.55
        [Sub(StylizedPBR)] _LitGrazingIbl("Lit-Side Grazing IBL Rim (GFL2 v=0.625)", Range(0.0, 2.5)) = 0.0
        [Sub(StylizedPBR)] _GTAOWeight("GTAO Crevice Weight", Range(0.0, 1.0)) = 0.72
        [Sub(StylizedPBR)] _LumenGIWeight("Lumen Real-Time GI Weight", Range(0.0, 1.0)) = 0.90
        [Sub(StylizedPBR)] _IndirectChromaPreserve("GI Shadow Chroma Preserve", Range(0.0, 1.0)) = 0.60

        [Main(SpecularAndMatCap, _, on, off)] [ShowIf(_ToonMaterialType, NotEqual, 3)] _SpecularGroup("Specular, Metal MatCap & Silk", Float) = 1
        [Sub(SpecularAndMatCap)] _SpecularColor("Specular Color", Color) = (1.0, 0.98, 0.95, 1.0)
        [Sub(SpecularAndMatCap)] _SpecularIntensity("Specular Intensity", Range(0.0, 3.0)) = 0.45
        [Sub(SpecularAndMatCap)] _SpecularPower("Specular Exponent", Range(4.0, 256.0)) = 32.0
        [Sub(SpecularAndMatCap)] _SpecularStepThreshold("Specular Step Threshold", Range(0.05, 0.98)) = 0.65
        [Sub(SpecularAndMatCap)] _SpecularStepSoftness("Specular Step Softness", Range(0.005, 0.35)) = 0.06
        [Tex(SpecularAndMatCap)] _MatCapMap("MatCap Map (Metal / Holographic sRGB)", 2D) = "black" {}
        [Sub(SpecularAndMatCap)] _MatCapIntensity("MatCap Intensity", Range(0.0, 2.5)) = 1.0
        [Sub(SpecularAndMatCap)] _MatCapFresnelPower("MatCap Grazing Fresnel Power (0:Full)", Range(0.0, 6.0)) = 0.0
        [Sub(SpecularAndMatCap)] _MatCapAlbedoTint("MatCap Albedo Tint Blend", Range(0.0, 1.0)) = 0.35
        [SubToggle(SpecularAndMatCap, _)] _MatCapUseRmoAlpha("Mask MatCap With RMO.A", Float) = 0
        [Sub(SpecularAndMatCap)] [ShowIf(_ToonMaterialType, Equal, 2)] _SilkAnisoShift("Silk Anisotropy Shift", Range(-1.0, 1.0)) = 0.15

        [Main(StockingLayer, _, on, off)] [ShowIf(_ToonMaterialType, Equal, 3)] _StockingGroup("Sheer Stocking (Stocking Preset)", Float) = 1
        [Sub(StockingLayer)] _StockingSkinColor("Underlying Skin Color", Color) = (0.99, 0.79, 0.75, 1.0)
        [Sub(StockingLayer)] _StockingFiberColor("Fiber Dye Color (Grazing Floor)", Color) = (0.125, 0.115, 0.12, 1.0)
        [Sub(StockingLayer)] _StockingDenier("Denier / Thickness", Range(0.0, 1.0)) = 0.36
        [Sub(StockingLayer)] _StockingPower("Grazing Falloff Power", Range(0.5, 4.0)) = 1.68
        [Sub(StockingLayer)] _StockingSssLift("Warm Skin SSS Lift", Range(0.0, 1.0)) = 0.16
        [Sub(StockingLayer)] _StockingRimScale("Rim Light Pass-Through Scale", Range(0.0, 1.0)) = 0.0
        [Sub(StockingLayer)] _StockingSheenColor("Silk Sheen Tint", Color) = (0.98, 0.96, 0.97, 1.0)
        [Sub(StockingLayer)] _StockingSheenIntensity("Silk Sheen Intensity", Range(0.0, 3.0)) = 0.90
        [Sub(StockingLayer)] _StockingSheenRoughness("Silk Sheen Roughness", Range(0.12, 0.85)) = 0.51
        [Sub(StockingLayer)] _StockingSheenAniso("Silk Sheen Anisotropy", Range(0.0, 1.0)) = 0.50
        [Sub(StockingLayer)] _StockingKnitScale("Micro-Knit Scale (Courses/V)", Range(64.0, 3200.0)) = 2150.0
        [Sub(StockingLayer)] _StockingKnitAspect("Micro-Knit U/V Aspect", Range(0.15, 2.0)) = 0.50
        [Sub(StockingLayer)] _StockingKnitStrength("Micro-Knit Strength", Range(0.0, 1.0)) = 0.68
        [Sub(StockingLayer)] _StockingGlintIntensity("Micro-Glint Sparkle Intensity", Range(0.0, 3.0)) = 1.72
        [Sub(StockingLayer)] [ShowIf(_StockingGlintIntensity, Greater, 0.0001)] _StockingGlintDensity("Micro-Glint Facet Density", Range(128.0, 4800.0)) = 3200.0
        [Sub(StockingLayer)] [ShowIf(_StockingGlintIntensity, Greater, 0.0001)] _StockingGlintSharpness("Micro-Glint Sharpness", Range(2.0, 20.0)) = 8.2

        [Main(RimLight, _, on, off)] _RimGroup("Rim Light (Depth Offset + Fresnel)", Float) = 1
        [Sub(RimLight)] _RimColor("Rim Color", Color) = (1.0, 0.96, 0.92, 1.0)
        [Sub(RimLight)] _RimIntensity("Rim Intensity", Range(0.0, 3.0)) = 0.65
        [Sub(RimLight)] _RimWidthPx("Depth Rim Width (px)", Range(0.0, 8.0)) = 2.0
        [Sub(RimLight)] _RimDepthThreshold("Depth Rim Threshold (m)", Range(0.01, 0.5)) = 0.08
        [Sub(RimLight)] _RimDistanceFalloff("Rim Distance Falloff", Range(0.0, 1.0)) = 0.65
        [Sub(RimLight)] _RimLightDirMask("Light Dir Mask (-1:Back 0:All 1:Lit)", Range(-1.0, 1.0)) = 0.5
        [Sub(RimLight)] _FresnelRimPower("Fresnel Rim Power", Range(1.0, 10.0)) = 4.0
        [Sub(RimLight)] _FresnelRimWeight("Fresnel Rim Blend", Range(0.0, 1.0)) = 0.25

        [Main(Emission, _, off, off)] _EmissionGroup("Emission", Float) = 0
        [Tex(Emission)] _EmissionMap("Emission Map", 2D) = "white" {}
        [Sub(Emission)] [HDR] _EmissionColor("Emission Color", Color) = (0, 0, 0, 1)

        [Main(SurfaceInk, _, off, off)] _InkGroup("Surface Ink (UV5)", Float) = 0
        [SubToggle(SurfaceInk, _TOON_SURFACE_INK)] _SurfaceInk("Enable Surface Ink", Float) = 0
        [Sub(SurfaceInk)] _InkColor("Ink Tint and Opacity", Color) = (0.14, 0.10, 0.18, 0.93)
        [Sub(SurfaceInk)] _InkWidth("Ink Width (px)", Range(0, 6)) = 1.6
        [Sub(SurfaceInk)] _InkVertexWidth("Vertex R Width Influence", Range(0, 1)) = 0
        [Sub(SurfaceInk)] _InkDistanceFalloff("Distance Falloff", Range(0, 1.5)) = 0
        [Sub(SurfaceInk)] _InkTaperStart("Start Taper", Range(0, 1)) = 0.16
        [Sub(SurfaceInk)] _InkTaperEnd("End Taper", Range(0, 1)) = 0.32
        [Tex(SurfaceInk)] [NoScaleOffset] _InkProfile("Stroke Profile (R Width G Flow B Dry Mask)", 2D) = "white" {}
        [Sub(SurfaceInk)] _InkDryness("Dry Brush", Range(0, 1)) = 0

        [Main(Outline, _, on, off)] _OutlineGroup("Inverted Hull Outline", Float) = 1
        [Sub(Outline)] _OutlineColor("Outline Tint (Shadow Side)", Color) = (0.18, 0.14, 0.20, 1.0)
        [Sub(Outline)] _OutlineLitColor("Lit-Side Outline Tint", Color) = (0.58, 0.50, 0.56, 1.0)
        [Sub(Outline)] _OutlineLightInfluence("Main Light Dual-Tint Influence", Range(0.0, 1.0)) = 0.0
        [Sub(Outline)] _OutlineWidth("Outline Width at Vertex R = 1 (px)", Range(0.0, 6.0)) = 1.6
        [Sub(Outline)] _OutlineThinLineWidth("Thin Line Raster Width (px)", Range(0.0, 1.5)) = 1.08
        [Sub(Outline)] _OutlineZOffset("Outline Z-Offset", Range(0.0, 10.0)) = 0.5
        [Sub(Outline)] _OutlineColorBlend("Base Color Darken Blend", Range(0.0, 1.0)) = 0.75
        [Sub(Outline)] _OutlineDistanceScale("Distance Attenuation", Range(0.0, 1.0)) = 0.7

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

        // Unified SRP-Batcher CBUFFER shared by all 6 passes.
        HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _BaseMap_ST;
                float _Cull;
                float _Cutoff;
                float _AlphaClip;
                float _SoftAlphaFringe;
                float _AlphaFringePower;
                float _AlphaFringeBoost;
                float _AlphaFringeBacklit;
                float _AlphaFringeShDcLock;
                float _AlphaFringeLitGrazingIbl;
                float _AlphaFringeSpecPreserve;
                float _ShadowCutoff;
                float _ReceiveDecals;
                float _UseLightMap;
                float _BumpScale;
                float _DetailNormalScale;
                float _DetailNormalTiling;
                float _UseRmoAlphaMask;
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
                float _Metallic;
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
                float _SpecularAnisotropy;
                float4 _SheenColor;
                float _SheenWeight;
                float _EnvSpecIntensity;
                float _LitGrazingIbl;
                float _GTAOWeight;
                float _LumenGIWeight;
                float _IndirectChromaPreserve;
                float4 _SpecularColor;
                float _SpecularIntensity;
                float _SpecularPower;
                float _SpecularStepThreshold;
                float _SpecularStepSoftness;
                float _MatCapIntensity;
                float _MatCapFresnelPower;
                float _MatCapAlbedoTint;
                float _MatCapUseRmoAlpha;
                float _SilkAnisoShift;
                float4 _StockingSkinColor;
                float4 _StockingFiberColor;
                float _StockingPower;
                float _StockingDenier;
                float _StockingSssLift;
                float4 _StockingSheenColor;
                float _StockingSheenIntensity;
                float _StockingSheenRoughness;
                float _StockingSheenAniso;
                float _StockingKnitScale;
                float _StockingKnitAspect;
                float _StockingKnitStrength;
                float _StockingGlintIntensity;
                float _StockingGlintDensity;
                float _StockingGlintSharpness;
                float _StockingRimScale;
                float4 _RimColor;
                float _RimIntensity;
                float _RimWidthPx;
                float _RimDepthThreshold;
                float _RimDistanceFalloff;
                float _RimLightDirMask;
                float _FresnelRimPower;
                float _FresnelRimWeight;
                float4 _EmissionColor;
                float4 _InkColor;
                float _InkWidth;
                float _InkTaperStart;
                float _InkTaperEnd;
                float _InkDryness;
                float _InkDistanceFalloff;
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

            TEXTURE2D(_BaseMap);         SAMPLER(sampler_BaseMap);
            TEXTURE2D(_RMOMap);          SAMPLER(sampler_RMOMap);
            TEXTURE2D(_LightMap);        SAMPLER(sampler_LightMap);
            TEXTURE2D(_BumpMap);         SAMPLER(sampler_BumpMap);
            TEXTURE2D(_DetailNormalMap); SAMPLER(sampler_DetailNormalMap);
            TEXTURE2D(_RampAtlas);       SAMPLER(sampler_RampAtlas);
            TEXTURE2D(_MatCapMap);       SAMPLER(sampler_MatCapMap);
            TEXTURE2D(_EmissionMap);     SAMPLER(sampler_EmissionMap);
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
                #define VIVID_TOON_HAS_SHADOW_CUTOFF 1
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
            Stencil
            {
                WriteMask 192
                Ref 128
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local_fragment _RMOMAP
                #pragma shader_feature_local_fragment _USE_ILM_MAP
                #pragma shader_feature_local_fragment _TOONMATERIALTYPE_CLOTH _TOONMATERIALTYPE_METAL _TOONMATERIALTYPE_SILK _TOONMATERIALTYPE_STOCKING
                #pragma shader_feature_local_fragment _ _DETAIL_NORMALMAP
                #pragma shader_feature_local_fragment _ _STOCKING_GLINT
                #pragma shader_feature_local _TOON_SURFACE_INK
                #pragma vertex VertToonLit
                #pragma fragment FragToonLit

                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonLitForward.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "VividToonAlphaFringeBack"
            Tags { "LightMode" = "VividToonAlphaFringeBack" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Less
            Cull Front
            Stencil
            {
                WriteMask 0
            }

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local_fragment _RMOMAP
                #pragma shader_feature_local_fragment _USE_ILM_MAP
                #pragma shader_feature_local_fragment _TOONMATERIALTYPE_CLOTH _TOONMATERIALTYPE_METAL _TOONMATERIALTYPE_SILK _TOONMATERIALTYPE_STOCKING
                #pragma shader_feature_local_fragment _ _DETAIL_NORMALMAP
                #pragma shader_feature_local_fragment _ _STOCKING_GLINT
                #pragma shader_feature_local _TOON_SURFACE_INK
                #pragma vertex VertToonLit
                #pragma fragment FragToonLit

                #define VIVID_TOON_LIT_ALPHA_FRINGE_BACK 1
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonLitForward.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "VividToonAlphaFringe"
            Tags { "LightMode" = "VividToonAlphaFringe" }

            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            ZTest Less
            Cull [_Cull]
            Stencil
            {
                WriteMask 0
            }

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local_fragment _RMOMAP
                #pragma shader_feature_local_fragment _USE_ILM_MAP
                #pragma shader_feature_local_fragment _TOONMATERIALTYPE_CLOTH _TOONMATERIALTYPE_METAL _TOONMATERIALTYPE_SILK _TOONMATERIALTYPE_STOCKING
                #pragma shader_feature_local_fragment _ _DETAIL_NORMALMAP
                #pragma shader_feature_local_fragment _ _STOCKING_GLINT
                #pragma shader_feature_local _TOON_SURFACE_INK
                #pragma vertex VertToonLit
                #pragma fragment FragToonLit

                #define VIVID_TOON_LIT_ALPHA_FRINGE 1
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonLitForward.hlsl"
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
                #pragma multi_compile _ VIVID_TOON_OUTLINE_MOTION_VECTORS
                #pragma multi_compile_fragment _ VIVID_TOON_OUTLINE_TSR_COVERAGE
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex VertToonOutline
                #pragma fragment FragToonOutline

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
                #pragma vertex VertInkDebug
                #pragma fragment FragInkDebug
                #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonSurfaceInk.hlsl"

                struct InkDebugAttributes
                {
                    float3 positionOS : POSITION;
                    float2 uv0 : TEXCOORD0;
                    float4 ink : TEXCOORD5;
                    float4 color : COLOR;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };

                struct InkDebugVaryings
                {
                    float4 positionCS : SV_POSITION;
                    float4 ink : TEXCOORD0;
                    float red : TEXCOORD1;
                    float2 uv0 : TEXCOORD2;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                    UNITY_VERTEX_OUTPUT_STEREO
                };

                InkDebugVaryings VertInkDebug(InkDebugAttributes input)
                {
                    InkDebugVaryings o = (InkDebugVaryings)0;
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_TRANSFER_INSTANCE_ID(input, o);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                #if defined(_TOON_SURFACE_INK)
                    o.positionCS = TransformWorldToHClip(TransformObjectToWorld(input.positionOS));
                    o.ink = VividToonPrepareInk(input.ink, o.positionCS.w);
                    o.red = input.color.r;
                    o.uv0 = input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
                #else
                    o.positionCS = float4(2, 2, 0, 1);
                #endif
                    return o;
                }

                float4 FragInkDebug(InkDebugVaryings input) : SV_Target
                {
                #if defined(_TOON_SURFACE_INK)
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                    VividToonSetupPerObject();
                    float baseAlpha = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv0).a * _BaseColor.a;
                #if defined(_ALPHATEST_ON)
                    clip(baseAlpha - _Cutoff);
                #else
                    if (_AlphaClip > 0.5f)
                        clip(baseAlpha - _Cutoff);
                #endif
                    float alpha = VividToonEvaluateInk(input.ink, input.red, 0.0f, 0.0f).a;
                    return float4(0.0f, alpha, 0.0f, 0.0f);
                #else
                    return 0.0f;
                #endif
                }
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
