using System.Collections.Generic;
using UnityEngine;

namespace VividRP.Runtime
{
    public enum VividOceanFftResolution
    {
        Res128 = 128,
        Res256 = 256
    }

    /// <summary>
    /// Scene-level controller for VividRP's Phase 2 GPU Compute Multi-Cascade Stockham FFT Ocean Spectrum.
    /// When active in a scene, <see cref="VividOceanSystem"/> dispatches JONSWAP/TMA + Stockham FFT cascades
    /// and enables <c>VIVID_OCEAN_FFT_CASCADES</c> so <c>Ocean.shader</c> seamlessly renders cinema-grade FFT waves.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("VividRP/Water/Ocean FFT Spectrum")]
    public sealed class VividOceanSpectrumSettings : MonoBehaviour
    {
        [Header("FFT Cascade Grid")]
        [Tooltip("Enable GPU Compute multi-cascade Stockham FFT simulation.")]
        public bool enableFftSimulation = true;

        [Tooltip("Per-cascade FFT resolution (256 recommended for crisp multi-scale ocean waves).")]
        public VividOceanFftResolution resolution = VividOceanFftResolution.Res256;

        [Range(3, 4)]
        [Tooltip("Number of non-commensurate spectral cascades (4 covers 250m swells down to 4.7m chop).")]
        public int cascadeCount = 4;

        [Tooltip("World-space patch lengths (meters) for Cascades 0..3. Use non-commensurate ratios to avoid tiling.")]
        public Vector4 cascadePatchSizes = new Vector4(250.0f, 67.0f, 17.0f, 4.7f);

        [Tooltip("Deterministic random seed for initial Gaussian wave phases.")]
        public int spectrumSeed = 1337;

        [Header("JONSWAP / TMA Sea State")]
        [Range(1.5f, 32.0f)]
        [Tooltip("Wind speed at 10m altitude (m/s). Drives dominant wavelength and sea state energy.")]
        public float windSpeed = 11.5f;

        [Range(0.0f, 360.0f)]
        [Tooltip("Fallback wind/swell propagation azimuth in degrees when VividGlobalWind is absent or uncoupled.")]
        public float windDirectionDegrees = 31.0f;

        [Tooltip("Automatically couple wind direction and speed with active VividGlobalWind in the scene.")]
        public bool coupleWithGlobalWind = true;

        [Range(0.0f, 1.0f)]
        [Tooltip("Blend weight of VividGlobalWind speed/direction over manual sea state parameters.")]
        public float globalWindCoupling = 0.75f;

        [Range(10.0f, 800.0f)]
        [Tooltip("Wind fetch distance (kilometers) for JONSWAP spectrum development.")]
        public float fetchKilometers = 180.0f;

        [Range(2.0f, 200.0f)]
        [Tooltip("Effective ocean basin depth (meters) for TMA finite-depth attenuation.")]
        public float waterDepthMeters = 45.0f;

        [Range(0.0f, 1.0f)]
        [Tooltip("Directional swell elongation (higher = longer, cleaner ocean swell trains).")]
        public float swell = 0.45f;

        [Range(0.0f, 1.0f)]
        [Tooltip("Hasselmann directional spreading concentration (0 = isotropic, 1 = strongly wind-aligned).")]
        public float spreadBlend = 0.74f;

        [Header("Choppiness, Motion & Jacobian Foam")]
        [Range(0.2f, 2.5f)]
        [Tooltip("Overall vertical & horizontal wave amplitude multiplier.")]
        public float amplitudeScale = 1.0f;

        [Range(0.0f, 2.2f)]
        [Tooltip("Horizontal Trochoidal choppiness lambda (sharpens wave crests and drives Jacobian folding).")]
        public float choppiness = 1.15f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Time evolution speed multiplier.")]
        public float timeScale = 1.0f;

        [Range(-0.5f, 1.0f)]
        [Tooltip("Jacobian determinant threshold below which breaking whitecap foam is injected (lower = fewer whitecaps; negative = extreme storm crests only).")]
        public float foamBias = 0.36f;

