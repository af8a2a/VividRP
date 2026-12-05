using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// UE 5.7.4 <c>USkyAtmosphereComponent</c>-aligned physical sky and aerial perspective component.
    /// Replaces legacy HDRP <c>PhysicallyBasedSkyVolume</c> + <c>SkySettingsVolume</c> split.
    /// All radii, altitudes, and scale heights are in kilometers; scattering/absorption scales are in 1/km.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("VividRP/Environment/Sky Atmosphere")]
    public sealed class VividSkyAtmosphere : MonoBehaviour, IVividEnvironmentPriorityComponent
    {
        public const float EarthBottomRadiusKm = 6360.0f;
        public const float EarthAtmosphereHeightKm = 60.0f;
        public const float EarthRayleighScaleHeightKm = 8.0f;
        public const float EarthMieScaleHeightKm = 1.2f;

        [Header("Scene Selection")]
        [Tooltip("Higher priority wins when multiple Sky Atmosphere components are active in the same scene.")]
        public int priority = 0;

        [Header("Planet")]
        [Tooltip("Controls how the planet center and sea level relate to world space and this component's Transform.")]
        public VividSkyAtmosphereTransformMode transformMode = VividSkyAtmosphereTransformMode.PlanetTopAtAbsoluteWorldOrigin;

        [Range(0.1f, 10000.0f)]
        [Tooltip("Radius from planet center to ground level in kilometers (Earth default: 6360 km).")]
        public float bottomRadiusKm = EarthBottomRadiusKm;

        [Tooltip("Ground albedo (sRGB color) that tints multi-scattered light bouncing off the planet surface.")]
        public Color groundAlbedo = new(170.0f / 255.0f, 170.0f / 255.0f, 170.0f / 255.0f, 1.0f);

        [Header("Atmosphere")]
        [Min(0.1f)]
        [Tooltip("Height of the atmosphere layer above the ground in kilometers (Earth default: 60 km).")]
        public float atmosphereHeightKm = EarthAtmosphereHeightKm;

        [Range(0.0f, 100.0f)]
        [Tooltip("Multiplier applied to multiple scattering events.")]
        public float multiScatteringFactor = 1.0f;

        [Range(0.25f, 8.0f)]
        [Tooltip("Scales the atmosphere ray marching sample count (clamped to quality limits).")]
        public float traceSampleCountScale = 1.0f;

        [Header("Atmosphere - Rayleigh")]
        [Min(0.0f)]
        [Tooltip("Rayleigh scattering coefficient scale in 1/km (Earth default: 0.0331).")]
        public float rayleighScatteringScale = 0.033100f;

        [ColorUsage(false, false)]
        [Tooltip("Normalized Rayleigh scattering color at sea level (linear).")]
        public Color rayleighScattering = new(0.005802f / 0.033100f, 0.013558f / 0.033100f, 1.0f, 1.0f);

        [Min(0.001f)]
        [Tooltip("Exponential scale height for Rayleigh density in kilometers (Earth default: 8.0 km).")]
        public float rayleighExponentialDistributionKm = EarthRayleighScaleHeightKm;

        [Header("Atmosphere - Mie")]
        [Min(0.0f)]
        [Tooltip("Mie scattering coefficient scale in 1/km (Earth default: 0.003996).")]
        public float mieScatteringScale = 0.003996f;

        [ColorUsage(false, false)]
        [Tooltip("Mie scattering color at sea level (linear).")]
        public Color mieScattering = Color.white;

        [Min(0.0f)]
        [Tooltip("Mie absorption coefficient scale in 1/km (Earth default: 0.000444).")]
        public float mieAbsorptionScale = 0.000444f;

        [ColorUsage(false, false)]
        [Tooltip("Mie absorption color at sea level (linear).")]
        public Color mieAbsorption = Color.white;

        [Range(0.0f, 0.999f)]
        [Tooltip("Mie phase anisotropy (Henyey-Greenstein g). Higher values sharpen forward sun halo.")]
        public float mieAnisotropy = 0.8f;

        [Min(0.001f)]
        [Tooltip("Exponential scale height for Mie aerosol density in kilometers (Earth default: 1.2 km).")]
        public float mieExponentialDistributionKm = EarthMieScaleHeightKm;

        [Header("Atmosphere - Absorption (Ozone)")]
        [Min(0.0f)]
        [Tooltip("Absorption coefficient scale in 1/km for the ozone tent layer (Earth default: 0.001881).")]
        public float otherAbsorptionScale = 0.001881f;

        [ColorUsage(false, false)]
        [Tooltip("Normalized ozone absorption color (linear).")]
        public Color otherAbsorption = new(0.000650f / 0.001881f, 1.0f, 0.000085f / 0.001881f, 1.0f);

        [Tooltip("Altitude-based tent distribution representing Earth's ozone layer.")]
        public VividAtmosphereTentDistribution otherTentDistribution = VividAtmosphereTentDistribution.EarthOzoneDefault;

        [Header("Art Direction")]
        [ColorUsage(false, true)]
        [Tooltip("Scales the luminance of sky pixels (affects SkyLight real-time capture).")]
        public Color skyLuminanceFactor = Color.white;

        [ColorUsage(false, true)]
        [Tooltip("Scales the luminance of both sky and aerial perspective.")]
        public Color skyAndAerialPerspectiveLuminanceFactor = Color.white;

        [Min(0.0f)]
        [Tooltip("Scales view distance when evaluating aerial perspective (values > 1 thicken distant haze).")]
        public float aerialPerspectiveViewDistanceScale = 1.0f;

        [Range(0.0f, 1.0f)]
        [Tooltip("Scales how strongly SkyAtmosphere contributes ambient and directional light to ExponentialHeightFog.")]
        public float heightFogContribution = 1.0f;

        [Range(-90.0f, 90.0f)]
        [Tooltip("Minimum light elevation angle (degrees) used to evaluate sun transmittance at ground level.")]
        public float transmittanceMinLightElevationAngle = -90.0f;

        [Min(0.001f)]
        [Tooltip("Start distance in kilometers where aerial perspective begins (Earth default: 0.1 km = 100 m).")]
        public float aerialPerspectiveStartDepthKm = 0.1f;

        [Header("Sun Disk & Directional Light Coupling")]
        [Tooltip("Renders the physical sun disk in the main view sky pass (always excluded from SkyLight IBL capture).")]
        public bool renderSunDisk = true;

        [Min(0.01f)]
        [Tooltip("Multiplier for the sun angular diameter (1.0 = ~0.5357 deg).")]
        public float sunDiskAngularDiameterScale = 1.0f;

        [Tooltip("Automatically attenuates and tints the main directional light using physical atmospheric transmittance at ground level.")]
        public bool applyTransmittanceToDirectionalLight = true;

        int IVividEnvironmentPriorityComponent.Priority => priority;

        public VividAtmosphereSetup BuildSetup()
        {
            return VividAtmosphereSetup.BuildFrom(this);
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
            bottomRadiusKm = Mathf.Clamp(bottomRadiusKm, 0.1f, 10000.0f);
            atmosphereHeightKm = Mathf.Max(0.1f, atmosphereHeightKm);
            multiScatteringFactor = Mathf.Clamp(multiScatteringFactor, 0.0f, 100.0f);
            traceSampleCountScale = Mathf.Clamp(traceSampleCountScale, 0.25f, 8.0f);
            rayleighScatteringScale = Mathf.Max(0.0f, rayleighScatteringScale);
            rayleighExponentialDistributionKm = Mathf.Max(0.001f, rayleighExponentialDistributionKm);
            mieScatteringScale = Mathf.Max(0.0f, mieScatteringScale);
            mieAbsorptionScale = Mathf.Max(0.0f, mieAbsorptionScale);
            mieAnisotropy = Mathf.Clamp(mieAnisotropy, 0.0f, 0.999f);
            mieExponentialDistributionKm = Mathf.Max(0.001f, mieExponentialDistributionKm);
            otherAbsorptionScale = Mathf.Max(0.0f, otherAbsorptionScale);
            otherTentDistribution.tipAltitudeKm = Mathf.Max(0.0f, otherTentDistribution.tipAltitudeKm);
            otherTentDistribution.tipValue = Mathf.Clamp01(otherTentDistribution.tipValue);
            otherTentDistribution.widthKm = Mathf.Max(0.0f, otherTentDistribution.widthKm);
            aerialPerspectiveViewDistanceScale = Mathf.Max(0.0f, aerialPerspectiveViewDistanceScale);
            heightFogContribution = Mathf.Clamp01(heightFogContribution);
            transmittanceMinLightElevationAngle = Mathf.Clamp(transmittanceMinLightElevationAngle, -90.0f, 90.0f);
            aerialPerspectiveStartDepthKm = Mathf.Max(0.001f, aerialPerspectiveStartDepthKm);
            sunDiskAngularDiameterScale = Mathf.Max(0.01f, sunDiskAngularDiameterScale);
        }
    }
}
