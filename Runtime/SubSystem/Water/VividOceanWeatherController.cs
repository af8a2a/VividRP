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
        private float m_BaseLightYawDeg = 152.0f;
        private bool m_HasCapturedBaseLightYaw;
        private float m_CycleClock;

        private void OnEnable()
        {
            if (m_OceanMpb == null)
                m_OceanMpb = new MaterialPropertyBlock();
            AutoBindMissingReferences();
            CaptureBaseLightYaw();
            m_LastAppliedT = -1.0f;
            ApplySeaState(seaStateT, force: true);
        }

        private void OnDisable()
        {
            if (oceanSurfaceRenderer != null && m_OceanMpb != null)
            {
                m_OceanMpb.Clear();
                oceanSurfaceRenderer.SetPropertyBlock(m_OceanMpb);
            }
        }

        private void OnValidate()
        {
            seaStateT = Mathf.Clamp01(seaStateT);
            m_LastAppliedT = -1.0f;
            if (isActiveAndEnabled)
                ApplySeaState(seaStateT, force: true);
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
            t = Mathf.Clamp01(t);
            if (!force && Mathf.Abs(t - m_LastAppliedT) <= 1e-4f)
                return;

            seaStateT = t;
            m_LastAppliedT = t;

            ref readonly VividOceanSeaStateData stateA = ref (calmProfileAsset != null ? ref calmProfileAsset.state : ref calmFallback);
            ref readonly VividOceanSeaStateData stateB = ref (stormProfileAsset != null ? ref stormProfileAsset.state : ref stormFallback);
            VividOceanSeaStateData.Lerp(in stateA, in stateB, t, out VividOceanSeaStateData cur);

            // 1. Configure Dual-H0 GPU Spectral Cross-Fade (pinned A & B -> 0 H0 rebuilds during entire transition!)
            if (spectrumSettings != null)
            {
                spectrumSettings.enableDualSpectrumBlend = true;
                spectrumSettings.coupleWithGlobalWind = false;
                spectrumSettings.crossSeaEnergyPreserving = crossSeaEnergyPreserving;
                spectrumSettings.secondaryBlend = t;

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

            // 3. Main directional light
            if (mainDirectionalLight != null)
            {
                CaptureBaseLightYaw();
                mainDirectionalLight.color = cur.lightColor;
                mainDirectionalLight.intensity = cur.lightIntensity;
                mainDirectionalLight.transform.rotation = Quaternion.Euler(cur.lightElevationDegrees, m_BaseLightYawDeg, 0.0f);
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
                globalWind.transform.rotation = Quaternion.Euler(0.0f, cur.windDirectionDegrees, 0.0f);
            }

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

        private void CaptureBaseLightYaw()
        {
            if (m_HasCapturedBaseLightYaw || mainDirectionalLight == null)
                return;
            m_BaseLightYawDeg = mainDirectionalLight.transform.eulerAngles.y;
            m_HasCapturedBaseLightYaw = true;
        }
    }
}
