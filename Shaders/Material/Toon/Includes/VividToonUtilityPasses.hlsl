#ifndef VIVIDRP_TOON_UTILITY_PASSES_INCLUDED
#define VIVIDRP_TOON_UTILITY_PASSES_INCLUDED

// Shared SRP-Batcher-compatible utility passes for all VividRP Route A Toon Shaders:
//   - VIVID_TOON_PASS_PREDEPTH        : Early-Z opaque depth prepass
//   - VIVID_TOON_PASS_SHADOW_CASTER   : CSM + VirtualShadowMap (VSM) shadow caster
//   - VIVID_TOON_PASS_BANG_DEPTH      : Dedicated high-precision bang depth map (ToonBang only)
//   - VIVID_TOON_PASS_HAIR_SHADOW     : VividCharHairShadow world-space offset caster into camera stencil
//   - VIVID_TOON_PASS_GBUFFER_UNLIT   : Lightweight UNLIT SurfaceSummary stub (0 Substrate UAV writes,
//                                       valid ABI tag + world normal for VSM/CSM receiver resolve)
//   - VIVID_TOON_PASS_MOTION_VECTORS  : SkinnedMeshRenderer / Rigid object motion vectors (TEXCOORD4)
//
// Expects the including shader's HLSLINCLUDE to declare:
//   - UnityPerMaterial CBUFFER containing _BaseColor, _BaseMap_ST, _Cutoff, _AlphaClip, _ReceiveDecals
//   - TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

#if defined(VIVID_TOON_PASS_SHADOW_CASTER)
    #if defined(VIVIDRP_CORE_INCLUDED) && !defined(VIVIDRP_SHADERPASS_SHADOW_CASTER)
        #error Toon ShadowCaster pass must define VIVIDRP_SHADERPASS_SHADOW_CASTER before including Core.hlsl.
    #endif
    #if !defined(VIVIDRP_SHADERPASS_SHADOW_CASTER)
        #define VIVIDRP_SHADERPASS_SHADOW_CASTER 1
    #endif
#endif

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Texture.hlsl"

#if defined(VIVID_TOON_PASS_SHADOW_CASTER)
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Shadow/VirtualShadowMap/VividVirtualShadowMapCaster.hlsl"
    float4 _ShadowBias;
#endif

#if defined(VIVID_TOON_PASS_GBUFFER_UNLIT)
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/SurfaceSummaryGBuffer.hlsl"
#endif

#if defined(VIVID_TOON_PASS_MOTION_VECTORS)
    #include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/MotionVectorsCommon.hlsl"
#endif

float2 VividToonTransformBaseUV(float2 uv)
{
    return uv * _BaseMap_ST.xy + _BaseMap_ST.zw;
}

float4 VividToonSampleBaseMap(float2 uv)
{
    return SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv) * _BaseColor;
}

void VividToonApplyAlphaClip(float alpha)
{
#if defined(VIVID_TOON_PASS_SHADOW_CASTER) && defined(VIVID_TOON_HAS_SHADOW_CUTOFF)
    float activeCutoff = (_SoftAlphaFringe > 0.5f) ? _ShadowCutoff : _Cutoff;
#else
    float activeCutoff = _Cutoff;
#endif
#if defined(_ALPHATEST_ON)
    clip(alpha - activeCutoff);
#else
    if (_AlphaClip > 0.5f)
        clip(alpha - activeCutoff);
#endif
}

#if defined(VIVID_TOON_PASS_MOTION_VECTORS)

struct VividToonMotionAttributes
{
    float4 positionOS  : POSITION;
    float2 uv0         : TEXCOORD0;
    float3 positionOld : TEXCOORD4;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct VividToonMotionVaryings
{
    float4 positionCS                 : SV_POSITION;
    float4 positionCSNoJitter         : TEXCOORD0;
    float4 previousPositionCSNoJitter : TEXCOORD1;
    float3 uvAndMoved                 : TEXCOORD2;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

VividToonMotionVaryings VertToonMotionVectors(VividToonMotionAttributes input)
{
    VividToonMotionVaryings output = (VividToonMotionVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
    float4 worldPosMotion = mul(UNITY_MATRIX_M, input.positionOS);
    output.positionCSNoJitter = mul(_NonJitteredViewProjMatrix, worldPosMotion);

    float4 previousPositionOS = unity_MotionVectorsParams.x == 1.0f
        ? float4(input.positionOld, 1.0f)
        : input.positionOS;

    float4 previousWorldPosMotion = mul(UNITY_PREV_MATRIX_M, previousPositionOS);
    output.previousPositionCSNoJitter = mul(_PrevViewProjMatrix, previousWorldPosMotion);
    output.uvAndMoved.xy = VividToonTransformBaseUV(input.uv0);
    output.uvAndMoved.z = any(abs(worldPosMotion.xyz - previousWorldPosMotion.xyz) > 1e-5f) ? 1.0f : 0.0f;
    return output;
}

VividMotionVectorOutput FragToonMotionVectors(VividToonMotionVaryings input)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    VividToonApplyAlphaClip(VividToonSampleBaseMap(input.uvAndMoved.xy).a);

    if (input.uvAndMoved.z > 0.0f)
        return EncodeMotionVectorFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter);
    return EncodeCameraMotionVectorFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter);
}

#elif defined(VIVID_TOON_PASS_GBUFFER_UNLIT)

