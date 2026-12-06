#ifndef VIVIDRP_PARTICLE_UNLIT_PASS_INCLUDED
#define VIVIDRP_PARTICLE_UNLIT_PASS_INCLUDED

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

VIVID_PARTICLE_DECLARE_DOTS_INSTANCING()
VIVID_PARTICLE_DEFINE_LOADERS()

struct Attributes
{
    float3 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float4 tangentOS : TANGENT;
    float2 uv : TEXCOORD0;
    float2 particleSlot : TEXCOORD1;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    VIVID_PARTICLE_INSTANCE_ID_FIELD
};

struct Varyings
{
    float4 positionCS : SV_POSITION;
    float2 uv : TEXCOORD0;
    float particleVisible : TEXCOORD1;
    float4 instanceColor : TEXCOORD2;
    float3 positionWS : TEXCOORD3;
    float4 positionCSNoJitter : TEXCOORD4;
    float4 previousPositionCSNoJitter : TEXCOORD5;
    float motionMode : TEXCOORD6;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

float2 TransformParticleUnlitUV(float2 uv)
{
    return uv * _UnlitColorMap_ST.xy + _UnlitColorMap_ST.zw;
}

float4 SampleParticleUnlitColor(float2 uv)
{
    float4 colorSample = SAMPLE_TEXTURE2D(_UnlitColorMap, sampler_UnlitColorMap, uv);
    float alpha = lerp(_AlphaRemapMin, _AlphaRemapMax, colorSample.a) * _UnlitColor.a;
    return float4(colorSample.rgb * _UnlitColor.rgb, alpha);
}

float3 SampleParticleUnlitEmission(float2 uv)
{
    if (all(_EmissionColor.rgb <= 0.0))
        return 0.0;

    float2 emissionUV = uv * _EmissionMap_ST.xy + _EmissionMap_ST.zw;
    return max(_EmissionColor.rgb * SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, emissionUV).rgb, 0.0);
}

void ApplyParticleUnlitAlphaClip(float alpha)
{
#if defined(_ALPHATEST_ON)
    clip(alpha - _AlphaCutoff);
#endif
}

Varyings Vert(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    VividParticleData particle = VividLoadParticleData(
        input.particleSlot,
        VIVID_PARTICLE_GET_INSTANCE_ID(input));
    VividParticleGeometry geom = VividEvaluateParticleGeometry(
        particle,
        input.positionOS,
        input.normalOS,
        input.tangentOS,
        input.uv,
        0.0);

    output.particleVisible = geom.visible;
    output.instanceColor = particle.instanceColor;
    output.uv = TransformParticleUnlitUV(geom.uv);
    output.positionWS = geom.positionRWS;
    output.motionMode = geom.motionMode;

    if (geom.visible <= 0.0)
    {
        output.positionCS = float4(0.0, 0.0, 0.0, 1.0);
        return output;
    }

    output.positionCS = TransformWorldToHClip(geom.positionRWS);
#if defined(VIVIDRP_SHADERPASS_SHADOW_CASTER)
    output.positionCS = VividApplyParticleShadowClamping(output.positionCS);
#endif
    output.positionCSNoJitter = mul(_NonJitteredViewProjMatrix, float4(geom.positionRWS, 1.0));
    output.previousPositionCSNoJitter = geom.motionMode > 1.5
        ? output.positionCSNoJitter
        : mul(_PrevViewProjMatrix, float4(geom.previousPositionRWS, 1.0));
    return output;
}

float4 Frag(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    clip(input.particleVisible - 0.5);
    float4 color = SampleParticleUnlitColor(input.uv) * input.instanceColor;
    ApplyParticleUnlitAlphaClip(color.a);

    float softFade = VividEvaluateSoftParticleFade(
        input.positionCS,
        input.positionWS,
        _SoftParticlesEnabled,
        _SoftParticlesNearFadeDistance,
        _SoftParticlesFarFadeDistance);

    bool isTransparent = _SurfaceType > 0.5;
    bool isAdditive = isTransparent && _BlendMode > 1.5 && _BlendMode <= 2.5;
    bool isPremultiply = isTransparent && _BlendMode > 0.5 && _BlendMode <= 1.5;

    float alpha = color.a * softFade;
    float3 linearRgb = color.rgb + SampleParticleUnlitEmission(input.uv) * input.instanceColor.rgb;
    if (isAdditive || isPremultiply)
        linearRgb *= softFade;

    float3 finalRgb = VividApplyParticleExposureAndFog(
        linearRgb,
        alpha,
        input.positionWS,
        input.positionCS.xy,
        _SurfaceType,
        _BlendMode,
        _ApplyPreExposure,
        _FogEnabled);

    return float4(finalRgb, alpha);
}

#if defined(VIVIDRP_SHADERPASS_SHADOW_CASTER)
#if defined(VIVID_VSM_CASTER)
void FragShadow(Varyings input)
#else
float4 FragShadow(Varyings input) : SV_Target
#endif
{
    UNITY_SETUP_INSTANCE_ID(input);
    clip(input.particleVisible - 0.5);
    float4 color = SampleParticleUnlitColor(input.uv) * input.instanceColor;
    VividApplyParticleShadowAlpha(color.a, input.positionCS.xy, _SurfaceType, _AlphaCutoff, _ShadowOpacityScale);
#if defined(VIVID_VSM_CASTER)
    VividWriteVSMDepth(input.positionCS);
#else
    return 0.0;
#endif
}
#endif

float4 FragPicking(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    clip(input.particleVisible - 0.5);
    float4 color = SampleParticleUnlitColor(input.uv) * input.instanceColor;
    ApplyParticleUnlitAlphaClip(color.a);
    return _SelectionID;
}

float4 FragSceneSelection(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    clip(input.particleVisible - 0.5);
    float4 color = SampleParticleUnlitColor(input.uv) * input.instanceColor;
    ApplyParticleUnlitAlphaClip(color.a);
    return float4(_ObjectId, _PassValue, 1.0, 1.0);
}

float4 FragMotionVectors(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    clip(input.particleVisible - 0.5);
    float4 color = SampleParticleUnlitColor(input.uv) * input.instanceColor;
    ApplyParticleUnlitAlphaClip(color.a);
    if (input.motionMode > 1.5)
        return 0.0;

    return EncodeMotionVectorFromCsPositions(
        input.positionCSNoJitter,
        input.previousPositionCSNoJitter);
}

#endif // VIVIDRP_PARTICLE_UNLIT_PASS_INCLUDED
