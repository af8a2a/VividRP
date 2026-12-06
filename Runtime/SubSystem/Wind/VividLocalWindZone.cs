using UnityEngine;

namespace VividRP.Runtime
{
    public enum VividLocalWindMode
    {
        Directional = 0,
        Spherical = 1,
        Vortex = 2
    }

    public enum VividLocalWindShape
    {
        Sphere = 0,
        Box = 1
    }

    /// <summary>
    /// Local world-space wind force zone supporting Directional wind tunnels/jets, Spherical radial
    /// blasts/suction, and Vortex/tornado swirls. Contributes to both L0 analytic wind and L1 3D wind clipmaps.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("VividRP/Wind/Local Wind Zone")]
    public sealed class VividLocalWindZone : MonoBehaviour
    {
        [Header("Mode & Shape")]
        [Tooltip("Directional (jet along +Z), Spherical (radial outward/inward), or Vortex (swirl around +Y).")]
        public VividLocalWindMode mode = VividLocalWindMode.Directional;

        public VividLocalWindShape shape = VividLocalWindShape.Sphere;

        [Min(0.1f)]
        [Tooltip("Influence radius in local meters (Sphere shape).")]
        public float radius = 4.0f;

        [Tooltip("Full box dimensions in local meters (Box shape).")]
        public Vector3 boxSize = new Vector3(4.0f, 4.0f, 8.0f);

        [Range(0.05f, 1.0f)]
        [Tooltip("Smooth edge falloff fraction near the outer boundary.")]
        public float edgeFalloff = 0.35f;

        [Header("Wind Strength & Pulse")]
        [Tooltip("Primary wind speed (m/s). Negative values reverse direction (e.g. inward suction for Spherical).")]
        public float strength = 6.0f;

        [Min(0.0f)]
        [Tooltip("Sinusoidal pulse speed amplitude (m/s).")]
        public float pulseMagnitude = 1.0f;

        [Min(0.0f)]
        [Tooltip("Pulse oscillation frequency (Hz).")]
        public float pulseFrequency = 0.6f;

        [Header("Vortex Options (Mode = Vortex)")]
        [Tooltip("Radial inward pull speed (m/s) toward the vortex axis (+Y).")]
        public float vortexInwardPull = 1.5f;

        [Tooltip("Vertical updraft speed along local +Y (m/s).")]
        public float vortexUpdraft = 2.0f;

        [Min(0.0f)]
        [Tooltip("Extra localized turbulence amplitude inside this zone (m/s).")]
        public float turbulence = 0.35f;

        public float GetWorldRadiusMeters()
        {
            var scale = transform.lossyScale;
            var maxScale = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            return Mathf.Max(radius, 0.1f) * Mathf.Max(maxScale, 1e-4f);
        }

        public Vector3 GetWorldHalfExtentsMeters()
        {
            var scale = transform.lossyScale;
            return new Vector3(
                Mathf.Max(boxSize.x, 0.1f) * Mathf.Max(Mathf.Abs(scale.x), 1e-4f) * 0.5f,
                Mathf.Max(boxSize.y, 0.1f) * Mathf.Max(Mathf.Abs(scale.y), 1e-4f) * 0.5f,
                Mathf.Max(boxSize.z, 0.1f) * Mathf.Max(Mathf.Abs(scale.z), 1e-4f) * 0.5f);
        }

        public bool IsContributing()
        {
            return Mathf.Abs(strength) > 1e-4f
                || pulseMagnitude > 1e-4f
                || (mode == VividLocalWindMode.Vortex && (Mathf.Abs(vortexInwardPull) > 1e-4f || Mathf.Abs(vortexUpdraft) > 1e-4f));
        }

        public VividLocalWindZoneGpuData PackGpuData(float simTime)
        {
            var pos = transform.position;
            var rot = transform.rotation;
            var axisX = (rot * Vector3.right).normalized;
            var axisY = (rot * Vector3.up).normalized;
            var axisZ = (rot * Vector3.forward).normalized;

            float pulse = pulseMagnitude > 1e-5f && pulseFrequency > 1e-5f
                ? Mathf.Sin(simTime * pulseFrequency * 6.2831853f) * pulseMagnitude
                : 0.0f;
            float effectiveStrength = strength + pulse;

            var halfExt = GetWorldHalfExtentsMeters();
            var worldRad = GetWorldRadiusMeters();

            return new VividLocalWindZoneGpuData
            {
                worldCenterAndMode = new Vector4(pos.x, pos.y, pos.z, (float)mode),
                axisXAndRadius = new Vector4(axisX.x, axisX.y, axisX.z, worldRad),
                axisYAndShape = new Vector4(axisY.x, axisY.y, axisY.z, (float)shape),
                axisZAndFalloff = new Vector4(axisZ.x, axisZ.y, axisZ.z, Mathf.Clamp(edgeFalloff, 0.05f, 1.0f)),
                halfExtentsAndStrength = new Vector4(halfExt.x, halfExt.y, halfExt.z, effectiveStrength),
                vortexParams = new Vector4(vortexInwardPull, vortexUpdraft, Mathf.Max(turbulence, 0.0f), 0.0f)
            };
        }

        private void OnEnable()
        {
            VividWindSceneRegistry.Register(this);
        }

        private void OnDisable()
        {
            VividWindSceneRegistry.Unregister(this);
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            var prev = Gizmos.matrix;
            Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);

            Gizmos.color = mode == VividLocalWindMode.Vortex
                ? new Color(0.65f, 0.45f, 1.0f, 0.9f)
                : mode == VividLocalWindMode.Spherical
                    ? new Color(1.0f, 0.55f, 0.25f, 0.9f)
                    : new Color(0.25f, 0.90f, 1.0f, 0.9f);

            if (shape == VividLocalWindShape.Sphere)
                Gizmos.DrawWireSphere(Vector3.zero, GetWorldRadiusMeters());
            else
                Gizmos.DrawWireCube(Vector3.zero, GetWorldHalfExtentsMeters() * 2.0f);

            if (mode == VividLocalWindMode.Directional)
            {
                var len = shape == VividLocalWindShape.Box ? GetWorldHalfExtentsMeters().z : GetWorldRadiusMeters() * 0.8f;
                Gizmos.DrawLine(Vector3.zero, Vector3.forward * len);
                Gizmos.DrawLine(Vector3.forward * len, Vector3.forward * (len * 0.7f) + Vector3.right * 0.3f);
                Gizmos.DrawLine(Vector3.forward * len, Vector3.forward * (len * 0.7f) - Vector3.right * 0.3f);
            }
            else if (mode == VividLocalWindMode.Vortex)
            {
                var h = shape == VividLocalWindShape.Box ? GetWorldHalfExtentsMeters().y : GetWorldRadiusMeters() * 0.8f;
                Gizmos.DrawLine(Vector3.down * h, Vector3.up * h);
            }

            Gizmos.matrix = prev;
        }
#endif
    }
}
