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
        public float turnBankDegrees = 6.5f;

        [Header("Speed & Turn Hydrodynamics (Phase 6)")]
        [Range(0.0f, 2.5f)]
        [Tooltip("Dynamic planing bow-lift pitch trim per m/s of forward speed (degrees per m/s).")]
        public float bowLiftDegreesPerMps = 0.72f;

        [Range(0.0f, 15.0f)]
        [Tooltip("Maximum dynamic bow-lift pitch clamp (degrees).")]
        public float maxBowLiftDegrees = 8.5f;

        [Header("Long-Range Kelvin Wake & Prop-Wash Trail (Phase 6)")]
        [Tooltip("Record a persistent zero-GC curved breadcrumb trail for 19.47 deg Kelvin waves and 150m+ propeller wash.")]
        public bool enableKelvinWakeTrail = true;

        [Range(0.8f, 6.0f)]
        [Tooltip("Minimum horizontal distance traveled between wake breadcrumb samples (meters).")]
        public float wakeNodeSpacingMeters = 1.65f;

        [Range(4.0f, 60.0f)]
        [Tooltip("Persistence lifetime (seconds) of the long-range Kelvin wake and propeller whitewater trail.")]
        public float wakeMaxLifetimeSeconds = 22.0f;

        [Range(0.0f, 2.5f)]
        [Tooltip("Per-vessel amplitude multiplier for 19.47 deg Kelvin diverging & transverse waves.")]
        public float kelvinWakeStrength = 1.0f;

        [Range(0.0f, 2.5f)]
        [Tooltip("Per-vessel intensity multiplier for turbulent centerline propeller whitewater foam.")]
        public float propWashStrength = 1.15f;

        private static readonly int WaveHeightScaleId = Shader.PropertyToID("_WaveHeightScale");
        private static readonly int WaveChoppinessId = Shader.PropertyToID("_WaveChoppiness");
        private static readonly int WindCouplingId = Shader.PropertyToID("_WindCoupling");
        private const int ProbeCountPerBody = 5; // Bow, Stern, Starboard, Port, Center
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

        private const int MaxTrailCapacity = 64;

        private struct WakeTrailNode
        {
            public float WorldX;
            public float WorldZ;
            public float FwdX;
            public float FwdZ;
            public float SpeedMps;
            public float AgeSeconds;
            public float CumulativeArcMeters;
        }

        private readonly WakeTrailNode[] m_WakeRing = new WakeTrailNode[MaxTrailCapacity];
        private int m_WakeHeadIndex;
        private int m_WakeCount;
        private float m_TotalArcTraveled;

        private float m_OrbitAngleRad;
        private float m_CurrentY;
        private float m_HeaveVelocity;
        private float m_CurrentPitchDeg;
        private float m_CurrentRollDeg;
        private float m_CurrentYawDeg;
        private float m_CurrentForwardSpeed;
        private float m_SmoothedYawRateRad;
        private float m_CurrentBowLiftDeg;
        private float m_CurrentTurnBankDeg;
        private Vector3 m_LastHullPosXZ;
        private float m_LastWaveHeight;
        private float m_LastProbeFoam;
        private float m_LastConvergenceErrorMeters;
        private int m_ProbeBaseIndex = -1;
        private float m_LastObservedWindSpeed;
        private bool m_Initialized;
        private bool m_LastSampledFromFft;

        public float CurrentWaveHeight => m_LastWaveHeight;
        public float CurrentPitchDegrees => m_CurrentPitchDeg;
        public float CurrentRollDegrees => m_CurrentRollDeg;
        public float CurrentHeaveVelocity => m_HeaveVelocity;
        public float CurrentForwardSpeed => m_CurrentForwardSpeed;
        public float CurrentBowLiftDegrees => m_CurrentBowLiftDeg;
        public float CurrentTurnBankDegrees => m_CurrentTurnBankDeg;
        public float LastProbeFoam => m_LastProbeFoam;
        public float LastConvergenceErrorMeters => m_LastConvergenceErrorMeters;
        public int ProbeBaseIndex => m_ProbeBaseIndex;
        public int ActiveWakeNodeCount => m_WakeCount;
        public bool LastSampledFromFft => m_LastSampledFromFft;
        public float OrbitAngleRadians => m_OrbitAngleRad;

        private void OnEnable()
        {
            if (!s_ActiveBodies.Contains(this))
                s_ActiveBodies.Add(this);
            s_ActiveBodyCount = s_ActiveBodies.Count;
            EnsureProbeBlockAllocated();
            InitializeStateFromTransform();
            WriteBuoyancyProbes(m_LastObservedWindSpeed);
        }

        private void OnDisable()
        {
            s_ActiveBodies.Remove(this);
            s_ActiveBodyCount = s_ActiveBodies.Count;
            if (m_ProbeBaseIndex >= 0)
            {
                VividOceanSystem.ReleaseBuoyancyProbeBlock(m_ProbeBaseIndex, ProbeCountPerBody);
                m_ProbeBaseIndex = -1;
            }
        }

        private void EnsureProbeBlockAllocated()
        {
            if (m_ProbeBaseIndex < 0)
                m_ProbeBaseIndex = VividOceanSystem.AcquireBuoyancyProbeBlock(ProbeCountPerBody);
        }

        private void ResolveEffectiveMaterialWaveParams(float windSpeed, out float effectiveHeightScale, out float chopScale)
        {
            float hScale = waveHeightScale;
            chopScale = waveChoppinessScale;
            float windCoupling = 0.0f;
            if (oceanMaterial != null)
            {
                if (oceanMaterial.HasFloat(WaveHeightScaleId))
                    hScale = oceanMaterial.GetFloat(WaveHeightScaleId);
                if (oceanMaterial.HasFloat(WaveChoppinessId))
                    chopScale = oceanMaterial.GetFloat(WaveChoppinessId);
                if (oceanMaterial.HasFloat(WindCouplingId))
                    windCoupling = oceanMaterial.GetFloat(WindCouplingId);
            }

            // Match Ocean.shader VertOcean exact windAmpBoost so GPU buoyancy probes track the visual mesh to millimeter precision!
            float windAmpBoost = 1.0f + Mathf.Clamp01((windSpeed - 2.0f) * 0.06f) * windCoupling;
            effectiveHeightScale = Mathf.Max(hScale * windAmpBoost, 0.0f);
            chopScale = Mathf.Max(chopScale, 0.0f);
        }

        /// <summary>
        /// Writes this vessel's 5 hull pontoon world-space query points (Bow, Stern, Starboard, Port, Center)
        /// into <see cref="VividOceanSystem"/>'s 4 KB GPU Compute probe request buffer (0 B GC).
        /// </summary>
        internal void WriteBuoyancyProbes(float windSpeed)
        {
            EnsureProbeBlockAllocated();
            if (m_ProbeBaseIndex < 0)
                return;

            m_LastObservedWindSpeed = windSpeed;
            ResolveEffectiveMaterialWaveParams(windSpeed, out float effHeightScale, out float chopScale);

            Vector3 hullPos = m_Initialized ? m_LastHullPosXZ : transform.position;
            float yawDeg = m_Initialized ? m_CurrentYawDeg : transform.eulerAngles.y;
            float yawRad = yawDeg * Mathf.Deg2Rad;
            float sinY = Mathf.Sin(yawRad);
            float cosY = Mathf.Cos(yawRad);

            float bowX = hullPos.x + sinY * pontoonHalfLength;
            float bowZ = hullPos.z + cosY * pontoonHalfLength;
            float sternX = hullPos.x - sinY * pontoonHalfLength;
            float sternZ = hullPos.z - cosY * pontoonHalfLength;
            float stbdX = hullPos.x + cosY * pontoonHalfBeam;
            float stbdZ = hullPos.z - sinY * pontoonHalfBeam;
            float portX = hullPos.x - cosY * pontoonHalfBeam;
            float portZ = hullPos.z + sinY * pontoonHalfBeam;

            VividOceanSystem.SetBuoyancyProbeQuery(m_ProbeBaseIndex + 0, bowX, bowZ, effHeightScale, chopScale);
            VividOceanSystem.SetBuoyancyProbeQuery(m_ProbeBaseIndex + 1, sternX, sternZ, effHeightScale, chopScale);
            VividOceanSystem.SetBuoyancyProbeQuery(m_ProbeBaseIndex + 2, stbdX, stbdZ, effHeightScale, chopScale);
            VividOceanSystem.SetBuoyancyProbeQuery(m_ProbeBaseIndex + 3, portX, portZ, effHeightScale, chopScale);
            VividOceanSystem.SetBuoyancyProbeQuery(m_ProbeBaseIndex + 4, hullPos.x, hullPos.z, effHeightScale, chopScale);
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
            slamIntensity = Mathf.Clamp(0.45f + speedFactor * 0.75f + heaveSlam * 0.95f + m_LastProbeFoam * 0.45f, 0.0f, 2.4f);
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
            m_CurrentForwardSpeed = enableAutopilotCruise ? Mathf.Max(cruiseSpeed, 0.0f) : 0.0f;
            m_SmoothedYawRateRad = 0.0f;
            m_CurrentBowLiftDeg = Mathf.Min(m_CurrentForwardSpeed * bowLiftDegreesPerMps, maxBowLiftDegrees);
            m_CurrentTurnBankDeg = 0.0f;
            m_LastHullPosXZ = new Vector3(transform.position.x, 0.0f, transform.position.z);
            m_LastWaveHeight = seaLevelY;
            m_Initialized = true;

            SeedInitialWakeTrail();
        }

        private void SeedInitialWakeTrail()
        {
            m_WakeHeadIndex = 0;
            m_WakeCount = 0;
            m_TotalArcTraveled = 0.0f;

            if (!enableKelvinWakeTrail)
                return;

            float spacing = Mathf.Max(wakeNodeSpacingMeters, 0.8f);
            float maxAge = Mathf.Max(wakeMaxLifetimeSeconds, 4.0f);

            if (enableAutopilotCruise && cruiseSpeed > 0.25f)
            {
                // Back-seed 46 curved historical wake breadcrumbs along the exact elliptical cruise track
                // so Frame 0 immediately exhibits a ~75m curved Kelvin wake tapering cleanly behind the bow.
                const int seedCount = 46;
                float speed = Mathf.Max(cruiseSpeed, 0.5f);
                float dtPerNode = spacing / speed;
                float rx = Mathf.Max(cruiseRadiusX, 2.0f);
                float rz = Mathf.Max(cruiseRadiusZ, 2.0f);

                // Walk backward from m_OrbitAngleRad to find the oldest sample angle first
                float angle = m_OrbitAngleRad;
                for (int i = 0; i < seedCount - 1; i++)
                {
                    float dxdt = -rx * Mathf.Sin(angle);
                    float dzdt = rz * Mathf.Cos(angle);
                    float arcSpeed = Mathf.Max(Mathf.Sqrt(dxdt * dxdt + dzdt * dzdt), 0.5f);
                    angle -= (speed / arcSpeed) * dtPerNode;
                }

                // Walk forward pushing oldest -> newest so m_WakeHeadIndex holds the live stern/bow node
                for (int i = 0; i < seedCount; i++)
                {
                    ComputeCruisePose(angle, out Vector3 p, out float yawDeg);
                    float rad = yawDeg * Mathf.Deg2Rad;
                    float age = (seedCount - 1 - i) * dtPerNode;
                    if (age <= maxAge)
                        PushWakeNode(p.x, p.z, Mathf.Sin(rad), Mathf.Cos(rad), speed, age, i * spacing);

                    float dxdt = -rx * Mathf.Sin(angle);
                    float dzdt = rz * Mathf.Cos(angle);
                    float arcSpeed = Mathf.Max(Mathf.Sqrt(dxdt * dxdt + dzdt * dzdt), 0.5f);
                    angle += (speed / arcSpeed) * dtPerNode;
                }
                m_TotalArcTraveled = (seedCount - 1) * spacing;
            }
            else
            {
                Vector3 pos = transform.position;
                Vector3 fwd = transform.forward;
                fwd.y = 0.0f;
                fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
                PushWakeNode(pos.x, pos.z, fwd.x, fwd.z, 0.0f, 0.0f, 0.0f);
            }
        }

        private void PushWakeNode(float x, float z, float fwdX, float fwdZ, float speed, float age, float cumArc)
        {
            int idx;
            if (m_WakeCount == 0)
            {
                idx = 0;
                m_WakeHeadIndex = 0;
                m_WakeCount = 1;
            }
            else
            {
                idx = (m_WakeHeadIndex + 1) % MaxTrailCapacity;
                m_WakeHeadIndex = idx;
                if (m_WakeCount < MaxTrailCapacity)
                    m_WakeCount++;
            }

            m_WakeRing[idx] = new WakeTrailNode
            {
                WorldX = x,
                WorldZ = z,
                FwdX = fwdX,
                FwdZ = fwdZ,
                SpeedMps = speed,
                AgeSeconds = age,
                CumulativeArcMeters = cumArc
            };
        }

        private void UpdateWakeTrail(float dt, Vector3 hullXZ, Vector3 fwdXZ, float speedMps)
        {
            if (!enableKelvinWakeTrail)
                return;

            float maxAge = Mathf.Max(wakeMaxLifetimeSeconds, 4.0f);
            // Age all existing nodes in O(MaxTrailCapacity) with 0 B GC
            for (int i = 0; i < m_WakeCount; i++)
            {
                int idx = (m_WakeHeadIndex - i + MaxTrailCapacity) % MaxTrailCapacity;
                m_WakeRing[idx].AgeSeconds += dt;
            }

            // Trim expired oldest tail nodes
            while (m_WakeCount > 1)
            {
                int tailIdx = (m_WakeHeadIndex - (m_WakeCount - 1) + MaxTrailCapacity) % MaxTrailCapacity;
                if (m_WakeRing[tailIdx].AgeSeconds > maxAge)
                    m_WakeCount--;
                else
                    break;
            }

            if (m_WakeCount == 0)
            {
                PushWakeNode(hullXZ.x, hullXZ.z, fwdXZ.x, fwdXZ.z, speedMps, 0.0f, m_TotalArcTraveled);
                return;
            }

            ref WakeTrailNode head = ref m_WakeRing[m_WakeHeadIndex];
            float spacing = Mathf.Max(wakeNodeSpacingMeters, 0.8f);
            if (m_WakeCount >= 2)
            {
                // The head follows the hull every frame. Only the preceding fixed node
                // can measure accumulated travel when a frame covers less than spacing.
                int prevIdx = (m_WakeHeadIndex - 1 + MaxTrailCapacity) % MaxTrailCapacity;
                ref WakeTrailNode anchor = ref m_WakeRing[prevIdx];
                float dx = hullXZ.x - anchor.WorldX;
                float dz = hullXZ.z - anchor.WorldZ;
                float segmentSq = dx * dx + dz * dz;
                if (segmentSq < spacing * spacing)
                {
                    head.WorldX = hullXZ.x;
                    head.WorldZ = hullXZ.z;
                    head.FwdX = fwdXZ.x;
                    head.FwdZ = fwdXZ.z;
                    head.SpeedMps = speedMps;
                    head.AgeSeconds = 0.0f;
                    head.CumulativeArcMeters = anchor.CumulativeArcMeters + Mathf.Sqrt(segmentSq);
                    m_TotalArcTraveled = head.CumulativeArcMeters;
                    return;
                }
            }

            float stepX = hullXZ.x - head.WorldX;
            float stepZ = hullXZ.z - head.WorldZ;
            float stepSq = stepX * stepX + stepZ * stepZ;
            if (stepSq <= 1e-8f)
                return;
            m_TotalArcTraveled += Mathf.Sqrt(stepSq);
            PushWakeNode(hullXZ.x, hullXZ.z, fwdXZ.x, fwdXZ.z, speedMps, 0.0f, m_TotalArcTraveled);
        }

        internal int CopyWakeNodesToScratch(
            VividOceanKelvinWakeSystem.VividOceanWakeNodeGpuData[] dst,
            int offset,
            int maxAvailable,
            int vesselIndex,
            ref float minX,
            ref float minZ,
            ref float maxX,
            ref float maxZ)
        {
            if (m_WakeCount < 2 || maxAvailable < 2)
                return 0;

            int count = Mathf.Min(m_WakeCount, maxAvailable);
            float headArc = m_WakeRing[m_WakeHeadIndex].CumulativeArcMeters;
            float halfBeam = Mathf.Max(pontoonHalfBeam, 0.35f);
            float maxAge = Mathf.Max(wakeMaxLifetimeSeconds, 4.0f);

            // Emit newest (index 0 = live hull) to oldest so arcBehind increases monotonically
            for (int i = 0; i < count; i++)
            {
                int ringIdx = (m_WakeHeadIndex - i + MaxTrailCapacity) % MaxTrailCapacity;
                WakeTrailNode n = m_WakeRing[ringIdx];
                float arcBehind = Mathf.Max(headArc - n.CumulativeArcMeters, 0.0f);

                if (n.WorldX < minX) minX = n.WorldX;
                if (n.WorldX > maxX) maxX = n.WorldX;
                if (n.WorldZ < minZ) minZ = n.WorldZ;
                if (n.WorldZ > maxZ) maxZ = n.WorldZ;

                dst[offset + i] = new VividOceanKelvinWakeSystem.VividOceanWakeNodeGpuData
                {
                    PosAndAge = new Vector4(n.WorldX, n.WorldZ, n.AgeSeconds, arcBehind),
                    DirAndSpeed = new Vector4(n.FwdX, n.FwdZ, n.SpeedMps, halfBeam),
                    StrengthParams = new Vector4(kelvinWakeStrength, propWashStrength, maxAge, vesselIndex)
                };
            }

            return count;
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

            // 1. Advance horizontal hull position & heading + compute speed & yaw-rate for Bow Lift & Roll Banking
            Vector3 hullXZ;
            float prevYawDeg = m_CurrentYawDeg;
            float instForwardSpeed;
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
                instForwardSpeed = Mathf.Max(cruiseSpeed, 0.0f);
            }
            else
            {
                Vector3 pos = transform.position;
                hullXZ = new Vector3(pos.x, seaLevelY, pos.z);
                m_CurrentYawDeg = transform.eulerAngles.y;
                float moveDx = hullXZ.x - m_LastHullPosXZ.x;
                float moveDz = hullXZ.z - m_LastHullPosXZ.z;
                instForwardSpeed = Mathf.Clamp(Mathf.Sqrt(moveDx * moveDx + moveDz * moveDz) / Mathf.Max(dt, 1e-4f), 0.0f, 25.0f);
            }
            m_LastHullPosXZ = new Vector3(hullXZ.x, 0.0f, hullXZ.z);

            // Smooth forward speed & turn yaw-rate (0 B GC)
            float hydroLerp = 1.0f - Mathf.Exp(-6.0f * dt);
            m_CurrentForwardSpeed = Mathf.Lerp(m_CurrentForwardSpeed, instForwardSpeed, hydroLerp);

            float deltaYawDeg = Mathf.DeltaAngle(prevYawDeg, m_CurrentYawDeg);
            float instYawRateRad = (deltaYawDeg * Mathf.Deg2Rad) / Mathf.Max(dt, 1e-4f);
            m_SmoothedYawRateRad = Mathf.Lerp(m_SmoothedYawRateRad, instYawRateRad, hydroLerp);

            // Dynamic planing Bow Lift (raises nose with forward speed; negative Unity X-rotation = nose UP)
            m_CurrentBowLiftDeg = Mathf.Min(m_CurrentForwardSpeed * Mathf.Max(bowLiftDegreesPerMps, 0.0f), maxBowLiftDegrees);

            // Dynamic centripetal Turn Roll Banking (proportional to turn rate * speed)
            float speedNorm = Mathf.Clamp01(m_CurrentForwardSpeed / 4.0f);
            float bankNormalized = Mathf.Clamp(-m_SmoothedYawRateRad * 3.8f, -1.5f, 1.5f);
            m_CurrentTurnBankDeg = turnBankDegrees * speedNorm * bankNormalized;

            // Compute yaw basis in XZ
            float yawRad = m_CurrentYawDeg * Mathf.Deg2Rad;
            float sinY = Mathf.Sin(yawRad);
            float cosY = Mathf.Cos(yawRad);
            Vector3 fwdXZ = new Vector3(sinY, 0.0f, cosY);
            Vector3 rightXZ = new Vector3(cosY, 0.0f, -sinY);

            // Advance persistent curved Kelvin wake breadcrumb ring
            UpdateWakeTrail(dt, hullXZ, fwdXZ, m_CurrentForwardSpeed);

            // 2. Read 5 GPU-solved centimeter-accurate hull pontoon probes (Bow, Stern, Starboard, Port, Center)
            //    from VividOceanSystem's 4 KB AsyncGPUReadback probe ring (3-iteration Lagrangian inverse displacement)
            Vector3 bowProbe = hullXZ + fwdXZ * pontoonHalfLength;
            Vector3 sternProbe = hullXZ - fwdXZ * pontoonHalfLength;
            Vector3 starboardProbe = hullXZ + rightXZ * pontoonHalfBeam;
            Vector3 portProbe = hullXZ - rightXZ * pontoonHalfBeam;

            EnsureProbeBlockAllocated();
            bool ok0, ok1, ok2, ok3, ok4;
            Vector3 bowSurf, sternSurf, stbdSurf, portSurf, centerSurf;
            Vector3 centerNorm;
            float foam0 = 0.0f, foam1 = 0.0f, foam2 = 0.0f, foam3 = 0.0f, foam4 = 0.0f;
            float err0 = 0.0f, err1 = 0.0f, err2 = 0.0f, err3 = 0.0f, err4 = 0.0f;

            if (m_ProbeBaseIndex >= 0)
            {
                ok0 = VividOceanSystem.TryGetBuoyancyProbeResult(m_ProbeBaseIndex + 0, seaLevelY, out bowSurf, out _, out foam0, out err0);
                ok1 = VividOceanSystem.TryGetBuoyancyProbeResult(m_ProbeBaseIndex + 1, seaLevelY, out sternSurf, out _, out foam1, out err1);
                ok2 = VividOceanSystem.TryGetBuoyancyProbeResult(m_ProbeBaseIndex + 2, seaLevelY, out stbdSurf, out _, out foam2, out err2);
                ok3 = VividOceanSystem.TryGetBuoyancyProbeResult(m_ProbeBaseIndex + 3, seaLevelY, out portSurf, out _, out foam3, out err3);
                ok4 = VividOceanSystem.TryGetBuoyancyProbeResult(m_ProbeBaseIndex + 4, seaLevelY, out centerSurf, out centerNorm, out foam4, out err4);
            }
            else
            {
                ok0 = VividOceanSystem.TrySampleOceanSurface(bowProbe, seaLevelY, hScale, chopScale, out bowSurf, out _);
                ok1 = VividOceanSystem.TrySampleOceanSurface(sternProbe, seaLevelY, hScale, chopScale, out sternSurf, out _);
                ok2 = VividOceanSystem.TrySampleOceanSurface(starboardProbe, seaLevelY, hScale, chopScale, out stbdSurf, out _);
                ok3 = VividOceanSystem.TrySampleOceanSurface(portProbe, seaLevelY, hScale, chopScale, out portSurf, out _);
                ok4 = VividOceanSystem.TrySampleOceanSurface(hullXZ, seaLevelY, hScale, chopScale, out centerSurf, out centerNorm);
            }

            m_LastSampledFromFft = ok0 || ok1 || ok2 || ok3 || ok4;
            m_LastProbeFoam = Mathf.Max(foam0, Mathf.Max(foam4, 0.5f * (foam2 + foam3)));
            m_LastConvergenceErrorMeters = 0.20f * (err0 + err1 + err2 + err3 + err4);

            // Refresh GPU probe queries with newly advanced hull coordinates for the upcoming frame
            WriteBuoyancyProbes(m_LastObservedWindSpeed);

            // 3. Hydrostatic heave spring-damper (5-point pontoon average tracks sharp storm crests accurately)
            float avgWaveY = 0.20f * (bowSurf.y + sternSurf.y + stbdSurf.y + portSurf.y + centerSurf.y);
            m_LastWaveHeight = avgWaveY;
            float targetY = avgWaveY + draftOffsetY;

            float heaveAccel = (targetY - m_CurrentY) * heaveStiffness - m_HeaveVelocity * heaveDamping;
            m_HeaveVelocity += heaveAccel * dt;
            m_CurrentY += m_HeaveVelocity * dt;

            // 4. Physical pitch (bow vs stern) & roll (port vs starboard) blended with GPU analytical wave normal
            float hullLength = Mathf.Max(pontoonHalfLength * 2.0f, 0.5f);
            float hullBeam = Mathf.Max(pontoonHalfBeam * 2.0f, 0.5f);

            float pontoonPitchDeg = -Mathf.Atan2(bowSurf.y - sternSurf.y, hullLength) * Mathf.Rad2Deg;
            float pontoonRollDeg = Mathf.Atan2(portSurf.y - stbdSurf.y, hullBeam) * Mathf.Rad2Deg;
            float normPitchDeg = -Mathf.Asin(Mathf.Clamp(Vector3.Dot(centerNorm, fwdXZ), -0.85f, 0.85f)) * Mathf.Rad2Deg;
            float normRollDeg = Mathf.Asin(Mathf.Clamp(Vector3.Dot(centerNorm, rightXZ), -0.85f, 0.85f)) * Mathf.Rad2Deg;

            // Positive Unity X-rotation pitches nose DOWN -> blend 80% pontoon plane + 20% GPU normal, then subtract Bow Lift
            float targetPitchDeg = Mathf.Lerp(pontoonPitchDeg, normPitchDeg, 0.20f) - m_CurrentBowLiftDeg;
            // Positive Unity Z-rotation rolls starboard DOWN -> blend 80% pontoon plane + 20% GPU normal, then add Turn Bank
            float targetRollDeg = Mathf.Lerp(pontoonRollDeg, normRollDeg, 0.20f) + m_CurrentTurnBankDeg;

            targetPitchDeg = Mathf.Clamp(targetPitchDeg, -maxTiltDegrees, maxTiltDegrees);
            targetRollDeg = Mathf.Clamp(targetRollDeg, -maxTiltDegrees, maxTiltDegrees);

            float rotLerp = 1.0f - Mathf.Exp(-Mathf.Max(pitchRollResponsiveness, 0.5f) * dt);
            m_CurrentPitchDeg = Mathf.Lerp(m_CurrentPitchDeg, targetPitchDeg, rotLerp);
            m_CurrentRollDeg = Mathf.Lerp(m_CurrentRollDeg, targetRollDeg, rotLerp);

            // Subtle wave surge offset (purely around base cruise track so path never drifts away)
            float avgDispX = 0.20f * ((bowSurf.x - bowProbe.x) + (sternSurf.x - sternProbe.x) + (stbdSurf.x - starboardProbe.x) + (portSurf.x - portProbe.x) + (centerSurf.x - hullXZ.x));
            float avgDispZ = 0.20f * ((bowSurf.z - bowProbe.z) + (sternSurf.z - sternProbe.z) + (stbdSurf.z - starboardProbe.z) + (portSurf.z - portProbe.z) + (centerSurf.z - hullXZ.z));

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
