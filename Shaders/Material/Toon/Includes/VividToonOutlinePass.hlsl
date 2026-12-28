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
//   _OutlineColor, _OutlineLitColor, _OutlineLightInfluence,
//   _OutlineWidth, _OutlineZOffset, _OutlineColorBlend, _OutlineDistanceScale
//   _OutlineThinLineWidth when VIVID_TOON_THIN_OUTLINE is defined
// and TEXTURE2D(_BaseMap); SAMPLER(sampler_BaseMap);

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonLine.hlsl"
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/VividLightFetch.hlsl"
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
    float4 positionWSAndOpacity       : TEXCOORD0;
    float4 uv0AndCoverage             : TEXCOORD1; // uv, distance coverage, authored width
    float4 outlineLightMod            : TEXCOORD5; // xyz = main-light radiance mod, w = lit-side dual-tint factor
#if defined(VIVID_TOON_OUTLINE_MOTION_VECTORS)
    float4 positionCSNoJitter         : TEXCOORD2;
    float4 previousPositionCSNoJitter : TEXCOORD3;
    float  objectMoved                : TEXCOORD4;
#endif
    UNITY_VERTEX_INPUT_INSTANCE_ID
    UNITY_VERTEX_OUTPUT_STEREO
};

// GFL2-style directional dual-tint & main-light linkage evaluated once per vertex.
// Returns neutral (lightMod = 1, lightSide = 0) when _OutlineLightInfluence == 0 so legacy materials stay bit-exact.
float4 VividToonEvaluateOutlineLightMod(float3 smoothNormalWS)
{
    if (_OutlineLightInfluence <= 1e-4f)
        return float4(1.0f, 1.0f, 1.0f, 0.0f);

    float3 mainL = float3(0.35f, 0.80f, 0.48f);
    float3 mainLCol = 0.0f.xxx;
    bool foundMainLight = false;

    VividDirectionalLightRange dirLights = VividLight::Directionals();
    DirectionalLightData dl;
    uint di;
    [loop]
    while (dirLights.Next(dl, di))
    {
        if (dirLights.IsMain(di) || di == 0u)
        {
            mainL = SafeNormalize(dl.directionWS);
            mainLCol = max(dl.color, 0.0f.xxx);
            foundMainLight = true;
            if (dirLights.IsMain(di))
                break;
        }
    }

    if (!foundMainLight)
        return float4(1.0f, 1.0f, 1.0f, 0.0f);

    float3 clampedMainLCol = VividToonSoftClampRadiance(mainLCol, _ToonGlobalParams0.x);

    // Match GFL2 XZ-azimuthal light-side gradient (blended lightly with 3D NdotL for hats/shoulders).
    float3 nWS = SafeNormalize(smoothNormalWS);
    float2 nXZ = nWS.xz;
    float2 lXZ = mainL.xz;
    float nXZLenSq = dot(nXZ, nXZ);
    float lXZLenSq = dot(lXZ, lXZ);
    float dot3D = dot(nWS, mainL);
    float horizDot = (nXZLenSq > 1e-4f && lXZLenSq > 1e-4f)
        ? dot(nXZ * rsqrt(nXZLenSq), lXZ * rsqrt(lXZLenSq))
        : dot3D;
    float lightSide = saturate(lerp(dot3D, horizDot, 0.82f) * 0.5f + 0.5f);

    // Link outline radiance to soft-clamped main light color while preserving a crisp shadow-side anchor.
    float3 mainIrrad = clampedMainLCol * INV_PI;
    float3 litMod = clamp(mainIrrad * 1.18f + 0.40f.xxx, 0.55f.xxx, 1.45f.xxx);
    float3 shadowMod = clamp(mainIrrad * 0.28f + 0.72f.xxx, 0.68f.xxx, 1.00f.xxx);
    float3 lightMod = lerp(shadowMod, litMod, lightSide);
    return float4(lightMod, lightSide);
}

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
    out float2 coverage) // x = distance softening, y = close-up opacity
{
    coverage = 1.0f;
    if (widthPx <= 1e-5f)
        return;

    float eyeDepth = max(abs(clipPos.w), 0.05f);
    float projY = max(abs(projMatrix[1][1]), 1e-4f);
    float effDist, resScale, minRasterPx;
    float distScale = VividToonLineDistanceScale(eyeDepth, projY, _OutlineDistanceScale,
        effDist, resScale, minRasterPx);
    float2 screenSize = VividToonGetScreenDimensions();
    float2 invScreen = VividToonGetInvScreenSize();

    float authoredPx = widthPx * resScale;
    float targetWidthPx = authoredPx * distScale;

    // Preserve the existing distance fade independently of close-up raster coverage.
    float geoWidthPx = max(targetWidthPx, min(minRasterPx, authoredPx));
    coverage.x = saturate(targetWidthPx / max(geoWidthPx, 1e-4f));

#if defined(VIVID_TOON_THIN_OUTLINE)
    // Thin vertex-painted edges can miss every sample along a nearly vertical strand.
    // Widen only their raster footprint, in render pixels. Limit growth at a painted taper
    // so nearly invisible fragments do not claim a full pixel of depth and motion.
    float nearDist = VividToonInkNearDistance();
    float closeUpWeight = 1.0f - smoothstep(1.5f * nearDist, 2.25f * nearDist, effDist);
    float supportPx = min(_OutlineThinLineWidth, 8.0f * geoWidthPx);
    float rasterWidthPx = geoWidthPx + closeUpWeight * max(supportPx - geoWidthPx, 0.0f);
    // Preserve the painted ink weight. Let the close-up contrast boost grow with the
    // fraction of the footprint filled, keeping the finest tips translucent.
    float invRasterWidth = rcp(max(rasterWidthPx, 1e-6f));
    float fill = saturate(geoWidthPx * invRasterWidth);
    float inkWidthPx = lerp(min(authoredPx, geoWidthPx), geoWidthPx, fill);
    coverage.y = saturate(inkWidthPx * invRasterWidth);
    geoWidthPx = rasterWidthPx;
#endif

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
    float2 coverage;
    VividToonExtrudeClipPosition(posCS, normalWS, UNITY_MATRIX_VP, _ProjMatrix, effectiveWidthPx, effectiveZOffset, coverage);

    output.positionCS = posCS;
    output.positionWSAndOpacity = float4(posWS, coverage.y);
    output.uv0AndCoverage = float4(input.uv0 * _BaseMap_ST.xy + _BaseMap_ST.zw, coverage.x, effectiveWidthPx);
    output.outlineLightMod = VividToonEvaluateOutlineLightMod(normalWS);

#if defined(VIVID_TOON_OUTLINE_MOTION_VECTORS)
    float2 unusedCoverage;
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
#if defined(VIVID_TOON_OUTLINE_TSR_COVERAGE)
    float coverage      : SV_Target2;
#endif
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
    float opacity = saturate(input.positionWSAndOpacity.w);

    float4 baseSample = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv0) * _BaseColor;
    // A zero-width back face can still pass LEqual on a seam. Leave both depth and
    // motion vectors untouched there, independent of the distant line coverage.
    if (input.uv0AndCoverage.w <= 1e-5f)
        discard;
