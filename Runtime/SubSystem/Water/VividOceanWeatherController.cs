using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// WaveWorks P2 zero-GC Sea-State &amp; Weather Transition Controller.
    /// Smoothly blends between State A (e.g. calm sunny trade-wind sea) and State B
    /// (e.g. Beaufort 9-10 gale storm) using VividRP's GPU Dual-H0 spectral cross-fade
    /// (0 H0 rebuilds and 0 phase popping during transition), while synchronizing Ocean.shader
    /// optics (via cached MaterialPropertyBlock without dirtying .mat assets), SkyAtmosphere,
    /// ExponentialHeightFog, Directional Light, VividGlobalWind, Rain, GPU Spray, and Underwater optics.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("VividRP/Water/Ocean Weather Transition Controller")]
    public sealed class VividOceanWeatherController : MonoBehaviour
    {
        private static readonly int DeepScatterColorId = Shader.PropertyToID("_DeepScatterColor");
        private static readonly int ShallowColorId = Shader.PropertyToID("_ShallowColor");
        private static readonly int AbsorptionColorId = Shader.PropertyToID("_AbsorptionColor");
        private static readonly int ScatterColorId = Shader.PropertyToID("_ScatterColor");
        private static readonly int CrestScatterColorId = Shader.PropertyToID("_CrestScatterColor");
        private static readonly int WaveHeightScaleId = Shader.PropertyToID("_WaveHeightScale");
        private static readonly int WaveChoppinessId = Shader.PropertyToID("_WaveChoppiness");
        private static readonly int GlitterStrengthId = Shader.PropertyToID("_GlitterStrength");
        private static readonly int ReflectionIntensityId = Shader.PropertyToID("_ReflectionIntensity");
        private static readonly int WhitecapIntensityId = Shader.PropertyToID("_WhitecapIntensity");
        private static readonly int StormFoamIntensityId = Shader.PropertyToID("_StormFoamIntensity");
        private static readonly int StormCrestJadeGlowId = Shader.PropertyToID("_StormCrestJadeGlow");

        [Header("Sea State Blend (0 = Calm State A, 1 = Storm State B)")]
        [Range(0.0f, 1.0f)]
        public float seaStateT = 0.0f;

        [Tooltip("Use independent Gaussian seed + variance-preserving sqrt(1-t)/sqrt(t) cross-sea blend.")]
        public bool crossSeaEnergyPreserving = true;

        [Tooltip("Automatically cycle smoothly between Calm and Storm in Play Mode for live LookDev demonstration.")]
        public bool autoCycleInPlayMode = false;

        [Range(4.0f, 120.0f)]
        [Tooltip("Full Calm -> Storm -> Calm period in seconds when autoCycleInPlayMode is enabled.")]
        public float cyclePeriodSeconds = 28.0f;

        [Header("Profiles (Optional ScriptableObjects override inline defaults)")]
        public VividOceanSeaStateProfile calmProfileAsset;
        public VividOceanSeaStateProfile stormProfileAsset;
        public VividOceanSeaStateData calmFallback = VividOceanSeaStateData.CreateCalmTradeWindDefault();
        public VividOceanSeaStateData stormFallback = VividOceanSeaStateData.CreateGaleStormDefault();

        [Header("Optional sunset at the midpoint of the cycle")]
        public bool useSunsetKey;
        public VividOceanSeaStateData sunset = VividOceanSeaStateData.CreateCalmTradeWindDefault();
        [Range(0f, 360f)] public float daylightYaw = 222f;
        [Range(0f, 360f)] public float sunsetYaw = 132f;
        [Range(0f, 1f)] public float sunsetSpectrumBlend = 0.08f;

        [Header("Scene References")]
        public VividOceanSpectrumSettings spectrumSettings;
        public Renderer oceanSurfaceRenderer;
        public Light mainDirectionalLight;
        public VividSkyAtmosphere skyAtmosphere;
        public VividExponentialHeightFog heightFog;
        public VividGlobalWind globalWind;
        public ParticleSystem rainParticleSystem;

        private MaterialPropertyBlock m_OceanMpb;
        private float m_LastAppliedT = -1.0f;
        private float m_CycleClock;

        // The controller temporarily owns these scene values while enabled, including in Edit Mode.
        private VividOceanSeaStateData m_Original, m_OriginalSecondary;
        private MaterialPropertyBlock m_OriginalProperties;
        private Quaternion m_LightRotation, m_WindRotation;
        private ParticleSystem.MinMaxCurve m_OriginalRainRate;
        private bool m_OriginalDual, m_OriginalCoupled, m_OriginalCrossSea, m_OriginalRainEnabled;
        private float m_OriginalBlend, m_BaseLightYawDeg;

        private void OnEnable()
        {
            AutoBindMissingReferences();
            if (oceanSurfaceRenderer != null)
            {
                m_OriginalProperties ??= new MaterialPropertyBlock();
                oceanSurfaceRenderer.GetPropertyBlock(m_OriginalProperties);
            }
            if (spectrumSettings != null)
            {
                m_OriginalDual = spectrumSettings.enableDualSpectrumBlend;
                m_OriginalCoupled = spectrumSettings.coupleWithGlobalWind;
                m_OriginalCrossSea = spectrumSettings.crossSeaEnergyPreserving;
                m_OriginalBlend = spectrumSettings.secondaryBlend;
                m_Original.windSpeed = spectrumSettings.windSpeed;
                m_Original.windDirectionDegrees = spectrumSettings.windDirectionDegrees;
                m_Original.fetchKilometers = spectrumSettings.fetchKilometers;
                m_Original.swell = spectrumSettings.swell;
                m_Original.spreadBlend = spectrumSettings.spreadBlend;
                m_Original.amplitudeScale = spectrumSettings.amplitudeScale;
                m_Original.choppiness = spectrumSettings.choppiness;
                m_Original.foamBias = spectrumSettings.foamBias;
                m_Original.stormIntensity = spectrumSettings.stormIntensity;
                m_OriginalSecondary.windSpeed = spectrumSettings.secondaryWindSpeed;
                m_OriginalSecondary.windDirectionDegrees = spectrumSettings.secondaryWindDirectionDegrees;
                m_OriginalSecondary.fetchKilometers = spectrumSettings.secondaryFetchKilometers;
                m_OriginalSecondary.swell = spectrumSettings.secondarySwell;
                m_OriginalSecondary.spreadBlend = spectrumSettings.secondarySpreadBlend;
                m_OriginalSecondary.amplitudeScale = spectrumSettings.secondaryAmplitudeScale;
                m_OriginalSecondary.choppiness = spectrumSettings.secondaryChoppiness;
                m_OriginalSecondary.foamBias = spectrumSettings.secondaryFoamBias;
                m_OriginalSecondary.stormIntensity = spectrumSettings.secondaryStormIntensity;
                m_Original.stormCrestJadeGlow = spectrumSettings.stormCrestJadeGlow;
                m_Original.sprayGlobalIntensity = spectrumSettings.sprayGlobalIntensity;
                m_Original.sprayCrestRate = spectrumSettings.sprayCrestRate;
                m_Original.sprayOpacity = spectrumSettings.sprayOpacity;
                m_Original.underwaterScatterColor = spectrumSettings.underwaterScatterColor;
                m_Original.underwaterDeepColor = spectrumSettings.underwaterDeepColor;
                m_Original.underwaterAbsorptionScale = spectrumSettings.underwaterAbsorptionScale;
                m_Original.underwaterCausticsStrength = spectrumSettings.underwaterCausticsStrength;
                m_Original.underwaterGodRayIntensity = spectrumSettings.underwaterGodRayIntensity;
            }
            if (mainDirectionalLight != null)
            {
                m_LightRotation = mainDirectionalLight.transform.rotation;
                m_BaseLightYawDeg = m_LightRotation.eulerAngles.y;
                m_Original.lightColor = mainDirectionalLight.color;
                m_Original.lightIntensity = mainDirectionalLight.intensity;
            }
            if (skyAtmosphere != null)
            {
                m_Original.skyLuminanceFactor = skyAtmosphere.skyLuminanceFactor;
                m_Original.skyAndAerialLuminanceFactor = skyAtmosphere.skyAndAerialPerspectiveLuminanceFactor;
            }
            if (heightFog != null)
            {
                m_Original.fogDensity = heightFog.fogDensity;
                m_Original.fogInscatteringColor = heightFog.fogInscatteringLuminance;
            }
            if (globalWind != null)
            {
                m_WindRotation = globalWind.transform.rotation;
                m_Original.globalWindSpeed = globalWind.windSpeed;
                m_Original.globalWindGustStrength = globalWind.gustStrength;
            }
            if (rainParticleSystem != null)
            {
                m_OriginalRainEnabled = rainParticleSystem.emission.enabled;
                m_OriginalRainRate = rainParticleSystem.emission.rateOverTime;
            }

            m_CycleClock = Mathf.Acos(1.0f - 2.0f * Mathf.Clamp01(seaStateT)) * cyclePeriodSeconds / (2.0f * Mathf.PI);
            ApplySeaState(seaStateT, force: true);
        }

        private void OnDisable()
        {
            if (oceanSurfaceRenderer != null && m_OriginalProperties != null)
                oceanSurfaceRenderer.SetPropertyBlock(m_OriginalProperties.isEmpty ? null : m_OriginalProperties);
            if (spectrumSettings != null)
            {
                spectrumSettings.enableDualSpectrumBlend = m_OriginalDual;
                spectrumSettings.coupleWithGlobalWind = m_OriginalCoupled;
                spectrumSettings.crossSeaEnergyPreserving = m_OriginalCrossSea;
                spectrumSettings.secondaryBlend = m_OriginalBlend;
                SetSpectra(in m_Original, in m_OriginalSecondary, in m_Original);
            }
            SetEnvironment(in m_Original, m_LightRotation, m_WindRotation);
            if (rainParticleSystem != null)
            {
                var emission = rainParticleSystem.emission;
                emission.rateOverTime = m_OriginalRainRate;
                emission.enabled = m_OriginalRainEnabled;
            }
            m_LastAppliedT = -1.0f;
        }

        private void OnValidate()
        {
            // Apply on the main thread after OnEnable has captured the original values.
            seaStateT = Mathf.Clamp01(seaStateT);
            m_LastAppliedT = -1.0f;
        }

        private void Update()
        {
            if (Application.isPlaying && autoCycleInPlayMode)
            {
                float period = Mathf.Max(cyclePeriodSeconds, 4.0f);
                m_CycleClock += Mathf.Clamp(Time.deltaTime, 0.0f, 0.1f);
                float phase = (m_CycleClock / period) * (Mathf.PI * 2.0f);
                seaStateT = 0.5f - 0.5f * Mathf.Cos(phase);
            }

            if (Mathf.Abs(seaStateT - m_LastAppliedT) > 1e-4f)
                ApplySeaState(seaStateT, force: false);
        }

        /// <summary>
        /// Deterministically applies sea-state blend <paramref name="t"/> across FFT Dual-H0,
        /// Ocean.shader MaterialPropertyBlock, atmosphere, lighting, wind, rain, spray, and underwater optics (0 B GC).
        /// </summary>
        public void ApplySeaState(float t, bool force = false)
        {
            if (!isActiveAndEnabled)
                return;

            t = Mathf.Clamp01(t);
            if (!force && Mathf.Abs(t - m_LastAppliedT) <= 1e-4f)
                return;

            seaStateT = t;
            m_LastAppliedT = t;

            ref readonly VividOceanSeaStateData stateA = ref (calmProfileAsset != null ? ref calmProfileAsset.state : ref calmFallback);
            ref readonly VividOceanSeaStateData stateB = ref (stormProfileAsset != null ? ref stormProfileAsset.state : ref stormFallback);
            VividOceanSeaStateData cur;
            float spectrumBlend = t;
            float lightYaw = m_BaseLightYawDeg;
            if (useSunsetKey)
            {
                // Only optics, wind and light need a third key. Keep both FFT seeds fixed.
                float u = t <= 0.5f ? t * 2f : t * 2f - 1f;
                if (t <= 0.5f)
                    VividOceanSeaStateData.Lerp(in stateA, in sunset, u, out cur);
                else
                    VividOceanSeaStateData.Lerp(in sunset, in stateB, u, out cur);
                float s = Mathf.SmoothStep(0f, 1f, u);
                spectrumBlend = t <= 0.5f ? s * sunsetSpectrumBlend : Mathf.Lerp(sunsetSpectrumBlend, 1f, s);
                lightYaw = Mathf.LerpAngle(daylightYaw, sunsetYaw, t <= 0.5f ? s : 1f - s);
            }
            else
                VividOceanSeaStateData.Lerp(in stateA, in stateB, t, out cur);

            // 1. Configure Dual-H0 GPU Spectral Cross-Fade (pinned A & B -> 0 H0 rebuilds during entire transition!)
            if (spectrumSettings != null)
            {
                spectrumSettings.enableDualSpectrumBlend = true;
                spectrumSettings.coupleWithGlobalWind = false;
                spectrumSettings.crossSeaEnergyPreserving = crossSeaEnergyPreserving;
                spectrumSettings.secondaryBlend = spectrumBlend;

                SetSpectra(in stateA, in stateB, in cur);
            }

            // 2. Ocean.shader optics via cached MaterialPropertyBlock (0 B GC, never dirties .mat assets)
            if (oceanSurfaceRenderer != null)
            {
                if (m_OceanMpb == null)
                    m_OceanMpb = new MaterialPropertyBlock();

                oceanSurfaceRenderer.GetPropertyBlock(m_OceanMpb);
                m_OceanMpb.SetColor(DeepScatterColorId, cur.deepScatterColor);
                m_OceanMpb.SetColor(ShallowColorId, cur.shallowColor);
                m_OceanMpb.SetColor(AbsorptionColorId, cur.absorptionColor);
                m_OceanMpb.SetColor(ScatterColorId, cur.scatterColor);
                m_OceanMpb.SetColor(CrestScatterColorId, cur.crestScatterColor);
                m_OceanMpb.SetFloat(WaveHeightScaleId, cur.waveHeightScale);
                m_OceanMpb.SetFloat(WaveChoppinessId, cur.waveChoppiness);
                m_OceanMpb.SetFloat(GlitterStrengthId, cur.glitterStrength);
                m_OceanMpb.SetFloat(ReflectionIntensityId, cur.reflectionIntensity);
                m_OceanMpb.SetFloat(WhitecapIntensityId, cur.whitecapIntensity);
                m_OceanMpb.SetFloat(StormFoamIntensityId, cur.stormIntensity);
                m_OceanMpb.SetFloat(StormCrestJadeGlowId, cur.stormCrestJadeGlow);
                oceanSurfaceRenderer.SetPropertyBlock(m_OceanMpb);
            }

            // FFT azimuth is measured from +X toward +Z, Unity yaw from +Z toward +X.
            SetEnvironment(in cur, Quaternion.Euler(cur.lightElevationDegrees, lightYaw, 0f),
                Quaternion.Euler(0f, 90f - cur.windDirectionDegrees, 0f));

            // 6. Optional storm rain particle system
            if (rainParticleSystem != null)
            {
                var emission = rainParticleSystem.emission;
                bool wantRain = cur.rainEmissionRate > 1.0f;
                emission.enabled = wantRain;
                emission.rateOverTime = cur.rainEmissionRate;
            }
        }

        private void AutoBindMissingReferences()
        {
            if (spectrumSettings == null)
                spectrumSettings = FindAnyObjectByType<VividOceanSpectrumSettings>();
            if (oceanSurfaceRenderer == null)
            {
                var clipmap = FindAnyObjectByType<VividOceanClipmapSurface>();
                if (clipmap != null)
                    oceanSurfaceRenderer = clipmap.GetComponent<Renderer>();
            }
            if (skyAtmosphere == null)
                skyAtmosphere = FindAnyObjectByType<VividSkyAtmosphere>();
            if (heightFog == null)
                heightFog = FindAnyObjectByType<VividExponentialHeightFog>();
            if (globalWind == null)
                globalWind = FindAnyObjectByType<VividGlobalWind>();
            if (mainDirectionalLight == null)
            {
                var lights = FindObjectsByType<Light>();
                for (int i = 0; i < lights.Length; i++)
                {
                    if (lights[i].type == LightType.Directional)
                    {
                        mainDirectionalLight = lights[i];
                        break;
                    }
                }
            }
        }

        private void SetSpectra(in VividOceanSeaStateData stateA, in VividOceanSeaStateData stateB,
            in VividOceanSeaStateData cur)
        {
            // Primary State A (stays constant while transitioning -> zero H0_A rebuilds)
            spectrumSettings.windSpeed = stateA.windSpeed;
            spectrumSettings.windDirectionDegrees = stateA.windDirectionDegrees;
            spectrumSettings.fetchKilometers = stateA.fetchKilometers;
            spectrumSettings.swell = stateA.swell;
            spectrumSettings.spreadBlend = stateA.spreadBlend;
            spectrumSettings.amplitudeScale = stateA.amplitudeScale;
            spectrumSettings.choppiness = stateA.choppiness;
            spectrumSettings.foamBias = stateA.foamBias;
            spectrumSettings.stormIntensity = stateA.stormIntensity;

            // Secondary State B (stays constant while transitioning -> zero H0_B rebuilds)
            spectrumSettings.secondaryWindSpeed = stateB.windSpeed;
            spectrumSettings.secondaryWindDirectionDegrees = stateB.windDirectionDegrees;
            spectrumSettings.secondaryFetchKilometers = stateB.fetchKilometers;
            spectrumSettings.secondarySwell = stateB.swell;
            spectrumSettings.secondarySpreadBlend = stateB.spreadBlend;
            spectrumSettings.secondaryAmplitudeScale = stateB.amplitudeScale;
            spectrumSettings.secondaryChoppiness = stateB.choppiness;
            spectrumSettings.secondaryFoamBias = stateB.foamBias;
            spectrumSettings.secondaryStormIntensity = stateB.stormIntensity;

            // Interpolated non-H0 runtime subsystems (GPU Spray + Underwater Optics + Crest Jade Glow)
            spectrumSettings.stormCrestJadeGlow = cur.stormCrestJadeGlow;
            spectrumSettings.sprayGlobalIntensity = cur.sprayGlobalIntensity;
            spectrumSettings.sprayCrestRate = cur.sprayCrestRate;
            spectrumSettings.sprayOpacity = cur.sprayOpacity;
            spectrumSettings.underwaterScatterColor = cur.underwaterScatterColor;
            spectrumSettings.underwaterDeepColor = cur.underwaterDeepColor;
            spectrumSettings.underwaterAbsorptionScale = cur.underwaterAbsorptionScale;
            spectrumSettings.underwaterCausticsStrength = cur.underwaterCausticsStrength;
            spectrumSettings.underwaterGodRayIntensity = cur.underwaterGodRayIntensity;
        }

        private void SetEnvironment(in VividOceanSeaStateData cur, Quaternion lightRotation, Quaternion windRotation)
        {
            // 3. Main directional light
            if (mainDirectionalLight != null)
            {
                mainDirectionalLight.color = cur.lightColor;
                mainDirectionalLight.intensity = cur.lightIntensity;
                mainDirectionalLight.transform.rotation = lightRotation;
            }

            // 4. SkyAtmosphere & ExponentialHeightFog
            if (skyAtmosphere != null)
            {
                skyAtmosphere.skyLuminanceFactor = cur.skyLuminanceFactor;
                skyAtmosphere.skyAndAerialPerspectiveLuminanceFactor = cur.skyAndAerialLuminanceFactor;
            }

            if (heightFog != null)
            {
                heightFog.fogDensity = cur.fogDensity;
                heightFog.fogInscatteringLuminance = cur.fogInscatteringColor;
            }

            // 5. Global Wind (drives GPU Spray particles, Rain slant & Foliage/Smoke)
            if (globalWind != null)
            {
                globalWind.windSpeed = cur.globalWindSpeed;
                globalWind.gustStrength = cur.globalWindGustStrength;
                globalWind.transform.rotation = windRotation;
            }
        }
    }
}
