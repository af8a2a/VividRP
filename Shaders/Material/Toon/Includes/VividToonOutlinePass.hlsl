#ifndef VIVIDRP_TOON_OUTLINE_PASS_INCLUDED
#define VIVIDRP_TOON_OUTLINE_PASS_INCLUDED

// Inverted-hull toon outline pass with:
//   - Tangent-space smooth normal reconstruction from UV7 (TEXCOORD7), strictly avoiding UV4 (TEXCOORD4).
//   - Automatic graceful fallback to mesh normalOS when UV7 is unbaked.
//   - Screen-space constant-width extrusion with FOV and camera-distance curves.
//   - VertexColor.R = width multiplier, VertexColor.G = view-space Z-offset pushback.
//   - Single-pass MRT MotionVectors output (VIVID_TOON_OUTLINE_MOTION_VECTORS) using SkinnedMesh TEXCOORD4.
//
// Expects the including shader's HLSLINCLUDE to declare UnityPerMaterial containing:
//   _BaseColor, _BaseMap_ST, _Cutoff, _AlphaClip,
//   _OutlineColor, _OutlineWidth, _OutlineZOffset, _OutlineColorBlend, _OutlineDistanceScale
// and TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/MotionVectorsCommon.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Environment/VividEnvironmentFogSampling.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Texture.hlsl"

