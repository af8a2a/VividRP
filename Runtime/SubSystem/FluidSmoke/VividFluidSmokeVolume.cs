using System;
using UnityEngine;

namespace VividRP.Runtime
{
    public enum VividFluidAdvectionMethod
    {
        SemiLagrangian = 0,
        MacCormack = 1
    }

    public enum VividFluidVelocityResolutionScale
    {
        Full = 1,
        Half = 2
    }

    [Flags]
    public enum VividFluidBoundaryMask : uint
    {
        None = 0,
        OpenMinX = 1u << 0,
        OpenMaxX = 1u << 1,
        OpenMinY = 1u << 2,
        OpenMaxY = 1u << 3,
        OpenMinZ = 1u << 4,
        OpenMaxZ = 1u << 5,
        AllOpen = OpenMinX | OpenMaxX | OpenMinY | OpenMaxY | OpenMinZ | OpenMaxZ,
        OpenSidesAndTop = OpenMinX | OpenMaxX | OpenMaxY | OpenMinZ | OpenMaxZ
    }

    public enum VividHvDownsampleFactor
    {
        Full = 1,
        Half = 2
    }

    public enum VividHvUpsampleMode
    {
        Off = 0,
        Nearest = 1,
        Bilinear = 2
    }

    public enum VividHvFilterMode
    {
        Off = 0,
        Bilateral = 1,
        Gaussian3x3 = 2,
        Gaussian5x5 = 3
    }

    /// <summary>
    /// Real-time interactive 3D fluid smoke volume aligned with UE 5.7.4 <c>NiagaraFluids</c> (<c>Grid3D_Gas</c>)
    /// simulation stages and <c>HeterogeneousVolumes</c> (<c>LiveShadingPipeline</c>) rendering contracts.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("VividRP/Fluid Smoke/Fluid Smoke Volume")]
    public sealed class VividFluidSmokeVolume : MonoBehaviour
    {
        public const int MinGridResolution = 16;
        public const int MaxGridResolution = 192;
        public const int MinLightingCacheResolution = 8;
        public const int MaxLightingCacheResolution = 96;

        [Header("Domain & Grid")]
        [Tooltip("Full box dimensions (Width, Height, Depth) in local meters. Multiplied by Transform lossyScale.")]
        public Vector3 boundsSize = new Vector3(6.0f, 6.0f, 6.0f);

        [Tooltip("3D density/temperature grid resolution (clamped to 16..192 per axis).")]
        public Vector3Int gridResolution = new Vector3Int(64, 64, 64);

        [Tooltip("Velocity/pressure grid resolution divisor relative to density grid (Half cuts pressure solve cost by ~8x).")]
        public VividFluidVelocityResolutionScale velocityResolutionScale = VividFluidVelocityResolutionScale.Half;

        [Tooltip("Which faces of the simulation box allow outflow (open) versus solid wall containment (closed).")]
        public VividFluidBoundaryMask openBoundaries = VividFluidBoundaryMask.OpenSidesAndTop;

        [Header("Fluid Simulation (UE Grid3D_Gas)")]
        [Tooltip("Advance simulation while in Edit Mode when rendering SceneView/GameView.")]
        public bool simulateInEditMode = true;

        [Range(1.0f / 120.0f, 1.0f / 15.0f)]
        [Tooltip("Fixed simulation substep delta time in seconds.")]
        public float fixedDeltaTime = 1.0f / 60.0f;

        [Range(1, 4)]
        [Tooltip("Maximum simulation substeps executed per rendered world frame.")]
        public int maxSubsteps = 2;

        [Tooltip("Advection scheme for velocity and scalar fields (MacCormack preserves sharper smoke curls).")]
        public VividFluidAdvectionMethod advectionMethod = VividFluidAdvectionMethod.MacCormack;

        [Tooltip("Upward (+Y) thermal buoyancy acceleration factor.")]
        public float buoyancy = 1.2f;