        [Range(0.05f, 3.0f)]
        [Tooltip("Exponential temporal decay rate (1/s) for persistent breaking whitecap foam trails.")]
        public float foamDecayRate = 0.85f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Spatial diffusion speed spreading persistent FFT breaking foam into downwind trailing plumes inside DiffuseOceanFoamCS (0 disables spatial blur).")]
        public float foamDissipationSpeed = 0.65f;

        [Range(0.0f, 2.5f)]
        [Tooltip("Multiplier applied to FFT temporal foam output in Ocean.shader.")]
        public float foamScale = 1.0f;

        [Header("Local FFT Wave Shelter")]
        [Tooltip("World XZ center of a protected bay in metres.")]
        public Vector2 swellShelterCenter;

        [Min(0.0f), Tooltip("Full protection inside half this radius, fading to open sea at the boundary. Zero disables shelter.")]
        public float swellShelterRadius;

        [Range(0.0f, 1.0f), Tooltip("Fraction of FFT wave amplitude removed in the protected area.")]
        public float swellShelterStrength;

        internal Vector4 SwellShelterParams => swellShelterRadius > 0.01f && swellShelterStrength > 0.0f
            ? new Vector4(swellShelterCenter.x, swellShelterCenter.y,
                1.0f / (swellShelterRadius * swellShelterRadius), Mathf.Clamp01(swellShelterStrength))
            : Vector4.zero;

        [Header("Coastal Per-Cascade Depth Attenuation (Path B1)")]
        [Range(0.0f, 1.5f)]
        [Tooltip("Physical per-cascade FFT wave attenuation by cliff-protected seabed depth sqrt(tanh(k_c * d)). Dampens long deep-sea swells smoothly on shallow beaches while preserving crisp fine ripples and cliff-edge wave continuity (0 disables).")]
        public float coastalDepthAttenuation = 1.0f;

        [Range(0.0f, 0.35f)]
        [Tooltip("Minimum vertical wave amplitude fraction retained at zero beach depth so the waterline settles smoothly without abrupt clipping.")]
        public float coastalMinVerticalRetention = 0.06f;

        [Range(1.0f, 2.5f)]
        [Tooltip("Exponent applied to horizontal Trochoidal chop attenuation in shallow water (values > 1 calm horizontal folding earlier than vertical heave).")]
        public float coastalChopAttenExponent = 1.35f;

        [Range(0.2f, 1.0f)]
        [Tooltip("Characteristic dominant wavelength ratio lambda_c / L_c per FFT cascade for finite-depth dispersion k_c = 2*pi / (ratio * L_c).")]
        public float coastalCascadeWavelengthRatio = 0.48f;

        internal Vector4 CoastalDepthAttenParams => new Vector4(
            Mathf.Clamp(coastalDepthAttenuation, 0.0f, 1.5f),
            Mathf.Clamp(coastalMinVerticalRetention, 0.0f, 0.35f),
            Mathf.Clamp(coastalChopAttenExponent, 1.0f, 2.5f),
            Mathf.Clamp(coastalCascadeWavelengthRatio, 0.2f, 1.0f));

        [Header("Coastal 2D SWE Reflection & Diffraction (Path B2)")]
        [Tooltip("Automatically drive VividShallowWaterSystem in camera-following scattered-wave coastal mode (when no explicit VividShallowWaterDomain overrides the scene) so incoming FFT swells physically reflect off steep reefs and diffract through boulder gaps.")]
        public bool enableCoastalSwe = true;

        [Tooltip("2D coastal SWE simulation grid resolution (512 gives 0.1875m/texel across a 96m window).")]
        public VividShallowWaterResolution coastalSweResolution = VividShallowWaterResolution.Res512;

        [Range(32.0f, 160.0f)]
        [Tooltip("World-space XZ window size (meters) for the camera-following coastal 2D SWE domain.")]
        public float coastalSweDomainSizeMeters = 96.0f;

