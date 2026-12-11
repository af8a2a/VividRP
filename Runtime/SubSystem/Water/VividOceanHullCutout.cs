using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// WaveWorks P2 zero-GC 3D water-exclusion volume for open-deck vessels, sunken cockpits,
    /// and below-waterline dry ship cabins. Excludes ocean surface fragments inside the tapered
    /// 3D hull interior without polluting the scene depth buffer, without falsely masking distant
    /// ocean viewed over the gunwale, and automatically suppresses underwater post-processing
    /// when the camera enters a dry below-waterline cabin.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("VividRP/Water/Ocean Hull Cutout Volume")]
    public sealed class VividOceanHullCutout : MonoBehaviour
    {
        [Header("Local Hull Interior Bounds (Meters)")]
        [Tooltip("Center offset of the dry hull interior volume in this Transform's local space.")]
        public Vector3 localCenter = new Vector3(0.0f, 0.35f, 0.0f);

        [Tooltip("Half-extents (X = half-beam, Y = half-height from keel floor to gunwale rim, Z = half-length).")]
        public Vector3 halfExtents = new Vector3(1.12f, 0.95f, 3.35f);

        [Header("Tapered Hull Cross-Section")]
        [Range(0.25f, 3.0f)]
        [Tooltip("Bow (+Z) horizontal taper power (0.35 = boxy barge, 1.0 = ellipse, 1.65 = sleek V-bow).")]
        public float bowTaper = 1.65f;

        [Range(0.25f, 3.0f)]
        [Tooltip("Stern (-Z) horizontal taper power (0.40 = wide transom stern, 1.0 = double-ended canoe).")]
        public float sternTaper = 0.45f;

        [Range(0.0f, 0.75f)]
        [Tooltip("Upward keel sheer / V-hull floor rise toward bow, stern, and chines (fraction of halfHeight).")]
        public float keelRise = 0.32f;

        [Header("Optional Dynamic Bilge Flooding")]
        [Tooltip("Enable water inside the hull below floodHeightLocalY (e.g. sinking / taking on water).")]
        public bool enableBilgeFlooding = false;

        [Tooltip("Local-space Y height of bilge water inside the hull when flooding is enabled.")]
        public float floodHeightLocalY = -0.55f;

        private void OnEnable()
        {
            VividOceanHullCutoutSystem.Register(this);
        }

        private void OnDisable()
        {
            VividOceanHullCutoutSystem.Unregister(this);
        }

        private void OnValidate()
        {
            halfExtents.x = Mathf.Max(halfExtents.x, 0.1f);
            halfExtents.y = Mathf.Max(halfExtents.y, 0.1f);
            halfExtents.z = Mathf.Max(halfExtents.z, 0.1f);
            bowTaper = Mathf.Clamp(bowTaper, 0.25f, 3.0f);
            sternTaper = Mathf.Clamp(sternTaper, 0.25f, 3.0f);
            keelRise = Mathf.Clamp(keelRise, 0.0f, 0.75f);
        }

        /// <summary>
        /// Exact CPU mirror of the HLSL <c>VividIsInsideOceanHullCutout</c> evaluation (0 B GC).
        /// </summary>
        public bool ContainsWorldPoint(Vector3 worldPos)
        {
            Matrix4x4 w2l = transform.worldToLocalMatrix;
            Vector3 localPos = w2l.MultiplyPoint3x4(worldPos);
            Vector3 p = localPos - localCenter;

            float hx = Mathf.Max(halfExtents.x, 1e-4f);
            float hy = Mathf.Max(halfExtents.y, 1e-4f);
            float hz = Mathf.Max(halfExtents.z, 1e-4f);

            float u = p.z / hz;
            float zAbs = Mathf.Abs(u);
            if (zAbs > 1.0f || p.y > hy || p.y < -hy)
                return false;

            float taper = (u >= 0.0f) ? bowTaper : sternTaper;
            float zExp = 2.0f / Mathf.Max(taper, 0.25f);
            float wProfile = Mathf.Sqrt(Mathf.Max(1.0f - Mathf.Pow(zAbs, zExp), 0.0f));
            float halfW = hx * wProfile;
            if (halfW <= 1e-4f || Mathf.Abs(p.x) > halfW)
                return false;

            float xNorm = Mathf.Clamp01(Mathf.Abs(p.x) / halfW);
            float floorY = -hy + hy * keelRise * (zAbs * zAbs * 0.65f + xNorm * xNorm * 0.35f);
            float minDryY = enableBilgeFlooding ? Mathf.Max(floorY, floodHeightLocalY - localCenter.y) : floorY;
            return p.y >= minDryY;
        }

        internal void FillGpuData(out VividOceanHullCutoutSystem.OceanHullCutoutGpuData data)
        {
            Matrix4x4 l2w = transform.localToWorldMatrix;
            Matrix4x4 w2l = transform.worldToLocalMatrix;

            Vector3 centerWS = l2w.MultiplyPoint3x4(localCenter);
            // Conservative world-space bounding sphere accounting for non-uniform scale
            Vector3 sx = l2w.MultiplyVector(new Vector3(halfExtents.x, 0.0f, 0.0f));
            Vector3 sy = l2w.MultiplyVector(new Vector3(0.0f, halfExtents.y, 0.0f));
            Vector3 sz = l2w.MultiplyVector(new Vector3(0.0f, 0.0f, halfExtents.z));
            float radius = sx.magnitude + sy.magnitude + sz.magnitude + 0.15f;

            float floodLocalRelative = enableBilgeFlooding ? (floodHeightLocalY - localCenter.y) : -1000.0f;

            data = new VividOceanHullCutoutSystem.OceanHullCutoutGpuData
            {
                WorldToLocalRow0 = w2l.GetRow(0),
                WorldToLocalRow1 = w2l.GetRow(1),
                WorldToLocalRow2 = w2l.GetRow(2),
                BoundsCenterAndRadiusSq = new Vector4(centerWS.x, centerWS.y, centerWS.z, radius * radius),
                LocalCenterAndFloodY = new Vector4(localCenter.x, localCenter.y, localCenter.z, floodLocalRelative),
                HalfExtents = new Vector4(
                    Mathf.Max(halfExtents.x, 0.05f),
                    Mathf.Max(halfExtents.y, 0.05f),
                    Mathf.Max(halfExtents.z, 0.05f),
                    0.0f),
                ShapeParams = new Vector4(
                    Mathf.Clamp(bowTaper, 0.25f, 3.0f),
                    Mathf.Clamp(sternTaper, 0.25f, 3.0f),
                    Mathf.Clamp(keelRise, 0.0f, 0.75f),
                    0.0f)
            };
        }

        private void OnDrawGizmosSelected()
        {
            Gizmos.matrix = transform.localToWorldMatrix;
            Gizmos.color = new Color(0.15f, 0.92f, 0.85f, 0.85f);

            const int segs = 28;
            float hx = Mathf.Max(halfExtents.x, 0.05f);
            float hy = Mathf.Max(halfExtents.y, 0.05f);
            float hz = Mathf.Max(halfExtents.z, 0.05f);

            Vector3 prevTopL = Vector3.zero, prevTopR = Vector3.zero;
            Vector3 prevBotL = Vector3.zero, prevBotR = Vector3.zero;
            for (int i = 0; i <= segs; i++)
            {
                float u = Mathf.Lerp(-1.0f, 1.0f, (float)i / segs);
                float zAbs = Mathf.Abs(u);
                float taper = (u >= 0.0f) ? bowTaper : sternTaper;
                float zExp = 2.0f / Mathf.Max(taper, 0.25f);
                float halfW = hx * Mathf.Sqrt(Mathf.Max(1.0f - Mathf.Pow(zAbs, zExp), 0.0f));
                float floorY = -hy + hy * keelRise * (zAbs * zAbs * 0.65f + 0.35f);
                float z = u * hz;

                Vector3 topL = localCenter + new Vector3(-halfW, hy, z);
                Vector3 topR = localCenter + new Vector3(halfW, hy, z);
                Vector3 botL = localCenter + new Vector3(-halfW, floorY, z);
                Vector3 botR = localCenter + new Vector3(halfW, floorY, z);

                if (i > 0)
                {
                    Gizmos.DrawLine(prevTopL, topL);
                    Gizmos.DrawLine(prevTopR, topR);
                    Gizmos.DrawLine(prevBotL, botL);
                    Gizmos.DrawLine(prevBotR, botR);
                }
                if (i % 7 == 0)
                {
                    Gizmos.DrawLine(topL, botL);
                    Gizmos.DrawLine(topR, botR);
                    Gizmos.DrawLine(botL, botR);
                }

                prevTopL = topL;
                prevTopR = topR;
                prevBotL = botL;
                prevBotR = botR;
            }
        }
    }
}
