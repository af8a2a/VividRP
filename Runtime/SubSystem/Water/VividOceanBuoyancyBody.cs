using System.Collections.Generic;
using UnityEngine;

namespace VividRP.Runtime
{
    /// <summary>
    /// Zero-GC Multi-Pontoon Ocean Buoyancy & Optional Autonomous Sailing Controller.
    /// Samples <see cref="VividOceanSystem.TrySampleOceanSurface"/> (fed asynchronously from GPU FFT
    /// Cascade 0 &amp; 1 via a 3-slot NativeArray ring buffer) at 4 hull pontoons (Bow, Stern, Port,
    /// Starboard) to drive realistic physical heave, pitch, roll, and gentle wave surge on real FFT swells.
    /// Pair with <see cref="VividShallowWaterDomain"/> (FollowTarget) and bow/stern
    /// <see cref="VividShallowWaterDisturber"/> nodes to carve live Kelvin V-wakes and prop-wash foam.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("VividRP/Water/Ocean Buoyancy Body")]
    public sealed class VividOceanBuoyancyBody : MonoBehaviour
    {
        [Header("Ocean Surface Reference")]
        [Tooltip("Resting sea level world Y coordinate (meters).")]
        public float seaLevelY = 0.0f;

        [Tooltip("Optional Ocean material reference to keep WaveHeightScale & WaveChoppiness synced automatically.")]
        public Material oceanMaterial;

        [Range(0.0f, 2.5f)]
        [Tooltip("Fallback wave height multiplier when oceanMaterial is unassigned.")]
        public float waveHeightScale = 0.92f;

        [Range(0.0f, 1.5f)]
        [Tooltip("Fallback wave choppiness multiplier when oceanMaterial is unassigned.")]
        public float waveChoppinessScale = 0.85f;

        [Header("Multi-Pontoon Hull Geometry")]
        [Min(0.25f)]
        [Tooltip("Half-length from pivot to Bow (+Z) and Stern (-Z) buoyancy pontoons (meters).")]
        public float pontoonHalfLength = 3.6f;

        [Min(0.25f)]
        [Tooltip("Half-beam from pivot to Starboard (+X) and Port (-X) buoyancy pontoons (meters).")]
        public float pontoonHalfBeam = 1.35f;

        [Tooltip("Vertical waterline draft offset relative to Transform pivot (negative sinks hull slightly into water).")]
        public float draftOffsetY = -0.22f;

        [Header("Hydrostatic Spring-Damper Dynamics")]
        [Range(2.0f, 40.0f)]
        [Tooltip("Vertical buoyancy restoring spring stiffness (1/s^2).")]
        public float heaveStiffness = 16.0f;

        [Range(0.5f, 15.0f)]
        [Tooltip("Vertical hydrodynamic heave damping (1/s).")]
        public float heaveDamping = 4.6f;

        [Range(1.0f, 16.0f)]
        [Tooltip("Pitch & roll angular responsiveness to ocean wave slope (1/s).")]
        public float pitchRollResponsiveness = 5.2f;

        [Range(5.0f, 45.0f)]
        [Tooltip("Maximum physical pitch/roll clamp angle (degrees).")]
        public float maxTiltDegrees = 26.0f;

        [Range(0.0f, 0.5f)]
        [Tooltip("Subtle lateral wave-surge drift weight from horizontal Trochoidal displacement.")]
        public float waveSurgeWeight = 0.08f;

        [Header("Autonomous Coastal Cruise (Optional)")]
        [Tooltip("Sail smoothly along an elliptical coastal patrol track to continuously carve Kelvin V-wakes.")]
        public bool enableAutopilotCruise = true;

        [Tooltip("World XZ center of the autonomous sailing orbit.")]
        public Vector2 cruiseCenterXZ = new Vector2(4.0f, 22.0f);

        [Min(2.0f)]
        [Tooltip("Semi-major X radius of the patrol loop (meters).")]
        public float cruiseRadiusX = 20.0f;

        [Min(2.0f)]
        [Tooltip("Semi-minor Z radius of the patrol loop (meters).")]
        public float cruiseRadiusZ = 14.0f;

        [Range(0.0f, 14.0f)]
        [Tooltip("Target forward cruising speed along the patrol curve (m/s).")]
        public float cruiseSpeed = 4.6f;