        [Range(1.5f, 8.0f)]
        [Tooltip("Maximum shallow-water gravity wave speed c_max (m/s). Local c(x)=min(sqrt(g*d), c_max, c_cfl) automatically slows & refracts waves over shallow shoals.")]
        public float coastalSweMaxWaveSpeed = 6.2f;

        [Range(0.05f, 3.0f)]
        [Tooltip("Base open-water scattered-wave damping rate (1/s). Lower values let reef reflections & diffracted arcs travel farther into coves.")]
        public float coastalSweDamping = 0.32f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Incident FFT orbital normal-flux reflection forcing strength along steep coastal reefs & headlands.")]
        public float coastalSweReflectionStrength = 1.15f;

        [Range(0.0f, 2.5f)]
        [Tooltip("Multiplier for coastal SWE vertical wave height offset published to Ocean.shader.")]
        public float coastalSweHeightScale = 1.0f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Multiplier for coastal SWE surface normal slope perturbation published to Ocean.shader.")]
        public float coastalSweNormalScale = 1.65f;

        [Range(0.0f, 2.5f)]
        [Tooltip("Multiplier for coastal SWE disturbance & steep-wall impact slap foam.")]
        public float coastalSweFoamScale = 0.65f;

        [Header("Storm Giant Waves & Gale Foam (Sea of Thieves Style)")]
        [Range(0.0f, 1.5f)]
        [Tooltip("Manual storm giant-wave foam intensity (0 = calm/moderate sea, 1 = Beaufort 9-10 gale braided windrows, persistent draped trough foam & translucent storm-jade crests).")]
        public float stormIntensity = 0.0f;

        [Tooltip("Automatically ramp storm foam when coupled windSpeed exceeds 15 m/s (gale force). Keeps calm/moderate seas untouched.")]
        public bool autoStormFromWind = true;

        [Range(0.05f, 1.5f)]
        [Tooltip("Minimum persistent foam decay rate (1/s) during peak storm so breaking crests trail foam down wave backs and troughs.")]
        public float stormFoamDecayRate = 0.22f;

        [Range(0.0f, 2.0f)]
        [Tooltip("Overcast/sky-transmitted storm-jade subsurface glow intensity inside tall thin wave peaks.")]
        public float stormCrestJadeGlow = 1.0f;

        [Header("Dual-Spectrum Sea State Blending (WaveWorks P2)")]
        [Tooltip("Enable zero-rebuild GPU Dual-H0 spectral cross-fade between primary sea state (A) and secondary sea state (B) inside TimeEvolveSpectrumCS.")]
        public bool enableDualSpectrumBlend = false;

        [Range(0.0f, 1.0f)]
        [Tooltip("Smooth spectral blend weight (0 = Primary Sea State A, 1 = Secondary Sea State B). Transitions with 0 H0 rebuilds and 0 phase popping.")]
        public float secondaryBlend = 0.0f;

        [Tooltip("When true, State B uses an independent Gaussian seed and variance-preserving sqrt(1-a)/sqrt(a) weights for authentic cross-sea swell transitions.")]
        public bool crossSeaEnergyPreserving = true;

        [Range(1.5f, 32.0f)]
        [Tooltip("Secondary sea state wind speed at 10m altitude (m/s), e.g., 24.5 m/s Beaufort 9-10 gale.")]
        public float secondaryWindSpeed = 24.5f;

        [Range(0.0f, 360.0f)]
        [Tooltip("Secondary sea state swell propagation azimuth in degrees (offset from primary for realistic cross-swell).")]
        public float secondaryWindDirectionDegrees = 215.0f;

        [Range(10.0f, 800.0f)]
        [Tooltip("Secondary sea state wind fetch distance (kilometers).")]
        public float secondaryFetchKilometers = 420.0f;

        [Range(0.0f, 1.0f)]
        [Tooltip("Secondary sea state directional swell elongation.")]
        public float secondarySwell = 0.62f;

