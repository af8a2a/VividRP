// VividRP Route A Stylized Character Shell-Based Fur Shader (Cat Tail / Fox Tail / Fluffy Ears / Plush Trim)
// Driven via VividFurShellRenderer (CommandBuffer.DrawMeshInstanced, outside-in h: 1 -> 0, zero GC):
//   - Pass 1 (VividPreDepth)    : Combed curved shell WPO + clumped fur strand AlphaClip (Early-Z gate)
//   - Pass 2 (ShadowCaster)     : Sparse core-shell CSM + VirtualShadowMap (VSM) shadow caster
//   - Pass 3 (VividGBuffer)     : Lightweight UNLIT SurfaceSummary stub (ZTest Equal + [earlydepthstencil], 0 UAV writes)
//   - Pass 4 (MotionVectors)    : Synchronized current/previous shell WPO motion vectors (ZTest Equal, ghost-free TAA)
//   - Pass 5 (VividToonForward) : ZTest Equal + [earlydepthstencil] stylized anime fur shading (Stencil Ref 128)
//                                 with hue-shifted volumetric root AO, combed velvet specular & backlit fuzz halo.
Shader "VividRP/Material/Toon/ToonFur"
{
    Properties
    {
        [Main(SurfaceOptions, _, on, off)] _SurfaceOptions("Surface Options", Float) = 1
        [SubEnum(SurfaceOptions, Back, 2, Front, 1, Off, 0)] _Cull("Cull Mode", Float) = 2
        [SubToggle(SurfaceOptions, _)] _ReceiveDecals("Receive Decals", Float) = 0

        [Main(FurGeometry, _, on, off)] _FurGeometry("Fur Shell Geometry & Flow", Float) = 1
        [Sub(FurGeometry)] _FurLength("Fur Length (m)", Range(0.0, 0.15)) = 0.036
        [SubToggle(FurGeometry, _)] _UseUv7SmoothNormal("Extrude Along UV7 Smooth Normal", Float) = 1
        [SubToggle(FurGeometry, _)] _UseUv2CombFlow("Use Mesh UV2 Comb Flow (Root->Tip)", Float) = 1
        [Sub(FurGeometry)] _CombDirWS("Fallback Comb Flow (WS)", Vector) = (0.0, -1.0, 0.0, 0.0)
        [Sub(FurGeometry)] _CombBendStrength("Comb Tip Sweep Strength", Range(0.0, 2.0)) = 0.72
        [Sub(FurGeometry)] _VertexLengthMaskWeight("Vertex Color.R Length Mask Weight", Range(0.0, 1.0)) = 1.0
        [Sub(FurGeometry)] _GravityWS("Gravity Vector (WS)", Vector) = (0.0, -1.0, 0.0, 0.0)
        [Sub(FurGeometry)] _GravityStrength("Gravity Droop Strength", Range(0.0, 1.5)) = 0.28
        [Sub(FurGeometry)] _WindDirWS("Wind Direction (WS)", Vector) = (1.0, 0.0, 0.35, 0.0)
        [Sub(FurGeometry)] _WindStrength("Wind Sway Strength", Range(0.0, 1.0)) = 0.0
        [Sub(FurGeometry)] _WindFrequency("Wind Frequency", Range(0.1, 10.0)) = 2.0

        [Main(FurStrands, _, on, off)] _FurStrands("Anime Fur Clumps & Strands", Float) = 1
        [SubEnum(FurStrands, Procedural Strands, 0, Heightfield Plush, 1)] _FurPatternMode("Fur Pattern Mode", Float) = 0
        [SubToggle(FurStrands, _)] _FurUseUV1("Sample Fur Lattice With Cylindrical UV1", Float) = 1
        [SubToggle(FurStrands, _)] _CylindricalWrapU("Seamless 360 Cylindrical U Wrap", Float) = 1
        [Tex(FurStrands)] _FurHeightMap("Plush Curl Height Map (Linear R)", 2D) = "white" {}
        [Sub(FurStrands)] _FurHeightTiling("Plush Height Tiling & Offset", Vector) = (6.0, 6.0, 0.0, 0.0)
        [Sub(FurStrands)] _PlushHeightPower("Plush Curl Dome Profile", Range(0.35, 2.5)) = 0.85
        [Sub(FurStrands)] _PlushSoftness("Plush Curl Edge Softness", Range(0.01, 0.35)) = 0.08
        [Sub(FurStrands)] _PlushFuzzDetail("Downy Micro-Fuzz Wisp Blend", Range(0.0, 0.85)) = 0.28
        [Sub(FurStrands)] _PlushFuzzFreq("Downy Micro-Fuzz Frequency", Range(12.0, 140.0)) = 52.0
        [Sub(FurStrands)] _PlushSlopeNormal("Plush Heightfield Slope Normal", Range(0.0, 1.5)) = 0.55
        [Tex(FurStrands)] _FurMaskMap("Fur Density Mask (R: Length/Density, G: AO)", 2D) = "white" {}
        [Sub(FurStrands)] _StrandTiling("Strand UV Tiling (X:Around, Y:Along)", Vector) = (2.0, 7.5, 0.0, 0.0)
        [Sub(FurStrands)] _FurDensity("Fine Strand Density", Range(8.0, 180.0)) = 44.0
        [Sub(FurStrands)] _ClumpScale("Strands Per Macro Tuft", Range(2.0, 10.0)) = 4.0
        [Sub(FurStrands)] _ClumpStrength("Anime Tuft Clumping", Range(0.0, 1.0)) = 0.72
        [Sub(FurStrands)] _StrandThickness("Strand Thickness", Range(0.12, 0.68)) = 0.48
        [Sub(FurStrands)] _StrandTaper("Strand Tip Taper", Range(0.30, 2.5)) = 0.78
        [Sub(FurStrands)] _LengthVariance("Strand Length Variance", Range(0.0, 0.85)) = 0.42
        [Sub(FurStrands)] _SilhouetteBoost("Grazing Silhouette Fullness", Range(0.0, 1.0)) = 0.55
        [Sub(FurStrands)] _AlphaCutoff("Base Alpha Cutoff", Range(0.02, 0.90)) = 0.28
        [Sub(FurStrands)] _DitherStrength("Tip Dither Blend (TAA)", Range(0.0, 1.0)) = 0.55
        [SubToggle(FurStrands, _)] _TemporalDither("Temporal IGN Jitter (TAA)", Float) = 1
        [SubToggle(FurStrands, _)] _HybridRaymarch("Hybrid Slab Raymarch (Zero Stepping)", Float) = 1
        [Sub(FurStrands)] _HybridSteps("Hybrid Raymarch Steps", Range(1.0, 6.0)) = 4.0
        [Sub(FurStrands)] _HybridMaxParallax("Hybrid Max Grazing Parallax", Range(1.0, 4.5)) = 2.8

        [Main(BaseColors, _, on, off)] _BaseColors("Root-to-Tip Color & Volumetric AO", Float) = 1
        [MainTexture] [Tex(BaseColors, _BaseColor)] _BaseMap("Base Albedo Map (sRGB UV0)", 2D) = "white" {}
        [HideInInspector] [MainColor] _BaseColor("Base Color", Color) = (1, 1, 1, 1)
        [TilingOffset(BaseColors)] _BaseMap_ST("Base UV Tiling & Offset", Vector) = (1, 1, 0, 0)
        [Tex(BaseColors)] _BumpMap("Plush Micro Normal Map (Tangent)", 2D) = "bump" {}
        [Sub(BaseColors)] _BumpScale("Plush Micro Normal Scale", Range(0.0, 2.0)) = 0.0
        [Sub(BaseColors)] _RootTint("Fur Root Tint (Inner Shell)", Color) = (0.58, 0.44, 0.74, 1.0)
        [Sub(BaseColors)] _TipTint("Fur Tip Tint (Outer Shell)", Color) = (1.12, 1.06, 1.18, 1.0)
        [Sub(BaseColors)] _ColorGradientPower("Root-to-Tip Gradient Power", Range(0.25, 3.0)) = 1.05
        [Sub(BaseColors)] _TailTipColor("Tail Plume Tip Tint (Color.G)", Color) = (0.86, 0.74, 1.0, 1.0)
        [Sub(BaseColors)] _TailTipStrength("Tail Plume Tip Blend", Range(0.0, 1.0)) = 0.24
        [Sub(BaseColors)] _TailTipStart("Tail Plume Gradient Start", Range(0.0, 0.95)) = 0.48
        [Sub(BaseColors)] _StrandColorVariance("Per-Tuft Color Variation", Range(0.0, 0.35)) = 0.10
        [Sub(BaseColors)] _RootAO("Volumetric Root AO (Inner)", Range(0.10, 1.0)) = 0.36
        [Sub(BaseColors)] _AOPower("Volumetric AO Power", Range(0.25, 3.0)) = 1.15
        [Sub(BaseColors)] _RootShadowTint("Root Crevice Chroma Tint", Color) = (0.34, 0.20, 0.52, 1.0)
        [Sub(BaseColors)] _StrandNormalStrength("Tuft & Strand Normal Relief", Range(0.0, 0.85)) = 0.32

        [Main(ToonShading, _, on, off)] _ToonShading("Cel Ramp, PBR Wrap & GI", Float) = 1
        [VividToonRamp(ToonShading, _RampRowIndex)] _RampAtlas("Ramp Atlas (sRGB 256xN)", 2D) = "white" {}
        [SubToggle(ToonShading, _)] _UseRampAtlas("Use Ramp Atlas", Float) = 0
        [Sub(ToonShading)] _RampRowIndex("Ramp Row (0..1)", Range(0.0, 1.0)) = 0.375
        [Sub(ToonShading)] _ShadowTint("Shadow Tint", Color) = (0.56, 0.46, 0.70, 1.0)
        [Sub(ToonShading)] _RampOffset("Terminator Offset", Range(-0.5, 0.5)) = 0.04
        [Sub(ToonShading)] _RampSoftness("Terminator Softness", Range(0.01, 0.5)) = 0.16
        [Sub(ToonShading)] _EnvShadowWeight("Scene Shadow Weight", Range(0.0, 1.0)) = 0.62
        [Sub(ToonShading)] _Roughness("Fur Roughness", Range(0.15, 0.98)) = 0.62
        [Sub(ToonShading)] _CelDiffuseBlend("Cel Ramp Blend (0:PBR 1:Cel)", Range(0.0, 1.0)) = 0.42
        [Sub(ToonShading)] _PbrDiffuseWrap("Soft Fur Diffuse Wrap", Range(0.0, 1.0)) = 0.58
        [Sub(ToonShading)] _EnvSpecIntensity("Sky / Probe IBL Specular", Range(0.0, 1.5)) = 0.28
        [Sub(ToonShading)] _GTAOWeight("GTAO Crevice Weight", Range(0.0, 1.0)) = 0.32
        [Sub(ToonShading)] _LumenGIWeight("Lumen Real-Time GI Weight", Range(0.0, 1.0)) = 0.88
        [Sub(ToonShading)] _IndirectChromaPreserve("GI Shadow Chroma Preserve", Range(0.0, 1.0)) = 0.75
        [Sub(ToonShading)] _AmbientShDcLock("SH-DC Ambient Luminance Lock", Range(0.0, 1.0)) = 0.0
        [Sub(ToonShading)] _AmbientWeight("Sky Ambient Weight", Range(0.0, 1.5)) = 0.90
        [Sub(ToonShading)] _MinAmbientFloor("Min Ambient Floor", Range(0.0, 0.5)) = 0.05
        [Sub(ToonShading)] _FogWeight("Environment Fog Weight", Range(0.0, 1.0)) = 1.0

        [Main(FurSpecAndFuzz, _, on, off)] _FurSpecAndFuzz("Velvet Aniso Specular & Backlit Fuzz", Float) = 1
        [Sub(FurSpecAndFuzz)] _FurSpecColor("Velvet Aniso Specular Color", Color) = (0.95, 0.84, 1.0, 1.0)
        [Sub(FurSpecAndFuzz)] _FurSpecIntensity("Velvet Aniso Intensity", Range(0.0, 2.5)) = 0.48
        [Sub(FurSpecAndFuzz)] _FurSpecPower("Velvet Aniso Sharpness", Range(4.0, 96.0)) = 16.0
        [Sub(FurSpecAndFuzz)] _FurSpecShift("Velvet Tangent Shift", Range(-0.8, 0.8)) = -0.12
        [Sub(FurSpecAndFuzz)] _FuzzRimColor("Backlit Fuzz Halo Color", Color) = (0.92, 0.76, 1.0, 1.0)
        [Sub(FurSpecAndFuzz)] _FuzzRimIntensity("Backlit Fuzz Halo Intensity", Range(0.0, 3.0)) = 0.95
        [Sub(FurSpecAndFuzz)] _FuzzRimPower("Backlit Fuzz Rim Power", Range(1.0, 8.0)) = 2.6
        [Sub(FurSpecAndFuzz)] _FuzzBacklitBoost("Backlit Transmission Boost", Range(0.0, 2.0)) = 0.85
        [Sub(FurSpecAndFuzz)] _LitGrazingIbl("Lit-Side Grazing IBL Rim", Range(0.0, 2.5)) = 0.0

        [Main(RimLight, _, on, off)] _RimGroup("Depth Rim Light", Float) = 1
        [Sub(RimLight)] _RimColor("Depth Rim Color", Color) = (0.96, 0.88, 1.0, 1.0)
        [Sub(RimLight)] _RimIntensity("Depth Rim Intensity", Range(0.0, 2.5)) = 0.35
        [Sub(RimLight)] _RimWidthPx("Depth Rim Width (px)", Range(0.0, 8.0)) = 1.8
        [Sub(RimLight)] _RimDepthThreshold("Depth Rim Threshold (m)", Range(0.01, 0.5)) = 0.08
        [Sub(RimLight)] _RimDistanceFalloff("Rim Distance Falloff", Range(0.0, 1.0)) = 0.65
        [Sub(RimLight)] _RimLightDirMask("Light Dir Mask (-1:Back 0:All 1:Lit)", Range(-1.0, 1.0)) = 0.25
        [Sub(RimLight)] _FresnelRimPower("Fresnel Rim Power", Range(1.0, 10.0)) = 3.5
        [Sub(RimLight)] _FresnelRimWeight("Fresnel Rim Blend", Range(0.0, 1.0)) = 0.20

        // Per-instance shell height driven by VividFurShellRenderer (defaults to 0 = solid base skin)
        [HideInInspector] _ShellHeight("Shell Height", Range(0.0, 1.0)) = 0.0
        [HideInInspector] _ShellStep("Shell Height Step", Range(0.001, 1.0)) = 0.05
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

        // Unified SRP-Batcher CBUFFER shared identically by all 5 passes.
        // Core.hlsl and VividToonFurCore.hlsl are included per pass so ShadowCaster can define
        // VIVIDRP_SHADERPASS_SHADOW_CASTER before Core.hlsl selects unity_MatrixVP.
        HLSLINCLUDE
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float _ReceiveDecals;
                float _FurLength;
                float _UseUv7SmoothNormal;
                float _UseUv2CombFlow;
                float4 _CombDirWS;
                float _CombBendStrength;
                float _VertexLengthMaskWeight;
                float4 _GravityWS;
                float _GravityStrength;
                float4 _WindDirWS;
                float _WindStrength;
                float _WindFrequency;
                float _FurPatternMode;
                float _FurUseUV1;
                float _CylindricalWrapU;
                float4 _FurHeightTiling;
                float _PlushHeightPower;
                float _PlushSoftness;
                float _PlushFuzzDetail;
                float _PlushFuzzFreq;
                float _PlushSlopeNormal;
                float4 _StrandTiling;
                float _FurDensity;
                float _ClumpScale;
                float _ClumpStrength;
                float _StrandThickness;
                float _StrandTaper;
                float _LengthVariance;
                float _SilhouetteBoost;
                float _AlphaCutoff;
                float _DitherStrength;
                float _TemporalDither;
                float _HybridRaymarch;
                float _HybridSteps;
                float _HybridMaxParallax;
                float4 _BaseColor;
                float4 _BaseMap_ST;
                float _BumpScale;
                float4 _RootTint;
                float4 _TipTint;
                float _ColorGradientPower;
                float4 _TailTipColor;
                float _TailTipStrength;
                float _TailTipStart;
                float _StrandColorVariance;
                float _RootAO;
                float _AOPower;
                float4 _RootShadowTint;
                float _StrandNormalStrength;
                float _UseRampAtlas;
                float _RampRowIndex;
                float4 _ShadowTint;
                float _RampOffset;
                float _RampSoftness;
                float _EnvShadowWeight;
                float _Roughness;
                float _CelDiffuseBlend;
                float _PbrDiffuseWrap;
                float _EnvSpecIntensity;
                float _GTAOWeight;
                float _LumenGIWeight;
                float _IndirectChromaPreserve;
                float _AmbientShDcLock;
                float _AmbientWeight;
                float _MinAmbientFloor;
                float _FogWeight;
                float4 _FurSpecColor;
                float _FurSpecIntensity;
                float _FurSpecPower;
                float _FurSpecShift;
                float4 _FuzzRimColor;
                float _FuzzRimIntensity;
                float _FuzzRimPower;
                float _FuzzBacklitBoost;
                float _LitGrazingIbl;
                float4 _RimColor;
                float _RimIntensity;
                float _RimWidthPx;
                float _RimDepthThreshold;
                float _RimDistanceFalloff;
                float _RimLightDirMask;
                float _FresnelRimPower;
                float _FresnelRimWeight;
            CBUFFER_END

            TEXTURE2D(_BaseMap);      SAMPLER(sampler_BaseMap);
            TEXTURE2D(_BumpMap);      SAMPLER(sampler_BumpMap);
            TEXTURE2D(_FurHeightMap); SAMPLER(sampler_FurHeightMap);
            TEXTURE2D(_FurMaskMap);   SAMPLER(sampler_FurMaskMap);
            TEXTURE2D(_RampAtlas);    SAMPLER(sampler_RampAtlas);
        ENDHLSL

        // =====================================================================
        // Pass 1: VividPreDepth (Early-Z shell depth gate with fur AlphaClip)
        // =====================================================================
        Pass
        {
            Name "VividPreDepth"
            Tags { "LightMode" = "VividPreDepth" }

            Blend One Zero
            ZWrite On
            ZTest LEqual
            Cull [_Cull]
            ColorMask 0

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma vertex VertToonFurDepth
                #pragma fragment FragToonFurDepth

                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonFurCore.hlsl"

                struct ToonFurDepthAttributes
                {
                    float3 positionOS : POSITION;
                    float3 normalOS   : NORMAL;
                    float4 tangentOS  : TANGENT;
                    float2 uv0        : TEXCOORD0;
                    float2 uv1        : TEXCOORD1;
                    float3 uv2CombOS  : TEXCOORD2;
                    float4 uv7Smooth  : TEXCOORD7;
                    float4 color      : COLOR;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };

                struct ToonFurDepthVaryings
                {
                    float4 positionCS  : SV_POSITION;
                    float3 positionWS  : TEXCOORD0;
                    float3 normalWS    : TEXCOORD1;
                    float4 combAndMask : TEXCOORD2;
                    float2 uv0         : TEXCOORD3;
                    float2 uv1         : TEXCOORD4;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                    UNITY_VERTEX_OUTPUT_STEREO
                };

                ToonFurDepthVaryings VertToonFurDepth(ToonFurDepthAttributes input)
                {
                    ToonFurDepthVaryings o = (ToonFurDepthVaryings)0;
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_TRANSFER_INSTANCE_ID(input, o);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                    float h = saturate(UNITY_ACCESS_INSTANCED_PROP(VividFurInstancedProps, _ShellHeight));
                    float3 smoothNOS = VividToonFurResolveSmoothNormalOS(input.normalOS, input.tangentOS, input.uv7Smooth.xyz);
                    float3 normalWS = TransformObjectToWorldNormal(smoothNOS);
                    float3 combWS = VividToonFurResolveCombDirWS(input.uv2CombOS, normalWS);

                    float3 basePosWS = TransformObjectToWorld(input.positionOS);
                    float3 posWS = basePosWS + VividToonFurEvaluateVertexOffset(
                        basePosWS, normalWS, combWS, input.color.r, h, _TimeParameters.x);

                    o.positionWS = posWS;
                    o.positionCS = TransformWorldToHClip(posWS);
                    o.normalWS = normalWS;
                    o.combAndMask = float4(combWS, input.color.r);
                    o.uv0 = input.uv0;
                    o.uv1 = input.uv1;
                    return o;
                }

                float4 FragToonFurDepth(ToonFurDepthVaryings input) : SV_Target
                {
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                    float h = saturate(UNITY_ACCESS_INSTANCED_PROP(VividFurInstancedProps, _ShellHeight));
                    float alpha, cutoff, effH;
                    VividToonFurStrandSample strand;
                    VividToonFurEvaluateCoverage(
                        input.uv0, input.uv1, input.positionWS, input.normalWS,
                        input.combAndMask.xyz, input.combAndMask.w, input.positionCS,
                        h, _TemporalDither > 0.5f, true, alpha, cutoff, effH, strand);
                    clip(alpha - cutoff);
                    return 0.0f;
                }
            ENDHLSL
        }

        // =====================================================================
        // Pass 2: ShadowCaster (Sparse core-shell CSM + VSM shadow caster)
        // =====================================================================
        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" "VividVSMCaster" = "2" "VividVSMConservativeBounds" = "1" }

            ZWrite On
            ZTest LEqual
            Cull [_Cull]
            ColorMask 0

            HLSLPROGRAM
                #pragma target 5.0
                #pragma use_dxc
                #pragma multi_compile_instancing
                #pragma multi_compile_fragment _ VIVID_VSM_CASTER
                #pragma require randomwrite : VIVID_VSM_CASTER
                #pragma vertex VertToonFurShadow
                #pragma fragment FragToonFurShadow

                #define VIVIDRP_SHADERPASS_SHADOW_CASTER 1
                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonFurCore.hlsl"
                #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapCaster.hlsl"
                float4 _ShadowBias;

                struct ToonFurShadowAttributes
                {
                    float3 positionOS : POSITION;
                    float3 normalOS   : NORMAL;
                    float4 tangentOS  : TANGENT;
                    float2 uv0        : TEXCOORD0;
                    float2 uv1        : TEXCOORD1;
                    float3 uv2CombOS  : TEXCOORD2;
                    float4 uv7Smooth  : TEXCOORD7;
                    float4 color      : COLOR;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };

                struct ToonFurShadowVaryings
                {
                    float4 positionCS : SV_POSITION;
                    float3 positionWS : TEXCOORD0;
                    float3 normalWS   : TEXCOORD1;
                    float2 uv0        : TEXCOORD2;
                    float2 uv1        : TEXCOORD3;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                    UNITY_VERTEX_OUTPUT_STEREO
                };

                ToonFurShadowVaryings VertToonFurShadow(ToonFurShadowAttributes input)
                {
                    ToonFurShadowVaryings o = (ToonFurShadowVaryings)0;
                    if (VividVSMShouldCullUnityTile())
                    {
                        o.positionCS = float4(2.0f, 2.0f, 2.0f, 1.0f);
                        return o;
                    }
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_TRANSFER_INSTANCE_ID(input, o);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                    float h = saturate(UNITY_ACCESS_INSTANCED_PROP(VividFurInstancedProps, _ShellHeight));
                    float3 smoothNOS = VividToonFurResolveSmoothNormalOS(input.normalOS, input.tangentOS, input.uv7Smooth.xyz);
                    float3 normalWS = TransformObjectToWorldNormal(smoothNOS);
                    float3 combWS = VividToonFurResolveCombDirWS(input.uv2CombOS, normalWS);

                    float3 basePosWS = TransformObjectToWorld(input.positionOS);
                    float3 posWS = basePosWS + VividToonFurEvaluateVertexOffset(
                        basePosWS, normalWS, combWS, input.color.r, h, _TimeParameters.x);

                    float4 posCS = TransformWorldToHClip(posWS);
                #if UNITY_REVERSED_Z
                    float clampedZ = min(posCS.z, posCS.w * UNITY_NEAR_CLIP_VALUE);
                #else
                    float clampedZ = max(posCS.z, posCS.w * UNITY_NEAR_CLIP_VALUE);
                #endif
                    posCS.z = lerp(posCS.z, clampedZ, round(_ShadowBias.z) == 1.0f ? 1.0f : 0.0f);

                    o.positionWS = posWS;
                    o.positionCS = posCS;
                    o.normalWS = normalWS;
                    o.uv0 = input.uv0;
                    o.uv1 = input.uv1;
                    return o;
                }

            #if defined(VIVID_VSM_CASTER)
                void FragToonFurShadow(ToonFurShadowVaryings input)
            #else
                float4 FragToonFurShadow(ToonFurShadowVaryings input) : SV_Target
            #endif
                {
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                    float h = saturate(UNITY_ACCESS_INSTANCED_PROP(VividFurInstancedProps, _ShellHeight));
                    float alpha, cutoff, effH;
                    VividToonFurStrandSample strand;
                    // Camera-independent non-temporal dither keeps VSM pages rock-solid
                    VividToonFurEvaluateCoverage(
                        input.uv0, input.uv1, input.positionWS, input.normalWS,
                        0.0f.xxx, 1.0f, input.positionCS,
                        h, false, false, alpha, cutoff, effH, strand);
                    clip(alpha - cutoff);

                    VividWriteVSMDepth(input.positionCS);
                #if !defined(VIVID_VSM_CASTER)
                    return 0.0f;
                #endif
                }
            ENDHLSL
        }

        // =====================================================================
        // Pass 3: VividGBuffer (UNLIT SurfaceSummary stub, Early-Z, 0 UAV writes)
        // =====================================================================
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
                #pragma vertex VertToonFurGBuffer
                #pragma fragment FragToonFurGBuffer

                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonFurCore.hlsl"
                #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/SurfaceSummaryGBuffer.hlsl"

                struct ToonFurGBufferAttributes
                {
                    float3 positionOS : POSITION;
                    float3 normalOS   : NORMAL;
                    float4 tangentOS  : TANGENT;
                    float2 uv0        : TEXCOORD0;
                    float3 uv2CombOS  : TEXCOORD2;
                    float4 uv7Smooth  : TEXCOORD7;
                    float4 color      : COLOR;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };

                struct ToonFurGBufferVaryings
                {
                    float4 positionCS : SV_POSITION;
                    float3 normalWS   : TEXCOORD0;
                    float2 uv0        : TEXCOORD1;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                    UNITY_VERTEX_OUTPUT_STEREO
                };

                ToonFurGBufferVaryings VertToonFurGBuffer(ToonFurGBufferAttributes input)
                {
                    ToonFurGBufferVaryings o = (ToonFurGBufferVaryings)0;
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_TRANSFER_INSTANCE_ID(input, o);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                    float h = saturate(UNITY_ACCESS_INSTANCED_PROP(VividFurInstancedProps, _ShellHeight));
                    float3 smoothNOS = VividToonFurResolveSmoothNormalOS(input.normalOS, input.tangentOS, input.uv7Smooth.xyz);
                    float3 normalWS = TransformObjectToWorldNormal(smoothNOS);
                    float3 combWS = VividToonFurResolveCombDirWS(input.uv2CombOS, normalWS);

                    float3 basePosWS = TransformObjectToWorld(input.positionOS);
                    float3 posWS = basePosWS + VividToonFurEvaluateVertexOffset(
                        basePosWS, normalWS, combWS, input.color.r, h, _TimeParameters.x);

                    o.positionCS = TransformWorldToHClip(posWS);
                    o.normalWS = normalWS;
                    o.uv0 = input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
                    return o;
                }

                [earlydepthstencil]
                VividSurfaceSummaryGBufferOutput FragToonFurGBuffer(
                    ToonFurGBufferVaryings input,
                    FRONT_FACE_TYPE frontFace : FRONT_FACE_SEMANTIC)
                {
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                    float3 baseRgb = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv0).rgb * _BaseColor.rgb;
                    float faceSign = IS_FRONT_VFACE(frontFace, 1.0f, -1.0f);

                    VividSurfaceSummaryData summary;
                    summary.diffuseAlbedo = saturate(baseRgb);
                    summary.normalWS = SafeNormalize(input.normalWS) * faceSign;
                    summary.perceptualRoughness = clamp(_Roughness, 0.15f, 0.98f);
                    summary.specularF0 = 0.04f.xxx;
                    summary.ambientOcclusion = 1.0f;
                    summary.deferredExportHeader = VividBuildDeferredExportHeader(
                        VIVID_DEFERRED_EXPORT_CLASS_UNLIT,
                        false,
                        false,
                        true,  // Enables Lumen Screen-Probe Diffuse GI receiver sampling
                        _ReceiveDecals > 0.5f);
                    summary.emissive = 0.0f.xxx;
                    summary.diffuseIrradiance = 0.0f.xxx;
                    return VividPackSurfaceSummaryGBuffer(summary);
                }
            ENDHLSL
        }

        // =====================================================================
        // Pass 4: MotionVectors (Exact current/previous shell WPO, Early-Z)
        // =====================================================================
        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }

            ColorMask RGBA
            ZWrite Off
            ZTest Equal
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
                #pragma vertex VertToonFurMotion
                #pragma fragment FragToonFurMotion

                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonFurCore.hlsl"
                #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/MotionVectorsCommon.hlsl"

                struct ToonFurMotionAttributes
                {
                    float4 positionOS  : POSITION;
                    float3 normalOS    : NORMAL;
                    float4 tangentOS   : TANGENT;
                    float3 uv2CombOS   : TEXCOORD2;
                    float3 positionOld : TEXCOORD4;
                    float4 uv7Smooth   : TEXCOORD7;
                    float4 color       : COLOR;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };

                struct ToonFurMotionVaryings
                {
                    float4 positionCS                 : SV_POSITION;
                    float4 positionCSNoJitter         : TEXCOORD0;
                    float4 previousPositionCSNoJitter : TEXCOORD1;
                    float  moved                      : TEXCOORD2;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                    UNITY_VERTEX_OUTPUT_STEREO
                };

                ToonFurMotionVaryings VertToonFurMotion(ToonFurMotionAttributes input)
                {
                    ToonFurMotionVaryings o = (ToonFurMotionVaryings)0;
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_TRANSFER_INSTANCE_ID(input, o);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                    float h = saturate(UNITY_ACCESS_INSTANCED_PROP(VividFurInstancedProps, _ShellHeight));
                    float3 smoothNOS = VividToonFurResolveSmoothNormalOS(input.normalOS, input.tangentOS, input.uv7Smooth.xyz);
                    float3 normalWS = TransformObjectToWorldNormal(smoothNOS);
                    float3 combWS = VividToonFurResolveCombDirWS(input.uv2CombOS, normalWS);

                    float3 basePosWS = TransformObjectToWorld(input.positionOS.xyz);
                    float3 curPosWS = basePosWS + VividToonFurEvaluateVertexOffset(
                        basePosWS, normalWS, combWS, input.color.r, h, _TimeParameters.x);

                    bool useCustomPrevMatrix = _VividFurUsePrevObjectToWorld > 0.5f;
                    float3 prevBasePosWS;
                    float3 prevNormalWS;
                    float3 prevCombWS;
                    if (useCustomPrevMatrix && _VividFurObjectMoved < 0.5f)
                    {
                        prevBasePosWS = basePosWS;
                        prevNormalWS = normalWS;
                        prevCombWS = combWS;
                    }
                    else
                    {
                        // CommandBuffer.DrawMeshInstanced does not populate UnityPerDraw.unity_MotionVectorsParams,
                        // so never read unity_MotionVectorsParams.x / input.positionOld on the custom-matrix rigid path
                        // (stale 1.0 from a preceding SkinnedMeshRenderer would read zeroed UV4 as prevPosOS).
                        float4 prevPosOS = (!useCustomPrevMatrix && unity_MotionVectorsParams.x == 1.0f)
                            ? float4(input.positionOld, 1.0f)
                            : input.positionOS;
                        float4x4 prevMatrixM = useCustomPrevMatrix
                            ? _VividFurPrevObjectToWorld
                            : UNITY_PREV_MATRIX_M;
                        prevBasePosWS = mul(prevMatrixM, prevPosOS).xyz;
                        prevNormalWS = SafeNormalize(mul((float3x3)prevMatrixM, smoothNOS));
                        prevCombWS = (_UseUv2CombFlow > 0.5f && dot(input.uv2CombOS, input.uv2CombOS) > 0.01f)
                            ? SafeNormalize(mul((float3x3)prevMatrixM, input.uv2CombOS))
                            : combWS;
                        prevCombWS = SafeNormalize(prevCombWS - prevNormalWS * dot(prevCombWS, prevNormalWS));
                    }
                    float3 prevPosWS = prevBasePosWS + VividToonFurEvaluateVertexOffset(
                        prevBasePosWS, prevNormalWS, prevCombWS, input.color.r, h, _LastTimeParameters.x);

                    o.positionCS = TransformWorldToHClip(curPosWS);
                    o.positionCSNoJitter = mul(_NonJitteredViewProjMatrix, float4(curPosWS, 1.0f));
                    o.previousPositionCSNoJitter = mul(_PrevViewProjMatrix, float4(prevPosWS, 1.0f));
                    o.moved = any(abs(curPosWS - prevPosWS) > 1e-5f) ? 1.0f : 0.0f;
                    return o;
                }

                [earlydepthstencil]
                VividMotionVectorOutput FragToonFurMotion(ToonFurMotionVaryings input)
                {
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

                    if (_VividFurUsePrevObjectToWorld > 0.5f)
                    {
                        if (input.moved > 0.0f)
                            return EncodeMotionVectorFromCsPositionsUnchecked(input.positionCSNoJitter, input.previousPositionCSNoJitter);
                        return EncodeCameraMotionVectorFromCsPositionsUnchecked(input.positionCSNoJitter, input.previousPositionCSNoJitter);
                    }

                    if (input.moved > 0.0f)
                        return EncodeMotionVectorFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter);
                    return EncodeCameraMotionVectorFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter);
                }
            ENDHLSL
        }

        // =====================================================================
        // Pass 5: VividToonForward (Zero-overdraw stylized anime fur shading)
        // =====================================================================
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
                #pragma vertex VertToonFurForward
                #pragma fragment FragToonFurForward

                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonFurCore.hlsl"
                #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonLighting.hlsl"

                struct ToonFurForwardAttributes
                {
                    float3 positionOS : POSITION;
                    float3 normalOS   : NORMAL;
                    float4 tangentOS  : TANGENT;
                    float2 uv0        : TEXCOORD0;
                    float2 uv1        : TEXCOORD1;
                    float3 uv2CombOS  : TEXCOORD2;
                    float4 uv7Smooth  : TEXCOORD7;
                    float4 color      : COLOR;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };

                struct ToonFurForwardVaryings
                {
                    float4 positionCS : SV_POSITION;
                    float3 positionWS : TEXCOORD0;
                    float3 normalWS   : TEXCOORD1;
                    float3 combDirWS  : TEXCOORD2;
                    float2 uv0        : TEXCOORD3;
                    float2 uv1        : TEXCOORD4;
                    float4 color      : TEXCOORD5;
                    float4 tangentWS  : TEXCOORD6;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                    UNITY_VERTEX_OUTPUT_STEREO
                };

                ToonFurForwardVaryings VertToonFurForward(ToonFurForwardAttributes input)
                {
                    ToonFurForwardVaryings o = (ToonFurForwardVaryings)0;
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_TRANSFER_INSTANCE_ID(input, o);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                    float h = saturate(UNITY_ACCESS_INSTANCED_PROP(VividFurInstancedProps, _ShellHeight));
                    float3 smoothNOS = VividToonFurResolveSmoothNormalOS(input.normalOS, input.tangentOS, input.uv7Smooth.xyz);
                    float3 normalWS = TransformObjectToWorldNormal(smoothNOS);
                    float3 combWS = VividToonFurResolveCombDirWS(input.uv2CombOS, normalWS);

                    float3 basePosWS = TransformObjectToWorld(input.positionOS);
                    float3 posWS = basePosWS + VividToonFurEvaluateVertexOffset(
                        basePosWS, normalWS, combWS, input.color.r, h, _TimeParameters.x);

                    o.positionWS = posWS;
                    o.positionCS = TransformWorldToHClip(posWS);
                    o.normalWS = normalWS;
                    o.combDirWS = combWS;
                    o.uv0 = input.uv0;
                    o.uv1 = input.uv1;
                    o.color = input.color;
                    o.tangentWS = float4(
                        TransformObjectToWorldDir(input.tangentOS.xyz),
                        input.tangentOS.w * GetOddNegativeScale());
                    return o;
                }

                [earlydepthstencil]
                float4 FragToonFurForward(
                    ToonFurForwardVaryings input,
                    FRONT_FACE_TYPE frontFace : FRONT_FACE_SEMANTIC) : SV_Target
                {
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                    if (_VividFurUsePrevObjectToWorld <= 0.5f)
                        VividToonSetupPerObject();

                    float h = saturate(UNITY_ACCESS_INSTANCED_PROP(VividFurInstancedProps, _ShellHeight));
                    float faceSign = IS_FRONT_VFACE(frontFace, 1.0f, -1.0f);
                    float3 geomN = SafeNormalize(input.normalWS) * faceSign;
                    float3 combT = SafeNormalize(input.combDirWS - geomN * dot(input.combDirWS, geomN));
                    float3 combB = SafeNormalize(cross(geomN, combT));
                    float3 V = SafeNormalize(GetWorldSpaceCameraViewDir(input.positionWS));

                    // Evaluate strand + macro clump metadata (matching Hybrid Slab Raymarch hit height when active)
                    float2 baseUv = input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;
                    float4 maskSample = SAMPLE_TEXTURE2D(_FurMaskMap, sampler_FurMaskMap, baseUv);
                    float NdotVGeom = saturate(dot(geomN, V));
                    float unusedAlpha, unusedCutoff, hEff;
                    VividToonFurStrandSample strand;
                    VividToonFurEvaluateCoverage(
                        input.uv0, input.uv1, input.positionWS, geomN,
                        combT, input.color.r, input.positionCS,
                        h, _TemporalDither > 0.5f, true,
                        unusedAlpha, unusedCutoff, hEff, strand);
                    h = hEff;

                    // Perturb shading normal softly around macro fur tufts + fine strands + optional plush micro-normal
                    float3 N = geomN;
                    float3 surfT, surfB;
                    VividToonFurBuildTangentFrame(geomN, input.tangentWS, surfT, surfB);
                    if (_BumpScale > 1e-4f)
                    {
                        float3 microTS = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, baseUv), _BumpScale);
                        N = SafeNormalize(surfT * microTS.x + surfB * microTS.y + geomN * microTS.z);
                    }
                    if (_StrandNormalStrength > 1e-4f)
                    {
                        float reliefWeight = (_FurPatternMode > 0.5f) ? lerp(0.55f, 1.0f, sqrt(h)) : sqrt(h);
                        if (_FurPatternMode > 0.5f)
                        {
                            float2 curlTilt = (strand.clumpOffsetTS * 0.78f + strand.strandOffsetTS * 0.22f)
                                * saturate(_StrandNormalStrength) * reliefWeight;
                            N = SafeNormalize(N + surfT * curlTilt.x + surfB * curlTilt.y);
                        }
                        else if (h > 1e-4f)
                        {
                            float2 combinedTilt = (strand.clumpOffsetTS * 0.65f + strand.strandOffsetTS * 0.35f)
                                * saturate(_StrandNormalStrength) * reliefWeight;
                            N = SafeNormalize(N + combB * combinedTilt.x + combT * combinedTilt.y);
                        }
                    }
                    float NdotV = saturate(dot(N, V));

                    // 1. Chroma-preserving Root-to-Tip + Along-Tail Plume Albedo
                    // Bare smooth regions (vertexLengthMask ~= 0, e.g., smooth pink inner cat ear) stay untouched skin!
                    float vLenMask = lerp(1.0f, saturate(input.color.r), saturate(_VertexLengthMaskWeight));
                    float furRegionWeight = smoothstep(0.01f, 0.12f, vLenMask);

                    float3 baseTex = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, baseUv).rgb * _BaseColor.rgb;
                    float gradT = pow(h, max(_ColorGradientPower, 0.15f));
                    float3 shellTint = lerp(1.0f.xxx, lerp(_RootTint.rgb, _TipTint.rgb, gradT), furRegionWeight);

                    // Subtle tail-shaft to fluffy-plume tip pastel lift driven by Color.g (spine progress s)
                    float plumeT = smoothstep(_TailTipStart, 1.0f, saturate(input.color.g)) * furRegionWeight;
                    float3 plumeBase = lerp(baseTex, baseTex * _TailTipColor.rgb * 1.22f, plumeT * saturate(_TailTipStrength));

                    // Subtle per-tuft brightness richness without noisy salt-and-pepper grain
                    float tuftVar = lerp(1.0f,
                        lerp(1.0f - _StrandColorVariance, 1.0f + _StrandColorVariance,
                            lerp(strand.clumpVariation, strand.strandVariation, 0.35f)),
                        furRegionWeight);
                    float3 furAlbedo = saturate(plumeBase * shellTint * tuftVar);

                    // 2. Hue-Shifted Volumetric Root Self-Occlusion (deep saturated purple crevices, never muddy gray!)
                    float rawShellAO = lerp(saturate(_RootAO), 1.0f, pow(h, max(_AOPower, 0.15f)));
                    float shellAO = lerp(1.0f, rawShellAO, furRegionWeight);
                    float combinedAO = saturate(shellAO * maskSample.g * lerp(0.75f, 1.0f, input.color.b));
                    float rootCreviceWeight = saturate(1.0f - shellAO);
                    furAlbedo = lerp(furAlbedo, furAlbedo * _RootShadowTint.rgb * 1.45f, rootCreviceWeight * 0.65f);

                    // 3. Stylized Combed Velvet Anisotropic Specular + Lush Backlit Fuzz Halo
                    float3 mainL, mainLCol;
                    float unusedShadowStr;
                    VividToonGetMainDirectionalLight(mainL, mainLCol, unusedShadowStr);
                    float3 clampedMainLCol = VividToonSoftClampRadiance(mainLCol, _ToonGlobalParams0.x);

                    float3 H = SafeNormalize(mainL + V);
                    float3 furTangent3D = SafeNormalize(combT + N * (_FurSpecShift + (strand.clumpVariation - 0.5f) * 0.22f + lerp(0.22f, 0.04f, h)));
                    float tDotH = dot(furTangent3D, H);
                    float sinTH = sqrt(max(1.0f - tDotH * tDotH, 0.0f));
                    float velvetSpec = pow(sinTH, max(_FurSpecPower, 4.0f));
                    float litWrap = saturate(dot(geomN, mainL) * 0.5f + 0.65f);
                    float tipSpecMask = lerp(0.22f, 1.0f, pow(h, 0.65f)) * furRegionWeight;
                    float3 directSpec = _FurSpecColor.rgb * lerp(1.0f.xxx, furAlbedo, 0.38f)
                        * (velvetSpec * _FurSpecIntensity * litWrap * tipSpecMask) * clampedMainLCol;

                    // Volumetric backlit fuzz / rim transmission glow along fluffy outer silhouette tips
                    float backlit = pow(saturate(dot(V, -mainL) * 0.5f + 0.5f), 1.6f);
                    float rimDirBoost = lerp(0.65f, 1.0f + _FuzzBacklitBoost, backlit);
                    float fuzzFresnel = pow(saturate(1.0f - NdotVGeom), max(_FuzzRimPower, 1.0f));
                    float fuzzShellWeight = lerp(0.14f, 1.0f, pow(h, 0.75f)) * furRegionWeight;
                    float3 fuzzHalo = _FuzzRimColor.rgb * lerp(1.0f.xxx, furAlbedo * 1.35f, 0.45f)
                        * (fuzzFresnel * fuzzShellWeight * _FuzzRimIntensity * rimDirBoost)
                        * (clampedMainLCol * 0.70f + 0.30f.xxx);

                    // 4. Route A Stylized Toon + PBR + GTAO + Lumen GI Evaluation
                    VividToonSurfaceData s = VividCreateDefaultToonSurfaceData();
                    s.baseColor = furAlbedo;
                    s.shadowTint = lerp(_RootShadowTint.rgb, _ShadowTint.rgb, pow(h, 0.65f));
                    s.normalWS = N;
                    s.viewDirWS = V;
                    s.positionWS = input.positionWS;
                    s.screenUV = VividToonComputeScreenUV(input.positionCS.xy);
                    s.pixelCoord = (uint2)clamp(input.positionCS.xy, 0.0f.xx, VividToonGetScreenDimensions() - 1.0f.xx);
                    s.linearEyeZ = max(-TransformWorldToView(input.positionWS).z, 1e-4f);
                    s.metallic = 0.0f;
                    s.perceptualRoughness = clamp(_Roughness, 0.15f, 0.98f);
                    s.occlusion = combinedAO;
                    s.celDiffuseBlend = _CelDiffuseBlend;
                    s.pbrDiffuseWrap = _PbrDiffuseWrap;
                    s.pbrSpecularIntensity = 0.0f; // Velvet Kajiya-Kay replaces plastic GGX lobe on fur
                    s.specularStylize = 0.25f;
                    s.sheenColor = _FuzzRimColor.rgb;
                    s.sheenWeight = 0.35f * fuzzShellWeight;
                    s.envSpecIntensity = _EnvSpecIntensity * tipSpecMask;
                    s.litGrazingIblIntensity = max(_LitGrazingIbl, 0.0f) * tipSpecMask;
                    // Dampen screen-space GTAO gently on outer wispy tips so tips stay airy and never turn grey
                    s.gtaoWeight = _GTAOWeight * lerp(1.0f, 0.35f, h);
                    s.lumenGiWeight = _LumenGIWeight;
                    s.indirectChromaPreserve = _IndirectChromaPreserve;
                    s.ambientShDcLock = saturate(_AmbientShDcLock);
                    s.useRampAtlas = _UseRampAtlas;
                    s.rampRowUV = _RampRowIndex;
                    s.rampOffset = _RampOffset + (shellAO - 1.0f) * 0.28f;
                    s.rampSoftness = _RampSoftness;
                    // Soften cast VSM shadows subtly on outermost tips to avoid dark layered self-shadow banding
                    s.envShadowWeight = _EnvShadowWeight * lerp(1.0f, 0.55f, h);
                    s.directSpecular = directSpec;
                    s.directSpecShadowWeight = 0.45f;
                    s.rimColor = _RimColor.rgb;
                    s.rimWidthPx = _RimWidthPx;
                    s.rimDepthThreshold = _RimDepthThreshold;
                    s.rimDistanceFalloff = _RimDistanceFalloff;
                    s.rimIntensity = _RimIntensity * lerp(0.35f, 1.0f, h);
                    s.rimLightDirMask = _RimLightDirMask;
                    s.fresnelRimPower = _FresnelRimPower;
                    s.fresnelRimWeight = _FresnelRimWeight;
                    s.emission = fuzzHalo * 0.35f; // Soft backlit rim transmission visible even in shadow side
                    s.minAmbientFloor = _MinAmbientFloor;
                    s.ambientWeight = _AmbientWeight;
                    s.fogWeight = _FogWeight;

                    float3 finalColor = VividToonEvaluateLighting(s, TEXTURE2D_ARGS(_RampAtlas, sampler_RampAtlas));
                    // Add directional backlit fuzz sheen cleanly on top without double-counting shadow darkness
                    finalColor += fuzzHalo * 0.65f * lerp(0.45f, 1.0f, litWrap);
                    return float4(finalColor, 1.0f);
                }
            ENDHLSL
        }

        // =====================================================================
        // Pass 6: ScenePickingPass (Editor SceneView clicking / marquee)
        // =====================================================================
        Pass
        {
            Name "ScenePickingPass"
            Tags { "LightMode" = "Picking" }

            ZWrite On
            ZTest LEqual
            Cull [_Cull]

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma editor_sync_compilation
                #pragma multi_compile_instancing
                #pragma vertex VertToonFurPicking
                #pragma fragment FragToonFurPicking

                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonFurCore.hlsl"

                float4 _SelectionID;

                struct ToonFurPickingAttributes
                {
                    float3 positionOS : POSITION;
                    float3 normalOS   : NORMAL;
                    float4 tangentOS  : TANGENT;
                    float3 uv2CombOS  : TEXCOORD2;
                    float4 uv7Smooth  : TEXCOORD7;
                    float4 color      : COLOR;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };

                struct ToonFurPickingVaryings
                {
                    float4 positionCS : SV_POSITION;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                    UNITY_VERTEX_OUTPUT_STEREO
                };

                ToonFurPickingVaryings VertToonFurPicking(ToonFurPickingAttributes input)
                {
                    ToonFurPickingVaryings o = (ToonFurPickingVaryings)0;
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_TRANSFER_INSTANCE_ID(input, o);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                    float h = saturate(UNITY_ACCESS_INSTANCED_PROP(VividFurInstancedProps, _ShellHeight));
                    float3 smoothNOS = VividToonFurResolveSmoothNormalOS(input.normalOS, input.tangentOS, input.uv7Smooth.xyz);
                    float3 normalWS = TransformObjectToWorldNormal(smoothNOS);
                    float3 combWS = VividToonFurResolveCombDirWS(input.uv2CombOS, normalWS);
                    float3 basePosWS = TransformObjectToWorld(input.positionOS);
                    float3 posWS = basePosWS + VividToonFurEvaluateVertexOffset(
                        basePosWS, normalWS, combWS, input.color.r, h, 0.0f);

                    o.positionCS = TransformWorldToHClip(posWS);
                    return o;
                }

                float4 FragToonFurPicking(ToonFurPickingVaryings input) : SV_Target
                {
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                    return _SelectionID;
                }
            ENDHLSL
        }

        // =====================================================================
        // Pass 7: SceneSelectionPass (Editor SceneView selection outline)
        // =====================================================================
        Pass
        {
            Name "SceneSelectionPass"
            Tags { "LightMode" = "SceneSelectionPass" }

            ZWrite On
            ZTest LEqual
            Cull [_Cull]

            HLSLPROGRAM
                #pragma target 4.5
                #pragma use_dxc
                #pragma editor_sync_compilation
                #pragma multi_compile_instancing
                #pragma vertex VertToonFurSelection
                #pragma fragment FragToonFurSelection

                #include "Packages/com.vivid.render-pipelines/Shaders/Material/Toon/Includes/VividToonFurCore.hlsl"

                int _ObjectId;
                int _PassValue;

                struct ToonFurSelectionAttributes
                {
                    float3 positionOS : POSITION;
                    float3 normalOS   : NORMAL;
                    float4 tangentOS  : TANGENT;
                    float3 uv2CombOS  : TEXCOORD2;
                    float4 uv7Smooth  : TEXCOORD7;
                    float4 color      : COLOR;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                };

                struct ToonFurSelectionVaryings
                {
                    float4 positionCS : SV_POSITION;
                    UNITY_VERTEX_INPUT_INSTANCE_ID
                    UNITY_VERTEX_OUTPUT_STEREO
                };

                ToonFurSelectionVaryings VertToonFurSelection(ToonFurSelectionAttributes input)
                {
                    ToonFurSelectionVaryings o = (ToonFurSelectionVaryings)0;
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_TRANSFER_INSTANCE_ID(input, o);
                    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);

                    float h = saturate(UNITY_ACCESS_INSTANCED_PROP(VividFurInstancedProps, _ShellHeight));
                    float3 smoothNOS = VividToonFurResolveSmoothNormalOS(input.normalOS, input.tangentOS, input.uv7Smooth.xyz);
                    float3 normalWS = TransformObjectToWorldNormal(smoothNOS);
                    float3 combWS = VividToonFurResolveCombDirWS(input.uv2CombOS, normalWS);
                    float3 basePosWS = TransformObjectToWorld(input.positionOS);
                    float3 posWS = basePosWS + VividToonFurEvaluateVertexOffset(
                        basePosWS, normalWS, combWS, input.color.r, h, 0.0f);

                    o.positionCS = TransformWorldToHClip(posWS);
                    return o;
                }

                float4 FragToonFurSelection(ToonFurSelectionVaryings input) : SV_Target
                {
                    UNITY_SETUP_INSTANCE_ID(input);
                    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                    return float4(_ObjectId, _PassValue, 1.0f, 1.0f);
                }
            ENDHLSL
        }
    }

    CustomEditor "VividRP.Editor.ToonShaderGUI"
    FallBack Off
}