        [Tooltip("Starting orbit angle in degrees.")]
        public float initialOrbitAngleDegrees = 215.0f;

        [Range(0.0f, 20.0f)]
        [Tooltip("Extra hull heel angle banking gently into turns (degrees).")]
        public float turnBankDegrees = 4.5f;

        private static readonly int WaveHeightScaleId = Shader.PropertyToID("_WaveHeightScale");
        private static readonly int WaveChoppinessId = Shader.PropertyToID("_WaveChoppiness");
        private static readonly List<VividOceanBuoyancyBody> s_ActiveBodies = new(8);
        private static int s_ActiveBodyCount;

        public static int ActiveBodyCount => s_ActiveBodyCount;
        public static bool HasActiveBodies => s_ActiveBodyCount > 0;
        internal static List<VividOceanBuoyancyBody> ActiveBodies => s_ActiveBodies;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticCounters()
        {
            s_ActiveBodies.Clear();
            s_ActiveBodyCount = 0;
        }

        private float m_OrbitAngleRad;
        private float m_CurrentY;
        private float m_HeaveVelocity;
        private float m_CurrentPitchDeg;
        private float m_CurrentRollDeg;
        private float m_CurrentYawDeg;
        private float m_LastWaveHeight;
        private bool m_Initialized;
        private bool m_LastSampledFromFft;

        public float CurrentWaveHeight => m_LastWaveHeight;
        public float CurrentPitchDegrees => m_CurrentPitchDeg;
        public float CurrentRollDegrees => m_CurrentRollDeg;
        public float CurrentHeaveVelocity => m_HeaveVelocity;
        public bool LastSampledFromFft => m_LastSampledFromFft;
        public float OrbitAngleRadians => m_OrbitAngleRad;

        private void OnEnable()
        {
            if (!s_ActiveBodies.Contains(this))
                s_ActiveBodies.Add(this);
            s_ActiveBodyCount = s_ActiveBodies.Count;
            InitializeStateFromTransform();
        }

        private void OnDisable()
        {
            s_ActiveBodies.Remove(this);
            s_ActiveBodyCount = s_ActiveBodies.Count;
        }

        /// <summary>
        /// Computes zero-GC world-space bow spray emission state (position, forward, velocity, slam intensity)
        /// for <see cref="VividOceanSpraySystem"/>. Works in both Play Mode and Edit Mode lookdev previews.
        /// </summary>
        internal void GetBowSprayEmitterState(
            out Vector3 bowPosWS,
            out Vector3 forwardWS,
            out Vector3 velWS,
            out float slamIntensity,
            out float spawnRadius)
        {
            Transform tr = transform;
            Vector3 fwd = tr.forward;
            fwd.y = 0.0f;
            float fwdSq = fwd.sqrMagnitude;
            forwardWS = fwdSq > 1e-4f ? (fwd / Mathf.Sqrt(fwdSq)) : Vector3.forward;

            bowPosWS = tr.position + forwardWS * (pontoonHalfLength * 0.92f) + Vector3.up * 0.15f;
            float speed = enableAutopilotCruise ? Mathf.Max(cruiseSpeed, 0.0f) : 2.5f;
            velWS = forwardWS * speed;

            float heaveSlam = Mathf.Clamp01(Mathf.Max(-m_HeaveVelocity, 0.0f) * 0.45f);
            float speedFactor = Mathf.Clamp01(speed / 4.0f);
            slamIntensity = Mathf.Clamp(0.45f + speedFactor * 0.75f + heaveSlam * 0.95f, 0.0f, 2.2f);
            spawnRadius = Mathf.Max(pontoonHalfBeam * 0.85f, 0.55f);
        }

        private void Update()
        {
            if (!Application.isPlaying)
                return;

            float dt = Mathf.Clamp(Time.deltaTime, 0.0f, 0.05f);
            if (dt > 1e-5f)
                StepBuoyancy(dt);
        }