        [Range(0.0f, 1.0f)]
        [Tooltip("Secondary sea state Hasselmann directional spreading concentration.")]
        public float secondarySpreadBlend = 0.62f;

        [Range(0.2f, 2.5f)]
        [Tooltip("Secondary sea state overall amplitude multiplier.")]
        public float secondaryAmplitudeScale = 1.65f;

        [Range(0.0f, 2.2f)]
        [Tooltip("Secondary sea state horizontal Trochoidal choppiness lambda.")]
        public float secondaryChoppiness = 1.48f;

        [Range(-0.5f, 1.0f)]
        [Tooltip("Secondary sea state Jacobian whitecap threshold.")]
        public float secondaryFoamBias = 0.58f;

        [Range(0.0f, 1.5f)]
        [Tooltip("Secondary sea state storm giant-wave braided foam intensity.")]
        public float secondaryStormIntensity = 1.0f;

        [Header("Async GPU Buoyancy Readback")]
        [Tooltip("Asynchronously read back compact 32x32x2 packed-half Cascade 0 & 1 displacement fields (16 KB) when active VividOceanBuoyancyBody components exist.")]
        public bool enableBuoyancyReadback = true;

        [Range(1, 4)]
        [Tooltip("Minimum dispatch cadence between buoyancy readbacks (2 = 30 Hz @ 60 FPS, halving PCIe copy overhead).")]
        public int buoyancyReadbackInterval = 2;

        [Header("Underwater Optics & Meniscus (Phase 4)")]
        [Tooltip("Enable physical underwater absorption, FFT-driven shadowed caustics, half-res volumetric God Rays, and half-submerged Meniscus waterline when camera approaches/dives below the ocean surface.")]
        public bool enableUnderwaterOptics = true;

        [Tooltip("World-space sea level height (Y, meters) matching VividOceanClipmapSurface.seaLevelY.")]
        public float seaLevelY = 0.0f;

        [Tooltip("Beer-Lambert spectral absorption coefficients per meter (R absorbs fastest, B penetrates deepest).")]
        public Color underwaterAbsorptionRGB = new Color(0.28f, 0.075f, 0.036f, 1.0f);

        [Range(0.1f, 3.0f)]
        [Tooltip("Global multiplier on Beer-Lambert underwater absorption distance.")]
        public float underwaterAbsorptionScale = 1.0f;

        [Tooltip("Shallow/mid underwater turquoise-emerald in-scattering color.")]
        public Color underwaterScatterColor = new Color(0.08f, 0.42f, 0.50f, 1.0f);

        [Tooltip("Deep abyssal cobalt underwater in-scattering color.")]
        public Color underwaterDeepColor = new Color(0.035f, 0.165f, 0.285f, 1.0f);

        [Range(0.0f, 0.90f)]
        [Tooltip("Henyey-Greenstein forward scattering anisotropy (higher = tighter solar glow & God Rays).")]
        public float underwaterAnisotropy = 0.68f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Intensity of FFT-derivative shadowed caustics projected onto submerged seabeds, reefs & hulls.")]
        public float underwaterCausticsStrength = 1.45f;

        [Range(1.0f, 40.0f)]
        [Tooltip("Exponential depth falloff (meters) for underwater FFT caustics.")]
        public float underwaterCausticsDepthFade = 16.0f;

        [Range(0.0f, 2.0f)]
        [Tooltip("Chromatic RGB dispersion split for underwater caustics.")]
        public float underwaterCausticsDispersion = 0.70f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Intensity of half-res volumetric underwater God Rays (crepuscular sunbeams).")]
        public float underwaterGodRayIntensity = 1.25f;

        [Range(6.0f, 48.0f)]
        [Tooltip("Maximum raymarch distance (meters) for volumetric underwater God Rays.")]
        public float underwaterGodRayMaxDistance = 26.0f;

