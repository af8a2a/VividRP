using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// Matches UE 5.7.4 <c>ESkyLightSourceType</c>.
    /// </summary>
    public enum VividSkyLightSourceType
    {
        /// <summary>Captures the active scene sky (SkyAtmosphere + future clouds) into a GPU cubemap without the sun disk.</summary>
        CapturedScene = 0,

        /// <summary>Uses a user-specified HDRI cubemap for IBL (and optionally renders it as the visual sky background).</summary>
        SpecifiedCubemap = 1
    }

    /// <summary>
    /// UE 5.7.4 <c>USkyLightComponent</c>-aligned scene component unifying IBL diffuse/specular environment lighting
    /// and HDRI sky authoring without requiring a separate Volume Stack.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("VividRP/Environment/Sky Light")]
    public sealed class VividSkyLight : MonoBehaviour, IVividEnvironmentPriorityComponent
    {
        [Header("Scene Selection")]
        [Tooltip("Higher priority wins when multiple Sky Light components are active in the same scene.")]
        public int priority = 0;

        [Header("Light Source")]
        [Tooltip("CapturedScene dynamically captures SkyAtmosphere (excluding sun disk); SpecifiedCubemap uses an HDRI Cubemap.")]
        public VividSkyLightSourceType sourceType = VividSkyLightSourceType.CapturedScene;

        [Tooltip("Source cubemap used when Source Type is SpecifiedCubemap.")]
        public Cubemap cubemap;

        [Range(0.0f, 360.0f)]
        [Tooltip("Rotation angle in degrees around the world Y axis when using SpecifiedCubemap.")]
        public float sourceCubemapAngleDeg = 0.0f;

        [Tooltip("When Source Type is SpecifiedCubemap and no SkyAtmosphere renders the sky, draw this cubemap as the sky background.")]
        public bool renderCubemapAsSkyBackground = true;

        [Header("Lighting & Scattering")]
        [Min(0.0f)]
        [Tooltip("Overall linear intensity multiplier applied to diffuse and specular sky lighting.")]
        public float intensity = 1.0f;

        [ColorUsage(false, false)]
        [Tooltip("Tint applied to sky light radiance.")]
        public Color lightColor = Color.white;

        [Min(0.0f)]
        [Tooltip("Multiplier controlling how strongly sky light illuminates VolumetricFog and LocalFogVolumes.")]
        public float volumetricScatteringIntensity = 1.0f;

        [Header("Capture & Convolution")]
        [Tooltip("When enabled in CapturedScene mode, automatically recaptures and convolves the sky cubemap when atmosphere/sun parameters change.")]
        public bool realTimeCapture = true;

        [Tooltip("Resolution per face of the captured sky cubemap (power of two, clamped to 32..512).")]
        public int cubemapResolution = 128;

        [Tooltip("Quality tier for GPU GGX specular cubemap convolution.")]
        public SkyGeneratedCubemapQuality specularQuality = SkyGeneratedCubemapQuality.Medium;

        [Header("Lower Hemisphere")]
        [Tooltip("Replaces the lower hemisphere of the captured sky light with a solid color to prevent sky light leaking from below the planet.")]
        public bool lowerHemisphereIsSolidColor = true;

        [ColorUsage(false, false)]
        [Tooltip("Solid color applied to the lower hemisphere when Lower Hemisphere Is Solid Color is enabled.")]
        public Color lowerHemisphereColor = Color.black;

        private int m_RecaptureVersion;

        int IVividEnvironmentPriorityComponent.Priority => priority;

        internal int RecaptureVersion => m_RecaptureVersion;

        /// <summary>
        /// Forces the sky light capture and IBL/SH convolution to refresh on the next rendered frame.
        /// </summary>
        public void Recapture()
        {
            unchecked
            {
                m_RecaptureVersion++;
            }
        }

        public int GetClampedCubemapResolution()
        {
            return Mathf.Clamp(Mathf.ClosestPowerOfTwo(Mathf.Max(32, cubemapResolution)), 32, 512);
        }

        public Color GetEffectiveColorMultiplier()
        {
            var lin = lightColor.linear;
            var scale = Mathf.Max(0.0f, intensity);
            return new Color(lin.r * scale, lin.g * scale, lin.b * scale, 1.0f);
        }

        private void OnEnable()
        {
            VividEnvironmentSceneRegistry.Register(this);
        }

        private void OnDisable()
        {
            VividEnvironmentSceneRegistry.Unregister(this);
        }

        private void OnValidate()
        {
            sourceCubemapAngleDeg = Mathf.Repeat(sourceCubemapAngleDeg, 360.0f);
            intensity = Mathf.Max(0.0f, intensity);
            volumetricScatteringIntensity = Mathf.Max(0.0f, volumetricScatteringIntensity);
            cubemapResolution = GetClampedCubemapResolution();
        }
    }
}
