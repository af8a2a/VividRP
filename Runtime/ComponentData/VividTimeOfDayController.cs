using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Reusable Time-of-Day controller for VividRP scenes.
    /// Drives solar/lunar directional lighting, VividRP PhysicallyBasedSky atmosphere,
    /// night-activated scene local lights, and synchronized post-processing (AutoExposure,
    /// LocalExposure Fusion, WhiteBalance, ColorAdjustments, Bloom) via a non-destructive
    /// runtime override Volume.
    /// Subclass to add scene-specific defaults or custom lighting/emissive hooks.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("VividRP/Vivid Time Of Day Controller")]
    public class VividTimeOfDayController : MonoBehaviour
    {
        [Serializable]
        public struct ManagedSceneLight
        {
            [Tooltip("Scene Light controlled by the day/night cycle (Point, Spot, or Area).")]
            public Light light;

            [Tooltip("Target intensity when fully active at night (preserves authored intensity even when daytime turns the light off).")]
            [Min(0f)]
            public float nightIntensity;

            [Tooltip("Optional residual intensity during full daylight (0 turns the light completely off).")]
            [Min(0f)]
            public float dayIntensity;

            [Tooltip("Per-light intensity multiplier.")]
            [Min(0f)]
            public float intensityMultiplier;

            [Tooltip("Disable the Light component when effective intensity reaches 0 to eliminate daytime culling/shadow overhead.")]
            public bool disableWhenOff;

            public static ManagedSceneLight CreateFromLight(Light sourceLight, bool disableWhenOff = true)
            {
                float authoredIntensity = sourceLight != null && sourceLight.intensity > 0.001f
                    ? sourceLight.intensity
                    : 100f;
                return new ManagedSceneLight
                {
                    light = sourceLight,
                    nightIntensity = authoredIntensity,
                    dayIntensity = 0f,
                    intensityMultiplier = 1f,
                    disableWhenOff = disableWhenOff,
                };
            }
        }

        private struct RuntimeRootLight
        {
            public Light light;
            public float baseNightIntensity;
        }

        public readonly struct EvaluatedState
        {
            public readonly float hour;
            public readonly float sunElevationDeg;
            public readonly float sunAzimuthDeg;
            public readonly float sunLux;
            public readonly float moonElevationDeg;
            public readonly float moonLux;
            public readonly float nightLightFactor;
            public readonly int activeSceneLightCount;
            public readonly float exposureCompensation;
            public readonly float minEV100;
            public readonly float highlightContrastScale;
            public readonly float shadowContrastScale;
            public readonly float bloomIntensity;

            public EvaluatedState(
                float hour,
                float sunElevationDeg,
                float sunAzimuthDeg,
                float sunLux,
                float moonElevationDeg,
                float moonLux,
                float nightLightFactor,
                int activeSceneLightCount,
                float exposureCompensation,
                float minEV100,
                float highlightContrastScale,
                float shadowContrastScale,
                float bloomIntensity)
            {
                this.hour = hour;
                this.sunElevationDeg = sunElevationDeg;
                this.sunAzimuthDeg = sunAzimuthDeg;
                this.sunLux = sunLux;
                this.moonElevationDeg = moonElevationDeg;
                this.moonLux = moonLux;
                this.nightLightFactor = nightLightFactor;
                this.activeSceneLightCount = activeSceneLightCount;
                this.exposureCompensation = exposureCompensation;
                this.minEV100 = minEV100;
                this.highlightContrastScale = highlightContrastScale;
                this.shadowContrastScale = shadowContrastScale;
                this.bloomIntensity = bloomIntensity;
            }
        }

        [Header("Time Of Day")]
        [Tooltip("Current scene time in hours [0..24).")]
        [Range(0f, 24f)]
        public float timeOfDay = 13.0f;

        [Tooltip("Automatically advance time of day in Play Mode.")]
        public bool autoCycle = false;

        [Tooltip("Also advance time of day while in Edit Mode when Auto Cycle is enabled.")]
        public bool cycleInEditMode = false;

        [Tooltip("Real-time seconds for a full 24-hour cycle.")]
        [Min(1f)]
        public float dayLengthSeconds = 120f;

        [Header("Sun & Moon References")]
        [Tooltip("Primary Sun directional light (auto-resolved if unassigned).")]
        public Light sunLight;

        [Tooltip("Optional Moon directional light for physical night lighting & sky scattering.")]
        public Light moonLight;

        [Tooltip("Automatically create a managed child Moon Directional Light if none is assigned.")]
        public bool createMoonLightIfMissing = true;

        [Header("Orbital & Lighting Tuning")]
        [Range(4f, 8f)]
        public float sunriseHour = 6.0f;

        [Range(16f, 21f)]
        public float sunsetHour = 18.5f;

        [Tooltip("Peak solar elevation in degrees at solar noon.")]
        [Range(25f, 85f)]
        public float maxSunElevation = 72f;

        [Tooltip("Azimuth rotation offset in degrees to orient the solar arc to the scene.")]
        [Range(-180f, 180f)]
        public float solarAzimuthOffset = 0f;

        [Tooltip("Peak solar illuminance in Lux at solar noon.")]
        [Min(0f)]
        public float maxSunLux = 95000f;

        [Tooltip("Peak lunar illuminance in Lux at midnight.")]
        [Min(0f)]
        public float maxMoonLux = 30f;

        [Tooltip("Lunar peak elevation in degrees.")]
        [Range(15f, 75f)]
        public float maxMoonElevation = 48f;

        [Tooltip("Color tint of moonlight.")]
        public Color moonColor = new Color(0.58f, 0.72f, 1.0f, 1f);

        [Header("Scene Night Lights")]
        [Tooltip("Enable automatic dusk-to-night activation and dawn fade-out for managed scene lights.")]
        public bool controlSceneLights = true;

        [Tooltip("Sun elevation (degrees) where night lights begin turning on at dusk / finish turning off at dawn.")]
        [Range(-10f, 25f)]
        public float lightTurnOnSunElevation = 1.5f;

        [Tooltip("Sun elevation (degrees) where night lights reach full 100% intensity.")]
        [Range(-20f, 15f)]
        public float lightFullOnSunElevation = -5.5f;

        [Tooltip("Master intensity multiplier applied to all managed scene lights.")]
        [Min(0f)]
        public float globalSceneLightMultiplier = 1.0f;

        [Tooltip("Optional subtle per-light turn-on stagger across dusk/dawn (0 = uniform fade, >0 = organic staggered streetlamp turn-on).")]
        [Range(0f, 0.5f)]
        public float lightTurnOnStagger = 0.30f;

        [Tooltip("Disable auto-collected root lights when their effective intensity reaches 0.")]
        public bool disableRootLightsWhenOff = true;

        [Tooltip("Optional parent Transforms whose child Light components (excluding Sun/Moon) are automatically controlled at night.")]
        public Transform[] sceneLightRoots = Array.Empty<Transform>();

        [Tooltip("Explicitly managed scene lights with per-light night/day intensities. Takes precedence over Scene Light Roots.")]
        public ManagedSceneLight[] managedLights = Array.Empty<ManagedSceneLight>();

        [Header("Post-Processing Synchronization")]
        [Tooltip("Drive a dedicated high-priority Volume so the scene's original Global Volume Profile asset is never modified.")]
        public bool syncPostProcessing = true;

        [Tooltip("Priority for the managed TOD override Volume (must be higher than Global Volume's priority).")]
        public float overrideVolumePriority = 10f;

        [Tooltip("Optional existing Volume to drive instead of the auto-managed TOD override Volume.")]
        public Volume overrideVolume;

        [Tooltip("Synchronize PhysicallyBasedSkyVolume atmosphere overrides (exposure, aerosol, horizon/zenith tint).")]
        public bool syncAtmosphereOverrides = true;

        [Tooltip("Optional reusable Time-of-Day Profile asset. When assigned, its keyframes override the inline keyframes below.")]
        public VividTimeOfDayProfile profile;

        [Tooltip("Inline 24-hour keyframe table used when Profile is unassigned.")]
        public VividTimeOfDayKeyframe[] keyframes = VividTimeOfDayKeyframe.CreateDefaultKeyframes();

        private VividAdditionalLightData m_SunAdditionalData;
        private VividAdditionalLightData m_MoonAdditionalData;
        private VolumeProfile m_RuntimeProfile;
        private VolumeProfile m_CachedProfile;
        private AutoExposure m_AutoExposure;
        private LocalExposure m_LocalExposure;
        private PhysicallyBasedSkyVolume m_SkyVolume;
        private WhiteBalance m_WhiteBalance;
        private ColorAdjustments m_ColorAdjustments;
        private Bloom m_Bloom;

        private readonly List<RuntimeRootLight> m_RuntimeRootLights = new List<RuntimeRootLight>(32);
        private readonly List<Light> m_ScratchRootLights = new List<Light>(32);
        private readonly HashSet<Light> m_ExplicitLightSet = new HashSet<Light>();
        private bool m_RootLightsDirty = true;

        private float m_LastAppliedTime = -1f;
        private bool m_ForceApply = true;
        private EvaluatedState m_LastState;

        public EvaluatedState CurrentState => m_LastState;
        public float CurrentNightLightFactor => m_LastState.nightLightFactor;
        public int ActiveSceneLightCount => m_LastState.activeSceneLightCount;
        public int TotalManagedSceneLightCount =>
            (managedLights != null ? managedLights.Length : 0) + m_RuntimeRootLights.Count;

        protected virtual string DefaultMoonLightName => "Vivid Moon Light";

        protected virtual string DefaultRuntimeProfileName => "VividTimeOfDay Runtime Override Profile";

        protected virtual VividTimeOfDayKeyframe[] CreateSceneDefaultKeyframes()
        {
            return VividTimeOfDayKeyframe.CreateDefaultKeyframes();
        }

        protected virtual Light ResolveDefaultSunLight()
        {
            if (RenderSettings.sun != null
                && RenderSettings.sun.type == LightType.Directional
                && RenderSettings.sun != moonLight)
            {
                return RenderSettings.sun;
            }

            Light[] lights = FindObjectsByType<Light>(FindObjectsInactive.Exclude);
            for (int i = 0; i < lights.Length; i++)
            {
                Light candidate = lights[i];
                if (candidate != null
                    && candidate.type == LightType.Directional
                    && candidate != moonLight)
                {
                    return candidate;
                }
            }

            return null;
        }

        /// <summary>
        /// Extension hook invoked after lights and post-processing are updated.
        /// Override in scene-specific subclasses to drive custom lanterns, emissives, fog, or audio.
        /// </summary>
        protected virtual void OnApplyTimeOfDay(in EvaluatedState state, in VividTimeOfDayKeyframe blendedKeyframe)
        {
        }

        public void ResetDefaultKeyframes()
        {
            keyframes = CreateSceneDefaultKeyframes();
            m_ForceApply = true;
            ApplyNow();
        }

        public void SetTimeOfDay(float hours)
        {
            timeOfDay = Mathf.Repeat(hours, 24f);
            m_ForceApply = true;
            ApplyNow();
        }

        public VividTimeOfDayKeyframe[] GetActiveKeyframes()
        {
            if (profile != null && profile.keyframes != null && profile.keyframes.Length > 0)
            {
                return profile.keyframes;
            }

            if (keyframes == null || keyframes.Length == 0)
            {
                keyframes = CreateSceneDefaultKeyframes();
            }

            return keyframes;
        }

        public void RefreshSceneLightRoots()
        {
            m_RootLightsDirty = true;
            m_ForceApply = true;
            if (isActiveAndEnabled)
            {
                ApplyNow();
            }
        }

        /// <summary>
        /// Scans <see cref="sceneLightRoots"/> and materializes their child lights into the
        /// serialized <see cref="managedLights"/> array so per-light night/day intensities can be
        /// authored explicitly in the Inspector. Existing entries are preserved unless
        /// <paramref name="replaceExisting"/> is true.
        /// </summary>
        public int CollectSceneLightsFromRoots(bool replaceExisting = false)
        {
            var collected = new List<ManagedSceneLight>();
            m_ExplicitLightSet.Clear();

            if (!replaceExisting && managedLights != null)
            {
                for (int i = 0; i < managedLights.Length; i++)
                {
                    if (managedLights[i].light != null && m_ExplicitLightSet.Add(managedLights[i].light))
                    {
                        collected.Add(managedLights[i]);
                    }
                }
            }

            int addedCount = 0;
            if (sceneLightRoots != null)
            {
                for (int r = 0; r < sceneLightRoots.Length; r++)
                {
                    Transform root = sceneLightRoots[r];
                    if (root == null)
                    {
                        continue;
                    }

                    m_ScratchRootLights.Clear();
                    root.GetComponentsInChildren(true, m_ScratchRootLights);
                    for (int i = 0; i < m_ScratchRootLights.Count; i++)
                    {
                        Light candidate = m_ScratchRootLights[i];
                        if (candidate == null
                            || candidate == sunLight
                            || candidate == moonLight
                            || !m_ExplicitLightSet.Add(candidate))
                        {
                            continue;
                        }

                        var entry = ManagedSceneLight.CreateFromLight(candidate, disableRootLightsWhenOff);
                        if (TryGetCachedRootBaseIntensity(candidate, out float cachedNightIntensity))
                        {
                            entry.nightIntensity = cachedNightIntensity;
                        }

                        collected.Add(entry);
                        addedCount++;
                    }
                }
            }

            managedLights = collected.ToArray();
            m_RootLightsDirty = true;
            m_ForceApply = true;
            if (isActiveAndEnabled)
            {
                ApplyNow();
            }

            return addedCount;
        }

        /// <summary>
        /// Restores every managed scene light (and cached root light) to its authored night
        /// intensity and enables it—useful when authoring lamp intensities during daytime.
        /// </summary>
        public void RestoreManagedLightsToNightIntensity()
        {
            if (managedLights != null)
            {
                for (int i = 0; i < managedLights.Length; i++)
                {
                    Light l = managedLights[i].light;
                    if (l == null)
                    {
                        continue;
                    }

                    float mul = managedLights[i].intensityMultiplier > 0f ? managedLights[i].intensityMultiplier : 1f;
                    l.intensity = managedLights[i].nightIntensity * mul;
                    l.enabled = true;
                }
            }

            for (int i = 0; i < m_RuntimeRootLights.Count; i++)
            {
                Light l = m_RuntimeRootLights[i].light;
                if (l != null)
                {
                    l.intensity = m_RuntimeRootLights[i].baseNightIntensity;
                    l.enabled = true;
                }
            }
        }

        public void ApplyNow()
        {
            EnsureBindings();
            VividTimeOfDayKeyframe[] activeKeyframes = GetActiveKeyframes();

            float h = Mathf.Repeat(timeOfDay, 24f);
            UpdateCelestialLights(h, out float sunElev, out float sunAzim, out float sunLux, out float moonElev, out float moonLux);
            float nightLightFactor = EvaluateNightLightFactor(sunElev);
            int activeSceneLights = ApplySceneLights(nightLightFactor);
            VividTimeOfDayKeyframe blended = EvaluateKeyframes(activeKeyframes, h);
            ApplyPostProcessing(in blended);

            m_LastState = new EvaluatedState(
                h,
                sunElev,
                sunAzim,
                sunLux,
                moonElev,
                moonLux,
                nightLightFactor,
                activeSceneLights,
                blended.exposureCompensation,
                blended.minEV100,
                blended.highlightContrastScale,
                blended.shadowContrastScale,
                blended.bloomIntensity);

            OnApplyTimeOfDay(in m_LastState, in blended);

            m_LastAppliedTime = h;
            m_ForceApply = false;
        }

        protected virtual void Reset()
        {
            keyframes = CreateSceneDefaultKeyframes();
            m_ForceApply = true;
        }

        protected virtual void OnEnable()
        {
            m_RootLightsDirty = true;
            EnsureBindings();
            if (overrideVolume != null)
            {
                overrideVolume.enabled = syncPostProcessing;
            }

            m_ForceApply = true;
            ApplyNow();
        }

        protected virtual void OnDisable()
        {
            if (overrideVolume != null && overrideVolume.gameObject == gameObject)
            {
                overrideVolume.enabled = false;
            }
        }

        protected virtual void OnDestroy()
        {
            if (m_RuntimeProfile != null)
            {
                if (Application.isPlaying)
                {
                    Destroy(m_RuntimeProfile);
                }
                else
                {
                    DestroyImmediate(m_RuntimeProfile);
                }

                m_RuntimeProfile = null;
                m_CachedProfile = null;
            }
        }

        protected virtual void OnValidate()
        {
            dayLengthSeconds = Mathf.Max(1f, dayLengthSeconds);
            maxSunLux = Mathf.Max(0f, maxSunLux);
            maxMoonLux = Mathf.Max(0f, maxMoonLux);
            globalSceneLightMultiplier = Mathf.Max(0f, globalSceneLightMultiplier);
            sunsetHour = Mathf.Max(sunriseHour + 2f, sunsetHour);
            if (lightFullOnSunElevation >= lightTurnOnSunElevation)
            {
                lightFullOnSunElevation = lightTurnOnSunElevation - 1f;
            }

            if (keyframes == null || keyframes.Length == 0)
            {
                keyframes = CreateSceneDefaultKeyframes();
            }

            m_RootLightsDirty = true;
            m_ForceApply = true;
            if (isActiveAndEnabled)
            {
                ApplyNow();
            }
        }

        protected virtual void Update()
        {
            bool shouldAdvance = autoCycle && (Application.isPlaying || cycleInEditMode);
            if (shouldAdvance && dayLengthSeconds > 0.01f)
            {
                float dt = Application.isPlaying ? Time.deltaTime : 1f / 60f;
                timeOfDay = Mathf.Repeat(timeOfDay + (24f / dayLengthSeconds) * dt, 24f);
            }

            float wrapped = Mathf.Repeat(timeOfDay, 24f);
            if (m_ForceApply || !Mathf.Approximately(wrapped, m_LastAppliedTime))
            {
                ApplyNow();
            }
        }

        private void EnsureBindings()
        {
            if (sunLight == null)
            {
                sunLight = ResolveDefaultSunLight();
            }

            if (sunLight != null && m_SunAdditionalData == null)
            {
                if (!sunLight.TryGetComponent(out m_SunAdditionalData))
                {
                    m_SunAdditionalData = sunLight.gameObject.AddComponent<VividAdditionalLightData>();
                }
            }

            if (moonLight == null && createMoonLightIfMissing)
            {
                Transform existing = transform.Find(DefaultMoonLightName);
                if (existing != null)
                {
                    moonLight = existing.GetComponent<Light>();
                }
                else
                {
                    var moonGo = new GameObject(DefaultMoonLightName);
                    moonGo.transform.SetParent(transform, false);
                    moonLight = moonGo.AddComponent<Light>();
                    moonLight.type = LightType.Directional;
                    moonLight.lightUnit = LightUnit.Lux;
                    moonLight.luxAtDistance = 1f;
                    moonLight.color = moonColor;
                    moonLight.intensity = 0f;
                    moonLight.shadows = LightShadows.None;

                    m_MoonAdditionalData = moonGo.AddComponent<VividAdditionalLightData>();
                    m_MoonAdditionalData.interactsWithSky = true;
                    m_MoonAdditionalData.celestialBodyShadingSource = VividAdditionalLightData.CelestialBodyShadingSource.Manual;
                    m_MoonAdditionalData.angularDiameter = 0.65f;
                    m_MoonAdditionalData.moonPhase = 0.0f;
                }
            }

            if (moonLight != null && m_MoonAdditionalData == null)
            {
                moonLight.TryGetComponent(out m_MoonAdditionalData);
            }

            if (syncPostProcessing)
            {
                EnsureOverrideVolume();
            }
            else if (overrideVolume != null && overrideVolume.gameObject == gameObject)
            {
                overrideVolume.enabled = false;
            }

            if (m_RootLightsDirty)
            {
                RebuildRuntimeRootLightsCache();
            }
        }

        private bool TryGetCachedRootBaseIntensity(Light candidate, out float baseIntensity)
        {
            for (int i = 0; i < m_RuntimeRootLights.Count; i++)
            {
                if (m_RuntimeRootLights[i].light == candidate)
                {
                    baseIntensity = m_RuntimeRootLights[i].baseNightIntensity;
                    return true;
                }
            }

            baseIntensity = 0f;
            return false;
        }

        private void RebuildRuntimeRootLightsCache()
        {
            m_RootLightsDirty = false;

            // Preserve previously captured baseNightIntensity for lights that remain in roots
            // so scrubbing during daytime (when light.intensity == 0) never loses their night intensity.
            Dictionary<Light, float> previousBaseIntensities = null;
            if (m_RuntimeRootLights.Count > 0)
            {
                previousBaseIntensities = new Dictionary<Light, float>(m_RuntimeRootLights.Count);
                for (int i = 0; i < m_RuntimeRootLights.Count; i++)
                {
                    if (m_RuntimeRootLights[i].light != null)
                    {
                        previousBaseIntensities[m_RuntimeRootLights[i].light] = m_RuntimeRootLights[i].baseNightIntensity;
                    }
                }
            }

            m_RuntimeRootLights.Clear();
            m_ExplicitLightSet.Clear();

            if (managedLights != null)
            {
                for (int i = 0; i < managedLights.Length; i++)
                {
                    if (managedLights[i].light != null)
                    {
                        m_ExplicitLightSet.Add(managedLights[i].light);
                    }
                }
            }

            if (sceneLightRoots == null || sceneLightRoots.Length == 0)
            {
                return;
            }

            for (int r = 0; r < sceneLightRoots.Length; r++)
            {
                Transform root = sceneLightRoots[r];
                if (root == null)
                {
                    continue;
                }

                m_ScratchRootLights.Clear();
                root.GetComponentsInChildren(true, m_ScratchRootLights);
                for (int i = 0; i < m_ScratchRootLights.Count; i++)
                {
                    Light candidate = m_ScratchRootLights[i];
                    if (candidate == null
                        || candidate == sunLight
                        || candidate == moonLight
                        || !m_ExplicitLightSet.Add(candidate))
                    {
                        continue;
                    }

                    float baseIntensity;
                    if (previousBaseIntensities != null && previousBaseIntensities.TryGetValue(candidate, out float cached))
                    {
                        baseIntensity = cached;
                    }
                    else
                    {
                        baseIntensity = candidate.intensity > 0.001f ? candidate.intensity : 100f;
                    }

                    m_RuntimeRootLights.Add(new RuntimeRootLight
                    {
                        light = candidate,
                        baseNightIntensity = baseIntensity,
                    });
                }
            }
        }

        private float EvaluateNightLightFactor(float sunElevationDeg)
        {
            if (lightTurnOnSunElevation <= lightFullOnSunElevation + 0.001f)
            {
                return sunElevationDeg <= lightFullOnSunElevation ? 1f : 0f;
            }

            // 0 when sunElevation >= lightTurnOnSunElevation, 1 when sunElevation <= lightFullOnSunElevation
            return 1f - SmoothStepRange(lightFullOnSunElevation, lightTurnOnSunElevation, sunElevationDeg);
        }

        private int ApplySceneLights(float globalNightFactor)
        {
            if (!controlSceneLights)
            {
                return 0;
            }

            const float OffEpsilon = 0.001f;
            int activeCount = 0;
            int lightOrder = 0;
            float masterMul = Mathf.Max(0f, globalSceneLightMultiplier);

            if (managedLights != null)
            {
                for (int i = 0; i < managedLights.Length; i++)
                {
                    Light targetLight = managedLights[i].light;
                    if (targetLight == null)
                    {
                        continue;
                    }

                    float localFactor = ApplyStagger(globalNightFactor, lightOrder++, lightTurnOnStagger);
                    float perLightMul = managedLights[i].intensityMultiplier > 0f ? managedLights[i].intensityMultiplier : 1f;
                    float targetIntensity = Mathf.Lerp(managedLights[i].dayIntensity, managedLights[i].nightIntensity, localFactor)
                        * perLightMul * masterMul;

                    bool shouldBeOn = targetIntensity > OffEpsilon;
                    if (managedLights[i].disableWhenOff)
                    {
                        if (targetLight.enabled != shouldBeOn)
                        {
                            targetLight.enabled = shouldBeOn;
                        }
                    }
                    else if (!targetLight.enabled && shouldBeOn)
                    {
                        targetLight.enabled = true;
                    }

                    if (!Mathf.Approximately(targetLight.intensity, targetIntensity))
                    {
                        targetLight.intensity = targetIntensity;
                    }

                    if (shouldBeOn)
                    {
                        activeCount++;
                    }
                }
            }

            for (int i = 0; i < m_RuntimeRootLights.Count; i++)
            {
                Light targetLight = m_RuntimeRootLights[i].light;
                if (targetLight == null)
                {
                    continue;
                }

                float localFactor = ApplyStagger(globalNightFactor, lightOrder++, lightTurnOnStagger);
                float targetIntensity = m_RuntimeRootLights[i].baseNightIntensity * localFactor * masterMul;
                bool shouldBeOn = targetIntensity > OffEpsilon;

                if (disableRootLightsWhenOff)
                {
                    if (targetLight.enabled != shouldBeOn)
                    {
                        targetLight.enabled = shouldBeOn;
                    }
                }
                else if (!targetLight.enabled && shouldBeOn)
                {
                    targetLight.enabled = true;
                }

                if (!Mathf.Approximately(targetLight.intensity, targetIntensity))
                {
                    targetLight.intensity = targetIntensity;
                }

                if (shouldBeOn)
                {
                    activeCount++;
                }
            }

            return activeCount;
        }

        private static float ApplyStagger(float globalFactor, int index, float stagger)
        {
            if (stagger <= 0.0001f || globalFactor <= 0f || globalFactor >= 1f)
            {
                return globalFactor;
            }

            // Deterministic golden-ratio sequence in [0..1) so adjacent lamps turn on organically without allocations
            float offset = Mathf.Repeat(index * 0.61803398875f, 1f) * stagger;
            float span = Mathf.Max(0.05f, 1f - stagger);
            float t = Mathf.Clamp01((globalFactor - offset) / span);
            return t * t * (3f - 2f * t);
        }

        private void EnsureOverrideVolume()
        {
            if (overrideVolume == null)
            {
                if (!TryGetComponent(out overrideVolume))
                {
                    overrideVolume = gameObject.AddComponent<Volume>();
                }

                overrideVolume.isGlobal = true;
                overrideVolume.weight = 1f;
            }

            if (!Mathf.Approximately(overrideVolume.priority, overrideVolumePriority))
            {
                overrideVolume.priority = overrideVolumePriority;
            }

            bool shouldEnable = isActiveAndEnabled && syncPostProcessing;
            if (overrideVolume.enabled != shouldEnable)
            {
                overrideVolume.enabled = shouldEnable;
            }

            if (overrideVolume.sharedProfile == null || overrideVolume.sharedProfile == m_RuntimeProfile)
            {
                if (m_RuntimeProfile == null)
                {
                    m_RuntimeProfile = ScriptableObject.CreateInstance<VolumeProfile>();
                    m_RuntimeProfile.name = DefaultRuntimeProfileName;
                    m_RuntimeProfile.hideFlags = HideFlags.DontSave;
                }

                if (overrideVolume.sharedProfile != m_RuntimeProfile)
                {
                    overrideVolume.sharedProfile = m_RuntimeProfile;
                }
            }

            VolumeProfile activeProfile = overrideVolume.sharedProfile;
            if (activeProfile == null)
            {
                return;
            }

            if (m_CachedProfile == activeProfile
                && m_AutoExposure != null
                && m_LocalExposure != null
                && m_SkyVolume != null
                && m_WhiteBalance != null
                && m_ColorAdjustments != null
                && m_Bloom != null)
            {
                return;
            }

            m_CachedProfile = activeProfile;

            if (!activeProfile.TryGet(out m_AutoExposure))
            {
                m_AutoExposure = activeProfile.Add<AutoExposure>(false);
            }

            if (!activeProfile.TryGet(out m_LocalExposure))
            {
                m_LocalExposure = activeProfile.Add<LocalExposure>(false);
            }

            if (!activeProfile.TryGet(out m_SkyVolume))
            {
                m_SkyVolume = activeProfile.Add<PhysicallyBasedSkyVolume>(false);
            }

            if (!activeProfile.TryGet(out m_WhiteBalance))
            {
                m_WhiteBalance = activeProfile.Add<WhiteBalance>(false);
            }

            if (!activeProfile.TryGet(out m_ColorAdjustments))
            {
                m_ColorAdjustments = activeProfile.Add<ColorAdjustments>(false);
            }

            if (!activeProfile.TryGet(out m_Bloom))
            {
                m_Bloom = activeProfile.Add<Bloom>(false);
            }
        }

        private void UpdateCelestialLights(
            float hour,
            out float sunElevationDeg,
            out float sunAzimuthDeg,
            out float sunLux,
            out float moonElevationDeg,
            out float moonLux)
        {
            float daySpan = Mathf.Max(2f, sunsetHour - sunriseHour);
            float nightSpan = 24f - daySpan;

            if (hour >= sunriseHour && hour <= sunsetHour)
            {
                float dayT = (hour - sunriseHour) / daySpan;
                sunElevationDeg = Mathf.Sin(dayT * Mathf.PI) * maxSunElevation;
                sunAzimuthDeg = Mathf.Repeat(solarAzimuthOffset - 90f + dayT * 180f, 360f);
            }
            else
            {
                float hoursSinceSunset = hour > sunsetHour ? (hour - sunsetHour) : (hour + (24f - sunsetHour));
                float nightT = Mathf.Clamp01(hoursSinceSunset / nightSpan);
                sunElevationDeg = -Mathf.Sin(nightT * Mathf.PI) * 55f;
                sunAzimuthDeg = Mathf.Repeat(solarAzimuthOffset + 90f + nightT * 180f, 360f);
            }

            sunLux = EvaluateAtmosphericLux(sunElevationDeg, maxSunLux, 14.0f, 0.22f);
            float sunAtmosphereScale = EvaluateSunAtmosphereScale(sunElevationDeg);

            float moonAzimuthDeg = Mathf.Repeat(sunAzimuthDeg + 180f, 360f);
            if (hour >= sunsetHour || hour <= sunriseHour)
            {
                float hoursSinceSunset = hour >= sunsetHour ? (hour - sunsetHour) : (hour + (24f - sunsetHour));
                float nightProgress = Mathf.Clamp01(hoursSinceSunset / nightSpan);
                moonElevationDeg = Mathf.Sin(nightProgress * Mathf.PI) * maxMoonElevation;
            }
            else
            {
                float dayT = (hour - sunriseHour) / daySpan;
                moonElevationDeg = -Mathf.Sin(dayT * Mathf.PI) * maxMoonElevation;
            }

            float nightPresence = 1f - SmoothStepRange(-6f, 1f, sunElevationDeg);
            float moonHorizonFade = SmoothStepRange(0f, 8f, moonElevationDeg);
            moonLux = maxMoonLux * nightPresence * moonHorizonFade;

            if (sunLight != null)
            {
                if (m_SunAdditionalData != null)
                {
                    if (m_SunAdditionalData.enableTimeOfDay)
                    {
                        m_SunAdditionalData.enableTimeOfDay = false;
                    }

                    if (!m_SunAdditionalData.interactsWithSky)
                    {
                        m_SunAdditionalData.interactsWithSky = true;
                    }

                    // Supply pure Top-Of-Atmosphere (TOA) solar irradiance to PhysicallyBasedSky
                    // independently of ground-level direct sunLux so nautical/civil twilight
                    // (-18 deg..0 deg) scatters naturally in the upper atmosphere with zero
                    // underground direct light leakage and zero double-reddening at sunrise/sunset.
                    if (!m_SunAdditionalData.useAtmosphereIlluminanceOverride)
                    {
                        m_SunAdditionalData.useAtmosphereIlluminanceOverride = true;
                    }

                    m_SunAdditionalData.atmosphereColor = new Color(1.00f, 0.98f, 0.95f, 1f);
                    m_SunAdditionalData.atmosphereIntensity = maxSunLux * sunAtmosphereScale;
                }

                Vector3 dirToSun = SphericalToDirection(sunElevationDeg, sunAzimuthDeg);
                sunLight.transform.rotation = LookFromCelestialDirection(dirToSun);
                if (sunLight.lightUnit != LightUnit.Lux)
                {
                    sunLight.lightUnit = LightUnit.Lux;
                }

                if (!Mathf.Approximately(sunLight.luxAtDistance, 1f))
                {
                    sunLight.luxAtDistance = 1f;
                }

                sunLight.intensity = sunLux;
                sunLight.color = EvaluateSunColor(sunElevationDeg);
                if (sunLight.useColorTemperature)
                {
                    sunLight.useColorTemperature = false;
                }

                bool sunDominant = sunElevationDeg > -1.0f;
                LightShadows targetSunShadows = sunDominant && sunLux > 1f ? LightShadows.Soft : LightShadows.None;
                if (sunLight.shadows != targetSunShadows)
                {
                    sunLight.shadows = targetSunShadows;
                }

                sunLight.shadowStrength = SmoothStepRange(0f, 3.5f, sunElevationDeg);
            }

            if (moonLight != null)
            {
                Vector3 dirToMoon = SphericalToDirection(moonElevationDeg, moonAzimuthDeg);
                moonLight.transform.rotation = LookFromCelestialDirection(dirToMoon);
                if (moonLight.lightUnit != LightUnit.Lux)
                {
                    moonLight.lightUnit = LightUnit.Lux;
                }

                if (!Mathf.Approximately(moonLight.luxAtDistance, 1f))
                {
                    moonLight.luxAtDistance = 1f;
                }

                moonLight.color = moonColor;
                moonLight.intensity = moonLux;
                if (moonLight.useColorTemperature)
                {
                    moonLight.useColorTemperature = false;
                }

                bool moonDominant = sunElevationDeg <= -1.0f && moonLux > 0.5f;
                LightShadows targetMoonShadows = moonDominant ? LightShadows.Soft : LightShadows.None;
                if (moonLight.shadows != targetMoonShadows)
                {
                    moonLight.shadows = targetMoonShadows;
                }

                moonLight.shadowStrength = moonDominant ? SmoothStepRange(-1.0f, -6.0f, sunElevationDeg) * 0.85f : 0f;

                if (m_MoonAdditionalData != null)
                {
                    bool moonSky = moonElevationDeg > -4f;
                    if (m_MoonAdditionalData.interactsWithSky != moonSky)
                    {
                        m_MoonAdditionalData.interactsWithSky = moonSky;
                    }
                }
            }
        }

        private void ApplyPostProcessing(in VividTimeOfDayKeyframe k)
        {
            if (!syncPostProcessing || overrideVolume == null)
            {
                return;
            }

            if (m_AutoExposure != null)
            {
                m_AutoExposure.active = true;
                m_AutoExposure.enabled.overrideState = true;
                m_AutoExposure.enabled.value = true;
                m_AutoExposure.exposureCompensation.overrideState = true;
                m_AutoExposure.exposureCompensation.value = k.exposureCompensation;
                m_AutoExposure.minEV100.overrideState = true;
                m_AutoExposure.minEV100.value = k.minEV100;
                m_AutoExposure.maxEV100.overrideState = true;
                m_AutoExposure.maxEV100.value = k.maxEV100;
                m_AutoExposure.percent.overrideState = true;
                float lowPct = Mathf.Clamp(k.histogramPercent.x, 1f, 98f);
                float highPct = Mathf.Clamp(k.histogramPercent.y, Mathf.Clamp(lowPct + 1f, 2f, 99f), 99f);
                m_AutoExposure.percent.value = new Vector2(lowPct, highPct);
            }

            if (m_LocalExposure != null)
            {
                m_LocalExposure.active = true;
                m_LocalExposure.enabled.overrideState = true;
                m_LocalExposure.enabled.value = true;
                m_LocalExposure.method.overrideState = true;
                m_LocalExposure.method.value = LocalExposureMethod.Fusion;
                m_LocalExposure.highlightContrastScale.overrideState = true;
                m_LocalExposure.highlightContrastScale.value = k.highlightContrastScale;
                m_LocalExposure.shadowContrastScale.overrideState = true;
                m_LocalExposure.shadowContrastScale.value = k.shadowContrastScale;
                m_LocalExposure.detailStrength.overrideState = true;
                m_LocalExposure.detailStrength.value = k.detailStrength;
                m_LocalExposure.middleGreyBias.overrideState = true;
                m_LocalExposure.middleGreyBias.value = k.middleGreyBias;
            }

            var ueAtmosphere = VividEnvironmentSceneRegistry.ResolveSkyAtmosphere(null);
            if (ueAtmosphere != null && syncAtmosphereOverrides)
            {
                var exposureGain = Mathf.Pow(2.0f, k.skyExposure);
                var skyTint = Color.Lerp(k.horizonTint, k.zenithTint, 0.5f);
                ueAtmosphere.skyLuminanceFactor = new Color(
                    Mathf.Max(0.0f, skyTint.r * exposureGain),
                    Mathf.Max(0.0f, skyTint.g * exposureGain),
                    Mathf.Max(0.0f, skyTint.b * exposureGain),
                    1.0f);
                // Map HDRP zenith aerosol opacity (~0.012 default) smoothly to UE5 mieScatteringScale (~0.003996 default).
                ueAtmosphere.mieScatteringScale = Mathf.Clamp(k.aerosolDensity * 0.333f, 0.0005f, 0.05f);
            }

            if (m_SkyVolume != null)
            {
                m_SkyVolume.active = syncAtmosphereOverrides && ueAtmosphere == null;
                if (syncAtmosphereOverrides && ueAtmosphere == null)
                {
                    m_SkyVolume.exposure.overrideState = true;
                    m_SkyVolume.exposure.value = k.skyExposure;
                    m_SkyVolume.aerosolDensity.overrideState = true;
                    m_SkyVolume.aerosolDensity.value = k.aerosolDensity;
                    m_SkyVolume.horizonTint.overrideState = true;
                    m_SkyVolume.horizonTint.value = k.horizonTint;
                    m_SkyVolume.zenithTint.overrideState = true;
                    m_SkyVolume.zenithTint.value = k.zenithTint;
                }
            }

            if (m_WhiteBalance != null)
            {
                m_WhiteBalance.active = true;
                m_WhiteBalance.temperature.overrideState = true;
                m_WhiteBalance.temperature.value = k.whiteBalanceTemperature;
                m_WhiteBalance.tint.overrideState = true;
                m_WhiteBalance.tint.value = k.whiteBalanceTint;
            }

            if (m_ColorAdjustments != null)
            {
                m_ColorAdjustments.active = true;
                m_ColorAdjustments.contrast.overrideState = true;
                m_ColorAdjustments.contrast.value = k.contrast;
                m_ColorAdjustments.saturation.overrideState = true;
                m_ColorAdjustments.saturation.value = k.saturation;
            }

            if (m_Bloom != null)
            {
                m_Bloom.active = k.bloomIntensity > 0.0001f;
                m_Bloom.intensity.overrideState = true;
                m_Bloom.intensity.value = k.bloomIntensity;
                m_Bloom.threshold.overrideState = true;
                m_Bloom.threshold.value = k.bloomThreshold;
                m_Bloom.scatter.overrideState = true;
                m_Bloom.scatter.value = k.bloomScatter;
            }
        }

        public static VividTimeOfDayKeyframe EvaluateKeyframes(VividTimeOfDayKeyframe[] sourceKeyframes, float hour)
        {
            if (sourceKeyframes == null || sourceKeyframes.Length == 0)
            {
                return default;
            }

            int count = sourceKeyframes.Length;
            if (count == 1)
            {
                return sourceKeyframes[0];
            }

            int prevIndex = 0;
            int nextIndex = 0;
            float bestPrevDist = float.PositiveInfinity;
            float bestNextDist = float.PositiveInfinity;

            for (int i = 0; i < count; i++)
            {
                float kh = Mathf.Repeat(sourceKeyframes[i].hour, 24f);
                float distBehind = Mathf.Repeat(hour - kh, 24f);
                float distAhead = Mathf.Repeat(kh - hour, 24f);

                if (distBehind < bestPrevDist)
                {
                    bestPrevDist = distBehind;
                    prevIndex = i;
                }

                if (distAhead < bestNextDist)
                {
                    bestNextDist = distAhead;
                    nextIndex = i;
                }
            }

            if (prevIndex == nextIndex || bestPrevDist < 1e-4f)
            {
                return sourceKeyframes[prevIndex];
            }

            float span = bestPrevDist + bestNextDist;
            float linearT = span > 1e-4f ? Mathf.Clamp01(bestPrevDist / span) : 0f;
            float t = linearT * linearT * (3f - 2f * linearT);
            return VividTimeOfDayKeyframe.Lerp(in sourceKeyframes[prevIndex], in sourceKeyframes[nextIndex], t);
        }

        protected static float SmoothStepRange(float edge0, float edge1, float value)
        {
            float t = Mathf.InverseLerp(edge0, edge1, value);
            return t * t * (3f - 2f * t);
        }

        /// <summary>
        /// Evaluates the top-of-atmosphere (TOA) solar irradiance multiplier fed into
        /// PhysicallyBasedSky across astronomical/nautical/civil twilight and daytime.
        /// Below -18 deg returns 0 (astronomical night). Between -9.5 deg and +20 deg,
        /// applies a smooth grazing-horizon envelope to approximate tropospheric horizon
        /// extinction and prevent the cloudless stratospheric-to-tropospheric density cliff
        /// from clipping the forward-scattering sky while shadowed streets and night lights
        /// are still adapting. Net sky radiance remains strictly monotonic with elevation.
        /// </summary>
        protected static float EvaluateSunAtmosphereScale(float sunElevationDeg)
        {
            float twilightOn = SmoothStepRange(-18f, -11.5f, sunElevationDeg);
            if (twilightOn <= 0f)
            {
                return 0f;
            }

            float intoGrazing = SmoothStepRange(-9.5f, -3.5f, sunElevationDeg);
            float outOfGrazing = SmoothStepRange(0.5f, 20.0f, sunElevationDeg);
            float grazingFactor = Mathf.Lerp(1.0f, 0.12f, intoGrazing * (1.0f - outOfGrazing));
            return twilightOn * grazingFactor;
        }

        protected static float EvaluateAtmosphericLux(float elevationDeg, float maxLux, float horizonFadeDeg, float extinction)
        {
            if (maxLux <= 0f || elevationDeg <= 0f)
            {
                return 0f;
            }

            float horizonFade = SmoothStepRange(0f, horizonFadeDeg, elevationDeg);
            float clampedElev = Mathf.Clamp(elevationDeg, 0.001f, 90f);
            float sinElev = Mathf.Sin(clampedElev * Mathf.Deg2Rad);
            float airMass = 1f / (sinElev + 0.50572f * Mathf.Pow(clampedElev + 6.07995f, -1.6364f));
            float zenithAirMass = 1f / (1f + 0.50572f * Mathf.Pow(96.07995f, -1.6364f));
            float atmosphericScale = Mathf.Exp(-extinction * Mathf.Max(airMass - zenithAirMass, 0f));
            return maxLux * horizonFade * atmosphericScale;
        }

        protected virtual Color EvaluateSunColor(float elevationDeg)
        {
            Color horizonColor = new Color(1.00f, 0.72f, 0.46f, 1f);
            Color goldenColor = new Color(1.00f, 0.86f, 0.68f, 1f);
            Color dayColor = new Color(1.00f, 0.98f, 0.95f, 1f);

            if (elevationDeg <= 12f)
            {
                float t = SmoothStepRange(0f, 12f, elevationDeg);
                return Color.Lerp(horizonColor, goldenColor, t);
            }

            float dayBlend = SmoothStepRange(12f, 40f, elevationDeg);
            return Color.Lerp(goldenColor, dayColor, dayBlend);
        }

        private static Vector3 SphericalToDirection(float elevationDeg, float azimuthDeg)
        {
            float elevRad = elevationDeg * Mathf.Deg2Rad;
            float azimRad = azimuthDeg * Mathf.Deg2Rad;
            float cosElev = Mathf.Cos(elevRad);
            var dir = new Vector3(
                Mathf.Sin(azimRad) * cosElev,
                Mathf.Sin(elevRad),
                Mathf.Cos(azimRad) * cosElev);
            return dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.up;
        }

        private static Quaternion LookFromCelestialDirection(Vector3 directionToBody)
        {
            Vector3 forward = directionToBody.sqrMagnitude > 1e-6f ? -directionToBody.normalized : Vector3.down;
            Vector3 up = Mathf.Abs(Vector3.Dot(forward, Vector3.up)) > 0.999f ? Vector3.forward : Vector3.up;
            return Quaternion.LookRotation(forward, up);
        }
    }
}