        [Range(8, 24)]
        [Tooltip("Raymarch step count for half-res volumetric underwater God Rays.")]
        public int underwaterGodRaySteps = 16;

        [Range(0.01f, 0.12f)]
        [Tooltip("Half-width (meters) of the curved camera-lens meniscus film across half-submerged wave crests.")]
        public float underwaterMeniscusHalfWidth = 0.032f;

        [Range(0.25f, 4.0f)]
        [Tooltip("Above-water camera margin (meters above max wave crest) beyond which underwater passes are completely skipped.")]
        public float underwaterActivationMargin = 1.5f;

        [Header("GPU Ocean Spray & Breaking Surf (Phase 5)")]
        [Tooltip("Enable pure GPU zero-GC ocean spray particles (FFT breaking crests, vessel bow wave-slam & GlobalSDF reef crash).")]
        public bool enableOceanSpray = true;

        [Range(0.0f, 3.0f)]
        [Tooltip("Master multiplier on ocean spray emission rate across all sources.")]
        public float sprayGlobalIntensity = 1.0f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Emission weight for deep-sea breaking wave crest spindrift (driven by FFT Jacobian).")]
        public float sprayCrestRate = 1.15f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Emission weight for vessel bow wave-slam & hull cut spray sheets.")]
        public float sprayBowRate = 1.65f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Emission weight for coastal reef & sea-stack crashing surf plumes (GlobalSDF + emitters).")]
        public float sprayReefRate = 1.45f;

        [Range(-0.5f, 1.0f)]
        [Tooltip("FFT Jacobian folding determinant threshold below which breaking wave crests emit spindrift.")]
        public float sprayCrestJacobianThreshold = 0.40f;

        [Range(18.0f, 140.0f)]
        [Tooltip("Maximum camera-centered radius (meters) for deep-sea breaking crest spray probes.")]
        public float sprayEmissionRange = 85.0f;

        [Range(0.2f, 3.0f)]
        [Tooltip("Base billboard diameter (meters) of ocean spray mist particles.")]
        public float sprayParticleSize = 0.58f;

        [Range(0.35f, 3.5f)]
        [Tooltip("Minimum lifetime of spray particles (seconds).")]
        public float sprayLifetimeMin = 0.65f;

        [Range(0.6f, 5.0f)]
        [Tooltip("Maximum lifetime of spray particles (seconds).")]
        public float sprayLifetimeMax = 1.55f;

        [Range(1.0f, 18.0f)]
        [Tooltip("Gravity acceleration acting on ballistic spray droplets (m/s^2).")]
        public float sprayGravity = 7.2f;

        [Range(0.1f, 6.0f)]
        [Tooltip("Aerodynamic drag coupling spray velocity toward VividGlobalWind.")]
        public float sprayWindDrag = 1.55f;

        [Range(0.05f, 1.5f)]
        [Tooltip("Global opacity scale of rendered ocean spray mist.")]
        public float sprayOpacity = 0.24f;

        [Range(0.08f, 2.5f)]
        [Tooltip("Soft depth intersection fade range (meters) against hulls, rocks & water surface.")]
        public float spraySoftDepthRange = 0.45f;

        [Header("Long-Range Kelvin Wake & Propeller Wash (Phase 6)")]
        [Tooltip("Enable GPU analytical 19.47-degree Kelvin wake & 150m+ turbulent propeller wash ribbons for cruising vessels.")]
        public bool enableKelvinWake = true;

        [Range(0.0f, 2.5f)]
        [Tooltip("Global amplitude multiplier for long-range 19.47-degree Kelvin diverging & transverse waves.")]
        public float kelvinWakeGlobalScale = 1.0f;

        [Range(0.0f, 2.5f)]
        [Tooltip("Global intensity multiplier for turbulent centerline propeller whitewater wash.")]
        public float propWashGlobalScale = 1.15f;

        [Header("Priority")]
        public int priority = 0;

        private void OnEnable()
        {
            VividOceanSceneRegistry.Register(this);
        }

