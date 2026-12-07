using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// Plays back an offline baked Sparse Volume Texture sequence (<see cref="VividSparseVolumeAsset"/> / OpenVDB)
    /// through VividRP's unified UE 5.7.4 <c>HeterogeneousVolumes</c> (<c>FVolumeSampleContext</c>) pipeline,
    /// sharing LightingCache, VSM shadows, Self-Shadowing, BeerShadowMap occlusion, and front-to-back sorting
    /// seamlessly with real-time <see cref="VividFluidSmokeVolume"/> instances.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("VividRP/Fluid Smoke/Sparse Volume (SVT / OpenVDB)")]
    public sealed class VividSparseVolumeComponent : MonoBehaviour
    {
        [Header("Sparse Volume Sequence")]
        [Tooltip("Baked .vividsvt Sparse Volume Texture asset (imported from OpenVDB or baked from FluidSmoke).")]
        public VividSparseVolumeAsset asset;

        [Tooltip("Automatically advance sequence playback while in Edit Mode.")]
        public bool playInEditMode = true;

        [Tooltip("Play or pause animated frame progression.")]
        public bool isPlaying = true;

        [Tooltip("Loop sequence playback when reaching the end of the frame range.")]
        public bool loop = true;

        [Range(-4.0f, 4.0f)]
        [Tooltip("Playback speed multiplier relative to the asset's baked frame rate.")]
        public float playbackSpeed = 1.0f;

        [Min(0.0f)]
        [Tooltip("Current floating-point playback frame index (supports timeline scrubbing & sub-frame interpolation).")]
        public float currentFrame = 0.0f;

        [Tooltip("Smoothly interpolate between Frame N and Frame N+1 in shader using dual page tables into the shared physical tile pool.")]
        public bool enableFrameInterpolation = true;

        [Header("Domain & Bounds")]
        [Tooltip("Use the baked bounding box size from the VividSparseVolumeAsset.")]
        public bool useAssetBounds = true;

        [Tooltip("Custom local bounding box dimensions in meters when Use Asset Bounds is disabled.")]
        public Vector3 customBoundsSize = new Vector3(6.0f, 6.0f, 6.0f);

        [Header("Appearance & Shading (UE 5.7.4 HV)")]
        [ColorUsage(false, false)]
        [Tooltip("Single-scattering albedo of the sparse volume medium.")]
        public Color smokeAlbedo = new Color(0.86f, 0.88f, 0.90f, 1.0f);

        [Min(0.0f)]
        [Tooltip("Extinction multiplier converting stored density to optical extinction (1/m).")]
        public float extinctionScale = 4.0f;

        [Range(-0.9f, 0.9f)]
        [Tooltip("Henyey-Greenstein phase anisotropy g (0.0 matches UE HV isotropic LightingCache baseline).")]
        public float scatteringPhaseG = 0.0f;

        [ColorUsage(false, true)]
        [Tooltip("HDR emission color modulated by temperature channel above threshold.")]
        public Color emissionColor = new Color(5.0f, 1.4f, 0.25f, 1.0f);

        [Min(0.0f)]
        [Tooltip("Temperature threshold above which emission contributes.")]
        public float emissionTemperatureThreshold = 1.0f;

        [Min(0.0f)]
        [Tooltip("Multiplier for temperature-driven fire/ember emission.")]
        public float emissionTemperatureScale = 0.0f;

        [Min(0.0f)]
        [Tooltip("SkyLight / indirect ambient inscattering multiplier (UE IndirectInscatteringFactor).")]
        public float indirectInscatteringFactor = 1.0f;

        [Header("Heterogeneous Volumes Quality (UE 5.7.4 HV)")]
        [Tooltip("3D LightingCache resolution (UE LIGHTING_CACHE_INSCATTERING).")]
        public Vector3Int lightingCacheResolution = new Vector3Int(32, 32, 32);

        [Range(0.25f, 4.0f)]
        [Tooltip("Primary camera raymarch step multiplier relative to voxel size.")]
        public float stepFactor = 1.0f;

        [Range(0.5f, 8.0f)]
        [Tooltip("Shadow transmittance raymarch step multiplier.")]
        public float shadowStepFactor = 2.0f;

        [Range(16, 512)]
        [Tooltip("Maximum raymarch steps per ray.")]
        public int maxStepCount = 256;

        [Min(1.0f)]
        [Tooltip("Maximum camera trace distance in meters.")]
        public float maxTraceDistanceMeters = 300.0f;

        [Min(1.0f)]
        [Tooltip("Maximum shadow trace distance in meters.")]
        public float maxShadowTraceDistanceMeters = 300.0f;

        [Tooltip("Screen-space raymarching resolution divisor.")]
        public VividHvDownsampleFactor downsampleFactor = VividHvDownsampleFactor.Half;

        [Tooltip("Upsampling mode when DownsampleFactor > 1.")]
        public VividHvUpsampleMode upsampleMode = VividHvUpsampleMode.Bilinear;

        [Tooltip("Spatial smoothing filter applied during upsampling.")]
        public VividHvFilterMode filterMode = VividHvFilterMode.Bilateral;

        [Tooltip("Enable BlueNoise ray-start jittering.")]
        public bool jitter = true;

        [Tooltip("Build an ExistenceMask to skip empty air voxels during LightingCache evaluation.")]
        public bool useExistenceMask = true;

        [Header("3D Mip Chain & Screen-Space LOD (UE 5.7.4 CalcLOD)")]
        [Tooltip("Automatically select 3D SVT MipLevel from screen-space voxel projection distance (UE 5.7.4 HeterogeneousVolumes::CalcLOD) to eliminate distant oversampling shimmer.")]
        public bool enableAutoLod = true;

        [Range(-2.0f, 6.0f)]
        [Tooltip("Manual MipLevel bias added on top of Auto LOD (or used directly as MipLevel when Auto LOD is disabled).")]
        public float mipBias = 0.0f;

        [Tooltip("Scale primary raymarch step size by 2^MipLevel at coarse LODs (matches UE CalcLODFactor) for faster distant rendering.")]
        public bool scaleStepSizeWithLod = true;

        [Tooltip("Stream only Mip levels [Coarsest .. floor(MipLevel)] on demand from disk & GPU brick pool, skipping fine Mip 0 at distance.")]
        public bool enableDemandMipStreaming = true;

        [Range(-127, 127)]
        [Tooltip("Sorting priority when multiple volumes overlap. Higher values draw in front of lower values.")]
        public int sortPriority = 0;

        /// <summary>
        /// Most recently resolved continuous 3D MipLevel computed for this component (diagnostic / Inspector display).
        /// </summary>
        public float LastResolvedMipLevel { get; internal set; }

        /// <summary>
        /// Most recently requested finest MipLevel index for demand-driven streaming (diagnostic).
        /// </summary>
        public int LastRequestedMinMip { get; internal set; }

        /// <summary>
        /// Most recently bound finest resident MipLevel index in the GPU tile pool (diagnostic).
        /// </summary>
        public int LastResidentMinMip { get; internal set; }

        /// <summary>
        /// Most recently bound resident GPU brick count for Frame A (diagnostic).
        /// </summary>
        public int LastResidentBrickCount { get; internal set; }

        private int m_LastPlaybackFrame = -1;
        private double m_LastRealtimeSeconds = -1.0;

        public Vector3 GetWorldBoundsSizeMeters()
        {
            var baseSize = useAssetBounds && asset != null && asset.boundsSizeMeters.sqrMagnitude > 1e-4f
                ? asset.boundsSizeMeters
                : customBoundsSize;
            var scale = transform.lossyScale;
            return new Vector3(
                Mathf.Max(baseSize.x, 0.1f) * Mathf.Max(Mathf.Abs(scale.x), 1e-4f),
                Mathf.Max(baseSize.y, 0.1f) * Mathf.Max(Mathf.Abs(scale.y), 1e-4f),
                Mathf.Max(baseSize.z, 0.1f) * Mathf.Max(Mathf.Abs(scale.z), 1e-4f));
        }

        public Vector3 GetLocalBoundsExtentMeters() => GetWorldBoundsSizeMeters() * 0.5f;

        public Vector3Int GetVolumeResolution()
        {
            if (asset != null && asset.volumeResolution.x > 0 && asset.volumeResolution.y > 0 && asset.volumeResolution.z > 0)
                return asset.volumeResolution;
            return new Vector3Int(64, 64, 64);
        }

        public Vector3Int GetClampedLightingCacheResolution()
        {
            return new Vector3Int(
                Mathf.Clamp(lightingCacheResolution.x, VividFluidSmokeVolume.MinLightingCacheResolution, VividFluidSmokeVolume.MaxLightingCacheResolution),
                Mathf.Clamp(lightingCacheResolution.y, VividFluidSmokeVolume.MinLightingCacheResolution, VividFluidSmokeVolume.MaxLightingCacheResolution),
                Mathf.Clamp(lightingCacheResolution.z, VividFluidSmokeVolume.MinLightingCacheResolution, VividFluidSmokeVolume.MaxLightingCacheResolution));
        }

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
            var ext = GetLocalBoundsExtentMeters();
            var rot = transform.rotation;
            var axisX = rot * Vector3.right;
            var axisY = rot * Vector3.up;
            var axisZ = rot * Vector3.forward;
            var worldExt = new Vector3(
                Mathf.Abs(axisX.x) * ext.x + Mathf.Abs(axisY.x) * ext.y + Mathf.Abs(axisZ.x) * ext.z,
                Mathf.Abs(axisX.y) * ext.x + Mathf.Abs(axisY.y) * ext.y + Mathf.Abs(axisZ.y) * ext.z,
                Mathf.Abs(axisX.z) * ext.x + Mathf.Abs(axisY.z) * ext.y + Mathf.Abs(axisZ.z) * ext.z);
            return new Bounds(transform.position, worldExt * 2.0f);
        }

        public bool IsContributing()
        {
            return asset != null
                && asset.HasValidStream
                && (extinctionScale > 1e-5f || emissionTemperatureScale > 1e-5f);
        }

        /// <summary>
        /// Advances playback time at most once per world frame (immune to SceneView/GameView double-stepping).
        /// </summary>
        public void AdvancePlaybackIfNeeded(int worldFrame)
        {
            if (asset == null || asset.frameCount <= 1 || !isPlaying)
                return;

            if (!Application.isPlaying && !playInEditMode)
                return;

            if (m_LastPlaybackFrame == worldFrame)
                return;

            float dt;
            if (Application.isPlaying)
            {
                dt = Mathf.Clamp(Time.deltaTime, 0.0f, 0.1f);
            }
            else
            {
                double now = Time.realtimeSinceStartupAsDouble;
                dt = m_LastRealtimeSeconds < 0.0
                    ? (1.0f / 60.0f)
                    : Mathf.Clamp((float)(now - m_LastRealtimeSeconds), 0.0f, 0.1f);
                m_LastRealtimeSeconds = now;
            }

            m_LastPlaybackFrame = worldFrame;
            currentFrame += dt * Mathf.Max(asset.frameRate, 1.0f) * playbackSpeed;

            float total = asset.frameCount;
            if (loop)
            {
                currentFrame %= total;
                if (currentFrame < 0.0f)
                    currentFrame += total;
            }
            else
            {
                currentFrame = Mathf.Clamp(currentFrame, 0.0f, Mathf.Max(0.0f, total - 1.0f));
            }
        }

        /// <summary>
        /// Resolves current playback frame into integer <paramref name="frameA"/>, optional next <paramref name="frameB"/>,
        /// and fractional sub-frame blend factor <paramref name="blendAlpha"/> in [0, 1].
        /// </summary>
        public void ResolveFrameIndices(out int frameA, out int frameB, out float blendAlpha)
        {
            if (asset == null || asset.frameCount <= 1)
            {
                frameA = 0;
                frameB = 0;
                blendAlpha = 0.0f;
                return;
            }

            int count = asset.frameCount;
            float f = currentFrame;
            if (loop)
            {
                f %= count;
                if (f < 0.0f)
                    f += count;
            }
            else
            {
                f = Mathf.Clamp(f, 0.0f, count - 1.0f);
            }

            frameA = Mathf.Clamp(Mathf.FloorToInt(f), 0, count - 1);
            blendAlpha = enableFrameInterpolation ? Mathf.Clamp01(f - frameA) : 0.0f;

            if (blendAlpha > 1e-4f)
            {
                if (frameA + 1 < count)
                    frameB = frameA + 1;
                else
                    frameB = loop ? 0 : frameA;
            }
            else
            {
                frameB = frameA;
                blendAlpha = 0.0f;
            }
        }

        private void OnEnable()
        {
            m_LastPlaybackFrame = -1;
            m_LastRealtimeSeconds = -1.0;
            VividSparseVolumeSceneRegistry.Register(this);
        }

        private void OnDisable()
        {
            VividSparseVolumeSceneRegistry.Unregister(this);
        }

        private void OnValidate()
        {
            customBoundsSize.x = Mathf.Max(0.25f, customBoundsSize.x);
            customBoundsSize.y = Mathf.Max(0.25f, customBoundsSize.y);
            customBoundsSize.z = Mathf.Max(0.25f, customBoundsSize.z);
            extinctionScale = Mathf.Max(0.0f, extinctionScale);
            emissionTemperatureThreshold = Mathf.Max(0.0f, emissionTemperatureThreshold);
            emissionTemperatureScale = Mathf.Max(0.0f, emissionTemperatureScale);
            indirectInscatteringFactor = Mathf.Max(0.0f, indirectInscatteringFactor);
            lightingCacheResolution = GetClampedLightingCacheResolution();
            stepFactor = Mathf.Clamp(stepFactor, 0.25f, 4.0f);
            shadowStepFactor = Mathf.Clamp(shadowStepFactor, 0.5f, 8.0f);
            maxStepCount = Mathf.Clamp(maxStepCount, 16, 512);
            maxTraceDistanceMeters = Mathf.Max(1.0f, maxTraceDistanceMeters);
            maxShadowTraceDistanceMeters = Mathf.Max(1.0f, maxShadowTraceDistanceMeters);
            mipBias = Mathf.Clamp(mipBias, -2.0f, 6.0f);
            if (asset != null && asset.frameCount > 0)
                currentFrame = Mathf.Clamp(currentFrame, 0.0f, asset.frameCount);
            else
                currentFrame = Mathf.Max(0.0f, currentFrame);
        }

        private void OnDrawGizmosSelected()
        {
            var prevMatrix = Gizmos.matrix;
            Gizmos.matrix = GetMeterLocalToWorldMatrix();
            Gizmos.color = new Color(0.85f, 0.55f, 1.0f, 0.90f);
            Gizmos.DrawWireCube(Vector3.zero, GetWorldBoundsSizeMeters());
            Gizmos.matrix = prevMatrix;
        }
    }
}
