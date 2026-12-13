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
    float3 uv0AndCoverage             : TEXCOORD1;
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
    float4x4 projMatrix,
    float widthPx,
    float zOffsetScale,
    out float subPixelCoverage)
{
    subPixelCoverage = 1.0f;
    if (widthPx <= 1e-5f)
        return;

    float4 distP0 = _ToonOutlineDistanceParams0.y > 1e-4f
        ? _ToonOutlineDistanceParams0
        : float4(0.40f, 2.20f, 8.50f, 1080.0f);
    float4 distP1 = _ToonOutlineDistanceParams0.y > 1e-4f
        ? _ToonOutlineDistanceParams1
        : float4(1.35f, 0.22f, 0.72f, 0.85f);

    float nearDist  = max(distP0.x, 0.10f);
    float midDist   = max(distP0.y, nearDist + 0.10f);
    float farDist   = max(distP0.z, midDist + 0.25f);
    float refHeight = max(distP0.w, 360.0f);

    float nearScale   = max(distP1.x, 0.25f);
    float farScale    = clamp(distP1.y, 0.05f, 1.0f);
    float minRasterPx = max(distP1.z, 0.25f);

    float eyeDepth = max(abs(clipPos.w), 0.05f);
    float projY = max(abs(projMatrix[1][1]), 1e-4f);

    // FOV-normalized effective distance (meters at 60 deg vertical FOV, tan(30 deg) = 0.57735027).
    // Equal apparent character screen height produces identical effDist across SceneView, Game View, and FOV zoom.
    float effDist;
    if (unity_OrthoParams.w < 0.5f)
    {
        effDist = eyeDepth / (projY * 0.57735027f);
    }
    else
    {
        float orthoHeight = max(abs(unity_OrthoParams.y), 0.1f);
        effDist = orthoHeight * 0.8660254f;
    }

    // 3-segment continuous power curve in effective distance:
    //   1) Near/macro (<= midDist): gentle boost capped at nearDist so closeups stay crisp without bloating.
    //   2) Mid-far (midDist..farDist): proportional decay keeping world extrusion controlled (~3..5 mm).
    //   3) Beyond farDist: inverse-distance tail (approaches 0 cleanly instead of stalling at a hard floor).
    float baseCurveScale;
    if (effDist <= midDist)
    {
        float clampedNear = max(effDist, nearDist);
        float tNear = saturate(log2(clampedNear / nearDist) / max(log2(midDist / nearDist), 1e-4f));
        baseCurveScale = exp2(log2(nearScale) * (1.0f - tNear));
    }
    else if (effDist <= farDist)
    {
        float tFar = saturate(log2(effDist / midDist) / max(log2(farDist / midDist), 1e-4f));
        baseCurveScale = exp2(log2(farScale) * tFar);
    }
    else
    {
        baseCurveScale = farScale * (farDist / max(effDist, farDist));
    }

    // Exponent-based _OutlineDistanceScale keeps 0 = constant-px and >0 free of a hard far floor.
    float distScale = pow(max(baseCurveScale, 1e-4f), saturate(_OutlineDistanceScale));

    float2 screenSize = VividToonGetScreenDimensions();
    float2 invScreen = VividToonGetInvScreenSize();
    float resScale = max(screenSize.y / refHeight, 0.45f);

    float authoredPx = widthPx * resScale;
    float targetWidthPx = authoredPx * distScale;

    // Preserve artist vertex-color feathering (Color.R -> 0) by never clamping above authoredPx,
    // while keeping full-width outlines above the sub-pixel rasterization breakup floor.
    float effectiveMinPx = min(minRasterPx, authoredPx);
    float geoWidthPx = max(targetWidthPx, effectiveMinPx);
    subPixelCoverage = saturate(targetWidthPx / max(geoWidthPx, 1e-4f));

    // Convert clip-space normal into isotropic pixel space before normalizing so wide aspect ratios
    // never skew diagonal outline extrusion toward vertical, while preserving GPU Y-flip automatically.
    float4 normalCS = mul(viewProjMatrix, float4(normalWS, 0.0f));
    float2 offsetDirPx = normalCS.xy * screenSize;
    float dirLenSq = dot(offsetDirPx, offsetDirPx);
    offsetDirPx = dirLenSq > 1e-8f ? offsetDirPx * rsqrt(dirLenSq) : float2(0.0f, 0.0f);

    float2 ndcOffset = offsetDirPx * (geoWidthPx * 2.0f) * invScreen;
    clipPos.xy += ndcOffset * clipPos.w;

    // Push outline back by a Near/Far-invariant view-space depth offset linked to FOV-normalized distance
    // and actual world-space extrusion width, preventing internal folds from poking through at any distance.
    //   Perspective:  z_ndc(z) = -P22 + P23 / z  =>  deltaClipZ = -P23 * dz / (z + dz)
    //   Orthographic: z_clip(z) = -P22 * z + P23 =>  deltaClipZ = -P22 * dz
    if (zOffsetScale > 1e-5f)
    {
        float deltaClipZ;
        if (unity_OrthoParams.w < 0.5f)
        {
            float worldExtrudeMeters = (geoWidthPx * 2.0f * invScreen.y) * (eyeDepth / projY);
            float pushMeters = zOffsetScale * max(0.04f * clamp(effDist, 0.35f, 4.0f), worldExtrudeMeters * 3.5f);
            deltaClipZ = -projMatrix[2][3] * (pushMeters * rcp(eyeDepth + pushMeters));
        }
        else
        {
            float orthoHeight = max(abs(unity_OrthoParams.y), 0.1f);
            float worldExtrudeMeters = (geoWidthPx * invScreen.y) * orthoHeight;
            float pushMeters = zOffsetScale * max(0.05f, worldExtrudeMeters * 3.5f);
            deltaClipZ = -projMatrix[2][2] * pushMeters;
        }

    #if UNITY_REVERSED_Z
        clipPos.z = max(clipPos.z + deltaClipZ, 0.0f);
    #else
        clipPos.z = min(clipPos.z + deltaClipZ, clipPos.w);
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
    float subPixelCoverage = 1.0f;
    VividToonExtrudeClipPosition(posCS, normalWS, UNITY_MATRIX_VP, _ProjMatrix, effectiveWidthPx, effectiveZOffset, subPixelCoverage);

    output.positionCS = posCS;
    output.positionWS = posWS;
    output.uv0AndCoverage = float3(input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw, subPixelCoverage);

#if defined(VIVID_TOON_OUTLINE_MOTION_VECTORS)
    float unusedCoverage = 1.0f;
    float4 currWorldMotion = mul(UNITY_MATRIX_M, input.positionOS);
    float4 currCSNoJitter = mul(_NonJitteredViewProjMatrix, currWorldMotion);
    VividToonExtrudeClipPosition(currCSNoJitter, normalWS, _NonJitteredViewProjMatrix, _ProjMatrix, effectiveWidthPx, effectiveZOffset, unusedCoverage);

    float4 prevPosOS = unity_MotionVectorsParams.x == 1.0f
        ? float4(input.previousPosOS, 1.0f)
        : input.positionOS;
    float4 prevWorldMotion = mul(UNITY_PREV_MATRIX_M, prevPosOS);
    float3 prevNormalWS = SafeNormalize(mul((float3x3)UNITY_PREV_MATRIX_M, smoothNormalOS));
    float4 prevCSNoJitter = mul(_PrevViewProjMatrix, prevWorldMotion);
    VividToonExtrudeClipPosition(prevCSNoJitter, prevNormalWS, _PrevViewProjMatrix, _PrevProjMatrix, effectiveWidthPx, effectiveZOffset, unusedCoverage);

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

    float2 uv0 = input.uv0AndCoverage.xy;
    float subPixelCoverage = saturate(input.uv0AndCoverage.z);

    float4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv0) * _BaseColor;
#if defined(_ALPHATEST_ON)
    clip(baseSample.a - _Cutoff);
#else
    if (_AlphaClip > 0.5f)
        clip(baseSample.a - _Cutoff);
#endif

    // Darkened, hue-preserved base albedo blended with explicit _OutlineColor avoids harsh pure-black outlines.
    float3 darkenedBase = pow(saturate(baseSample.rgb), 1.6f) * 0.42f;
    float3 outlineLinear = lerp(_OutlineColor.rgb, darkenedBase * _OutlineColor.rgb, saturate(_OutlineColorBlend));

    // Sub-pixel far-distance softening: when target width falls below minRasterPx, blend contrast smoothly
    // toward softened base albedo to emulate sub-pixel AA coverage without breaking opaque MRT MotionVectors.
    float farSoftenStrength = _ToonOutlineDistanceParams0.y > 1e-4f
        ? saturate(_ToonOutlineDistanceParams1.w)
        : 0.85f;
    float effectiveCoverage = lerp(1.0f, subPixelCoverage, farSoftenStrength);
    if (effectiveCoverage < 0.999f)
    {
        float3 softenedBase = max(baseSample.rgb, 0.04f.xxx) * 0.72f;
        outlineLinear = lerp(softenedBase, outlineLinear, effectiveCoverage);
    }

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
