#ifndef VIVIDRP_TOON_LINE_INCLUDED
#define VIVIDRP_TOON_LINE_INCLUDED

#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonCommon.hlsl"

// Scoped to the two toon renderer lists of the TSR debug reference. Zero in normal rendering.
float _VividToonHullOnly;

// Shared by the hull and surface ink. The raster floor applies only to extruded geometry.
float VividToonLineDistanceScale(
    float eyeDepth, float projY, float distanceScale,
    out float effDist, out float resScale, out float minRasterPx)
{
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
    minRasterPx = max(distP1.z, 0.25f);

    // FOV-normalized effective distance (meters at 60 deg vertical FOV, tan(30 deg) = 0.57735027).
    // Equal apparent character screen height produces identical effDist across SceneView, Game View, and FOV zoom.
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

    // Exponent-based distanceScale keeps 0 = constant-px and >0 free of a hard far floor.
    float distScale = pow(max(baseCurveScale, 1e-4f), saturate(distanceScale));

    resScale = max(VividToonGetScreenDimensions().y / refHeight, 0.45f);
    return distScale;
}

// The hull always follows COLOR.r. Existing surface accents and ribbons opt in separately.
float VividToonInkWidthMask(float vertexRed, float influence)
{
    return lerp(1.0f, saturate(vertexRed), saturate(influence));
}

float VividToonInkNearDistance()
{
    return _ToonOutlineDistanceParams0.y > 1e-4f
        ? max(_ToonOutlineDistanceParams0.x, 0.10f) : 0.40f;
}

// End close-up adjustments before the distant ink becomes subpixel.
float VividToonInkCloseupWeight(float effDist)
{
    float nearDist = VividToonInkNearDistance();
    return 1.0f - smoothstep(nearDist, 1.5f * nearDist, effDist);
}

// Additional perspective falloff for thin accents. Keep full pressure up to the volume's
// near distance. The quadratic knee matches the zero slope there and tends to 1/d.
float VividToonInkDistanceScale(float effDist, float falloff)
{
    float excess = max(effDist / VividToonInkNearDistance() - 1.0f, 0.0f);
    float knee = excess * excess / (excess + 0.15f);
    return rcp(1.0f + max(falloff, 0.0f) * knee);
}

// Use the actual vertical render scale, including dynamic resolution.
float VividToonInkUpscaleWeight()
{
    return smoothstep(1.0f, 5.0f / 3.0f, _ScreenParams.y * _ScreenSize.w);
}

// Integral of the unit-area triangular filter on [-1, 1].
float VividToonInkTentIntegral(float x)
{
    float t = saturate(1.0f - abs(x));
    float tail = 0.5f * t * t;
    return x < 0.0f ? tail : 1.0f - tail;
}

float VividToonInkTentCoverage(float d, float width, float invRadius)
{
    // Scale both limits so changing the footprint preserves stripe area.
    float halfWidth = max(width, 0.0f) * 0.5f;
    return VividToonInkTentIntegral((d + halfWidth) * invRadius)
         - VividToonInkTentIntegral((d - halfWidth) * invRadius);
}

// Box-filter a stripe in signed pixel space. A 0.25 px stroke can cover at most 1/4 of a pixel.
float VividToonStripeCoverage(float distancePx, float widthPx)
{
    float halfWidth = max(0.0f, widthPx) * 0.5f;
    return saturate(0.5f + halfWidth - distancePx) - saturate(0.5f - halfWidth - distancePx);
}

#endif