struct VividToonGBufferAttributes
{
    float3 positionOS : POSITION;
    float3 normalOS   : NORMAL;
    float2 uv0        : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct VividToonGBufferVaryings
{
    float4 positionCS : SV_POSITION;
    float3 normalWS   : TEXCOORD0;
    float2 uv0        : TEXCOORD1;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

VividToonGBufferVaryings VertToonGBufferUnlit(VividToonGBufferAttributes input)
{
    VividToonGBufferVaryings output = (VividToonGBufferVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    output.positionCS = TransformObjectToHClip(input.positionOS);
    output.normalWS = TransformObjectToWorldNormal(input.normalOS);
    output.uv0 = VividToonTransformBaseUV(input.uv0);
    return output;
}

// Writes VIVID_DEFERRED_EXPORT_CLASS_UNLIT with valid ABI tag & world normal so:
//   1) MaterialClassification skips DeferredLightingPass with 0 tile cost (no magenta ERROR!).
//   2) ScreenSpaceShadowPass (VSM/CSM) resolves accurate scene-to-character directional shadows.
//   3) Zero writes to Substrate Closure Buffer UAV (u5/u8).
VividSurfaceSummaryGBufferOutput FragToonGBufferUnlit(
    VividToonGBufferVaryings input,
    FRONT_FACE_TYPE frontFace : FRONT_FACE_SEMANTIC)
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    float4 baseSample = VividToonSampleBaseMap(input.uv0);
    VividToonApplyAlphaClip(baseSample.a);

    float faceSign = IS_FRONT_VFACE(frontFace, 1.0f, -1.0f);
    VividSurfaceSummaryData summary;
    summary.diffuseAlbedo = saturate(baseSample.rgb);
    summary.normalWS = SafeNormalize(input.normalWS) * faceSign;
    summary.perceptualRoughness = 0.85f;
    summary.specularF0 = 0.04f.xxx;
    summary.ambientOcclusion = 1.0f;
    summary.deferredExportHeader = VividBuildDeferredExportHeader(
        VIVID_DEFERRED_EXPORT_CLASS_UNLIT,
        false,
        false,
        true,  // Opt-in flag: enables Lumen Screen-Probe Diffuse GI receiver sampling while Deferred/SSR still skip UNLIT.
        _ReceiveDecals > 0.5f);
    summary.emissive = 0.0f.xxx;
    summary.diffuseIrradiance = 0.0f.xxx;
    return VividPackSurfaceSummaryGBuffer(summary);
}

#else // VIVID_TOON_PASS_PREDEPTH / VIVID_TOON_PASS_SHADOW_CASTER / VIVID_TOON_PASS_BANG_DEPTH

struct VividToonDepthAttributes
{
    float3 positionOS : POSITION;
    float2 uv0        : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct VividToonDepthVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv0        : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

#if defined(VIVID_TOON_PASS_SHADOW_CASTER)
float4 ApplyVividToonShadowClamping(float4 positionCS)
{
#if UNITY_REVERSED_Z
    float clampedZ = min(positionCS.z, positionCS.w * UNITY_NEAR_CLIP_VALUE);
#else
    float clampedZ = max(positionCS.z, positionCS.w * UNITY_NEAR_CLIP_VALUE);
#endif
    positionCS.z = lerp(positionCS.z, clampedZ, round(_ShadowBias.z) == 1.0f ? 1.0f : 0.0f);
    return positionCS;
}
#endif

VividToonDepthVaryings VertToonDepth(VividToonDepthAttributes input)
{
    VividToonDepthVaryings output = (VividToonDepthVaryings)0;
#if defined(VIVID_TOON_PASS_SHADOW_CASTER)
    if (VividVSMShouldCullUnityTile())
    {
        output.positionCS = float4(2.0f, 2.0f, 2.0f, 1.0f);
        return output;
    }
#endif
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    output.positionCS = TransformObjectToHClip(input.positionOS);
#if defined(VIVID_TOON_PASS_SHADOW_CASTER)
    output.positionCS = ApplyVividToonShadowClamping(output.positionCS);
#endif
    output.uv0 = VividToonTransformBaseUV(input.uv0);
    return output;
}

#if defined(VIVID_TOON_PASS_SHADOW_CASTER) && defined(VIVID_VSM_CASTER)
void FragToonDepth(VividToonDepthVaryings input)
#else
float4 FragToonDepth(VividToonDepthVaryings input) : SV_Target
#endif
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);

    VividToonApplyAlphaClip(VividToonSampleBaseMap(input.uv0).a);

#if defined(VIVID_TOON_PASS_SHADOW_CASTER)
    VividWriteVSMDepth(input.positionCS);
#endif

#if !(defined(VIVID_TOON_PASS_SHADOW_CASTER) && defined(VIVID_VSM_CASTER))
    return 0.0f;
#endif
}

#endif

#if defined(VIVID_TOON_PASS_HAIR_SHADOW)
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonLighting.hlsl"

struct HairShadowAttributes
{
    float3 positionOS : POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct HairShadowVaryings
{
    float4 positionCS : SV_POSITION;
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

HairShadowVaryings HairShadowVert(HairShadowAttributes input)
{
    HairShadowVaryings output = (HairShadowVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

    // The VividRP main directional light supplies URP's _MainLightPosition.xyz.
    float3 mainLightPosition, radiance;
    float shadowStrength;
    VividToonGetMainDirectionalLight(mainLightPosition, radiance, shadowStrength);
    float3 positionWS = TransformObjectToWorld(input.positionOS);
    positionWS.x += _HairShadowX * mainLightPosition.x;
    positionWS.y -= _HairShadowY;
    float4 positionCS = TransformWorldToHClip(positionWS);
    output.positionCS = positionCS;
    return output;
}

float4 HairShadowFrag(HairShadowVaryings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    return 0;
}
#endif

#endif // VIVIDRP_TOON_UTILITY_PASSES_INCLUDED
