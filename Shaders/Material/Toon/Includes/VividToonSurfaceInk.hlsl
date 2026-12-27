#ifndef VIVIDRP_TOON_SURFACE_INK_INCLUDED
#define VIVIDRP_TOON_SURFACE_INK_INCLUDED

#if defined(_TOON_SURFACE_INK)
#include "Packages/com.vivid.render-pipelines/Shaders/Core/Public/Toon/VividToonLine.hlsl"

TEXTURE2D(_InkProfile);
SAMPLER(sampler_InkProfile);

// UV5: rest arc length [0,1] (extend past both ends), signed transverse coordinate,
// pressure multiplier (zero on unmarked islands), flow. Never use the hull's raster floor.
float4 VividToonPrepareInk(float4 ink, float clipW, out float effDist)
{
    float resolution, minRasterPx;
    float distanceScale = VividToonLineDistanceScale(
        max(abs(clipW), 0.05f), max(abs(_ProjMatrix[1][1]), 1e-4f),
        _OutlineDistanceScale, effDist, resolution, minRasterPx);
    ink.z *= _InkWidth * resolution * distanceScale * VividToonInkDistanceScale(effDist, _InkDistanceFalloff);
    return ink;
}

float4 VividToonPrepareInk(float4 ink, float clipW)
{
    float effDist;
    return VividToonPrepareInk(ink, clipW, effDist);
}

float4 VividToonEvaluateInk(float4 ink, float vertexRed, float4 motion, float slide)
{
    // Differentiate before abs, clamping, or discarding empty triangles. Signed distances
    // interpolate through the centre, including when the entire stroke is subpixel.
    float2 dx = ddx(ink.xy);
    float2 dy = ddy(ink.xy);
    float dGrad = length(float2(dx.y, dy.y));
    float sGrad = length(float2(dx.x, dy.x));
    float s = saturate(ink.x);
    // Widen the mip footprint along the stroke to stabilize dry transitions.
    // Preserve the authored arc, taper and the visibility test's true derivative.
    float footprint = 1.0f + slide;
    float3 profile = SAMPLE_TEXTURE2D_GRAD(_InkProfile, sampler_InkProfile,
        float2(s, 0.5f), float2(dx.x * footprint, 0.0f), float2(dy.x * footprint, 0.0f)).rgb;
    float pressure = smoothstep(0.0f, max(_InkTaperStart, 1e-4f), s)
                   * smoothstep(0.0f, max(_InkTaperEnd, 1e-4f), 1.0f - s);
    float width = ink.z * profile.r * pressure
                * max(_ToonGlobalParams0.z, 0.0f) * max(VividToonGetDynamicParams().x, 0.0f);
    // Interpolate pressure and COLOR.r independently. Keep the dry mask and centreline untouched.
    float widthMask = VividToonInkWidthMask(vertexRed, _InkVertexWidth);
    width *= widthMask;

    // The wider brush sample picks up ink from the shoulders of a dry gap.
    // Reduce the extra ink while preserving the wider low-flow filter.
    float dry = lerp(1.0f, profile.b, _InkDryness);
    float upscale = VividToonInkUpscaleWeight();
    float weak = upscale * (1.0f - smoothstep(0.2f, 0.4f, dry));
    dry *= 1.0f + (0.35f - 0.04f * slide) * motion.z * weak;
    motion.w = lerp(motion.w, 1.0f / 1.35f, weak);

    // On thin painted strands, changing the footprint as the tip swings through
    // a dry gap modulates the apparent width. Keep a near-unit tent and less lead.
    float thin = upscale * (1.0f - smoothstep(0.44f, 0.56f, widthMask));
    motion.w = lerp(motion.w, 1.0f / 0.98f, thin);
    motion.xy *= 1.0f - 0.2f * thin;
    // Recover faint ink while balancing the stronger edge contrast on solid strokes.
    // Multiplicative compensation keeps empty gaps transparent.
    float recovery = 0.25f * (1.0f - smoothstep(0.3f, 0.95f, dry)) - 0.02f;
    dry *= 1.0f + motion.z * thin * recovery;

    // Apply the lead across the stroke only. Never move the brush along its arc.
    float d = (ink.y - dot(float2(dx.y, dy.y), motion.xy)) / max(dGrad, 1e-8f);
    float coverage = VividToonStripeCoverage(d, width);
    if (motion.z > 0.0f && width > 0.0f)
    {
        float filtered = VividToonInkTentCoverage(d, width, motion.w);
        // Restore at most 0.0475 coverage on thin strokes, 1/32 elsewhere.
        filtered += lerp(0.125f, 0.19f, thin) * filtered * (1.0f - filtered);
        coverage = lerp(coverage, filtered, motion.z);
    }
    // Suppress collapsed charts and strokes shorter than a few pixels at grazing angles.
    float visible = step(1e-8f, dGrad) * (1.0f - smoothstep(0.125f, 0.5f, sGrad));
    float flow = profile.g * dry * ink.w;
    return float4(_InkColor.rgb, saturate(_InkColor.a * coverage * visible * flow) * (1.0f - _VividToonHullOnly));
}

#endif

#endif
