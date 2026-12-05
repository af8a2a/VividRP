using System;
using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// Keyframe describing post-processing and atmosphere parameters at a specific hour [0..24)
    /// for <see cref="VividTimeOfDayController"/>.
    /// </summary>
    [Serializable]
    public struct VividTimeOfDayKeyframe
    {
        [Tooltip("Label for readability in Inspector.")]
        public string label;

        [Range(0f, 24f)]
        public float hour;

        [Header("Auto Exposure")]
        [Tooltip("Exposure compensation in EV stops.")]
        public float exposureCompensation;

        [Tooltip("Lower EV100 clamp. Raise at dusk/night to prevent auto-exposure from turning night into fake daytime.")]
        [Range(-10f, 10f)]
        public float minEV100;

        [Tooltip("Upper EV100 clamp.")]
        [Range(0f, 20f)]
        public float maxEV100;

        [Tooltip("Histogram lower/upper percentiles (x=low%, y=high%).")]
        public Vector2 histogramPercent;

        [Header("Local Exposure (Fusion)")]
        [Range(0f, 1f)]
        public float highlightContrastScale;

        [Range(0f, 1f)]
        public float shadowContrastScale;

        [Range(0f, 2f)]
        public float detailStrength;

        [Range(-2f, 2f)]
        public float middleGreyBias;

        [Header("Atmosphere & Sky")]
        [Range(-4f, 6f)]
        public float skyExposure;

        [Range(0.001f, 0.1f)]
        public float aerosolDensity;

        public Color horizonTint;
        public Color zenithTint;

        [Header("Color Grading & Bloom")]
        [Range(-100f, 100f)]
        public float whiteBalanceTemperature;

        [Range(-100f, 100f)]
        public float whiteBalanceTint;

        [Range(-50f, 50f)]
        public float contrast;

        [Range(-50f, 50f)]
        public float saturation;

        [Min(0f)]
        public float bloomIntensity;

        [Min(0f)]
        public float bloomThreshold;

        [Range(0f, 1f)]
        public float bloomScatter;

        public static VividTimeOfDayKeyframe Lerp(in VividTimeOfDayKeyframe a, in VividTimeOfDayKeyframe b, float t)
        {
            return new VividTimeOfDayKeyframe
            {
                hour = Mathf.Lerp(a.hour, b.hour, t),
                exposureCompensation = Mathf.Lerp(a.exposureCompensation, b.exposureCompensation, t),
                minEV100 = Mathf.Lerp(a.minEV100, b.minEV100, t),
                maxEV100 = Mathf.Lerp(a.maxEV100, b.maxEV100, t),
                histogramPercent = Vector2.Lerp(a.histogramPercent, b.histogramPercent, t),
                highlightContrastScale = Mathf.Lerp(a.highlightContrastScale, b.highlightContrastScale, t),
                shadowContrastScale = Mathf.Lerp(a.shadowContrastScale, b.shadowContrastScale, t),
                detailStrength = Mathf.Lerp(a.detailStrength, b.detailStrength, t),
                middleGreyBias = Mathf.Lerp(a.middleGreyBias, b.middleGreyBias, t),
                skyExposure = Mathf.Lerp(a.skyExposure, b.skyExposure, t),
                aerosolDensity = Mathf.Lerp(a.aerosolDensity, b.aerosolDensity, t),
                horizonTint = Color.Lerp(a.horizonTint, b.horizonTint, t),
                zenithTint = Color.Lerp(a.zenithTint, b.zenithTint, t),
                whiteBalanceTemperature = Mathf.Lerp(a.whiteBalanceTemperature, b.whiteBalanceTemperature, t),
                whiteBalanceTint = Mathf.Lerp(a.whiteBalanceTint, b.whiteBalanceTint, t),
                contrast = Mathf.Lerp(a.contrast, b.contrast, t),
                saturation = Mathf.Lerp(a.saturation, b.saturation, t),
                bloomIntensity = Mathf.Lerp(a.bloomIntensity, b.bloomIntensity, t),
                bloomThreshold = Mathf.Lerp(a.bloomThreshold, b.bloomThreshold, t),
                bloomScatter = Mathf.Lerp(a.bloomScatter, b.bloomScatter, t),
            };
        }

        public static VividTimeOfDayKeyframe[] CreateDefaultKeyframes()
        {
            return new[]
            {
                new VividTimeOfDayKeyframe
                {
                    label = "Midnight",
                    hour = 0.0f,
                    exposureCompensation = -1.25f,
                    minEV100 = 0.6f,
                    maxEV100 = 20f,
                    histogramPercent = new Vector2(18f, 92f),
                    highlightContrastScale = 0.62f,
                    shadowContrastScale = 0.66f,
                    detailStrength = 1.0f,
                    middleGreyBias = -0.15f,
                    skyExposure = -0.35f,
                    aerosolDensity = 0.014f,
                    horizonTint = new Color(0.32f, 0.44f, 0.78f, 1f),
                    zenithTint = new Color(0.14f, 0.22f, 0.48f, 1f),
                    whiteBalanceTemperature = -12f,
                    whiteBalanceTint = 2f,
                    contrast = 6f,
                    saturation = -10f,
                    bloomIntensity = 0.24f,
                    bloomThreshold = 0.85f,
                    bloomScatter = 0.72f,
                },
                new VividTimeOfDayKeyframe
                {
                    label = "Late Night",
                    hour = 4.25f,
                    exposureCompensation = -1.20f,
                    minEV100 = 0.55f,
                    maxEV100 = 20f,
                    histogramPercent = new Vector2(18f, 92f),
                    highlightContrastScale = 0.60f,
                    shadowContrastScale = 0.66f,
                    detailStrength = 1.0f,
                    middleGreyBias = -0.14f,
                    skyExposure = -0.30f,
                    aerosolDensity = 0.014f,
                    horizonTint = new Color(0.36f, 0.48f, 0.80f, 1f),
                    zenithTint = new Color(0.18f, 0.26f, 0.52f, 1f),
                    whiteBalanceTemperature = -11f,
                    whiteBalanceTint = 2f,
                    contrast = 6f,
                    saturation = -9f,
                    bloomIntensity = 0.23f,
                    bloomThreshold = 0.85f,
                    bloomScatter = 0.72f,
                },
                new VividTimeOfDayKeyframe
                {
                    label = "Pre-Dawn",
                    hour = 5.25f,
                    exposureCompensation = -1.00f,
                    minEV100 = 0.15f,
                    maxEV100 = 20f,
                    histogramPercent = new Vector2(16f, 94f),
                    highlightContrastScale = 0.50f,
                    shadowContrastScale = 0.62f,
                    detailStrength = 1.02f,
                    middleGreyBias = -0.08f,
                    skyExposure = 0.10f,
                    aerosolDensity = 0.014f,
                    horizonTint = new Color(0.92f, 0.92f, 0.98f, 1f),
                    zenithTint = new Color(0.68f, 0.78f, 0.98f, 1f),
                    whiteBalanceTemperature = -6f,
                    whiteBalanceTint = 2f,
                    contrast = 4f,
                    saturation = -3f,
                    bloomIntensity = 0.18f,
                    bloomThreshold = 0.95f,
                    bloomScatter = 0.70f,
                },
                new VividTimeOfDayKeyframe
                {
                    label = "Sunrise",
                    hour = 6.0f,
                    exposureCompensation = -0.82f,
                    minEV100 = -0.85f,
                    maxEV100 = 20f,
                    histogramPercent = new Vector2(15f, 95f),
                    highlightContrastScale = 0.40f,
                    shadowContrastScale = 0.58f,
                    detailStrength = 1.03f,
                    middleGreyBias = -0.03f,
                    skyExposure = -0.05f,
                    aerosolDensity = 0.013f,
                    horizonTint = new Color(1.00f, 0.98f, 0.96f, 1f),
                    zenithTint = new Color(0.92f, 0.96f, 1.00f, 1f),
                    whiteBalanceTemperature = 0f,
                    whiteBalanceTint = 1f,
                    contrast = 3f,
                    saturation = 0f,
                    bloomIntensity = 0.15f,
                    bloomThreshold = 1.05f,
                    bloomScatter = 0.69f,
                },
                new VividTimeOfDayKeyframe
                {
                    label = "Dawn",
                    hour = 6.75f,
                    exposureCompensation = -0.68f,
                    minEV100 = -2.60f,
                    maxEV100 = 20f,
                    histogramPercent = new Vector2(15f, 96f),
                    highlightContrastScale = 0.32f,
                    shadowContrastScale = 0.56f,
                    detailStrength = 1.03f,
                    middleGreyBias = 0.0f,
                    skyExposure = -0.10f,
                    aerosolDensity = 0.013f,
                    horizonTint = new Color(1.00f, 0.98f, 0.96f, 1f),
                    zenithTint = new Color(0.96f, 0.98f, 1.00f, 1f),
                    whiteBalanceTemperature = 2f,
                    whiteBalanceTint = 0f,
                    contrast = 2f,
                    saturation = 1f,
                    bloomIntensity = 0.12f,
                    bloomThreshold = 1.15f,
                    bloomScatter = 0.67f,
                },
                new VividTimeOfDayKeyframe
                {
                    label = "Morning",
                    hour = 9.5f,
                    exposureCompensation = -0.58f,
                    minEV100 = -8.0f,
                    maxEV100 = 20f,
                    histogramPercent = new Vector2(15f, 97f),
                    highlightContrastScale = 0.28f,
                    shadowContrastScale = 0.60f,
                    detailStrength = 1.0f,
                    middleGreyBias = 0.0f,
                    skyExposure = 0.0f,
                    aerosolDensity = 0.014f,
                    horizonTint = Color.white,
                    zenithTint = Color.white,
                    whiteBalanceTemperature = 2f,
                    whiteBalanceTint = 0f,
                    contrast = 1f,
                    saturation = 1f,
                    bloomIntensity = 0.09f,
                    bloomThreshold = 1.25f,
                    bloomScatter = 0.65f,
                },
                new VividTimeOfDayKeyframe
                {
                    label = "Noon",
                    hour = 13.0f,
                    exposureCompensation = -0.70f,
                    minEV100 = -10.0f,
                    maxEV100 = 20f,
                    histogramPercent = new Vector2(15f, 97f),
                    highlightContrastScale = 0.25f,
                    shadowContrastScale = 0.60f,
                    detailStrength = 1.0f,
                    middleGreyBias = 0.0f,
                    skyExposure = 0.0f,
                    aerosolDensity = 0.0119f,
                    horizonTint = Color.white,
                    zenithTint = Color.white,
                    whiteBalanceTemperature = 0f,
                    whiteBalanceTint = 0f,
                    contrast = 0f,
                    saturation = 0f,
                    bloomIntensity = 0.07f,
                    bloomThreshold = 1.35f,
                    bloomScatter = 0.65f,
                },
                new VividTimeOfDayKeyframe
                {
                    label = "Golden Hour",
                    hour = 17.25f,
                    exposureCompensation = -0.62f,
                    minEV100 = -4.0f,
                    maxEV100 = 20f,
                    histogramPercent = new Vector2(15f, 96f),
                    highlightContrastScale = 0.30f,
                    shadowContrastScale = 0.54f,
                    detailStrength = 1.03f,
                    middleGreyBias = 0.0f,
                    skyExposure = -0.05f,
                    aerosolDensity = 0.015f,
                    horizonTint = new Color(1.00f, 0.97f, 0.94f, 1f),
                    zenithTint = new Color(0.94f, 0.97f, 1.00f, 1f),
                    whiteBalanceTemperature = 3f,
                    whiteBalanceTint = 1f,
                    contrast = 2f,
                    saturation = 2f,
                    bloomIntensity = 0.13f,
                    bloomThreshold = 1.10f,
                    bloomScatter = 0.68f,
                },
                new VividTimeOfDayKeyframe
                {
                    label = "Dusk",
                    hour = 18.75f,
                    exposureCompensation = -0.92f,
                    minEV100 = -0.10f,
                    maxEV100 = 20f,
                    histogramPercent = new Vector2(16f, 94f),
                    highlightContrastScale = 0.50f,
                    shadowContrastScale = 0.62f,
                    detailStrength = 1.02f,
                    middleGreyBias = -0.08f,
                    skyExposure = 0.10f,
                    aerosolDensity = 0.014f,
                    horizonTint = new Color(0.98f, 0.94f, 0.96f, 1f),
                    zenithTint = new Color(0.68f, 0.78f, 0.98f, 1f),
                    whiteBalanceTemperature = -3f,
                    whiteBalanceTint = 2f,
                    contrast = 4f,
                    saturation = -2f,
                    bloomIntensity = 0.20f,
                    bloomThreshold = 0.95f,
                    bloomScatter = 0.70f,
                },
                new VividTimeOfDayKeyframe
                {
                    label = "Night",
                    hour = 21.0f,
                    exposureCompensation = -1.20f,
                    minEV100 = 0.6f,
                    maxEV100 = 20f,
                    histogramPercent = new Vector2(18f, 92f),
                    highlightContrastScale = 0.62f,
                    shadowContrastScale = 0.66f,
                    detailStrength = 1.0f,
                    middleGreyBias = -0.15f,
                    skyExposure = -0.35f,
                    aerosolDensity = 0.014f,
                    horizonTint = new Color(0.32f, 0.44f, 0.78f, 1f),
                    zenithTint = new Color(0.14f, 0.22f, 0.48f, 1f),
                    whiteBalanceTemperature = -12f,
                    whiteBalanceTint = 2f,
                    contrast = 6f,
                    saturation = -10f,
                    bloomIntensity = 0.24f,
                    bloomThreshold = 0.85f,
                    bloomScatter = 0.72f,
                },
            };
        }
    }

    /// <summary>
    /// Reusable 24-hour Time-of-Day preset asset shared across scenes using
    /// <see cref="VividTimeOfDayController"/>.
    /// </summary>
    [CreateAssetMenu(menuName = "VividRP/Time Of Day Profile", fileName = "VividTimeOfDayProfile")]
    public sealed class VividTimeOfDayProfile : ScriptableObject
    {
        [Tooltip("24-hour keyframe table (evaluated with circular C1 smoothstep interpolation).")]
        public VividTimeOfDayKeyframe[] keyframes = VividTimeOfDayKeyframe.CreateDefaultKeyframes();

        private void Reset()
        {
            keyframes = VividTimeOfDayKeyframe.CreateDefaultKeyframes();
        }
    }
}