#if defined(_ALPHATEST_ON)
    clip(baseSample.a - _Cutoff);
#else
    if (_AlphaClip > 0.5f)
        clip(baseSample.a - _Cutoff);
#endif

    // Darkened, hue-preserved base albedo blended with explicit _OutlineColor avoids harsh pure-black outlines.
    float3 darkenedBase = pow(saturate(baseSample.rgb), 1.6f) * 0.42f;
    float3 baseOutlineLinear = lerp(_OutlineColor.rgb, darkenedBase * _OutlineColor.rgb, saturate(_OutlineColorBlend));
    float3 outlineLinear = baseOutlineLinear;

    float lightInfluence = saturate(_OutlineLightInfluence);
    if (lightInfluence > 1e-4f)
    {
        float lightSide = saturate(input.outlineLightMod.w);
        float3 dualTint = lerp(_OutlineColor.rgb, _OutlineLitColor.rgb, lightSide);
        float3 litDarkenedBase = lerp(darkenedBase, pow(saturate(baseSample.rgb), 1.15f) * 0.58f, lightSide);
        float3 litOutlineLinear = lerp(dualTint, litDarkenedBase * dualTint, saturate(_OutlineColorBlend))
            * input.outlineLightMod.xyz;
        outlineLinear = lerp(baseOutlineLinear, litOutlineLinear, lightInfluence);
    }

    // Sub-pixel far-distance softening: when target width falls below minRasterPx, blend contrast smoothly
    // toward softened base albedo to emulate sub-pixel AA coverage without breaking opaque MRT MotionVectors.
    float farSoftenStrength = _ToonOutlineDistanceParams0.y > 1e-4f
        ? saturate(_ToonOutlineDistanceParams1.w)
        : 0.85f;
    float effectiveCoverage = lerp(1.0f, subPixelCoverage, farSoftenStrength);
