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

        [Range(0.2f, 1.3f)]
        [Tooltip("Jacobian determinant threshold below which breaking whitecap foam is injected.")]
        public float foamBias = 0.78f;

        [Range(0.05f, 3.0f)]
        [Tooltip("Exponential temporal decay rate (1/s) for persistent breaking whitecap foam trails.")]
        public float foamDecayRate = 0.55f;

        [Range(0.0f, 2.5f)]
        [Tooltip("Multiplier applied to FFT temporal foam output in Ocean.shader.")]
        public float foamScale = 1.0f;

        [Header("Async GPU Buoyancy Readback")]
        [Tooltip("Asynchronously read back compact 32x32x2 packed-half Cascade 0 & 1 displacement fields (16 KB) when active VividOceanBuoyancyBody components exist.")]
        public bool enableBuoyancyReadback = true;

        [Range(1, 4)]
        [Tooltip("Minimum dispatch cadence between buoyancy readbacks (2 = 30 Hz @ 60 FPS, halving PCIe copy overhead).")]
        public int buoyancyReadbackInterval = 2;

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
