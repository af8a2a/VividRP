using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.ToonCharacter
{
    /// <summary>
    /// Scene/camera Volume override controlling global stylized character shading,
    /// radiance soft-clamping (for PBR-scene coexistence), outline scaling,
    /// screen-space bang shadow strength, and hair-over-eye transparency.
    /// </summary>
    [Serializable]
    [VolumeComponentMenu("VividRP/Toon Character Rendering")]
    public sealed class VividToonRenderingVolume : VolumeComponent
    {
        [Tooltip("Master enable toggle for VividRP stylized character passes.")]
        public BoolParameter enableToonRendering = new(true);

        [Tooltip("Enable bang shadows. By default these use screen-space depth.")]
        public BoolParameter enableBangDepthShadow = new(true);

        [Tooltip("Draw world-space offset bangs into camera stencil, then re-shade the visible face. Hair Shadow X/Y are set on ToonBang.")]
        public BoolParameter useStencilBangShadow = new(false);

        [Tooltip("Enable inverted-hull toon outline pass.")]
        public BoolParameter enableOutline = new(true);

        [Tooltip("Enable hair-over-eye stencil overlay pass (eyebrow / eyelash / iris visibility through bangs).")]
        public BoolParameter enableEyeOverlay = new(true);

        [Header("Lighting & Exposure Protection")]
        [Tooltip("Hue-preserving soft-clamp ceiling for direct directional light radiance on toon characters (0 = unlimited).")]
        public MinFloatParameter maxDirectLuminance = new(2.5f, 0.0f);

        [Tooltip("Hue-preserving soft-clamp ceiling for accumulated clustered punctual/area lights on toon characters (0 = unlimited).")]
        public MinFloatParameter maxLocalLightLuminance = new(2.0f, 0.0f);

        [Tooltip("Minimum linear ambient luminance floor so characters do not crush to pitch black in dark interiors.")]
        public ClampedFloatParameter minAmbientFloor = new(0.08f, 0.0f, 1.0f);

        [Header("Stylized Features")]
        [Tooltip("Global multiplier applied to toon outline widths.")]
        public ClampedFloatParameter outlineGlobalScale = new(1.0f, 0.0f, 3.0f);

        [Header("Outline Distance Stability")]
        [Tooltip("FOV-normalized effective distance (meters at 60 deg vertical FOV) where near closeup outline scale caps.")]
        public ClampedFloatParameter outlineNearDistance = new(0.40f, 0.10f, 2.0f);

        [Tooltip("FOV-normalized reference distance (meters at 60 deg vertical FOV) where outline width scale equals 1.0.")]
        public ClampedFloatParameter outlineMidDistance = new(2.20f, 0.50f, 6.0f);

        [Tooltip("FOV-normalized far distance (meters at 60 deg vertical FOV) marking the end of the proportional decay band.")]
        public ClampedFloatParameter outlineFarDistance = new(8.50f, 2.50f, 40.0f);

        [Tooltip("Outline width multiplier at or closer than Outline Near Distance.")]
        public ClampedFloatParameter outlineNearScale = new(1.35f, 0.50f, 2.50f);

        [Tooltip("Target outline width multiplier at Outline Far Distance (continues inverse-distance decay beyond).")]
        public ClampedFloatParameter outlineFarScale = new(0.22f, 0.05f, 1.0f);

        [Tooltip("Reference vertical resolution (pixels) used to keep outline proportion consistent across 720p/1080p/4K viewports.")]
        public ClampedFloatParameter outlineReferenceHeight = new(1080.0f, 360.0f, 2160.0f);

        [Tooltip("Minimum geometric outline width in physical screen pixels to prevent sub-pixel rasterization breakup/flicker.")]
        public ClampedFloatParameter outlineMinRasterWidthPx = new(0.72f, 0.25f, 1.50f);

        [Tooltip("Sub-pixel color softening strength when target width drops below Min Raster Width (prevents distant black blobs).")]
        public ClampedFloatParameter outlineFarSoftenStrength = new(0.85f, 0.0f, 1.0f);

        [Tooltip("Global multiplier applied to toon rim light intensity.")]
        public ClampedFloatParameter rimGlobalScale = new(1.0f, 0.0f, 3.0f);

        [Tooltip("Strength multiplier for screen-space bang shadows. In stencil mode, zero disables both stencil bang shadow passes and any positive value enables full shadow.")]
        public ClampedFloatParameter bangShadowGlobalStrength = new(1.0f, 0.0f, 1.5f);

        [Tooltip("Global opacity multiplier for hair-over-eye overlay rendering.")]
        public ClampedFloatParameter eyeOverlayGlobalAlpha = new(1.0f, 0.0f, 1.5f);

        [Tooltip("Maximum linear view-space depth gap (meters) between bangs and eye/brow to allow overlay transparency. Prevents character A's bangs from revealing character B's eyes.")]
        public ClampedFloatParameter eyeOverlayMaxDepthGapMeters = new(0.16f, 0.02f, 0.60f);

        public static VividToonRenderingVolume GetActive()
        {
            if (!VolumeManager.instance.isInitialized)
                return null;

            return VolumeManager.instance.stack?.GetComponent<VividToonRenderingVolume>();
        }

        public static void ResolveGlobalParameters(
            out bool toonEnabled,
            out bool bangDepthEnabled,
            out bool outlineEnabled,
            out bool eyeOverlayEnabled,
            out Vector4 globalParams0,
            out Vector4 globalParams1)
        {
            var volume = GetActive();
            if (volume == null)
            {
                toonEnabled = true;
                bangDepthEnabled = true;
                outlineEnabled = true;
                eyeOverlayEnabled = true;
                globalParams0 = new Vector4(2.5f, 0.08f, 1.0f, 1.0f);
                globalParams1 = new Vector4(1.0f, 1.0f, 0.16f, 2.0f);
                return;
            }

            toonEnabled = volume.enableToonRendering.value;
            bangDepthEnabled = toonEnabled && volume.enableBangDepthShadow.value;
            outlineEnabled = toonEnabled && volume.enableOutline.value;
            eyeOverlayEnabled = toonEnabled && volume.enableEyeOverlay.value;

            globalParams0 = new Vector4(
                Mathf.Max(0.0f, volume.maxDirectLuminance.value),
                Mathf.Clamp01(volume.minAmbientFloor.value),
                Mathf.Max(0.0f, volume.outlineGlobalScale.value),
                Mathf.Max(0.0f, volume.rimGlobalScale.value));

            globalParams1 = new Vector4(
                Mathf.Max(0.0f, volume.bangShadowGlobalStrength.value),
                Mathf.Max(0.0f, volume.eyeOverlayGlobalAlpha.value),
                Mathf.Clamp(volume.eyeOverlayMaxDepthGapMeters.value, 0.02f, 0.60f),
                Mathf.Max(0.0f, volume.maxLocalLightLuminance.value));
        }

        public static void ResolveOutlineDistanceParameters(
            out Vector4 outlineDistanceParams0,
            out Vector4 outlineDistanceParams1)
        {
            var volume = GetActive();
            if (volume == null)
            {
                outlineDistanceParams0 = new Vector4(0.40f, 2.20f, 8.50f, 1080.0f);
                outlineDistanceParams1 = new Vector4(1.35f, 0.22f, 0.72f, 0.85f);
                return;
            }

            float nearDist = Mathf.Max(0.10f, volume.outlineNearDistance.value);
            float midDist = Mathf.Max(nearDist + 0.10f, volume.outlineMidDistance.value);
            float farDist = Mathf.Max(midDist + 0.25f, volume.outlineFarDistance.value);
            float refHeight = Mathf.Max(360.0f, volume.outlineReferenceHeight.value);

            outlineDistanceParams0 = new Vector4(nearDist, midDist, farDist, refHeight);
            outlineDistanceParams1 = new Vector4(
                Mathf.Clamp(volume.outlineNearScale.value, 0.50f, 2.50f),
                Mathf.Clamp(volume.outlineFarScale.value, 0.05f, 1.0f),
                Mathf.Clamp(volume.outlineMinRasterWidthPx.value, 0.25f, 1.50f),
                Mathf.Clamp01(volume.outlineFarSoftenStrength.value));
        }
    }
}