#if defined(VIVID_TOON_OUTLINE_DEBUG)
    return float4(opacity * effectiveCoverage, 0.0f, 0.0f, 0.0f);
#else
    if (effectiveCoverage < 0.999f)
    {
        float3 softenedBase = max(baseSample.rgb, 0.04f.xxx) * 0.72f;
        outlineLinear = lerp(softenedBase, outlineLinear, effectiveCoverage);
    }

    outlineLinear *= VividToonGetOverrideTint().rgb;
    outlineLinear = VividToonApplyHitFlash(outlineLinear, VividToonGetDynamicParams().z);

    float3 preExposed = VividApplyPreExposure(max(outlineLinear, 0.0f.xxx));
    float4 envFog = VividEvaluateEnvironmentAerialPerspectiveAndFog(input.positionWSAndOpacity.xyz, input.positionCS.xy);
    preExposed = preExposed * envFog.a + envFog.rgb;

#if defined(VIVID_TOON_OUTLINE_MOTION_VECTORS)
    VividToonOutlineFragOutput fragOut;
    fragOut.color = float4(preExposed, opacity);
    float2 velocity = input.objectMoved > 0.0f
        ? EncodeMotionUVFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter)
        : EncodeCameraMotionUVFromCsPositions(input.positionCSNoJitter, input.previousPositionCSNoJitter);
    // Face ribbons can cross hull edges. Keep the same motion source on either
    // side of the crossing. Body and stocking outlines write full velocity.
    float writeVelocity = 1.0f;
#if defined(VIVID_TOON_SKIN_OUTLINE)
    writeVelocity = step(0.5f, _ToonSkinMode);
#endif
    fragOut.motionVector = float4(velocity, 0.0f, writeVelocity);
#if defined(VIVID_TOON_OUTLINE_TSR_COVERAGE)
    // Opacity is the fill fraction of the protected close-up footprint. Full-width,
    // distant and bypassed lines have unit fill. Ignore subpixel tracking roundoff.
    #if defined(VIVID_TOON_HAIR_OUTLINE)
        float speedPx = length(velocity * VividToonGetScreenDimensions());
        float thin = 1.0f - smoothstep(0.4f, 0.65f, input.uv0AndCoverage.w);
        float protectedLine = 1.0f - smoothstep(0.55f, 0.85f, opacity);
        fragOut.coverage = thin * protectedLine * smoothstep(0.003f, 0.012f, speedPx);
    #else
        fragOut.coverage = 0.0f;
    #endif
#endif
    return fragOut;
#else
    return float4(preExposed, opacity);
#endif
#endif
}

#endif // VIVIDRP_TOON_OUTLINE_PASS_INCLUDED
