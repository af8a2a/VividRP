using System;
using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// Value-type snapshot of a complete ocean sea-state (FFT spectrum, water optics,
    /// atmosphere/lighting, global wind, spray, and underwater scattering) for zero-GC
    /// continuous interpolation between calm seas and Beaufort 9-10 storms.
    /// </summary>
    [Serializable]
    public struct VividOceanSeaStateData
    {
        [Header("JONSWAP / TMA FFT Spectrum")]
        [Range(1.5f, 32.0f)] public float windSpeed;
        [Range(0.0f, 360.0f)] public float windDirectionDegrees;
        [Range(10.0f, 800.0f)] public float fetchKilometers;
        [Range(0.0f, 1.0f)] public float swell;
        [Range(0.0f, 1.0f)] public float spreadBlend;
        [Range(0.2f, 2.5f)] public float amplitudeScale;
        [Range(0.0f, 2.2f)] public float choppiness;
        [Range(-0.5f, 1.0f)] public float foamBias;
        [Range(0.0f, 1.5f)] public float stormIntensity;
        [Range(0.0f, 2.0f)] public float stormCrestJadeGlow;

        [Header("Ocean Surface Material Optics")]
        public Color deepScatterColor;
        public Color shallowColor;
        public Color absorptionColor;
        public Color scatterColor;
        public Color crestScatterColor;
        [Range(0.2f, 2.5f)] public float waveHeightScale;
        [Range(0.0f, 2.0f)] public float waveChoppiness;
        [Range(0.0f, 1.0f)] public float glitterStrength;
        [Range(0.0f, 2.0f)] public float reflectionIntensity;
        [Range(0.0f, 2.5f)] public float whitecapIntensity;

        [Header("Atmosphere, Sun, Fog & Wind")]
        public Color lightColor;
        [Range(0.2f, 10.0f)] public float lightIntensity;
        [Range(4.0f, 80.0f)] public float lightElevationDegrees;
        [ColorUsage(false, true)] public Color skyLuminanceFactor;
        [ColorUsage(false, true)] public Color skyAndAerialLuminanceFactor;
        [Range(0.0f, 0.5f)] public float fogDensity;
        [ColorUsage(false, true)] public Color fogInscatteringColor;
        [Range(0.0f, 35.0f)] public float globalWindSpeed;
        [Range(0.0f, 12.0f)] public float globalWindGustStrength;
        [Range(0.0f, 2000.0f)] public float rainEmissionRate;

        [Header("GPU Spray & Underwater Optics")]
        [Range(0.0f, 3.0f)] public float sprayGlobalIntensity;
        [Range(0.0f, 3.0f)] public float sprayCrestRate;
        [Range(0.05f, 1.5f)] public float sprayOpacity;
        public Color underwaterScatterColor;
        public Color underwaterDeepColor;
        [Range(0.1f, 3.0f)] public float underwaterAbsorptionScale;
        [Range(0.0f, 3.0f)] public float underwaterCausticsStrength;
        [Range(0.0f, 3.0f)] public float underwaterGodRayIntensity;

        public static VividOceanSeaStateData CreateCalmTradeWindDefault()
        {
            return new VividOceanSeaStateData
            {
                windSpeed = 10.5f,
                windDirectionDegrees = 31.0f,
                fetchKilometers = 160.0f,
                swell = 0.44f,
                spreadBlend = 0.74f,
                amplitudeScale = 0.96f,
                choppiness = 1.08f,
                foamBias = 0.36f,
                stormIntensity = 0.0f,
                stormCrestJadeGlow = 0.90f,

                deepScatterColor = new Color(0.007f, 0.044f, 0.095f, 1.0f),
                shallowColor = new Color(0.68f, 0.95f, 0.90f, 1.0f),
                absorptionColor = new Color(0.025f, 0.28f, 0.34f, 1.0f),
                scatterColor = new Color(0.014f, 0.24f, 0.30f, 1.0f),
                crestScatterColor = new Color(0.055f, 0.62f, 0.48f, 1.0f),
                waveHeightScale = 0.92f,
                waveChoppiness = 0.85f,
                glitterStrength = 0.26f,
                reflectionIntensity = 1.05f,
                whitecapIntensity = 0.85f,

                lightColor = new Color(1.0f, 0.96f, 0.88f, 1.0f),
                lightIntensity = 4.2f,
                lightElevationDegrees = 36.0f,
                skyLuminanceFactor = new Color(1.0f, 1.0f, 1.0f, 1.0f),
                skyAndAerialLuminanceFactor = new Color(1.0f, 1.0f, 1.0f, 1.0f),
                fogDensity = 0.004f,
                fogInscatteringColor = new Color(0.55f, 0.68f, 0.82f, 1.0f),
                globalWindSpeed = 9.0f,
                globalWindGustStrength = 1.6f,
                rainEmissionRate = 0.0f,

                sprayGlobalIntensity = 1.0f,
                sprayCrestRate = 1.15f,
                sprayOpacity = 0.24f,
                underwaterScatterColor = new Color(0.08f, 0.42f, 0.50f, 1.0f),
                underwaterDeepColor = new Color(0.035f, 0.165f, 0.285f, 1.0f),
                underwaterAbsorptionScale = 1.0f,
                underwaterCausticsStrength = 1.45f,
                underwaterGodRayIntensity = 1.25f
            };
        }

        public static VividOceanSeaStateData CreateGaleStormDefault()
        {
            return new VividOceanSeaStateData
            {
                // Calibrated directly to ApplyStormGiantWavesPreset() so FFT amplitude & material scale never double-multiply
                windSpeed = 23.0f,
                windDirectionDegrees = 195.0f,
                fetchKilometers = 360.0f,
                swell = 0.62f,
                spreadBlend = 0.68f,
                amplitudeScale = 1.42f,
                choppiness = 1.32f,
                foamBias = 0.14f,
                stormIntensity = 1.0f,
                stormCrestJadeGlow = 0.85f,

                deepScatterColor = new Color(0.008f, 0.032f, 0.044f, 1.0f),
                shallowColor = new Color(0.28f, 0.54f, 0.52f, 1.0f),
                absorptionColor = new Color(0.018f, 0.14f, 0.16f, 1.0f),
                scatterColor = new Color(0.016f, 0.16f, 0.17f, 1.0f),
                crestScatterColor = new Color(0.055f, 0.42f, 0.36f, 1.0f),
                waveHeightScale = 1.0f,
                waveChoppiness = 0.98f,
                glitterStrength = 0.05f,
                reflectionIntensity = 0.85f,
                whitecapIntensity = 1.05f,

                lightColor = new Color(0.72f, 0.82f, 0.86f, 1.0f),
                lightIntensity = 2.15f,
                lightElevationDegrees = 22.0f,
                skyLuminanceFactor = new Color(0.68f, 0.78f, 0.84f, 1.0f),
                skyAndAerialLuminanceFactor = new Color(0.72f, 0.84f, 0.90f, 1.0f),
                fogDensity = 0.024f,
                fogInscatteringColor = new Color(0.16f, 0.22f, 0.26f, 1.0f),
                globalWindSpeed = 23.0f,
                globalWindGustStrength = 7.0f,
                rainEmissionRate = 1150.0f,

                sprayGlobalIntensity = 2.10f,
                sprayCrestRate = 2.40f,
                sprayOpacity = 0.34f,
                underwaterScatterColor = new Color(0.035f, 0.20f, 0.22f, 1.0f),
                underwaterDeepColor = new Color(0.015f, 0.075f, 0.11f, 1.0f),
                underwaterAbsorptionScale = 1.55f,
                underwaterCausticsStrength = 0.42f,
                underwaterGodRayIntensity = 0.24f
            };
        }

        public static void Lerp(in VividOceanSeaStateData a, in VividOceanSeaStateData b, float t, out VividOceanSeaStateData dst)
        {
            t = Mathf.Clamp01(t);
            // Smoothstep curve for organic meteorological onset without abrupt linear kinks
            float s = t * t * (3.0f - 2.0f * t);

            dst.windSpeed = Mathf.Lerp(a.windSpeed, b.windSpeed, s);
            dst.windDirectionDegrees = Mathf.LerpAngle(a.windDirectionDegrees, b.windDirectionDegrees, s);
            dst.fetchKilometers = Mathf.Lerp(a.fetchKilometers, b.fetchKilometers, s);
            dst.swell = Mathf.Lerp(a.swell, b.swell, s);
            dst.spreadBlend = Mathf.Lerp(a.spreadBlend, b.spreadBlend, s);
            dst.amplitudeScale = Mathf.Lerp(a.amplitudeScale, b.amplitudeScale, s);
            dst.choppiness = Mathf.Lerp(a.choppiness, b.choppiness, s);
            dst.foamBias = Mathf.Lerp(a.foamBias, b.foamBias, s);
            dst.stormIntensity = Mathf.Lerp(a.stormIntensity, b.stormIntensity, s);
            dst.stormCrestJadeGlow = Mathf.Lerp(a.stormCrestJadeGlow, b.stormCrestJadeGlow, s);

            dst.deepScatterColor = Color.Lerp(a.deepScatterColor, b.deepScatterColor, s);
            dst.shallowColor = Color.Lerp(a.shallowColor, b.shallowColor, s);
            dst.absorptionColor = Color.Lerp(a.absorptionColor, b.absorptionColor, s);
            dst.scatterColor = Color.Lerp(a.scatterColor, b.scatterColor, s);
            dst.crestScatterColor = Color.Lerp(a.crestScatterColor, b.crestScatterColor, s);
            dst.waveHeightScale = Mathf.Lerp(a.waveHeightScale, b.waveHeightScale, s);
            dst.waveChoppiness = Mathf.Lerp(a.waveChoppiness, b.waveChoppiness, s);
            dst.glitterStrength = Mathf.Lerp(a.glitterStrength, b.glitterStrength, s);
            dst.reflectionIntensity = Mathf.Lerp(a.reflectionIntensity, b.reflectionIntensity, s);
            dst.whitecapIntensity = Mathf.Lerp(a.whitecapIntensity, b.whitecapIntensity, s);

            dst.lightColor = Color.Lerp(a.lightColor, b.lightColor, s);
            dst.lightIntensity = Mathf.Lerp(a.lightIntensity, b.lightIntensity, s);
            dst.lightElevationDegrees = Mathf.Lerp(a.lightElevationDegrees, b.lightElevationDegrees, s);
            dst.skyLuminanceFactor = Color.Lerp(a.skyLuminanceFactor, b.skyLuminanceFactor, s);
            dst.skyAndAerialLuminanceFactor = Color.Lerp(a.skyAndAerialLuminanceFactor, b.skyAndAerialLuminanceFactor, s);
            dst.fogDensity = Mathf.Lerp(a.fogDensity, b.fogDensity, s);
            dst.fogInscatteringColor = Color.Lerp(a.fogInscatteringColor, b.fogInscatteringColor, s);
            dst.globalWindSpeed = Mathf.Lerp(a.globalWindSpeed, b.globalWindSpeed, s);
            dst.globalWindGustStrength = Mathf.Lerp(a.globalWindGustStrength, b.globalWindGustStrength, s);
            dst.rainEmissionRate = Mathf.Lerp(a.rainEmissionRate, b.rainEmissionRate, Mathf.Clamp01((s - 0.30f) / 0.70f));

            dst.sprayGlobalIntensity = Mathf.Lerp(a.sprayGlobalIntensity, b.sprayGlobalIntensity, s);
            dst.sprayCrestRate = Mathf.Lerp(a.sprayCrestRate, b.sprayCrestRate, s);
            dst.sprayOpacity = Mathf.Lerp(a.sprayOpacity, b.sprayOpacity, s);
            dst.underwaterScatterColor = Color.Lerp(a.underwaterScatterColor, b.underwaterScatterColor, s);
            dst.underwaterDeepColor = Color.Lerp(a.underwaterDeepColor, b.underwaterDeepColor, s);
            dst.underwaterAbsorptionScale = Mathf.Lerp(a.underwaterAbsorptionScale, b.underwaterAbsorptionScale, s);
            dst.underwaterCausticsStrength = Mathf.Lerp(a.underwaterCausticsStrength, b.underwaterCausticsStrength, s);
            dst.underwaterGodRayIntensity = Mathf.Lerp(a.underwaterGodRayIntensity, b.underwaterGodRayIntensity, s);
        }
    }

    /// <summary>
    /// Reusable ScriptableObject preset for <see cref="VividOceanWeatherController"/>.
    /// </summary>
    [CreateAssetMenu(fileName = "OceanSeaStateProfile", menuName = "VividRP/Water/Ocean Sea State Profile")]
    public sealed class VividOceanSeaStateProfile : ScriptableObject
    {
        public VividOceanSeaStateData state = VividOceanSeaStateData.CreateCalmTradeWindDefault();
    }
}