        [Tooltip("Baseline ambient temperature subtracted before computing thermal buoyancy.")]
        public float ambientTemperature = 0.0f;

        [Min(0.0f)]
        [Tooltip("Exponential smoke density dissipation rate (1/s).")]
        public float densityDissipation = 0.25f;

        [Min(0.0f)]
        [Tooltip("Exponential temperature cooling rate (1/s).")]
        public float temperatureDissipation = 0.6f;

        [Min(0.0f)]
        [Tooltip("Velocity drag/dissipation rate (1/s).")]
        public float velocityDissipation = 0.08f;

        [Min(0.0f)]
        [Tooltip("Vorticity confinement strength to restore small-scale rolling smoke detail.")]
        public float vorticityStrength = 1.5f;

        [Range(4, 64)]
        [Tooltip("Jacobi / Red-Black Gauss-Seidel pressure projection iterations per substep.")]
        public int pressureIterations = 20;

        [Tooltip("Sample VividRP GlobalSDF clipmap for automatic static scene wall/floor obstacle collision.")]
        public bool enableGlobalSdfCollision = true;

        [Min(0.0f)]
        [Tooltip("Surface distance bias (meters) when rasterizing GlobalSDF into the fluid obstacle grid.")]
        public float globalSdfSurfaceBiasMeters = 0.05f;

        [Header("Wind Coupling (VividWindSystem + Local Override)")]
        [Range(0.0f, 3.0f)]
        [Tooltip("Influence multiplier for scene-wide VividWindSystem (VividGlobalWind & VividLocalWindZone).")]
        public float windInfluence = 1.0f;

        [Tooltip("Additional constant per-volume ambient world-space wind velocity (m/s).")]
        public Vector3 ambientWindVelocity = Vector3.zero;

        [Min(0.0f)]
        [Tooltip("Simple low-frequency procedural wind gust amplitude (m/s).")]
        public float windTurbulenceAmplitude = 0.25f;

        [Min(0.0f)]
        [Tooltip("Procedural wind turbulence frequency (Hz).")]
        public float windTurbulenceFrequency = 0.35f;

        [Header("Appearance & Shading (UE 5.7.4 HV)")]
        [ColorUsage(false, false)]
        [Tooltip("Single-scattering albedo of the smoke medium.")]
        public Color smokeAlbedo = new Color(0.85f, 0.85f, 0.85f, 1.0f);

        [Min(0.0f)]
        [Tooltip("Extinction scale converting unit smoke density to optical extinction (1/m).")]
        public float extinctionScale = 4.0f;

        [Range(-0.9f, 0.9f)]
        [Tooltip("Henyey-Greenstein phase anisotropy g (0.0 matches UE HV isotropic LightingCache baseline).")]
        public float scatteringPhaseG = 0.0f;

        [ColorUsage(false, true)]
        [Tooltip("Optional hot-smoke / ember emission tint modulated by temperature above threshold.")]
        public Color emissionColor = Color.black;

        [Min(0.0f)]
        [Tooltip("Temperature threshold above which emission starts contributing.")]
        public float emissionTemperatureThreshold = 1.5f;

        [Min(0.0f)]
        [Tooltip("Multiplier for temperature-driven emission.")]
        public float emissionTemperatureScale = 0.0f;

        [Min(0.0f)]
        [Tooltip("SkyLight / indirect ambient inscattering multiplier (UE IndirectInscatteringFactor).")]
        public float indirectInscatteringFactor = 1.0f;

        [Header("Heterogeneous Volumes Quality (UE 5.7.4 HV)")]
        [Tooltip("3D LightingCache resolution (UE LIGHTING_CACHE_INSCATTERING).")]
        public Vector3Int lightingCacheResolution = new Vector3Int(32, 32, 32);

        [Range(0.25f, 4.0f)]
        [Tooltip("Primary camera raymarch step multiplier relative to voxel size (UE StepFactor).")]
        public float stepFactor = 1.0f;