        private void OnDisable()
        {
            VividOceanSceneRegistry.Unregister(this);
        }

        private void OnValidate()
        {
            cascadeCount = Mathf.Clamp(cascadeCount, 3, 4);
            cascadePatchSizes.x = Mathf.Max(cascadePatchSizes.x, 40.0f);
            cascadePatchSizes.y = Mathf.Clamp(cascadePatchSizes.y, 12.0f, cascadePatchSizes.x * 0.65f);
            cascadePatchSizes.z = Mathf.Clamp(cascadePatchSizes.z, 4.0f, cascadePatchSizes.y * 0.65f);
            cascadePatchSizes.w = Mathf.Clamp(cascadePatchSizes.w, 1.2f, cascadePatchSizes.z * 0.65f);
            windSpeed = Mathf.Clamp(windSpeed, 1.5f, 32.0f);
            fetchKilometers = Mathf.Clamp(fetchKilometers, 10.0f, 800.0f);
            waterDepthMeters = Mathf.Clamp(waterDepthMeters, 2.0f, 200.0f);
            stormIntensity = Mathf.Clamp(stormIntensity, 0.0f, 1.5f);
            stormFoamDecayRate = Mathf.Clamp(stormFoamDecayRate, 0.05f, 1.5f);
            stormCrestJadeGlow = Mathf.Clamp(stormCrestJadeGlow, 0.0f, 2.0f);
        }

        [ContextMenu("Apply Storm Giant Waves Preset (Sea of Thieves Style)")]
        public void ApplyStormGiantWavesPreset()
        {
            windSpeed = 23.0f;
            fetchKilometers = 360.0f;
            waterDepthMeters = 85.0f;
            swell = 0.62f;
            spreadBlend = 0.68f;
            amplitudeScale = 1.42f;
            choppiness = 1.52f;
            timeScale = 1.08f;
            foamBias = 0.62f;
            foamDecayRate = 0.32f;
            foamDissipationSpeed = 0.85f;
            foamScale = 1.05f;
            stormIntensity = 1.0f;
            stormFoamDecayRate = 0.28f;
            stormCrestJadeGlow = 0.85f;
        }

        [ContextMenu("Apply Calm Open Sea Preset")]
        public void ApplyCalmOpenSeaPreset()
        {
            windSpeed = 11.5f;
            fetchKilometers = 180.0f;
            waterDepthMeters = 45.0f;
            swell = 0.45f;
            spreadBlend = 0.74f;
            amplitudeScale = 1.0f;
            choppiness = 1.15f;
            timeScale = 1.0f;
            foamBias = 0.36f;
            foamDecayRate = 0.85f;
            foamScale = 1.0f;
            stormIntensity = 0.0f;
            stormFoamDecayRate = 0.22f;
            stormCrestJadeGlow = 1.0f;
        }
    }

    internal static class VividOceanSceneRegistry
    {
        private static readonly List<VividOceanSpectrumSettings> s_Settings = new(4);

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_Settings.Clear();
        }

        public static void Register(VividOceanSpectrumSettings settings)
        {
            if (settings != null && !s_Settings.Contains(settings))
                s_Settings.Add(settings);
        }

        public static void Unregister(VividOceanSpectrumSettings settings)
        {
            if (settings != null)
                s_Settings.Remove(settings);
        }

        public static VividOceanSpectrumSettings SelectPrimary()
        {
            VividOceanSpectrumSettings best = null;
            int bestPriority = int.MinValue;
            for (int i = s_Settings.Count - 1; i >= 0; i--)
            {
                VividOceanSpectrumSettings s = s_Settings[i];
                if (s == null)
                {
                    s_Settings.RemoveAt(i);
                    continue;
                }
                if (!s.isActiveAndEnabled || !s.enableFftSimulation)
                    continue;
                if (best == null || s.priority > bestPriority)
                {
                    best = s;
                    bestPriority = s.priority;
                }
            }
            return best;
        }
    }
}
