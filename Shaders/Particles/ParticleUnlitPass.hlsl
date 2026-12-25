#ifndef VIVIDRP_PARTICLE_UNLIT_PASS_INCLUDED
#define VIVIDRP_PARTICLE_UNLIT_PASS_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Particles/ParticleUnlitVfx.hlsl"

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
    float4 customData1 : TEXCOORD7;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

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
    output.uv = geom.uv;
    output.positionWS = geom.positionRWS;
    output.motionMode = geom.motionMode;
    output.customData1 = particle.customData1;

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
    VividParticleUnlitVfxResult vfx = VividEvaluateParticleUnlitVfx(
        input.uv,
        input.instanceColor,
        input.customData1);
    ApplyParticleUnlitAlphaClip(vfx.alpha);

    float softFade = VividEvaluateSoftParticleFade(
        input.positionCS,
        input.positionWS,
        _SoftParticlesEnabled,
        _SoftParticlesNearFadeDistance,
        _SoftParticlesFarFadeDistance,
        _SoftParticlesContrast);

    float alpha = vfx.alpha;
    float3 linearRgb = vfx.rgb
        + vfx.dissolveGlow
        + VividSampleParticleUnlitEmission(input.uv, vfx.uvDistortion) * input.instanceColor.rgb;
    VividApplySoftParticleBlend(linearRgb, alpha, softFade, _SurfaceType, _BlendMode);

    float3 finalRgb = VividApplyParticleExposureAndFog(
        linearRgb,
        alpha,
        input.positionWS,
        input.positionCS.xy,
        _SurfaceType,
        _BlendMode,
        _ApplyPreExposure,
        _FogEnabled);

    VividApplyParticleHeterogeneousVolumeOcclusion(
        finalRgb,
        alpha,
        input.positionWS,
        input.positionCS.xy,
        _SurfaceType,
        _BlendMode);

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
    VividParticleUnlitVfxResult vfx = VividEvaluateParticleUnlitVfx(
        input.uv,
        input.instanceColor,
        input.customData1);
    VividApplyParticleShadowAlpha(vfx.alpha, input.positionCS.xy, _SurfaceType, _AlphaCutoff, _ShadowOpacityScale);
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
    VividParticleUnlitVfxResult vfx = VividEvaluateParticleUnlitVfx(
        input.uv,
        input.instanceColor,
        input.customData1);
    ApplyParticleUnlitAlphaClip(vfx.alpha);
    return _SelectionID;
}

float4 FragSceneSelection(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    clip(input.particleVisible - 0.5);
    VividParticleUnlitVfxResult vfx = VividEvaluateParticleUnlitVfx(
        input.uv,
        input.instanceColor,
        input.customData1);
    ApplyParticleUnlitAlphaClip(vfx.alpha);
    return float4(_ObjectId, _PassValue, 1.0, 1.0);
}

VividMotionVectorOutput FragMotionVectors(Varyings input)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    clip(input.particleVisible - 0.5);
    VividParticleUnlitVfxResult vfx = VividEvaluateParticleUnlitVfx(
        input.uv,
        input.instanceColor,
        input.customData1);
    ApplyParticleUnlitAlphaClip(vfx.alpha);
    if (input.motionMode > 1.5)
        return EncodeNoMotionVector();

    return input.motionMode > 0.5
        ? EncodeMotionVectorFromCsPositions(
            input.positionCSNoJitter,
            input.previousPositionCSNoJitter)
        : EncodeCameraMotionVectorFromCsPositions(
            input.positionCSNoJitter,
            input.previousPositionCSNoJitter);
}

#endif // VIVIDRP_PARTICLE_UNLIT_PASS_INCLUDED
