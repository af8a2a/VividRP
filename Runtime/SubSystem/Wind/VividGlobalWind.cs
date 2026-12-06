using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// Primary world-scale wind component driving VividRP's shared 2-tier wind architecture:
    /// L0 analytic directional wind + travelling gusts + procedural turbulence, and
    /// L1 camera-centered 2-cascade 3D dynamic velocity clipmap with GlobalSDF obstacle deflection.
    /// Consumed uniformly by FluidSmoke, GPU Particles, and future Foliage/Hair via <c>VividWindSampling.hlsl</c>.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("VividRP/Wind/Global Wind")]
    public sealed class VividGlobalWind : MonoBehaviour
    {
        [Header("Priority")]
        [Tooltip("Highest priority active VividGlobalWind in the camera's scene wins.")]
        public int priority = 0;

        [Header("Base Wind (Direction = Transform Forward)")]
        [Min(0.0f)]
        [Tooltip("Mean world-space wind speed along Transform.forward (m/s).")]
        public float windSpeed = 2.5f;

        [Header("Travelling Gusts")]
        [Min(0.0f)]
        [Tooltip("Additional gust speed amplitude (m/s).")]
        public float gustStrength = 1.2f;

        [Min(0.0f)]
        [Tooltip("Temporal gust oscillation frequency (Hz).")]
        public float gustFrequency = 0.25f;

        [Min(1.0f)]
        [Tooltip("Spatial wavelength of travelling wind gusts (meters).")]
        public float gustSpatialScale = 18.0f;

        [Header("3D Turbulence")]
        [Min(0.0f)]
        [Tooltip("Small-scale 3D swirling turbulence amplitude (m/s).")]
        public float turbulenceStrength = 0.5f;

        [Min(0.0f)]
        [Tooltip("Turbulence temporal evolution frequency (Hz).")]
        public float turbulenceFrequency = 0.6f;

        [Min(0.5f)]
        [Tooltip("Spatial scale of 3D wind turbulence eddies (meters).")]
        public float turbulenceScale = 4.0f;

        [Header("Dynamic 3D Velocity Clipmap")]
        [Tooltip("Enable 2-cascade camera-centered 3D velocity clipmap (advection + GlobalSDF obstacle deflection).")]
        public bool enableDynamicClipmap = true;

        [Tooltip("Half-extents of the Near high-resolution wind cascade (meters). Full span is 2x extent.")]
        public Vector3 nearExtentMeters = new Vector3(16.0f, 8.0f, 16.0f);

        [Tooltip("Half-extents of the Far medium-resolution wind cascade (meters). Full span is 2x extent.")]
        public Vector3 farExtentMeters = new Vector3(64.0f, 32.0f, 64.0f);

        [Tooltip("Deflect wind tangentially around static scene geometry using VividRP GlobalSDF clipmap.")]
        public bool enableGlobalSdfDeflection = true;

        [Min(0.05f)]
        [Tooltip("Boundary band thickness (meters) around GlobalSDF surfaces where inward wind deflects tangentially.")]
        public float obstacleDeflectionMarginMeters = 0.35f;

        [Range(0.0f, 2.0f)]
        [Tooltip("Self-advection multiplier propagating wakes and gusts downwind inside the clipmap.")]
        public float advectionRate = 1.0f;

        [Range(0.25f, 12.0f)]
        [Tooltip("Relaxation rate (1/s) pulling advected clipmap wind back toward the analytic target field.")]
        public float relaxationRate = 3.5f;

        public Vector3 WindDirectionWS
        {
            get
            {
                var fwd = transform.forward;
                return fwd.sqrMagnitude > 1e-6f ? fwd.normalized : Vector3.right;
            }
        }

        private void OnEnable()
        {
            VividWindSceneRegistry.Register(this);
        }

        private void OnDisable()
        {
            VividWindSceneRegistry.Unregister(this);
        }

        private void OnValidate()
        {
            windSpeed = Mathf.Max(0.0f, windSpeed);
            gustStrength = Mathf.Max(0.0f, gustStrength);
            gustFrequency = Mathf.Max(0.0f, gustFrequency);
            gustSpatialScale = Mathf.Max(1.0f, gustSpatialScale);
            turbulenceStrength = Mathf.Max(0.0f, turbulenceStrength);
            turbulenceFrequency = Mathf.Max(0.0f, turbulenceFrequency);
            turbulenceScale = Mathf.Max(0.5f, turbulenceScale);

            nearExtentMeters.x = Mathf.Max(4.0f, nearExtentMeters.x);
            nearExtentMeters.y = Mathf.Max(2.0f, nearExtentMeters.y);
            nearExtentMeters.z = Mathf.Max(4.0f, nearExtentMeters.z);

            farExtentMeters.x = Mathf.Max(nearExtentMeters.x * 2.0f, farExtentMeters.x);
            farExtentMeters.y = Mathf.Max(nearExtentMeters.y * 2.0f, farExtentMeters.y);
            farExtentMeters.z = Mathf.Max(nearExtentMeters.z * 2.0f, farExtentMeters.z);
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            var pos = transform.position;
            var dir = WindDirectionWS;
            var len = Mathf.Clamp(1.5f + windSpeed * 0.4f, 1.5f, 6.0f);
            var tip = pos + dir * len;
            var right = transform.right * 0.35f;
            var up = transform.up * 0.35f;

            Gizmos.color = new Color(0.25f, 0.90f, 1.0f, 0.95f);
            Gizmos.DrawLine(pos, tip);
            Gizmos.DrawLine(tip, tip - dir * 0.55f + right);
            Gizmos.DrawLine(tip, tip - dir * 0.55f - right);
            Gizmos.DrawLine(tip, tip - dir * 0.55f + up);
            Gizmos.DrawLine(tip, tip - dir * 0.55f - up);
        }
#endif
    }
}
