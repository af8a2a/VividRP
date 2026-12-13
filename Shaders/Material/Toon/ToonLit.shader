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
        [Sub(SurfaceOptions)] _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        [SubToggle(SurfaceOptions, _)] _ReceiveDecals("Receive Decals", Float) = 0

        [Main(BaseInputs, _, on, off)] _BaseInputs("Base Albedo & ILM Maps", Float) = 1
        [MainTexture] [Tex(BaseInputs, _BaseColor)] _BaseMap("Base Map (sRGB)", 2D) = "white" {}
        [HideInInspector] [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        [TilingOffset(BaseInputs)] _BaseMap_ST("Base UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Tex(BaseInputs)] _LightMap("ILM / Light Map (R:Spec/Metal G:AO B:Thresh A:RampID)", 2D) = "gray" {}
        [SubToggle(BaseInputs, _USE_ILM_MAP)] _UseLightMap("Use ILM / Light Map", Float) = 0
        [Tex(BaseInputs, _BumpScale)] [Normal] _BumpMap("Normal Map", 2D) = "bump" {}
        [HideInInspector] _BumpScale("Normal Scale", Range(0.0, 2.0)) = 1.0
        [Tex(BaseInputs, _DetailNormalScale)] [Normal] _DetailNormalMap("Fabric / Knit Detail Normal (Tileable)", 2D) = "bump" {}
        [HideInInspector] _DetailNormalScale("Detail Normal Scale", Range(0.0, 2.0)) = 0.0
        [Sub(BaseInputs)] _DetailNormalTiling("Detail Normal Tiling", Range(1.0, 64.0)) = 18.0

        [Main(ToonShading, _, on, off)] _ToonShading("Cel Ramp & Shadow", Float) = 1
        [VividToonRamp(ToonShading, _RampRowIndex)] _RampAtlas("Ramp Atlas (sRGB 256xN)", 2D) = "white" {}
        [SubToggle(ToonShading, _)] _UseRampAtlas("Use Ramp Atlas", Float) = 0
        [Sub(ToonShading)] _RampRowIndex("Default Ramp Row (0..1)", Range(0.0, 1.0)) = 0.5
        [Sub(ToonShading)] _ShadowTint("Shadow Tint", Color) = (0.62, 0.56, 0.68, 1.0)
        [Sub(ToonShading)] _RampOffset("Terminator Offset", Range(-0.5, 0.5)) = 0.0
        [Sub(ToonShading)] _RampSoftness("Terminator Softness", Range(0.004, 0.5)) = 0.06
        [Sub(ToonShading)] _EnvShadowWeight("Scene Shadow Weight", Range(0.0, 1.0)) = 0.85
        [Sub(ToonShading)] _AmbientWeight("Sky Ambient Weight", Range(0.0, 1.5)) = 0.85
        [Sub(ToonShading)] _MinAmbientFloor("Min Ambient Floor", Range(0.0, 0.5)) = 0.03
        [Sub(ToonShading)] _FogWeight("Environment Fog Weight", Range(0.0, 1.0)) = 1.0

        [Main(StylizedPBR, _, on, off)] _StylizedPBRGroup("Stylized PBR & Global Illumination", Float) = 1
        [Tex(StylizedPBR)] _RMOMap("RMO Map (R:Rough G:Metal B:AO A:Sheer/MatCapMask)", 2D) = "white" {}
        [SubToggle(StylizedPBR, _)] _UseRmoAlphaMask("Use RMO.A Mask (Stocking Sheer / MatCap)", Float) = 0
        [Sub(StylizedPBR)] _Metallic("Metallic (Fallback Without RMO)", Range(0.0, 1.0)) = 0.0
        [Sub(StylizedPBR)] _Roughness("Roughness (Fallback Without RMO)", Range(0.06, 0.98)) = 0.52
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _RoughnessRemapMin, _RoughnessRemapMax)] _RoughnessRemap("RMO Roughness Remap", Range(0.06, 0.98)) = 1.0
        [HideInInspector] _RoughnessRemapMin("Roughness Remap Min", Range(0.06, 0.98)) = 0.06
        [HideInInspector] _RoughnessRemapMax("Roughness Remap Max", Range(0.06, 0.98)) = 0.98
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _MetallicRemapMin, _MetallicRemapMax)] _MetallicRemap("RMO Metallic Remap", Range(0.0, 1.0)) = 1.0
        [HideInInspector] _MetallicRemapMin("Metallic Remap Min", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _MetallicRemapMax("Metallic Remap Max", Range(0.0, 1.0)) = 1.0
        [Sub(StylizedPBR)] [MinMaxSlider(StylizedPBR, _AORemapMin, _AORemapMax)] _AORemap("RMO AO Remap", Range(0.0, 1.0)) = 1.0
        [HideInInspector] _AORemapMin("AO Remap Min", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _AORemapMax("AO Remap Max", Range(0.0, 1.0)) = 1.0
        [Sub(StylizedPBR)] _CelDiffuseBlend("Cel Ramp Blend (0:PBR 1:Cel)", Range(0.0, 1.0)) = 0.35
        [Sub(StylizedPBR)] _PbrDiffuseWrap("PBR Diffuse Wrap", Range(0.0, 1.0)) = 0.28
        [Sub(StylizedPBR)] _PbrSpecularIntensity("PBR GGX Specular Intensity", Range(0.0, 2.5)) = 0.85
        [Sub(StylizedPBR)] _SpecularStylize("GGX Anime Focus", Range(0.0, 1.0)) = 0.30
        [Sub(StylizedPBR)] _SheenColor("Fabric Charlie Sheen Tint", Color) = (0.95, 0.92, 1.0, 1.0)
        [Sub(StylizedPBR)] _SheenWeight("Fabric Charlie Sheen Weight", Range(0.0, 2.0)) = 0.40
        [Sub(StylizedPBR)] _EnvSpecIntensity("Sky / Probe IBL Specular", Range(0.0, 2.5)) = 0.55
        [Sub(StylizedPBR)] _GTAOWeight("GTAO Crevice Weight", Range(0.0, 1.0)) = 0.72
        [Sub(StylizedPBR)] _LumenGIWeight("Lumen Real-Time GI Weight", Range(0.0, 1.0)) = 0.90
        [Sub(StylizedPBR)] _IndirectChromaPreserve("GI Shadow Chroma Preserve", Range(0.0, 1.0)) = 0.60

        [Main(SpecularAndMatCap, _, on, off)] _SpecularGroup("Specular, Metal MatCap & Stocking", Float) = 1
        [Sub(SpecularAndMatCap)] _SpecularColor("Specular Color", Color) = (1.0, 0.98, 0.95, 1.0)
        [Sub(SpecularAndMatCap)] _SpecularIntensity("Specular Intensity", Range(0.0, 3.0)) = 0.45
        [Sub(SpecularAndMatCap)] _SpecularPower("Specular Exponent", Range(4.0, 256.0)) = 32.0
        [Sub(SpecularAndMatCap)] _SpecularStepThreshold("Specular Step Threshold", Range(0.05, 0.98)) = 0.65
        [Sub(SpecularAndMatCap)] _SpecularStepSoftness("Specular Step Softness", Range(0.005, 0.35)) = 0.06
        [Tex(SpecularAndMatCap)] _MatCapMap("MatCap Map (Metal / Stocking / Holographic sRGB)", 2D) = "black" {}
        [Sub(SpecularAndMatCap)] _MatCapIntensity("MatCap Intensity", Range(0.0, 2.5)) = 1.0
        [Sub(SpecularAndMatCap)] _MatCapFresnelPower("MatCap Grazing Fresnel Power (0:Full)", Range(0.0, 6.0)) = 0.0
        [Sub(SpecularAndMatCap)] _MatCapAlbedoTint("MatCap Albedo Tint Blend", Range(0.0, 1.0)) = 0.35
        [SubToggle(SpecularAndMatCap, _)] _MatCapUseRmoAlpha("Mask MatCap With RMO.A", Float) = 0
        [Sub(SpecularAndMatCap)] _SilkAnisoShift("Silk Anisotropy Shift", Range(-1.0, 1.0)) = 0.15
        [Sub(SpecularAndMatCap)] _StockingSkinColor("Stocking Underlying Skin Color", Color) = (0.95, 0.78, 0.69, 1.0)
        [Sub(SpecularAndMatCap)] _StockingPower("Stocking Grazing Power", Range(0.4, 5.0)) = 1.6
        [Sub(SpecularAndMatCap)] _StockingDenier("Stocking Thickness / Denier", Range(0.0, 1.0)) = 0.45
        [Sub(SpecularAndMatCap)] _StockingSssLift("Stocking Warm Skin SSS Lift", Range(0.0, 1.0)) = 0.22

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

        [Main(Outline, _, on, off)] _OutlineGroup("Inverted Hull Outline", Float) = 1
        [Sub(Outline)] _OutlineColor("Outline Tint", Color) = (0.18, 0.14, 0.20, 1.0)
        [Sub(Outline)] _OutlineWidth("Outline Width (px)", Range(0.0, 6.0)) = 1.6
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
            #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseColor;
                float4 _BaseMap_ST;
                float _Cutoff;
                float _AlphaClip;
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
                float4 _SheenColor;
                float _SheenWeight;
                float _EnvSpecIntensity;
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
                float _StockingPower;
                float _StockingDenier;
                float _StockingSssLift;
                float4 _RimColor;
                float _RimIntensity;
                float _RimWidthPx;
                float _RimDepthThreshold;
                float _RimDistanceFalloff;
                float _RimLightDirMask;
                float _FresnelRimPower;
                float _FresnelRimWeight;
                float4 _EmissionColor;
                float4 _OutlineColor;
                float _OutlineWidth;
                float _OutlineZOffset;
                float _OutlineColorBlend;
                float _OutlineDistanceScale;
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
                #pragma vertex VertToonLit
                #pragma fragment FragToonLit

                #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonLighting.hlsl"
                #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Texture.hlsl"

                struct ToonLitAttributes
                {
                    float3 positionOS : POSITION;
                    float3 normalOS   : NORMAL;
                    float4 tangentOS  : TANGENT;
                    float2 uv0        : TEXCOORD0;
                    float4 color      : COLOR;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };

                struct ToonLitVaryings
                {
                    float4 positionCS : SV_POSITION;
                    float3 positionWS : TEXCOORD0;
                    float3 normalWS   : TEXCOORD1;
                    float4 tangentWS  : TEXCOORD2;
                    float2 uv0        : TEXCOORD3;
                    float4 color      : TEXCOORD4;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                    UNITY_VERTEX_OUTPUT_STEREO
                };

                ToonLitVaryings VertToonLit(ToonLitAttributes input)
                {
                    ToonLitVaryings o = (ToonLitVaryings)0;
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
                    o.color = input.color;
                    return o;
                }

                float4 FragToonLit(ToonLitVaryings input, FRONT_FACE_TYPE frontFace : FRONT_FACE_SEMANTIC) : SV_Target
                {
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                    VividToonSetupPerObject();

                    float4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv0) * _BaseColor;
                #if defined(_ALPHATEST_ON)
                    clip(baseSample.a - _Cutoff);
                #else
                    if (_AlphaClip > 0.5f)
                        clip(baseSample.a - _Cutoff);
                #endif

                    float faceSign = IS_FRONT_VFACE(frontFace, 1.0f, -1.0f);
                    float3 geomN = SafeNormalize(input.normalWS) * faceSign;
                    float3 geomT = SafeNormalize(input.tangentWS.xyz);
                    float3 geomB = SafeNormalize(cross(geomN, geomT) * input.tangentWS.w);

                    float3 normalTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, input.uv0), _BumpScale);
                    if (_DetailNormalScale > 1e-4f)
                    {
                        float3 detailTS = UnpackNormalScale(
                            SAMPLE_TEXTURE2D(_DetailNormalMap, sampler_DetailNormalMap, input.uv0 * _DetailNormalTiling),
                            _DetailNormalScale);
                        normalTS = VividToonBlendDetailNormalTS(normalTS, detailTS);
                    }
                    float3 N = SafeNormalize(geomT * normalTS.x + geomB * normalTS.y + geomN * normalTS.z);
                    float3 V = SafeNormalize(GetWorldSpaceCameraViewDir(input.positionWS));
                    float NdotV = saturate(dot(N, V));

                    // ILM packing: R = Specular/Metal mask, G = Intrinsic AO (0.5 neutral), B = Spec threshold/roughness, A = Ramp row ID
                    float4 ilm = float4(1.0f, 0.5f, 0.5f, _RampRowIndex);
                    bool hasIlm = false;
                #if defined(_USE_ILM_MAP)
                    ilm = SAMPLE_TEXTURE2D(_LightMap, sampler_LightMap, input.uv0);
                    hasIlm = true;
                #else
                    if (_UseLightMap > 0.5f)
                    {
                        ilm = SAMPLE_TEXTURE2D(_LightMap, sampler_LightMap, input.uv0);
                        hasIlm = true;
                    }
                #endif

                    // Derive energy-conserving Stylized PBR parameters: RMO map (R:Rough G:Metal B:AO A:Sheer/MatCapMask) takes priority when assigned.
                    float metallic = hasIlm ? saturate(_Metallic * saturate(ilm.r * 1.25f)) : saturate(_Metallic);
                    float perceptualRoughness = hasIlm
                        ? clamp(_Roughness * lerp(1.30f, 0.68f, ilm.b), 0.06f, 0.96f)
                        : clamp(_Roughness, 0.06f, 0.96f);
                    float rmoAO = 1.0f;
                    float rmoAlphaMask = 1.0f;
                    bool hasRmo = false;
                #if defined(_RMOMAP)
                    float4 rmoSample = SAMPLE_TEXTURE2D(_RMOMap, sampler_RMOMap, input.uv0);
                    VividToonRMOData rmo = VividToonUnpackRMO(
                        rmoSample,
                        _RoughnessRemapMin, _RoughnessRemapMax,
                        _MetallicRemapMin, _MetallicRemapMax,
                        _AORemapMin, _AORemapMax);
                    perceptualRoughness = rmo.perceptualRoughness;
                    metallic = rmo.metallic;
                    rmoAO = rmo.occlusion;
                    if (_UseRmoAlphaMask > 0.5f)
                        rmoAlphaMask = rmo.alphaMask;
                    hasRmo = true;
                #endif

                    float3 albedo = saturate(baseSample.rgb);
                    float fabricCoverage = 1.0f;

                #if defined(_TOONMATERIALTYPE_STOCKING)
                    // View-dependent denier stocking translucent blend modulated by RMO.A sheerness mask:
                    //   RMO.A = 1.0 -> full sheer nylon denier (_StockingDenier)
                    //   RMO.A = 0.0 -> opaque welt / cuff / heel / toe reinforcement (fabricCoverage = 1.0)
                    float grazing = pow(saturate(1.0f - NdotV), max(_StockingPower, 0.25f));
                    float effectiveDenier = lerp(1.0f, _StockingDenier, rmoAlphaMask);
                    fabricCoverage = saturate(lerp(effectiveDenier, 1.0f, grazing));
                    albedo = lerp(_StockingSkinColor.rgb, albedo, fabricCoverage);
                #endif

                    float intrinsicAO = rmoAO * lerp(1.0f, saturate(ilm.g * 1.85f), hasIlm ? 0.65f : 0.0f) * lerp(0.55f, 1.0f, input.color.b);
                    float sheenWeight = _SheenWeight * (1.0f - metallic);

                    // Main light vector for bespoke silk anisotropy / stocking SSS / full-preset MatCap accent
                    float3 mainL, mainLCol;
                    float unusedShadowStr;
                    VividToonGetMainDirectionalLight(mainL, mainLCol, unusedShadowStr);
                    float3 clampedMainLCol = VividToonSoftClampRadiance(mainLCol, _ToonGlobalParams0.x);
                    float3 H = SafeNormalize(mainL + V);

                    float3 directSpec = 0.0f.xxx;
                    float specMask = ilm.r * _SpecularIntensity;
                #if defined(_TOONMATERIALTYPE_METAL)
                    sheenWeight = 0.0f;
                #elif defined(_TOONMATERIALTYPE_SILK)
                    float3 shiftedB = SafeNormalize(geomB + N * _SilkAnisoShift);
                    float bDotH = dot(shiftedB, H);
                    float sinTH = sqrt(max(1.0f - bDotH * bDotH, 0.0f));
                    float anisoSpec = pow(sinTH, max(_SpecularPower, 4.0f));
                    float specStep = smoothstep(
                        _SpecularStepThreshold - _SpecularStepSoftness,
                        _SpecularStepThreshold + _SpecularStepSoftness,
                        anisoSpec);
                    directSpec += _SpecularColor.rgb * lerp(1.0f.xxx, albedo, 0.45f) * (specStep * specMask) * clampedMainLCol;
                #elif defined(_TOONMATERIALTYPE_STOCKING)
                    // Warm underlying-skin terminator bounce visible through sheer nylon zones.
                    if (_StockingSssLift > 1e-4f)
                    {
                        float stockingTerm = dot(N, mainL) * 0.5f + 0.5f;
                        float stockingSssBand = saturate(1.0f - abs(stockingTerm - 0.5f) * 4.5f);
                        float skinBleed = saturate(1.0f - fabricCoverage);
                        directSpec += _StockingSkinColor.rgb * float3(1.0f, 0.62f, 0.52f)
                            * (stockingSssBand * skinBleed * _StockingSssLift * 0.45f) * clampedMainLCol;
                    }
                #else
                    // Legacy cel specular fallback only when PBR GGX is explicitly disabled.
                    if (_PbrSpecularIntensity <= 0.01f && specMask > 1e-4f)
                    {
                        float ndh = saturate(dot(N, H));
                        float specVal = pow(ndh, max(_SpecularPower, 4.0f));
                        float specThreshold = saturate(_SpecularStepThreshold + (0.5f - ilm.b) * 0.35f);
                        float specStep = smoothstep(
                            specThreshold - _SpecularStepSoftness,
                            specThreshold + _SpecularStepSoftness,
                            specVal);
                        directSpec += _SpecularColor.rgb * (specStep * specMask * saturate(dot(N, mainL) + 0.25f)) * clampedMainLCol;
                    }
                #endif

                    // Full-preset spherical MatCap: Metal chrome/pearl, Stocking silk dome (Socks2), Cloth/Silk holographic laser (DiamondRainbow).
                    // Default unassigned _MatCapMap is "black", guaranteeing zero overhead/regression on legacy materials.
                    if (_MatCapIntensity > 1e-4f)
                    {
                        float2 matCapUV = VividToonComputeMatCapUV(N);
                        float3 matCap = SAMPLE_TEXTURE2D(_MatCapMap, sampler_MatCapMap, matCapUV).rgb * _MatCapIntensity;
                        float matCapFresnel = (_MatCapFresnelPower > 1e-3f)
                            ? pow(saturate(1.0f - NdotV), _MatCapFresnelPower)
                            : 1.0f;
                        float matCapRmoMask = (_MatCapUseRmoAlpha > 0.5f) ? rmoAlphaMask : 1.0f;
                    #if defined(_TOONMATERIALTYPE_METAL)
                        directSpec += matCap * lerp(0.25f.xxx, albedo, metallic) * (hasIlm ? ilm.r : 1.0f) * matCapFresnel * matCapRmoMask * clampedMainLCol;
                    #elif defined(_TOONMATERIALTYPE_STOCKING)
                        directSpec += matCap * lerp(1.0f.xxx, albedo, _MatCapAlbedoTint) * lerp(0.25f, 1.0f, fabricCoverage) * matCapFresnel * matCapRmoMask * clampedMainLCol;
                    #else
                        directSpec += matCap * lerp(1.0f.xxx, albedo, _MatCapAlbedoTint) * matCapFresnel * matCapRmoMask * clampedMainLCol;
                    #endif
                    }

                    float3 emission = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, input.uv0).rgb * _EmissionColor.rgb;

                    VividToonSurfaceData s = VividCreateDefaultToonSurfaceData();
                    s.baseColor = albedo;
                    s.shadowTint = _ShadowTint.rgb;
                    s.normalWS = N;
                    s.viewDirWS = V;
                    s.positionWS = input.positionWS;
                    s.screenUV = VividToonComputeScreenUV(input.positionCS.xy);
                    s.pixelCoord = (uint2)clamp(input.positionCS.xy, 0.0f.xx, VividToonGetScreenDimensions() - 1.0f.xx);
                    s.linearEyeZ = max(-TransformWorldToView(input.positionWS).z, 1e-4f);
                    s.metallic = metallic;
                    s.perceptualRoughness = perceptualRoughness;
                    s.occlusion = intrinsicAO;
                    s.celDiffuseBlend = _CelDiffuseBlend;
                    s.pbrDiffuseWrap = _PbrDiffuseWrap;
                    s.pbrSpecularIntensity = _PbrSpecularIntensity * ((hasIlm && !hasRmo) ? lerp(0.35f, 1.0f, ilm.r) : 1.0f);
                    s.specularStylize = _SpecularStylize;
                    s.sheenColor = _SheenColor.rgb * lerp(1.0f.xxx, albedo, 0.35f);
                    s.sheenWeight = sheenWeight;
                    s.envSpecIntensity = _EnvSpecIntensity * ((hasIlm && !hasRmo) ? lerp(0.45f, 1.0f, ilm.r) : 1.0f);
                    s.gtaoWeight = _GTAOWeight;
                    s.lumenGiWeight = _LumenGIWeight;
                    s.indirectChromaPreserve = _IndirectChromaPreserve;
                    s.useRampAtlas = _UseRampAtlas;
                    s.rampRowUV = hasIlm ? ilm.a : _RampRowIndex;
                    // Combine material terminator offset, RMO baked AO, ILM intrinsic AO, and vertex AO (B channel, 1.0 = neutral)
                    s.rampOffset = _RampOffset + (rmoAO - 1.0f) * 0.22f + (ilm.g - 0.5f) * 0.55f + (input.color.b - 1.0f) * 0.25f;
                    s.rampSoftness = _RampSoftness;
                    s.envShadowWeight = _EnvShadowWeight;
                    s.directSpecular = directSpec;
                    s.rimColor = _RimColor.rgb;
                    s.rimWidthPx = _RimWidthPx;
                    s.rimDepthThreshold = _RimDepthThreshold;
                    s.rimDistanceFalloff = _RimDistanceFalloff;
                    s.rimIntensity = _RimIntensity;
                    s.rimLightDirMask = _RimLightDirMask;
                    s.fresnelRimPower = _FresnelRimPower;
                    s.fresnelRimWeight = _FresnelRimWeight;
                    s.emission = emission;
                    s.minAmbientFloor = _MinAmbientFloor;
                    s.ambientWeight = _AmbientWeight;
                    s.fogWeight = _FogWeight;

                    float3 finalColor = VividToonEvaluateLighting(s, TEXTURE2D_ARGS(_RampAtlas, sampler_RampAtlas));
                    return float4(finalColor, 1.0f);
                }
            ENDHLSL
        }

        Pass
        {
            Name "VividToonOutline"
            Tags { "LightMode" = "VividToonOutline" }

            Blend One Zero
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
                #pragma multi_compile_fragment _ VIVID_TOON_OUTLINE_MOTION_VECTORS
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma vertex VertToonOutline
                #pragma fragment FragToonOutline

                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonOutlinePass.hlsl"
            ENDHLSL
        }
    }

    CustomEditor "VividRP.Editor.ToonShaderGUI"
    FallBack Off
}