struct VividToonOutlineAttributes
{
    float4 positionOS     : POSITION;
    float3 normalOS       : NORMAL;
    float4 tangentOS      : TANGENT;
    float2 uv0            : TEXCOORD0;
    float3 previousPosOS  : TEXCOORD4;
    float3 smoothNormalTS : TEXCOORD7;
    float4 color          : COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct VividToonOutlineVaryings
{
    float4 positionCS                 : SV_POSITION;
    float3 positionWS                 : TEXCOORD0;
    float2 uv0                        : TEXCOORD1;
#if defined(VIVID_TOON_OUTLINE_MOTION_VECTORS)
    float4 positionCSNoJitter         : TEXCOORD2;
    float4 previousPositionCSNoJitter : TEXCOORD3;
    float  objectMoved                : TEXCOORD4;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

float3 VividToonReconstructSmoothNormalOS(float3 normalOS, float4 tangentOS, float3 smoothNormalTS)
{
    float smoothLenSq = dot(smoothNormalTS, smoothNormalTS);
    if (smoothLenSq < 0.01f)
        return SafeNormalize(normalOS);

    float3 nOS = SafeNormalize(normalOS);
    float3 tOS = SafeNormalize(tangentOS.xyz);
    float tLenSq = dot(tOS, tOS);
    if (tLenSq < 0.01f)
        return nOS;

    float handedness = tangentOS.w < 0.0f ? -1.0f : 1.0f;
    float3 bOS = SafeNormalize(cross(nOS, tOS) * handedness);
    float3 sTS = smoothNormalTS * rsqrt(smoothLenSq);
    return SafeNormalize(tOS * sTS.x + bOS * sTS.y + nOS * sTS.z);
}

void VividToonExtrudeClipPosition(
    inout float4 clipPos,
    float3 normalWS,
    float4x4 viewProjMatrix,
    float widthPx,
    float zOffsetMeters)
{
    if (widthPx <= 1e-5f)
        return;

    float4 normalCS = mul(viewProjMatrix, float4(normalWS, 0.0f));
    float2 offsetDir = normalCS.xy;
    float dirLenSq = dot(offsetDir, offsetDir);
    if (dirLenSq > 1e-8f)
        offsetDir *= rsqrt(dirLenSq);
    else
        offsetDir = float2(0.0f, 0.0f);

    float2 invScreen = VividToonGetInvScreenSize();
    // Distance attenuation keeps closeups crisp and distant silhouettes from collapsing into black blobs.
    float viewDist = max(abs(clipPos.w), 0.1f);
    float distScale = lerp(1.0f, clamp(sqrt(2.2f / viewDist), 0.35f, 1.45f), saturate(_OutlineDistanceScale));
    float2 ndcOffset = offsetDir * (widthPx * distScale * 2.0f) * invScreen;

    clipPos.xy += ndcOffset * clipPos.w;

    // Push outline slightly back along view depth to suppress self-intersection around lips/nose/fingers.
    if (zOffsetMeters > 1e-5f && unity_OrthoParams.w < 0.5f)
    {
        float zBias = zOffsetMeters * 0.001f;
    #if UNITY_REVERSED_Z
        clipPos.z = max(clipPos.z - zBias, 0.0f);
    #else
        clipPos.z = min(clipPos.z + zBias, clipPos.w);
    #endif
    }
}

VividToonOutlineVaryings VertToonOutline(VividToonOutlineAttributes input)
{
    VividToonOutlineVaryings output = (VividToonOutlineVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    VividToonSetupPerObject();

    float3 smoothNormalOS = VividToonReconstructSmoothNormalOS(input.normalOS, input.tangentOS, input.smoothNormalTS);
    float3 normalWS = TransformObjectToWorldNormal(smoothNormalOS);

    float vertexWidthMask = input.color.r;
    float vertexZOffsetMask = input.color.g;
    float effectiveWidthPx = max(_OutlineWidth, 0.0f)
        * vertexWidthMask
        * max(_ToonGlobalParams0.z, 0.0f)
        * max(VividToonGetDynamicParams().x, 0.0f);
    float effectiveZOffset = max(_OutlineZOffset, 0.0f) * vertexZOffsetMask;

    float3 posWS = TransformObjectToWorld(input.positionOS.xyz);
    float4 posCS = TransformWorldToHClip(posWS);
    VividToonExtrudeClipPosition(posCS, normalWS, UNITY_MATRIX_VP, effectiveWidthPx, effectiveZOffset);

    output.positionCS = posCS;
    output.positionWS = posWS;
    output.uv0 = input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw;

#if defined(VIVID_TOON_OUTLINE_MOTION_VECTORS)
    float4 currWorldMotion = mul(UNITY_MATRIX_M, input.positionOS);
    float4 currCSNoJitter = mul(_NonJitteredViewProjMatrix, currWorldMotion);
    VividToonExtrudeClipPosition(currCSNoJitter, normalWS, _NonJitteredViewProjMatrix, effectiveWidthPx, effectiveZOffset);

    float4 prevPosOS = unity_MotionVectorsParams.x == 1.0f
        ? float4(input.previousPosOS, 1.0f)
        : input.positionOS;
    float4 prevWorldMotion = mul(UNITY_PREV_MATRIX_M, prevPosOS);
    float3 prevNormalWS = SafeNormalize(mul((float3x3)UNITY_PREV_MATRIX_M, smoothNormalOS));
    float4 prevCSNoJitter = mul(_PrevViewProjMatrix, prevWorldMotion);
    VividToonExtrudeClipPosition(prevCSNoJitter, prevNormalWS, _PrevViewProjMatrix, effectiveWidthPx, effectiveZOffset);

    output.positionCSNoJitter = currCSNoJitter;
    output.previousPositionCSNoJitter = prevCSNoJitter;
    output.objectMoved = any(abs(currWorldMotion.xyz - prevWorldMotion.xyz) > 1e-5f) ? 1.0f : 0.0f;
#endif

    return output;
}

#if defined(VIVID_TOON_OUTLINE_MOTION_VECTORS)
struct VividToonOutlineFragOutput
{
    float4 color        : SV_Target0;
    float4 motionVector : SV_Target1;
};

VividToonOutlineFragOutput FragToonOutline(VividToonOutlineVaryings input)
#else
float4 FragToonOutline(VividToonOutlineVaryings input) : SV_Target0
#endif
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

    // Darkened, hue-preserved base albedo blended with explicit _OutlineColor avoids harsh pure-black outlines.
    float3 darkenedBase = pow(saturate(baseSample.rgb), 1.6f) * 0.42f;
    float3 outlineLinear = lerp(_OutlineColor.rgb, darkenedBase * _OutlineColor.rgb, saturate(_OutlineColorBlend));
    outlineLinear *= VividToonGetOverrideTint().rgb;
    outlineLinear = VividToonApplyHitFlash(outlineLinear, VividToonGetDynamicParams().z);

    float3 preExposed = VividApplyPreExposure(max(outlineLinear, 0.0f.xxx));
    float4 envFog = VividEvaluateEnvironmentAerialPerspectiveAndFog(input.positionWS, input.positionCS.xy);
    preExposed = preExposed * envFog.a + envFog.rgb;

#if defined(VIVID_TOON_OUTLINE_MOTION_VECTORS)
    VividToonOutlineFragOutput fragOut;
    fragOut.color = float4(preExposed, 1.0f);
    fragOut.motionVector = input.objectMoved > 0.0f
        ? EncodeMotionVectorFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter)
        : EncodeCameraMotionVectorFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter);
    return fragOut;
#else
    return float4(preExposed, 1.0f);
#endif
}

#endif // VIVIDRP_TOON_OUTLINE_PASS_INCLUDED