        [Range(0.5f, 8.0f)]
        [Tooltip("Shadow transmittance raymarch step multiplier (UE ShadowStepFactor).")]
        public float shadowStepFactor = 2.0f;

        [Range(16, 512)]
        [Tooltip("Maximum raymarch steps per ray (UE r.HeterogeneousVolumes.MaxStepCount).")]
        public int maxStepCount = 256;

        [Min(1.0f)]
        [Tooltip("Maximum camera trace distance in meters (UE 30000 cm = 300 m).")]
        public float maxTraceDistanceMeters = 300.0f;

        [Min(1.0f)]
        [Tooltip("Maximum shadow trace distance in meters (UE 30000 cm = 300 m).")]
        public float maxShadowTraceDistanceMeters = 300.0f;

        [Tooltip("Screen-space raymarching resolution divisor (UE r.HeterogeneousVolumes.DownsampleFactor).")]
        public VividHvDownsampleFactor downsampleFactor = VividHvDownsampleFactor.Half;

        [Tooltip("Upsampling mode when DownsampleFactor > 1 (UE r.HeterogeneousVolumes.Upsample).")]
        public VividHvUpsampleMode upsampleMode = VividHvUpsampleMode.Bilinear;

        [Tooltip("Spatial smoothing filter applied during upsampling (UE r.HeterogeneousVolumes.Filter).")]
        public VividHvFilterMode filterMode = VividHvFilterMode.Bilateral;

        [Tooltip("Enable BlueNoise ray-start jittering to trade banding for high-frequency noise (UE bJitter).")]
        public bool jitter = true;

        [Tooltip("Build an ExistenceMask to skip empty air voxels during LightingCache evaluation.")]
        public bool useExistenceMask = true;

        [Tooltip("Optionally inject low-frequency density into UE VolumetricFogPass Froxel grid.")]
        public bool injectIntoVolumetricFog = false;

        [Range(0.0f, 2.0f)]
        [Tooltip("Extinction multiplier when injecting this volume into VolumetricFogPass (keeps atmospheric god-rays balanced alongside HV).")]
        public float volumetricFogInjectionScale = 0.35f;

        [Range(-127, 127)]
        [Tooltip("Sorting priority when multiple volumes overlap. Higher values draw in front of lower values.")]
        public int sortPriority = 0;

        private bool m_ResetRequested;

        public bool ResetRequested => m_ResetRequested;

        public void RequestSimulationReset()
        {
            m_ResetRequested = true;
        }

        internal bool ConsumeResetRequest()
        {
            var requested = m_ResetRequested;
            m_ResetRequested = false;
            return requested;
        }

        public Vector3 GetWorldBoundsSizeMeters()
        {
            var scale = transform.lossyScale;
            return new Vector3(
                Mathf.Max(boundsSize.x, 0.1f) * Mathf.Max(Mathf.Abs(scale.x), 1e-4f),
                Mathf.Max(boundsSize.y, 0.1f) * Mathf.Max(Mathf.Abs(scale.y), 1e-4f),
                Mathf.Max(boundsSize.z, 0.1f) * Mathf.Max(Mathf.Abs(scale.z), 1e-4f));
        }

        public Vector3 GetLocalBoundsExtentMeters()
        {
            return GetWorldBoundsSizeMeters() * 0.5f;
        }

        public Vector3Int GetClampedGridResolution()
        {
            return new Vector3Int(
                Mathf.Clamp(gridResolution.x, MinGridResolution, MaxGridResolution),
                Mathf.Clamp(gridResolution.y, MinGridResolution, MaxGridResolution),
                Mathf.Clamp(gridResolution.z, MinGridResolution, MaxGridResolution));
        }

        public Vector3Int GetVelocityGridResolution()
        {
            var densityRes = GetClampedGridResolution();
            var divisor = (int)velocityResolutionScale;
            if (divisor <= 1)
                return densityRes;

            return new Vector3Int(
                Mathf.Max(MinGridResolution / 2, (densityRes.x + divisor - 1) / divisor),
                Mathf.Max(MinGridResolution / 2, (densityRes.y + divisor - 1) / divisor),
                Mathf.Max(MinGridResolution / 2, (densityRes.z + divisor - 1) / divisor));
        }