        /// <summary>
        /// Resets internal cruise phase and buoyancy spring state from Inspector parameters (0 B GC).
        /// </summary>
        public void InitializeStateFromTransform()
        {
            m_OrbitAngleRad = initialOrbitAngleDegrees * Mathf.Deg2Rad;
            if (enableAutopilotCruise)
            {
                ComputeCruisePose(m_OrbitAngleRad, out Vector3 basePos, out float yawDeg);
                m_CurrentYawDeg = yawDeg;
                m_CurrentY = seaLevelY + draftOffsetY;
                transform.SetPositionAndRotation(
                    new Vector3(basePos.x, m_CurrentY, basePos.z),
                    Quaternion.Euler(0.0f, yawDeg, 0.0f));
            }
            else
            {
                Vector3 pos = transform.position;
                m_CurrentY = pos.y;
                m_CurrentYawDeg = transform.eulerAngles.y;
            }

            m_HeaveVelocity = 0.0f;
            m_CurrentPitchDeg = 0.0f;
            m_CurrentRollDeg = 0.0f;
            m_LastWaveHeight = seaLevelY;
            m_Initialized = true;
        }

        /// <summary>
        /// Advances cruise position and 4-pontoon GPU FFT buoyancy physics by <paramref name="dt"/> seconds (0 B GC).
        /// Can be invoked from Play Mode Update or deterministic Editor verification scripts.
        /// </summary>
        public void StepBuoyancy(float dt)
        {
            if (!m_Initialized)
                InitializeStateFromTransform();

            dt = Mathf.Clamp(dt, 0.0f, 0.05f);
            if (dt <= 1e-6f)
                return;

            float hScale = waveHeightScale;
            float chopScale = waveChoppinessScale;
            if (oceanMaterial != null)
            {
                if (oceanMaterial.HasFloat(WaveHeightScaleId))
                    hScale = oceanMaterial.GetFloat(WaveHeightScaleId);
                if (oceanMaterial.HasFloat(WaveChoppinessId))
                    chopScale = oceanMaterial.GetFloat(WaveChoppinessId);
            }

            // 1. Advance horizontal hull position & heading (or keep user-controlled XZ)
            Vector3 hullXZ;
            float bankRollDeg = 0.0f;
            if (enableAutopilotCruise)
            {
                float rx = Mathf.Max(cruiseRadiusX, 2.0f);
                float rz = Mathf.Max(cruiseRadiusZ, 2.0f);
                float dxdt = -rx * Mathf.Sin(m_OrbitAngleRad);
                float dzdt = rz * Mathf.Cos(m_OrbitAngleRad);
                float arcSpeed = Mathf.Max(Mathf.Sqrt(dxdt * dxdt + dzdt * dzdt), 0.5f);
                m_OrbitAngleRad += (cruiseSpeed / arcSpeed) * dt;
                if (m_OrbitAngleRad > Mathf.PI * 2.0f)
                    m_OrbitAngleRad -= Mathf.PI * 2.0f;

                ComputeCruisePose(m_OrbitAngleRad, out hullXZ, out m_CurrentYawDeg);
                bankRollDeg = turnBankDegrees * Mathf.Clamp01(cruiseSpeed / 4.5f);
            }
            else
            {
                Vector3 pos = transform.position;
                hullXZ = new Vector3(pos.x, seaLevelY, pos.z);
                m_CurrentYawDeg = transform.eulerAngles.y;
            }

            // Compute yaw basis in XZ
            float yawRad = m_CurrentYawDeg * Mathf.Deg2Rad;
            float sinY = Mathf.Sin(yawRad);
            float cosY = Mathf.Cos(yawRad);
            Vector3 fwdXZ = new Vector3(sinY, 0.0f, cosY);
            Vector3 rightXZ = new Vector3(cosY, 0.0f, -sinY);

            // 2. Sample 4 hull pontoons (Bow, Stern, Starboard, Port) via zero-GC AsyncGPUReadback FFT data
            Vector3 bowProbe = hullXZ + fwdXZ * pontoonHalfLength;
            Vector3 sternProbe = hullXZ - fwdXZ * pontoonHalfLength;
            Vector3 starboardProbe = hullXZ + rightXZ * pontoonHalfBeam;
            Vector3 portProbe = hullXZ - rightXZ * pontoonHalfBeam;

            bool ok0 = VividOceanSystem.TrySampleOceanSurface(bowProbe, seaLevelY, hScale, chopScale, out Vector3 bowSurf, out _);
            bool ok1 = VividOceanSystem.TrySampleOceanSurface(sternProbe, seaLevelY, hScale, chopScale, out Vector3 sternSurf, out _);
            bool ok2 = VividOceanSystem.TrySampleOceanSurface(starboardProbe, seaLevelY, hScale, chopScale, out Vector3 stbdSurf, out _);
            bool ok3 = VividOceanSystem.TrySampleOceanSurface(portProbe, seaLevelY, hScale, chopScale, out Vector3 portSurf, out _);
            m_LastSampledFromFft = ok0 || ok1 || ok2 || ok3;

            // 3. Hydrostatic heave spring-damper
            float avgWaveY = 0.25f * (bowSurf.y + sternSurf.y + stbdSurf.y + portSurf.y);
            m_LastWaveHeight = avgWaveY;
            float targetY = avgWaveY + draftOffsetY;

            float heaveAccel = (targetY - m_CurrentY) * heaveStiffness - m_HeaveVelocity * heaveDamping;
            m_HeaveVelocity += heaveAccel * dt;
            m_CurrentY += m_HeaveVelocity * dt;

            // 4. Physical pitch (bow vs stern) & roll (port vs starboard) from wave plane across hull
            float hullLength = Mathf.Max(pontoonHalfLength * 2.0f, 0.5f);
            float hullBeam = Mathf.Max(pontoonHalfBeam * 2.0f, 0.5f);

            // Positive Unity X-rotation pitches nose DOWN -> negate (bow - stern)
            float targetPitchDeg = -Mathf.Atan2(bowSurf.y - sternSurf.y, hullLength) * Mathf.Rad2Deg;
            // Positive Unity Z-rotation rolls starboard DOWN -> (port - starboard)
            float targetRollDeg = Mathf.Atan2(portSurf.y - stbdSurf.y, hullBeam) * Mathf.Rad2Deg + bankRollDeg;

            targetPitchDeg = Mathf.Clamp(targetPitchDeg, -maxTiltDegrees, maxTiltDegrees);
            targetRollDeg = Mathf.Clamp(targetRollDeg, -maxTiltDegrees, maxTiltDegrees);

            float rotLerp = 1.0f - Mathf.Exp(-Mathf.Max(pitchRollResponsiveness, 0.5f) * dt);
            m_CurrentPitchDeg = Mathf.Lerp(m_CurrentPitchDeg, targetPitchDeg, rotLerp);
            m_CurrentRollDeg = Mathf.Lerp(m_CurrentRollDeg, targetRollDeg, rotLerp);

            // Subtle wave surge offset (purely around base cruise track so path never drifts away)
            float avgDispX = 0.25f * ((bowSurf.x - bowProbe.x) + (sternSurf.x - sternProbe.x) + (stbdSurf.x - starboardProbe.x) + (portSurf.x - portProbe.x));
            float avgDispZ = 0.25f * ((bowSurf.z - bowProbe.z) + (sternSurf.z - sternProbe.z) + (stbdSurf.z - starboardProbe.z) + (portSurf.z - portProbe.z));

            Vector3 finalPos = new Vector3(
                hullXZ.x + avgDispX * waveSurgeWeight,
                m_CurrentY,
                hullXZ.z + avgDispZ * waveSurgeWeight);
            Quaternion finalRot = Quaternion.Euler(m_CurrentPitchDeg, m_CurrentYawDeg, m_CurrentRollDeg);

            transform.SetPositionAndRotation(finalPos, finalRot);
        }

        private void ComputeCruisePose(float angleRad, out Vector3 worldXZ, out float yawDeg)
        {
            float rx = Mathf.Max(cruiseRadiusX, 2.0f);
            float rz = Mathf.Max(cruiseRadiusZ, 2.0f);
            float cx = cruiseCenterXZ.x + rx * Mathf.Cos(angleRad);
            float cz = cruiseCenterXZ.y + rz * Mathf.Sin(angleRad);
            worldXZ = new Vector3(cx, seaLevelY, cz);

            float tx = -rx * Mathf.Sin(angleRad);
            float tz = rz * Mathf.Cos(angleRad);
            yawDeg = Mathf.Atan2(tx, tz) * Mathf.Rad2Deg;
        }
    }
}
