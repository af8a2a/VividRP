using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Samples.WaterLookDev
{
    /// <summary>
    /// Drives a stylized wading character silhouette across the courtyard shallow water pool
    /// in Play Mode along a smooth figure-8 path (feeding velocity into <see cref="VividShallowWaterDisturber"/>).
    /// Disable <see cref="AutoPatrol"/> (or drag directly in Edit Mode Scene View) for manual wave testing.
    /// Zero managed allocations per frame.
    /// </summary>
    public sealed class VividShallowWaterWaderRunner : MonoBehaviour
    {
        public VividShallowWaterDisturber Disturber;

        [Header("Auto Patrol (Wading Figure-8)")]
        public bool AutoPatrol = true;
        public Vector3 CenterOffset = new Vector3(0.0f, 0.0f, 0.55f);
        public float SpanX = 3.1f;
        public float SpanZ = 1.65f;
        [Min(0.1f)] public float CycleSpeed = 0.68f;
        [Range(0.0f, 0.8f)] public float StrideSurge = 0.35f;

        private float m_Phase;

        private void Start()
        {
            if (Disturber == null)
                Disturber = GetComponent<VividShallowWaterDisturber>();

            if (AutoPatrol)
            {
                transform.position = EvaluatePosition(m_Phase);
                if (Disturber != null)
                    Disturber.ResetStationary();
            }
        }

        private void Update()
        {
            if (!AutoPatrol)
                return;

            float dt = Time.deltaTime;
            if (dt > 1e-5f)
                StepPatrol(dt);
        }

        public void StepPatrol(float deltaTime)
        {
            if (deltaTime <= 1e-5f)
                return;

            float surge = 1.0f + StrideSurge * Mathf.Cos(m_Phase * 2.0f);
            m_Phase += deltaTime * CycleSpeed * Mathf.Max(0.2f, surge);

            Vector3 prev = transform.position;
            Vector3 next = EvaluatePosition(m_Phase);
            transform.position = next;

            Vector3 delta = next - prev;
            delta.y = 0.0f;
            if (delta.sqrMagnitude > 1e-6f)
            {
                Quaternion targetRot = Quaternion.LookRotation(delta.normalized, Vector3.up);
                transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, 1.0f - Mathf.Exp(-12.0f * deltaTime));
            }
        }

        public Vector3 EvaluatePosition(float phase)
        {
            float x = Mathf.Sin(phase) * SpanX;
            float z = Mathf.Sin(phase * 2.0f) * 0.5f * SpanZ;
            return CenterOffset + new Vector3(x, 0.0f, z);
        }
    }
}