        public Vector3Int GetClampedLightingCacheResolution()
        {
            var densityRes = GetClampedGridResolution();
            return new Vector3Int(
                Mathf.Clamp(lightingCacheResolution.x, MinLightingCacheResolution, Mathf.Min(MaxLightingCacheResolution, densityRes.x)),
                Mathf.Clamp(lightingCacheResolution.y, MinLightingCacheResolution, Mathf.Min(MaxLightingCacheResolution, densityRes.y)),
                Mathf.Clamp(lightingCacheResolution.z, MinLightingCacheResolution, Mathf.Min(MaxLightingCacheResolution, densityRes.z)));
        }

        /// <summary>
        /// Rigid local-to-world matrix whose local space is expressed in meters centered at the transform origin,
        /// with scale absorbed into <see cref="GetLocalBoundsExtentMeters"/> so ray step sizes remain isotropic in meters.
        /// </summary>
        public Matrix4x4 GetMeterLocalToWorldMatrix()
        {
            return Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
        }

        public Matrix4x4 GetMeterWorldToLocalMatrix()
        {
            return GetMeterLocalToWorldMatrix().inverse;
        }

        public Bounds ComputeWorldBounds()
        {
            var extent = GetLocalBoundsExtentMeters();
            var rot = Matrix4x4.Rotate(transform.rotation);
            var absExtent = new Vector3(
                Mathf.Abs(rot.m00) * extent.x + Mathf.Abs(rot.m01) * extent.y + Mathf.Abs(rot.m02) * extent.z,
                Mathf.Abs(rot.m10) * extent.x + Mathf.Abs(rot.m11) * extent.y + Mathf.Abs(rot.m12) * extent.z,
                Mathf.Abs(rot.m20) * extent.x + Mathf.Abs(rot.m21) * extent.y + Mathf.Abs(rot.m22) * extent.z);
            return new Bounds(transform.position, absExtent * 2.0f);
        }

        public bool IsContributing()
        {
            var size = GetWorldBoundsSizeMeters();
            return size.x > 1e-3f && size.y > 1e-3f && size.z > 1e-3f
                && (extinctionScale > 0.0f || emissionTemperatureScale > 0.0f);
        }

        private void OnEnable()
        {
            VividFluidSmokeSceneRegistry.Register(this);
        }

        private void OnDisable()
        {
            VividFluidSmokeSceneRegistry.Unregister(this);
        }

        private void OnValidate()
        {
            boundsSize.x = Mathf.Max(boundsSize.x, 0.1f);
            boundsSize.y = Mathf.Max(boundsSize.y, 0.1f);
            boundsSize.z = Mathf.Max(boundsSize.z, 0.1f);
            gridResolution = GetClampedGridResolution();
            lightingCacheResolution = GetClampedLightingCacheResolution();
            fixedDeltaTime = Mathf.Clamp(fixedDeltaTime, 1.0f / 120.0f, 1.0f / 15.0f);
            maxSubsteps = Mathf.Clamp(maxSubsteps, 1, 4);
            pressureIterations = Mathf.Clamp(pressureIterations, 4, 64);
            maxStepCount = Mathf.Clamp(maxStepCount, 16, 512);
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            var prevMatrix = Gizmos.matrix;
            Gizmos.matrix = GetMeterLocalToWorldMatrix();
            var size = GetWorldBoundsSizeMeters();
            Gizmos.color = new Color(0.35f, 0.85f, 1.0f, 0.9f);
            Gizmos.DrawWireCube(Vector3.zero, size);
            Gizmos.color = new Color(0.35f, 0.85f, 1.0f, 0.08f);
            Gizmos.DrawCube(Vector3.zero, size);
            Gizmos.matrix = prevMatrix;
        }
#endif
    }
}
