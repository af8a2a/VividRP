Shader "VividRP/Particles/TrailUnlit"
{
    Properties
    {
        [Main(SurfaceOptions, _, on, off)] _SurfaceOptions("Surface Options", Float) = 1
        [SubEnum(SurfaceOptions, Opaque, 0, Transparent, 1)] _SurfaceType("Surface Type", Float) = 1.0
        [SubEnum(SurfaceOptions, Alpha, 0, Premultiply, 1, Additive, 2, Multiply, 3)] _BlendMode("Blend Mode", Float) = 0.0
        [SubToggle(SurfaceOptions, _)] _AlphaCutoffEnable("Alpha Clipping", Float) = 0.0
        [Sub(SurfaceOptions)] _AlphaCutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
        [SubEnum(SurfaceOptions, Back, 2, Front, 1, Off, 0)] _CullMode("Cull", Float) = 0.0
        [SubToggle(SurfaceOptions, _)] _TransparentZWrite("Transparent ZWrite", Float) = 0.0
        [Sub(SurfaceOptions)] _QueueOffset("Queue Offset", Float) = 0.0
        [Sub(SurfaceOptions)] _ShadowOpacityScale("Shadow Opacity Scale", Range(0.0, 2.0)) = 1.0
        [SubToggle(SurfaceOptions, _)] _FogEnabled("Receive Fog", Float) = 1.0
        [SubToggle(SurfaceOptions, _)] _ApplyPreExposure("Apply Pre-Exposure", Float) = 1.0
        [HideInInspector] _TransparentSortPriority("Transparent Sort Priority", Float) = 0.0
        [HideInInspector] _DoubleSidedEnable("Double Sided Enable", Float) = 1.0

        [Main(SoftParticles, _, off, off)] _SoftParticlesGroup("Soft Particles", Float) = 0
        [SubToggle(SoftParticles, _)] _SoftParticlesEnabled("Enable Soft Particles", Float) = 0.0
        [Sub(SoftParticles)] _SoftParticlesNearFadeDistance("Near Fade Distance", Float) = 0.0
        [Sub(SoftParticles)] _SoftParticlesFarFadeDistance("Far Fade Distance", Float) = 1.0
        [Sub(SoftParticles)] _SoftParticlesContrast("Fade Contrast", Range(0.25, 4.0)) = 1.0

        [Main(SurfaceInputs, _, on, off)] _SurfaceInputs("Surface Inputs", Float) = 1
        [MainTexture] [Tex(SurfaceInputs, _UnlitColor)] _UnlitColorMap("Color Map", 2D) = "white" {}
        [HideInInspector] [MainColor] [HDR] _UnlitColor("Color (HDR)", Color) = (1, 1, 1, 1)
        [Sub(SurfaceInputs)] _MainUVScroll("Main UV Scroll (XY)", Vector) = (0, 0, 0, 0)
        [HideInInspector] _AlphaRemapMin("Alpha Remap Min", Float) = 0.0
        [HideInInspector] _AlphaRemapMax("Alpha Remap Max", Float) = 1.0

        [Main(DetailLayer, _, off, off)] _DetailGroup("Detail Color Map", Float) = 0
        [SubToggle(DetailLayer, _DETAIL_COLOR_MAP_ON)] _DetailEnabled("Enable Detail Map", Float) = 0.0
        [Tex(DetailLayer, _DetailColor)] _DetailColorMap("Detail Color Map", 2D) = "white" {}
        [HideInInspector] [HDR] _DetailColor("Detail Color (HDR)", Color) = (1, 1, 1, 1)
        [SubEnum(DetailLayer, Multiply, 0, Add, 1, Alpha Blend, 2, Screen, 3)] _DetailBlendMode("Blend Mode", Float) = 0.0
        [Sub(DetailLayer)] _DetailBlendWeight("Blend Weight", Range(0.0, 1.0)) = 1.0
        [SubEnum(DetailLayer, Keep Main, 0, Multiply, 1, Add, 2)] _DetailAlphaMode("Alpha Mode", Float) = 0.0
        [Sub(DetailLayer)] _DetailUVScroll("Detail UV Scroll (XY)", Vector) = (0, 0, 0, 0)

        [Main(NoiseDistortion, _, off, off)] _NoiseGroup("Noise Distortion", Float) = 0
        [SubToggle(NoiseDistortion, _NOISE_DISTORTION_ON)] _NoiseDistortionEnabled("Enable Noise Distortion", Float) = 0.0
        [Tex(NoiseDistortion, _NoiseColorTint)] _NoiseMap("Noise Map", 2D) = "gray" {}
        [HideInInspector] [HDR] _NoiseColorTint("Noise Color Tint (HDR)", Color) = (1, 1, 1, 1)
        [Sub(NoiseDistortion)] _NoiseUVDistortion("UV Distortion Strength", Range(0.0, 0.5)) = 0.08
        [Sub(NoiseDistortion)] _NoiseColorStrength("Color Perturbation Strength", Range(0.0, 2.0)) = 0.0
        [Sub(NoiseDistortion)] _NoiseUVScroll("Noise UV Scroll (XY)", Vector) = (0, 0.25, 0, 0)
        [SubToggle(NoiseDistortion, _)] _NoiseAffectDetail("Affect Detail Map", Float) = 1.0
        [SubToggle(NoiseDistortion, _)] _NoiseAffectDissolve("Affect Dissolve Map", Float) = 0.0

        [Main(Dissolve, _, off, off)] _DissolveGroup("Noise Dissolve", Float) = 0
        [SubToggle(Dissolve, _DISSOLVE_ON)] _DissolveEnabled("Enable Dissolve", Float) = 0.0
        [Tex(Dissolve, _DissolveEdgeColor)] _DissolveMap("Dissolve Noise Map", 2D) = "gray" {}
        [HideInInspector] [HDR] _DissolveEdgeColor("Edge Color (HDR)", Color) = (2, 0.8, 0.2, 1)
        [Sub(Dissolve)] _DissolveProgress("Dissolve Progress", Range(0.0, 1.0)) = 0.0
        [Sub(Dissolve)] _DissolveEdgeWidth("Edge Width", Range(0.0, 0.5)) = 0.08
        [Sub(Dissolve)] _DissolveSoftness("Edge Softness", Range(0.001, 0.5)) = 0.05
        [Sub(Dissolve)] _DissolveUVScroll("Dissolve UV Scroll (XY)", Vector) = (0, 0, 0, 0)
        [HideInInspector] _DissolveUseCustomData("Add CustomData1.x", Float) = 0.0

        [Main(Emission, _, off, off)] _EmissionGroup("Emission", Float) = 0
        [Sub(Emission)] [HDR] _EmissionColor("Emission Color", Color) = (0, 0, 0, 0)
        [Sub(Emission)] _EmissionMap("Emission Map", 2D) = "white" {}

        [HideInInspector] _SrcBlend("__src", Float) = 5.0
        [HideInInspector] _DstBlend("__dst", Float) = 10.0
        [HideInInspector] _AlphaSrcBlend("__alphaSrc", Float) = 1.0
        [HideInInspector] _AlphaDstBlend("__alphaDst", Float) = 10.0
        [HideInInspector] _ZWrite("__zw", Float) = 0.0

        [HideInInspector] _MainTex("Color Map", 2D) = "white" {}
        [HideInInspector] _Color("Color", Color) = (1, 1, 1, 1)
        [HideInInspector] _Cutoff("Alpha Cutoff", Range(0.0, 1.0)) = 0.5
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Transparent"
            "Queue" = "Transparent"
            "RenderPipeline" = "VividRenderPipeline"
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" "VividVSMCaster" = "2" "VividVSMConservativeBounds" = "1" }

            ZWrite On
            ZTest LEqual
            Cull [_CullMode]
            ColorMask 0

            HLSLPROGRAM
                #define VIVIDRP_SHADERPASS_SHADOW_CASTER 1
                #pragma target 5.0
                #pragma use_dxc
                #pragma multi_compile_fragment _ VIVID_VSM_CASTER
                #pragma require randomwrite : VIVID_VSM_CASTER
                #pragma shader_feature_local _SURFACE_TYPE_TRANSPARENT
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local_fragment _DETAIL_COLOR_MAP_ON
                #pragma shader_feature_local_fragment _NOISE_DISTORTION_ON
                #pragma shader_feature_local_fragment _DISSOLVE_ON
                #pragma vertex VertTrail
                #pragma fragment FragTrailShadow

                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleUnlitVfx.hlsl"

                struct TrailAttributes
                {
                    float3 positionWS : POSITION;
                    float3 normalWS : NORMAL;
                    float4 color : COLOR;
                    float2 uv : TEXCOORD0;
                };

                struct TrailVaryings
                {
                    float4 positionCS : SV_POSITION;
                    float2 uv : TEXCOORD0;
                    float4 color : TEXCOORD1;
                };

                TrailVaryings VertTrail(TrailAttributes input)
                {
                    TrailVaryings output = (TrailVaryings)0;
                    output.positionCS = VividApplyParticleShadowClamping(TransformWorldToHClip(input.positionWS));
                    output.uv = input.uv;
                    output.color = input.color;
                    return output;
                }

                #if defined(VIVID_VSM_CASTER)
                void FragTrailShadow(TrailVaryings input)
                #else
                float4 FragTrailShadow(TrailVaryings input) : SV_Target
                #endif
                {
                    VividParticleUnlitVfxResult vfx = VividEvaluateParticleUnlitVfx(input.uv, input.color, 0.0);
                    VividApplyParticleShadowAlpha(vfx.alpha, input.positionCS.xy, _SurfaceType, _AlphaCutoff, _ShadowOpacityScale);
                #if defined(VIVID_VSM_CASTER)
                    VividWriteVSMDepth(input.positionCS);
                #else
                    return 0.0;
                #endif
                }
            ENDHLSL
        }

        Pass
        {
            Name "VividForward"
            Tags { "LightMode" = "VividForward" }

            Blend [_SrcBlend] [_DstBlend], [_AlphaSrcBlend] [_AlphaDstBlend]
            ZWrite [_ZWrite]
            ZTest LEqual
            Cull [_CullMode]

            HLSLPROGRAM
                #pragma target 4.5
                #pragma shader_feature_local _SURFACE_TYPE_TRANSPARENT
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local_fragment _DETAIL_COLOR_MAP_ON
                #pragma shader_feature_local_fragment _NOISE_DISTORTION_ON
                #pragma shader_feature_local_fragment _DISSOLVE_ON
                #pragma vertex VertTrail
                #pragma fragment FragTrail

                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleUnlitVfx.hlsl"

                struct TrailAttributes
                {
                    float3 positionWS : POSITION;
                    float3 normalWS : NORMAL;
                    float4 color : COLOR;
                    float2 uv : TEXCOORD0;
                };

                struct TrailVaryings
                {
                    float4 positionCS : SV_POSITION;
                    float2 uv : TEXCOORD0;
                    float4 color : TEXCOORD1;
                    float3 positionWS : TEXCOORD2;
                };

                TrailVaryings VertTrail(TrailAttributes input)
                {
                    TrailVaryings output = (TrailVaryings)0;
                    output.positionCS = TransformWorldToHClip(input.positionWS);
                    output.uv = input.uv;
                    output.color = input.color;
                    output.positionWS = input.positionWS;
                    return output;
                }

                float4 FragTrail(TrailVaryings input) : SV_Target
                {
                    VividParticleUnlitVfxResult vfx = VividEvaluateParticleUnlitVfx(input.uv, input.color, 0.0);
                #if defined(_ALPHATEST_ON)
                    clip(vfx.alpha - _AlphaCutoff);
                #endif

                    float softFade = VividEvaluateSoftParticleFade(
                        input.positionCS,
                        input.positionWS,
                        _SoftParticlesEnabled,
                        _SoftParticlesNearFadeDistance,
                        _SoftParticlesFarFadeDistance,
                        _SoftParticlesContrast);

                    float finalAlpha = vfx.alpha;
                    float3 baseRgb = vfx.rgb
                        + vfx.dissolveGlow
                        + VividSampleParticleUnlitEmission(input.uv, vfx.uvDistortion) * input.color.rgb;
                    VividApplySoftParticleBlend(baseRgb, finalAlpha, softFade, _SurfaceType, _BlendMode);

                    float3 finalRgb = VividApplyParticleExposureAndFog(
                        baseRgb,
                        finalAlpha,
                        input.positionWS,
                        input.positionCS.xy,
                        _SurfaceType,
                        _BlendMode,
                        _ApplyPreExposure,
                        _FogEnabled);

                    VividApplyParticleHeterogeneousVolumeOcclusion(
                        finalRgb,
                        finalAlpha,
                        input.positionWS,
                        input.positionCS.xy,
                        _SurfaceType,
                        _BlendMode);

                    return float4(finalRgb, finalAlpha);
                }
            ENDHLSL
        }

        Pass
        {
            Name "SRPDefaultUnlit"
            Tags { "LightMode" = "SRPDefaultUnlit" }

            Blend [_SrcBlend] [_DstBlend], [_AlphaSrcBlend] [_AlphaDstBlend]
            ZWrite [_ZWrite]
            ZTest LEqual
            Cull [_CullMode]

            HLSLPROGRAM
                #pragma target 4.5
                #pragma shader_feature_local _SURFACE_TYPE_TRANSPARENT
                #pragma shader_feature_local_fragment _ALPHATEST_ON
                #pragma shader_feature_local_fragment _DETAIL_COLOR_MAP_ON
                #pragma shader_feature_local_fragment _NOISE_DISTORTION_ON
                #pragma shader_feature_local_fragment _DISSOLVE_ON
                #pragma vertex VertTrail
                #pragma fragment FragTrail

                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleUnlitVfx.hlsl"

                struct TrailAttributes
                {
                    float3 positionWS : POSITION;
                    float3 normalWS : NORMAL;
                    float4 color : COLOR;
                    float2 uv : TEXCOORD0;
                };

                struct TrailVaryings
                {
                    float4 positionCS : SV_POSITION;
                    float2 uv : TEXCOORD0;
                    float4 color : TEXCOORD1;
                    float3 positionWS : TEXCOORD2;
                };

                TrailVaryings VertTrail(TrailAttributes input)
                {
                    TrailVaryings output = (TrailVaryings)0;
                    output.positionCS = TransformWorldToHClip(input.positionWS);
                    output.uv = input.uv;
                    output.color = input.color;
                    output.positionWS = input.positionWS;
                    return output;
                }

                float4 FragTrail(TrailVaryings input) : SV_Target
                {
                    VividParticleUnlitVfxResult vfx = VividEvaluateParticleUnlitVfx(input.uv, input.color, 0.0);
                #if defined(_ALPHATEST_ON)
                    clip(vfx.alpha - _AlphaCutoff);
                #endif

                    float softFade = VividEvaluateSoftParticleFade(
                        input.positionCS,
                        input.positionWS,
                        _SoftParticlesEnabled,
                        _SoftParticlesNearFadeDistance,
                        _SoftParticlesFarFadeDistance,
                        _SoftParticlesContrast);

                    float finalAlpha = vfx.alpha;
                    float3 baseRgb = vfx.rgb
                        + vfx.dissolveGlow
                        + VividSampleParticleUnlitEmission(input.uv, vfx.uvDistortion) * input.color.rgb;
                    VividApplySoftParticleBlend(baseRgb, finalAlpha, softFade, _SurfaceType, _BlendMode);

                    float3 finalRgb = VividApplyParticleExposureAndFog(
                        baseRgb,
                        finalAlpha,
                        input.positionWS,
                        input.positionCS.xy,
                        _SurfaceType,
                        _BlendMode,
                        _ApplyPreExposure,
                        _FogEnabled);

                    VividApplyParticleHeterogeneousVolumeOcclusion(
                        finalRgb,
                        finalAlpha,
                        input.positionWS,
                        input.positionCS.xy,
                        _SurfaceType,
                        _BlendMode);

                    return float4(finalRgb, finalAlpha);
                }
            ENDHLSL
        }
    }

    CustomEditor "VividRP.Editor.ParticleUnlitShaderGUI"

    FallBack Off
}
