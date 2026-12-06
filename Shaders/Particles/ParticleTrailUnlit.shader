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

        [Main(SurfaceInputs, _, on, off)] _SurfaceInputs("Surface Inputs", Float) = 1
        [MainTexture] [Tex(SurfaceInputs, _UnlitColor)] _UnlitColorMap("Color Map", 2D) = "white" {}
        [HideInInspector] [MainColor] _UnlitColor("Color", Color) = (1, 1, 1, 1)
        [HideInInspector] _AlphaRemapMin("Alpha Remap Min", Float) = 0.0
        [HideInInspector] _AlphaRemapMax("Alpha Remap Max", Float) = 1.0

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
                #pragma vertex VertTrail
                #pragma fragment FragTrailShadow

                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleCommon.hlsl"

                CBUFFER_START(UnityPerMaterial)
                    float4 _UnlitColor;
                    float4 _UnlitColorMap_ST;
                    float4 _EmissionColor;
                    float4 _EmissionMap_ST;
                    VIVID_PARTICLE_COMMON_CBUFFER_FIELDS
                CBUFFER_END

                TEXTURE2D(_UnlitColorMap);
                SAMPLER(sampler_UnlitColorMap);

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
                    output.uv = input.uv * _UnlitColorMap_ST.xy + _UnlitColorMap_ST.zw;
                    output.color = input.color;
                    return output;
                }

                #if defined(VIVID_VSM_CASTER)
                void FragTrailShadow(TrailVaryings input)
                #else
                float4 FragTrailShadow(TrailVaryings input) : SV_Target
                #endif
                {
                    float4 tex = SAMPLE_TEXTURE2D(_UnlitColorMap, sampler_UnlitColorMap, input.uv);
                    float alpha = lerp(_AlphaRemapMin, _AlphaRemapMax, tex.a) * _UnlitColor.a * input.color.a;
                    VividApplyParticleShadowAlpha(alpha, input.positionCS.xy, _SurfaceType, _AlphaCutoff, _ShadowOpacityScale);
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
                #pragma vertex VertTrail
                #pragma fragment FragTrail

                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleCommon.hlsl"

                CBUFFER_START(UnityPerMaterial)
                    float4 _UnlitColor;
                    float4 _UnlitColorMap_ST;
                    float4 _EmissionColor;
                    float4 _EmissionMap_ST;
                    VIVID_PARTICLE_COMMON_CBUFFER_FIELDS
                CBUFFER_END

                TEXTURE2D(_UnlitColorMap);
                SAMPLER(sampler_UnlitColorMap);
                TEXTURE2D(_EmissionMap);
                SAMPLER(sampler_EmissionMap);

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
                    output.uv = input.uv * _UnlitColorMap_ST.xy + _UnlitColorMap_ST.zw;
                    output.color = input.color;
                    output.positionWS = input.positionWS;
                    return output;
                }

                float4 FragTrail(TrailVaryings input) : SV_Target
                {
                    float4 tex = SAMPLE_TEXTURE2D(_UnlitColorMap, sampler_UnlitColorMap, input.uv);
                    float alpha = lerp(_AlphaRemapMin, _AlphaRemapMax, tex.a) * _UnlitColor.a * input.color.a;
                #if defined(_ALPHATEST_ON)
                    clip(alpha - _AlphaCutoff);
                #endif
                    float softFade = VividEvaluateSoftParticleFade(
                        input.positionCS,
                        input.positionWS,
                        _SoftParticlesEnabled,
                        _SoftParticlesNearFadeDistance,
                        _SoftParticlesFarFadeDistance);

                    float3 baseRgb = tex.rgb * _UnlitColor.rgb * input.color.rgb;
                    if (any(_EmissionColor.rgb > 0.0))
                    {
                        float2 emissionUV = input.uv * _EmissionMap_ST.xy + _EmissionMap_ST.zw;
                        baseRgb += max(_EmissionColor.rgb * SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, emissionUV).rgb, 0.0) * input.color.rgb;
                    }

                    bool isTransparent = _SurfaceType > 0.5;
                    bool isAdditive = isTransparent && _BlendMode > 1.5 && _BlendMode <= 2.5;
                    bool isPremultiply = isTransparent && _BlendMode > 0.5 && _BlendMode <= 1.5;

                    float finalAlpha = alpha * softFade;
                    if (isAdditive || isPremultiply)
                        baseRgb *= softFade;

                    float3 finalRgb = VividApplyParticleExposureAndFog(
                        baseRgb,
                        finalAlpha,
                        input.positionWS,
                        input.positionCS.xy,
                        _SurfaceType,
                        _BlendMode,
                        _ApplyPreExposure,
                        _FogEnabled);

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
                #pragma vertex VertTrail
                #pragma fragment FragTrail

                #include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleCommon.hlsl"

                CBUFFER_START(UnityPerMaterial)
                    float4 _UnlitColor;
                    float4 _UnlitColorMap_ST;
                    float4 _EmissionColor;
                    float4 _EmissionMap_ST;
                    VIVID_PARTICLE_COMMON_CBUFFER_FIELDS
                CBUFFER_END

                TEXTURE2D(_UnlitColorMap);
                SAMPLER(sampler_UnlitColorMap);
                TEXTURE2D(_EmissionMap);
                SAMPLER(sampler_EmissionMap);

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
                    output.uv = input.uv * _UnlitColorMap_ST.xy + _UnlitColorMap_ST.zw;
                    output.color = input.color;
                    output.positionWS = input.positionWS;
                    return output;
                }

                float4 FragTrail(TrailVaryings input) : SV_Target
                {
                    float4 tex = SAMPLE_TEXTURE2D(_UnlitColorMap, sampler_UnlitColorMap, input.uv);
                    float alpha = lerp(_AlphaRemapMin, _AlphaRemapMax, tex.a) * _UnlitColor.a * input.color.a;
                #if defined(_ALPHATEST_ON)
                    clip(alpha - _AlphaCutoff);
                #endif
                    float softFade = VividEvaluateSoftParticleFade(
                        input.positionCS,
                        input.positionWS,
                        _SoftParticlesEnabled,
                        _SoftParticlesNearFadeDistance,
                        _SoftParticlesFarFadeDistance);

                    float3 baseRgb = tex.rgb * _UnlitColor.rgb * input.color.rgb;
                    if (any(_EmissionColor.rgb > 0.0))
                    {
                        float2 emissionUV = input.uv * _EmissionMap_ST.xy + _EmissionMap_ST.zw;
                        baseRgb += max(_EmissionColor.rgb * SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, emissionUV).rgb, 0.0) * input.color.rgb;
                    }

                    bool isTransparent = _SurfaceType > 0.5;
                    bool isAdditive = isTransparent && _BlendMode > 1.5 && _BlendMode <= 2.5;
                    bool isPremultiply = isTransparent && _BlendMode > 0.5 && _BlendMode <= 1.5;

                    float finalAlpha = alpha * softFade;
                    if (isAdditive || isPremultiply)
                        baseRgb *= softFade;

                    float3 finalRgb = VividApplyParticleExposureAndFog(
                        baseRgb,
                        finalAlpha,
                        input.positionWS,
                        input.positionCS.xy,
                        _SurfaceType,
                        _BlendMode,
                        _ApplyPreExposure,
                        _FogEnabled);

                    return float4(finalRgb, finalAlpha);
                }
            ENDHLSL
        }
    }

    CustomEditor "VividRP.Editor.ParticleUnlitShaderGUI"

    FallBack Off
}
