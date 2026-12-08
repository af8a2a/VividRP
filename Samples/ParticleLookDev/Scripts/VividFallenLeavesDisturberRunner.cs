using UnityEngine;
using VividRP.Runtime;
using VividRP.Runtime.Particle;

namespace VividRP.Samples.ParticleLookDev
{
    /// <summary>
    /// Phantom Blade Zero (PBZ) style courtyard disturber controller:
    ///   - Ensures the persistent ground leaf carpet is scattered flat once at startup (zero mid-air spawning).
    ///   - Drives a moving disturber silhouette along an organic figure-8 sprint/dash path (or allows free manual
    ///     control when <see cref="autoPatrol"/> is disabled), feeding velocity into <see cref="VividWindWakeDisturber"/>.
    /// </summary>
    public sealed class VividFallenLeavesDisturberRunner : MonoBehaviour
    {
        [Header("Scene References")]
        public VividWindWakeDisturber WakeDisturber;
        public VividParticleSystem GroundLeafCarpet;
        [Min(100)] public int InitialLeafCount = 3600;

        [Header("Auto Patrol (Figure-8 Sprint & Dash)")]
        public bool AutoPatrol = true;
        public Vector3 CenterOffset = new Vector3(0.0f, 0.0f, 0.4f);
        public float SpanX = 4.6f;
        public float SpanZ = 2.6f;
        [Min(0.1f)] public float CycleSpeed = 0.55f;
        [Tooltip("Modulates speed along the path to simulate Wuxia sprint bursts followed by brief stances.")]
        [Range(0.0f, 0.9f)] public float DashBurstModulation = 0.55f;

        private float m_Phase;
        private bool m_CarpetSeeded;

        private void Start()
        {
            if (WakeDisturber == null)
                WakeDisturber = GetComponent<VividWindWakeDisturber>();

            SeedGroundCarpetOnce();
            if (AutoPatrol)
            {
                transform.position = EvaluatePatrolPosition(m_Phase);
                if (WakeDisturber != null)
                    WakeDisturber.ResetStationary();
            }
        }

        private void Update()
        {
            if (!AutoPatrol)
                return;

            float dt = Time.deltaTime;
            if (dt <= 1e-5f)
                return;

            StepPatrol(dt);
        }

        public void SeedGroundCarpetOnce()
        {
            if (m_CarpetSeeded || GroundLeafCarpet == null)
                return;

            m_CarpetSeeded = true;
            GroundLeafCarpet.Stop(withChildren: false, VividParticleSystemStopBehavior.StopEmittingAndClear);
            GroundLeafCarpet.Play(withChildren: false);
            GroundLeafCarpet.Emit(Mathf.Clamp(InitialLeafCount, 1, GroundLeafCarpet.main.maxParticles));
            GroundLeafCarpet.Simulate(0.016f, withChildren: false, restart: false);
        }

        /// <summary>
        /// Advances patrol motion deterministically (callable from Update or Editor verification scripts).
        /// </summary>
        public void StepPatrol(float deltaTime)
        {
            if (deltaTime <= 1e-5f)
                return;

            // Speed burst waveform: brisk sprint + sharp dash sweep through center + brief stance pause at turns
            float burst = 1.0f + DashBurstModulation * Mathf.Cos(m_Phase * 2.0f);
            m_Phase += deltaTime * CycleSpeed * Mathf.Max(0.15f, burst);

            Vector3 prevPos = transform.position;
            Vector3 nextPos = EvaluatePatrolPosition(m_Phase);
            transform.position = nextPos;

            Vector3 delta = nextPos - prevPos;
            delta.y = 0.0f;
            if (delta.sqrMagnitude > 1e-6f)
            {
                Quaternion targetRot = Quaternion.LookRotation(delta.normalized, Vector3.up);
                transform.rotation = Quaternion.Slerp(transform.rotation, targetRot, 1.0f - Mathf.Exp(-14.0f * deltaTime));
            }
        }

        public Vector3 EvaluatePatrolPosition(float phase)
        {
            // Lissajous figure-8 sweeping cleanly across the courtyard stone floor
            float x = Mathf.Sin(phase) * SpanX;
            float z = Mathf.Sin(phase * 2.0f) * 0.5f * SpanZ;
            return CenterOffset + new Vector3(x, 0.0f, z);
        }
    }
}
