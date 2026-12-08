using UnityEngine;

namespace VividRP.Runtime
{
    public enum VividShallowWaterFollowMode
    {
        FixedToTransform = 0,
        FollowActiveCamera = 1,
        FollowTarget = 2
    }

    public enum VividShallowWaterResolution
    {
        Res128 = 128,
        Res256 = 256,
        Res512 = 512,
        Res1024 = 1024
    }

    /// <summary>
    /// Defines a world-space 2D GPU Shallow Water wave simulation domain for ground-overlaid
    /// <c>VividRP/Material/Water/ShallowWater</c> planes. Supports both pool-anchored fixed domains
    /// and integer-texel snapped camera-following domains with zero bilinear scroll blur.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("VividRP/Water/Shallow Water Simulation Domain")]
    public sealed class VividShallowWaterDomain : MonoBehaviour
    {
        [Header("Domain Coverage & Grid")]
        [Tooltip("Higher priority domain wins when multiple domains exist in the same scene.")]
        public int priority = 10;

        [Tooltip("FixedToTransform anchors the grid to this pool; FollowActiveCamera slides with the camera; FollowTarget locks high-res precision around a character/focal Transform across arbitrarily vast lakes.")]
        public VividShallowWaterFollowMode followMode = VividShallowWaterFollowMode.FixedToTransform;

        [Tooltip("Focal Transform tracked when followMode == FollowTarget (falls back to active camera if null).")]
        public Transform followTarget;

        [Range(0.0f, 0.45f)]
        [Tooltip("Forward horizon bias fraction of domainSizeMeters when followMode == FollowActiveCamera so most of the high-res window stays in front of the viewer.")]
        public float cameraForwardBias = 0.28f;

        [Min(2.0f)]
        [Tooltip("World-space XZ width and length of the simulated shallow-water area (meters).")]
        public float domainSizeMeters = 14.0f;

        [Tooltip("2D heightfield simulation resolution (256 gives ~5.5cm/texel on a 14m courtyard pool).")]
        public VividShallowWaterResolution resolution = VividShallowWaterResolution.Res256;

        [Tooltip("Optional vertical offset of the resting water surface relative to this Transform's Y position.")]
        public float waterSurfaceYOffset = 0.0f;

        [Header("Wave Physics & Stability")]
        [Range(0.2f, 8.0f)]
        [Tooltip("Shallow water gravity wave propagation speed (m/s). Automatically CFL-clamped on GPU for unconditional stability.")]
        public float waveSpeed = 2.35f;

        [Range(0.05f, 4.0f)]
        [Tooltip("Exponential wave energy damping rate (1/s). Lower values let ripples travel farther across the pool.")]
        public float waveDamping = 0.72f;

        [Range(0.2f, 5.0f)]
        [Tooltip("Decay rate for wake & splash foam (1/s).")]
        public float foamDecayRate = 1.15f;

        [Range(1, 4)]
        [Tooltip("GPU wave substeps per frame (2 gives smooth high-speed wave propagation).")]
        public int substeps = 2;

        [Range(0.02f, 0.25f)]
        [Tooltip("Fraction of outer domain border used as a PML absorbing sponge to prevent edge reflections.")]
        public float absorbingBorderFraction = 0.09f;

        [Range(0.05f, 0.5f)]
        [Tooltip("Maximum absolute wave height clamp (meters) for numerical safety.")]
        public float maxWaveHeight = 0.22f;

        [Header("Shader Output Coupling")]
        [Range(0.0f, 3.0f)]
        [Tooltip("Multiplier for vertex height displacement written into _VividShallowWaterParams.")]
        public float outputHeightScale = 1.0f;

        [Range(0.0f, 4.0f)]
        [Tooltip("Multiplier for ripple normal slope perturbation in ShallowWater.shader.")]
        public float outputNormalScale = 1.45f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Multiplier for disturbance foam in ShallowWater.shader.")]
        public float outputFoamScale = 1.0f;

        [Header("GlobalSDF Automatic Obstacles & Shoreline")]
        [Tooltip("Automatically reflect and diffract 2D shallow water ripples off static scene buildings, pillars, boulders, and dry shorelines via VividGlobalSdfClipmap without manual StaticObstacle components.")]
        public bool enableGlobalSdfObstacles = true;

        [Range(-0.15f, 0.35f)]
        [Tooltip("Vertical offset above WaterSurfaceY where GlobalSDF is probed (default +0.06m clears submerged floors while catching dry shores, pillars, and walls).")]
        public float sdfProbeHeightOffset = 0.06f;

        [Range(-0.10f, 0.25f)]
        [Tooltip("Signed distance threshold (m) below which GlobalSDF geometry acts as a solid wave-reflecting wall.")]
        public float sdfObstacleThreshold = 0.02f;

        [Range(0.02f, 0.45f)]
        [Tooltip("Soft near-shore shoaling & lapping transition band width outside GlobalSDF obstacles (m).")]
        public float sdfShoreTransitionWidth = 0.14f;

        [Range(0.0f, 8.0f)]
        [Tooltip("Extra gentle wave damping in the near-shore GlobalSDF shoaling band (1/s).")]
        public float sdfShoreDamping = 2.0f;

        [Range(0.0f, 2.0f)]
        [Tooltip("Subtle wave-lapping contact foam boost when ripples hit GlobalSDF shorelines or pillars.")]
        public float sdfShoreLapFoam = 0.45f;

        [Header("Optional Ambient Rain")]
        [Range(0.0f, 4.0f)]
        [Tooltip("Procedural ambient raindrop impulse rate (0 = mirror-calm until disturbed).")]
        public float rainRippleRate = 0.0f;

        [Header("Editor Scene View Preview")]
        [Tooltip("Allow dragging VividShallowWaterDisturber objects in Edit Mode Scene View to simulate live ripples.")]
        public bool editorPreview = true;

        public float WaterSurfaceY => transform.position.y + waterSurfaceYOffset;
        public int GridResolution => Mathf.Clamp((int)resolution, 64, 1024);
        public float CellSizeMeters => Mathf.Max(domainSizeMeters, 2.0f) / GridResolution;

        private void OnEnable()
        {
            VividShallowWaterSceneRegistry.Register(this);
        }

        private void OnDisable()
        {
            VividShallowWaterSceneRegistry.Unregister(this);
        }

        private void OnDrawGizmosSelected()
        {
            float size = Mathf.Max(domainSizeMeters, 2.0f);
            Vector3 center = new Vector3(transform.position.x, WaterSurfaceY, transform.position.z);
            Gizmos.color = new Color(0.15f, 0.78f, 0.95f, 0.75f);
            Gizmos.DrawWireCube(center, new Vector3(size, 0.08f, size));
        }
    }
}
