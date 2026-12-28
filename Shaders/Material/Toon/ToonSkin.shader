// VividRP Route A Stylized Character Skin Material (Face SDF + Bang Shadow & Body Skin)
//   - Face Mode: Head-space Face SDF Shadow + screen-space or stencil bang shadow
//                + Cheek Blush + Lip Specular + Warm Terminator SSS Band (zero noisy self-shadow / GTAO).
//   - Body Mode: Smooth normal + Warm Peach/Red Terminator SSS Band + Soft Specular + Depth Rim.
Shader "VividRP/Material/Toon/ToonSkin"
{
    Properties
    {
        [Main(SurfaceOptions, _, on, off)] _SurfaceOptions("Surface Options", Float) = 1
        [SubKeywordEnum(SurfaceOptions, Face, Body, Stocking)] _ToonSkinMode("Skin Mode", Float) = 0
        [SubEnum(SurfaceOptions, Back, 2, Front, 1, Off, 0)] _Cull("Cull Mode", Float) = 2
        [SubToggle(SurfaceOptions, _ALPHATEST_ON)] _AlphaClip("Alpha Clipping", Float) = 0
        [Sub(SurfaceOptions)] [ShowIf(_AlphaClip, Equal, 1)] _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        [SubToggle(SurfaceOptions, _)] _ReceiveDecals("Receive Decals", Float) = 0

        [Main(BaseInputs, _, on, off)] _BaseInputs("Skin Albedo & Masks", Float) = 1
        [MainTexture] [Tex(BaseInputs, _BaseColor)] _BaseMap("Skin Base Map (sRGB)", 2D) = "white" {}
        [HideInInspector] [MainColor] _BaseColor("Skin Tint", Color) = (1.0, 0.96, 0.94, 1.0)
        [TilingOffset(BaseInputs)] _BaseMap_ST("Base UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [SubToggle(BaseInputs, _USE_SKIN_MASK)] [ShowIf(_ToonSkinMode, Less, 2)] _UseSkinMask("Use Skin Mask Map", Float) = 0
        [Tex(BaseInputs)] [ShowIf(_ToonSkinMode, Less, 2)] [ShowIf(_UseSkinMask, Equal, 1)] _SkinMaskMap("Skin Mask (R:Blush G:Lip/Spec B:AO A:RimMask)", 2D) = "white" {}
        [Tex(BaseInputs, _BumpScale)] [Normal] [ShowIf(_ToonSkinMode, GreaterEqual, 1)] _BumpMap("Normal Map (Body / Detail)", 2D) = "bump" {}
        [HideInInspector] _BumpScale("Normal Scale", Range(0.0, 2.0)) = 0.25
        [Tex(BaseInputs, _DetailNormalScale)] [Normal] [ShowIf(_ToonSkinMode, Equal, 1)] _DetailNormalMap("Detail Normal (Body Micro-Grain)", 2D) = "bump" {}
        [HideInInspector] _DetailNormalScale("Detail Normal Scale", Range(0.0, 2.0)) = 0.0
        [Sub(BaseInputs)] [ShowIf(_ToonSkinMode, Equal, 1)] _DetailNormalTiling("Detail Normal Tiling", Range(1.0, 64.0)) = 18.0
        [SubEnum(BaseInputs, FullBody, 0, NonSkinOnly, 1)] [ShowIf(_ToonSkinMode, Equal, 1)] _DetailNormalMaskMode("Detail Normal Mask (0:Full 1:Non-Skin)", Float) = 0

        [Main(BodyStocking, _, on, off)] [ShowIf(_ToonSkinMode, Equal, 2)] _BodyStockingGroup("Sheer Stocking Layer (Body RMO.A)", Float) = 1
        [Sub(BodyStocking)] _BodySheerStrength("Stocking Blend Strength (RMO.A)", Range(0.0, 1.0)) = 1.0
        [Sub(BodyStocking)] _BodySheerSkinColor("Underlying Skin Color", Color) = (0.99, 0.79, 0.75, 1.0)
        [Sub(BodyStocking)] _BodySheerFiberColor("Fiber Dye Color (Grazing Floor)", Color) = (0.125, 0.115, 0.12, 1.0)
        [Sub(BodyStocking)] _BodySheerShadowTint("Stocking Shadow Tint", Color) = (0.55, 0.50, 0.52, 1.0)
        [Sub(BodyStocking)] _BodySheerDenier("Denier / Thickness", Range(0.0, 1.0)) = 0.36
        [Sub(BodyStocking)] _BodySheerPower("Grazing Falloff Power", Range(0.5, 4.0)) = 1.68
        [Sub(BodyStocking)] _BodySheerSssLift("Warm Skin SSS Lift", Range(0.0, 1.0)) = 0.16
        [Sub(BodyStocking)] _BodySheerRimScale("Rim Light Pass-Through Scale", Range(0.0, 1.0)) = 0.0
        [Sub(BodyStocking)] _BodySheerSheenColor("Silk Sheen Tint", Color) = (0.98, 0.96, 0.97, 1.0)
        [Sub(BodyStocking)] _BodySheerSheenIntensity("Silk Sheen Intensity", Range(0.0, 3.0)) = 0.90
        [Sub(BodyStocking)] _BodySheerSheenRoughness("Silk Sheen Roughness", Range(0.12, 0.85)) = 0.51
        [Sub(BodyStocking)] _BodySheerSheenAniso("Silk Sheen Anisotropy", Range(0.0, 1.0)) = 0.50
        [Sub(BodyStocking)] _BodySheerKnitScale("Micro-Knit Scale (Courses/V)", Range(64.0, 3200.0)) = 2150.0
        [Sub(BodyStocking)] _BodySheerKnitAspect("Micro-Knit U/V Aspect", Range(0.15, 2.0)) = 0.50
        [Sub(BodyStocking)] _BodySheerKnitStrength("Micro-Knit Strength", Range(0.0, 1.0)) = 0.68
        [Sub(BodyStocking)] _BodySheerGlintIntensity("Micro-Glint Sparkle Intensity", Range(0.0, 3.0)) = 1.72
        [Sub(BodyStocking)] [ShowIf(_BodySheerGlintIntensity, Greater, 0.0001)] _BodySheerGlintDensity("Micro-Glint Facet Density", Range(128.0, 4800.0)) = 3200.0
        [Sub(BodyStocking)] [ShowIf(_BodySheerGlintIntensity, Greater, 0.0001)] _BodySheerGlintSharpness("Micro-Glint Sharpness", Range(2.0, 20.0)) = 8.2
        [SubToggle(BodyStocking, _BODY_SHEER_MATCAP)] _UseBodySheerMatCap("Use Legacy Stocking MatCap", Float) = 0
        [Tex(BodyStocking)] [ShowIf(_UseBodySheerMatCap, Equal, 1)] _BodySheerMatCapMap("Legacy Stocking MatCap", 2D) = "black" {}
        [Sub(BodyStocking)] [ShowIf(_UseBodySheerMatCap, Equal, 1)] _BodySheerMatCapIntensity("Legacy MatCap Intensity", Range(0.0, 2.5)) = 0.0

        [Main(FaceSDFAndBangShadow, _, on, off)] [ShowIf(_ToonSkinMode, Equal, 0)] _FaceGroup("Face SDF & Screen-Space Bang Shadow", Float) = 1
        [Tex(FaceSDFAndBangShadow)] _FaceSDFMap("Face SDF Map (R:Shadow G:SpecL B:SpecR A:Mask)", 2D) = "white" {}
        [NoScaleOffset] [Tex(FaceSDFAndBangShadow)] _FaceSDFOmniMap("Face SDF Omni Map (R:Top G:Bot BA:BentN, Linear)", 2D) = "gray" {}
        [SubToggle(FaceSDFAndBangShadow, _)] _UseFaceSDF("Enable Face SDF Shadow", Float) = 1
        [SubToggle(FaceSDFAndBangShadow, _)] _FaceSDFUseUV1("Sample Face SDF With UV1", Float) = 0
        [SubToggle(FaceSDFAndBangShadow, _)] _FaceSDFFlipX("Flip Face SDF Left/Right", Float) = 0
        [SubEnum(FaceSDFAndBangShadow, UnshadowedMask, 0, GFL2DualHemisphere360, 1)] _FaceSDFAlphaMode("Face SDF Alpha Mode", Float) = 0
        [Sub(FaceSDFAndBangShadow)] _FaceSDFSoftness("Face SDF Softness", Range(0.005, 0.25)) = 0.045
        [Sub(FaceSDFAndBangShadow)] _FaceSDFPitchStrength("Omnidirectional Pitch Strength", Range(0.0, 1.0)) = 1.0
        [Sub(FaceSDFAndBangShadow)] _FaceSDFMaxUpSin("Pitch Soft-Knee Max Up Sin", Range(0.15, 1.0)) = 1.0
        [Sub(FaceSDFAndBangShadow)] _FaceSDFMaxDownSin("Pitch Soft-Knee Max Down Sin", Range(0.15, 1.0)) = 1.0
        [Sub(FaceSDFAndBangShadow)] _FaceLocalLightEllipsoidBlend("Local/Indirect Light Ellipsoid Blend", Range(0.0, 1.0)) = 0.75
        [HideInInspector] _FaceSDFPitchFade("Overhead Pitch Fade Start (Legacy)", Range(0.55, 0.98)) = 0.85
        [SubToggle(FaceSDFAndBangShadow, _)] _UseFaceSDFSpecular("Enable GFL2 Nose/Lip SDF Specular (GB)", Float) = 0
        [Sub(FaceSDFAndBangShadow)] _FaceSpecColor("Nose / Lip SDF Highlight Color", Color) = (1.0, 0.97, 0.95, 1.0)
        [Sub(FaceSDFAndBangShadow)] _FaceSpecIntensity("Nose / Lip SDF Highlight Intensity", Range(0.0, 2.0)) = 0.48
        [Sub(FaceSDFAndBangShadow)] _FaceSpecViewBlend("Spec Drive (0:Light 0.5:HalfVec 1:View)", Range(0.0, 1.0)) = 0.55
        [Sub(FaceSDFAndBangShadow)] _FaceSpecShiftScale("Spec Slide Range", Range(0.0, 1.5)) = 0.72
        [Sub(FaceSDFAndBangShadow)] _FaceSpecWidth("Spec Highlight Width", Range(0.04, 0.48)) = 0.24
        [Sub(FaceSDFAndBangShadow)] _FaceSpecSoftness("Spec Edge Softness", Range(0.005, 0.25)) = 0.04
        [Sub(FaceSDFAndBangShadow)] _FaceSpecPitchFade("Spec Pitch Fade Start", Range(0.25, 0.96)) = 0.80
        [Sub(FaceSDFAndBangShadow)] _FaceSpecShadowMask("Spec Shadow Attenuation", Range(0.0, 1.0)) = 0.65
        [SubToggle(FaceSDFAndBangShadow, _)] _UseFaceNoseLine("Enable GFL2 Nose-Tip Shadow Slit", Float) = 0
        [Sub(FaceSDFAndBangShadow)] _NoseLineColor("Nose-Tip Shadow Slit Tint", Color) = (0.64, 0.36, 0.34, 1.0)
        [Sub(FaceSDFAndBangShadow)] _NoseLineStrength("Nose-Tip Slit Strength", Range(0.0, 1.0)) = 0.72
        [Sub(FaceSDFAndBangShadow)] _NoseLineCenterUV("Nose Slit (XY:UV Z:HalfW W:HalfH)", Vector) = (0.505, 0.422, 0.0029, 0.020)
        [Sub(FaceSDFAndBangShadow)] _NoseLineViewShift("Nose Slit View/Light Micro-Shift", Range(0.0, 0.03)) = 0.008
        [Sub(FaceSDFAndBangShadow)] _NoseLineViewFade("Nose Slit Profile Fade Sin", Range(0.30, 0.95)) = 0.70
        [Sub(FaceSDFAndBangShadow)] _NoseLineSoftness("Nose Slit Edge Softness", Range(0.02, 0.50)) = 0.16
        [Sub(FaceSDFAndBangShadow)] _NoseSideShadowStrength("Nose-Flank Soft Shadow Strength", Range(0.0, 1.0)) = 0.26
        [Sub(FaceSDFAndBangShadow)] _BangShadowOffset("Bang Shadow Offset Scale", Range(0.0, 3.0)) = 1.0
        [Sub(FaceSDFAndBangShadow)] _BangShadowDepthBias("Bang Shadow Depth Bias (m)", Range(0.001, 0.05)) = 0.004
        [Sub(FaceSDFAndBangShadow)] _BangShadowMaxThickness("Bang Shadow Max Thickness (m)", Range(0.04, 0.45)) = 0.16
        [Sub(FaceSDFAndBangShadow)] _BangShadowFilterRadius("Bang Shadow Soft Edge (px)", Range(0.0, 3.0)) = 1.15
        [Sub(FaceSDFAndBangShadow)] _BangShadowMaxElevation("Bang Shadow Max Pitch Sin", Range(0.2, 0.95)) = 0.65
        [Sub(FaceSDFAndBangShadow)] _BangShadowStrength("Bang Shadow Strength", Range(0.0, 1.0)) = 0.90
        [Sub(FaceSDFAndBangShadow)] _BangShadowTint("Bang Shadow Tint", Color) = (0.72, 0.58, 0.68, 1.0)

        [Main(ToonShading, _, on, off)] _ToonShading("Skin Ramp & Warm SSS", Float) = 1
        [VividToonRamp(ToonShading, _RampRowIndex)] _RampAtlas("Ramp Atlas (sRGB 256xN)", 2D) = "white" {}
        [SubToggle(ToonShading, _)] _UseRampAtlas("Use Ramp Atlas", Float) = 0
        [Sub(ToonShading)] _RampRowIndex("Skin Ramp Row (0..1)", Range(0.0, 1.0)) = 0.15
        [Sub(ToonShading)] _ShadowTint("Skin Shadow Tint", Color) = (0.82, 0.64, 0.64, 1.0)
        [Sub(ToonShading)] _RampOffset("Terminator Offset", Range(-0.5, 0.5)) = 0.04
        [Sub(ToonShading)] _RampSoftness("Terminator Softness", Range(0.004, 0.5)) = 0.08
        [Sub(ToonShading)] _SkinSssBandColor("Warm Terminator SSS Band", Color) = (0.98, 0.48, 0.36, 1.0)
        [Sub(ToonShading)] _SkinSssBandStrength("Warm SSS Band Strength", Range(0.0, 1.0)) = 0.28
        [Sub(ToonShading)] [ShowIf(_ToonSkinMode, Equal, 0)] _BlushColor("Cheek Blush Color", Color) = (0.98, 0.52, 0.54, 1.0)
        [Sub(ToonShading)] [ShowIf(_ToonSkinMode, Equal, 0)] _BlushStrength("Cheek Blush Strength", Range(0.0, 1.0)) = 0.0
        [Sub(ToonShading)] [ShowIf(_ToonSkinMode, Less, 2)] _LipSpecularColor("Lip / Skin Highlight Color", Color) = (1.0, 0.92, 0.90, 1.0)
        [Sub(ToonShading)] [ShowIf(_ToonSkinMode, Less, 2)] _LipSpecularIntensity("Lip / Skin Highlight Intensity", Range(0.0, 2.0)) = 0.0
        [Sub(ToonShading)] [ShowIf(_ToonSkinMode, Less, 2)] _LipSpecularPower("Lip / Skin Highlight Power", Range(8.0, 128.0)) = 42.0
        [Sub(ToonShading)] _EnvShadowWeight("Scene Shadow Weight (Low for Face)", Range(0.0, 1.0)) = 0.25
        [Sub(ToonShading)] _DirShadowLightOffset("Shadow Light-Dir Offset (m, GFL2=0.10)", Range(0.0, 0.35)) = 0.0
        [Sub(ToonShading)] _AmbientWeight("Sky Ambient Weight", Range(0.0, 1.5)) = 0.80
        [Sub(ToonShading)] _MinAmbientFloor("Min Ambient Floor", Range(0.0, 0.5)) = 0.06
        [Sub(ToonShading)] _FogWeight("Environment Fog Weight", Range(0.0, 1.0)) = 1.0

        [Main(StylizedPBR, _, on, off)] _StylizedPBRGroup("Stylized PBR & Global Illumination", Float) = 1
        [Tex(StylizedPBR)] _RMOMap("RMO Map (R:Rough G:Metal B:AO A:SSS/SheerMask)", 2D) = "white" {}
        [SubToggle(StylizedPBR, _)] _UseRmoAlphaMask("Use RMO.A Skin SSS & Sheer Mask", Float) = 0
        [Sub(StylizedPBR)] _Roughness("Skin Roughness (Fallback Without RMO)", Range(0.15, 0.95)) = 0.52
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _RoughnessRemapMin, _RoughnessRemapMax)] _RoughnessRemap("RMO Roughness Remap", Range(0.06, 0.98)) = 1.0
        [HideInInspector] _RoughnessRemapMin("Roughness Remap Min", Range(0.06, 0.98)) = 0.20
        [HideInInspector] _RoughnessRemapMax("Roughness Remap Max", Range(0.06, 0.98)) = 0.85
        [Sub(StylizedPBR)] [ShowIf(_ToonSkinMode, Equal, 1)] [MinMaxSlider(StylizedPBR, _MetallicRemapMin, _MetallicRemapMax)] _MetallicRemap("RMO Metallic Remap", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _MetallicRemapMin("Metallic Remap Min", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _MetallicRemapMax("Metallic Remap Max", Range(0.0, 1.0)) = 0.0
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _AORemapMin, _AORemapMax)] _AORemap("RMO AO Remap", Range(0.0, 1.0)) = 1.0
        [HideInInspector] _AORemapMin("AO Remap Min", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _AORemapMax("AO Remap Max", Range(0.0, 1.0)) = 1.0
        [Sub(StylizedPBR)] _CelDiffuseBlend("Cel Ramp Blend (0:PBR 1:Cel)", Range(0.0, 1.0)) = 0.62
        [Sub(StylizedPBR)] _PbrDiffuseWrap("Skin Subsurface Diffuse Wrap", Range(0.0, 1.0)) = 0.48
        [Sub(StylizedPBR)] _PbrSpecularIntensity("Skin GGX Specular Intensity", Range(0.0, 1.5)) = 0.24
        [Sub(StylizedPBR)] _SpecularStylize("Skin Specular Soft Focus", Range(0.0, 1.0)) = 0.15
        [Sub(StylizedPBR)] _EnvSpecIntensity("Sky / Probe IBL Specular", Range(0.0, 1.5)) = 0.22
        [Sub(StylizedPBR)] _GTAOWeight("GTAO Weight (Face~0.05 Body~0.35)", Range(0.0, 1.0)) = 0.20
        [Sub(StylizedPBR)] _LumenGIWeight("Lumen Real-Time GI Weight", Range(0.0, 1.0)) = 0.85
        [Sub(StylizedPBR)] _IndirectChromaPreserve("GI Shadow Chroma Preserve", Range(0.0, 1.0)) = 0.75
        [Sub(StylizedPBR)] _AmbientShDcLock("SH-DC Ambient Luminance Lock (GFL2)", Range(0.0, 1.0)) = 0.0

        [Main(RimLight, _, on, off)] _RimGroup("Rim Light", Float) = 1
        [Sub(RimLight)] _RimColor("Rim Color", Color) = (1.0, 0.92, 0.88, 1.0)
        [Sub(RimLight)] _RimIntensity("Rim Intensity", Range(0.0, 3.0)) = 0.35
        [Sub(RimLight)] _RimWidthPx("Depth Rim Width (px)", Range(0.0, 8.0)) = 1.5
        [Sub(RimLight)] _RimDepthThreshold("Depth Rim Threshold (m)", Range(0.01, 0.5)) = 0.08
        [Sub(RimLight)] _RimDistanceFalloff("Rim Distance Falloff", Range(0.0, 1.0)) = 0.70
        [Sub(RimLight)] _RimLightDirMask("Light Dir Mask", Range(-1.0, 1.0)) = 0.65
        [Sub(RimLight)] _FresnelRimPower("Fresnel Rim Power", Range(1.0, 10.0)) = 5.0
        [Sub(RimLight)] _FresnelRimWeight("Fresnel Rim Blend", Range(0.0, 1.0)) = 0.15

        [Main(Outline, _, on, off)] _OutlineGroup("Inverted Hull Outline", Float) = 1
        [Sub(Outline)] _OutlineColor("Skin Outline Tint (Shadow Side)", Color) = (0.42, 0.24, 0.22, 1.0)
        [Sub(Outline)] _OutlineLitColor("Lit-Side Outline Tint", Color) = (0.82, 0.60, 0.54, 1.0)
        [Sub(Outline)] _OutlineLightInfluence("Main Light Dual-Tint Influence", Range(0.0, 1.0)) = 0.0
        [Sub(Outline)] _OutlineWidth("Outline Width at Vertex R = 1 (px)", Range(0.0, 6.0)) = 1.15
        [Sub(Outline)] _OutlineZOffset("Outline Z-Offset", Range(0.0, 10.0)) = 1.2
        [Sub(Outline)] _OutlineColorBlend("Base Color Darken Blend", Range(0.0, 1.0)) = 0.55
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
                float _ToonSkinMode;
                float4 _BaseColor;
                float4 _BaseMap_ST;
                float _Cutoff;
                float _AlphaClip;
                float _ReceiveDecals;
                float _UseSkinMask;
                float _BumpScale;
                float _DetailNormalScale;
                float _DetailNormalTiling;
                float _DetailNormalMaskMode;
                float _UseRmoAlphaMask;
                float _BodySheerStrength;
                float4 _BodySheerSkinColor;
                float4 _BodySheerFiberColor;
                float4 _BodySheerShadowTint;
                float _BodySheerDenier;
                float _BodySheerPower;
                float _BodySheerSssLift;
                float4 _BodySheerSheenColor;
                float _BodySheerSheenIntensity;
                float _BodySheerSheenRoughness;
                float _BodySheerSheenAniso;
                float _BodySheerKnitScale;
                float _BodySheerKnitAspect;
                float _BodySheerKnitStrength;
                float _BodySheerGlintIntensity;
                float _BodySheerGlintDensity;
                float _BodySheerGlintSharpness;
                float _BodySheerRimScale;
                float _UseBodySheerMatCap;
                float _BodySheerMatCapIntensity;
                float _UseFaceSDF;
                float _FaceSDFUseUV1;
                float _FaceSDFFlipX;
                float _FaceSDFAlphaMode;
                float _FaceSDFSoftness;
                float _FaceSDFPitchStrength;
                float _FaceSDFMaxUpSin;
                float _FaceSDFMaxDownSin;
                float _FaceLocalLightEllipsoidBlend;
                float _FaceSDFPitchFade;
                float _UseFaceSDFSpecular;
                float4 _FaceSpecColor;
                float _FaceSpecIntensity;
                float _FaceSpecViewBlend;
                float _FaceSpecShiftScale;
                float _FaceSpecWidth;
                float _FaceSpecSoftness;
                float _FaceSpecPitchFade;
                float _FaceSpecShadowMask;
                float _UseFaceNoseLine;
                float4 _NoseLineColor;
                float _NoseLineStrength;
                float4 _NoseLineCenterUV;
                float _NoseLineViewShift;
                float _NoseLineViewFade;
                float _NoseLineSoftness;
                float _NoseSideShadowStrength;
                float _BangShadowOffset;
                float _BangShadowDepthBias;
                float _BangShadowMaxThickness;
                float _BangShadowFilterRadius;
                float _BangShadowMaxElevation;
                float _BangShadowStrength;
                float4 _BangShadowTint;
                float _UseRampAtlas;
                float _RampRowIndex;
                float4 _ShadowTint;
                float _RampOffset;
                float _RampSoftness;
                float4 _SkinSssBandColor;
                float _SkinSssBandStrength;
                float4 _BlushColor;
                float _BlushStrength;
                float4 _LipSpecularColor;
                float _LipSpecularIntensity;
                float _LipSpecularPower;
                float _EnvShadowWeight;
                float _DirShadowLightOffset;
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
                float4 _RimColor;
                float _RimIntensity;
                float _RimWidthPx;
                float _RimDepthThreshold;
                float _RimDistanceFalloff;
                float _RimLightDirMask;
                float _FresnelRimPower;
                float _FresnelRimWeight;
                float4 _OutlineColor;
                float4 _OutlineLitColor;
                float _OutlineLightInfluence;
                float _OutlineWidth;
                float _OutlineZOffset;
                float _OutlineColorBlend;
                float _OutlineDistanceScale;
            CBUFFER_END

            TEXTURE2D(_BaseMap);             SAMPLER(sampler_BaseMap);
            TEXTURE2D(_RMOMap);              SAMPLER(sampler_RMOMap);
            TEXTURE2D(_SkinMaskMap);         SAMPLER(sampler_SkinMaskMap);
            TEXTURE2D(_BumpMap);             SAMPLER(sampler_BumpMap);
            TEXTURE2D(_DetailNormalMap);     SAMPLER(sampler_DetailNormalMap);
            TEXTURE2D(_BodySheerMatCapMap);  SAMPLER(sampler_BodySheerMatCapMap);
            TEXTURE2D(_FaceSDFMap);          SAMPLER(sampler_FaceSDFMap);
            TEXTURE2D(_FaceSDFOmniMap);
            TEXTURE2D(_RampAtlas);           SAMPLER(sampler_RampAtlas);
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
                Ref 64
                Comp Always
                Pass Replace
            }

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local_fragment _RMOMAP
                #pragma shader_feature_local_fragment _USE_SKIN_MASK
                #pragma shader_feature_local_fragment _FACE_SDF_OMNI
                #pragma shader_feature_local_fragment _TOONSKINMODE_FACE _TOONSKINMODE_BODY _TOONSKINMODE_STOCKING
                #pragma shader_feature_local_fragment _ _DETAIL_NORMALMAP
                #pragma shader_feature_local_fragment _ _STOCKING_GLINT
                #pragma shader_feature_local_fragment _ _BODY_SHEER_MATCAP
                #pragma vertex VertToonSkin
                #pragma fragment FragToonSkin

                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonSkinForward.hlsl"
            ENDHLSL
        }

        // The two Toon stencil bits encode the VividCharHairShadow/VividCharFaceShadow pair without touching bits 0..5.
        // Re-shade the hit face with the forward lighting and return 128 to 64.
        // Only Face mode ever executes this pass; Body and Stocking disable it via SetupToonMaterial
        // and omit all Body/Stocking variants here to halve pass variant count.
        Pass
        {
            Name "VividCharFaceShadow"
            Tags { "LightMode" = "VividCharFaceShadow" }

            ZWrite Off
            ZTest LEqual
            Cull [_Cull]
            Stencil
            {
                Ref 128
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
                #pragma shader_feature_local_fragment _RMOMAP
                #pragma shader_feature_local_fragment _USE_SKIN_MASK
                #pragma shader_feature_local_fragment _FACE_SDF_OMNI
                #pragma vertex VertToonSkin
                #pragma fragment FragToonSkin

                #define CHAR_FACE_SHADOW_PASS 1
                #define _TOONSKINMODE_FACE 1
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonSkinForward.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "VividToonOutline"
            Tags { "LightMode" = "VividToonOutline" }

            // Face linework uses the surface motion already under its contour.
            // Only the velocity attachment is masked, never the visible outline.
            Blend 0 One Zero
            Blend 1 SrcAlpha OneMinusSrcAlpha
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

                #define VIVID_TOON_SKIN_OUTLINE
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonOutlinePass.hlsl"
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
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonOutlinePass.hlsl"
            ENDHLSL
        }
    }

    CustomEditor "VividRP.Editor.ToonShaderGUI"
    FallBack Off
}
