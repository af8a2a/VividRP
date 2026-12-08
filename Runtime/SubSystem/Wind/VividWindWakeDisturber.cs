using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace VividRP.Runtime
{
    /// <summary>
    /// Attaches to any moving character, creature, blade, or vehicle to inject a velocity-coupled
    /// aerodynamic wake into <see cref="VividWindSystem"/> (a trailing swirling Vortex zone plus a
    /// foot-level slipstream zone). When stationary, wake wind strength drops smoothly to 0 so
    /// resting ground leaves remain completely calm; when running or dashing through, the wake
    /// peels ground leaves upward into a trailing swirl (Phantom Blade Zero / AAA foliage wake).
    /// Zero managed allocations per frame.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("VividRP/Wind/Wind Wake Disturber")]
    public sealed class VividWindWakeDisturber : MonoBehaviour
    {
        [Header("Velocity Tracking")]
        [Min(0.02f)]
        [Tooltip("Minimum movement speed (m/s) before wake wind activates.")]
        public float minActivationSpeed = 0.15f;

        [Min(0.5f)]
        [Tooltip("Reference sprint/dash speed (m/s) where wake reaches full strength.")]
        public float referenceSpeed = 5.5f;

        [Range(1.0f, 30.0f)]
        [Tooltip("Velocity decay smoothing rate when decelerating (1/s). Acceleration uses instant attack.")]
        public float velocitySmoothing = 14.0f;

        [Range(0.5f, 12.0f)]
        [Tooltip("Wake decay rate (1/s) after the disturber stops moving.")]
        public float wakeDecayRate = 4.5f;

        [Range(0.0f, 1.5f)]
        [Tooltip("Extra instantaneous takeoff kick multiplier during sharp acceleration bursts (e.g. PBZ dash start).")]
        public float accelerationBurstBoost = 0.45f;

        [Header("Trailing Wake Vortex")]
        [Min(0.25f)]
        [Tooltip("Radius of the trailing swirling vortex wake (meters).")]
        public float vortexRadius = 2.5f;

        [Min(0.0f)]
        [Tooltip("Max trailing distance behind movement direction at full speed (meters). At takeoff it centers near the feet.")]
        public float vortexTrailDistance = 0.45f;

        [Tooltip("Vertical offset of the wake vortex center above the disturber pivot (meters).")]
        public float vortexHeightOffset = 0.85f;

        [Min(0.0f)]
        [Tooltip("Peak tangential swirl speed of the trailing vortex at full speed (m/s).")]
        public float maxVortexStrength = 13.5f;

        [Min(0.0f)]
        [Tooltip("Peak radial inward suction pulling parted leaves into the trailing swirl (m/s).")]
        public float maxVortexInwardPull = 3.2f;

        [Min(0.0f)]
        [Tooltip("Peak vertical updraft lifting ground leaves off the floor (m/s).")]
        public float maxVortexUpdraft = 4.8f;

        [Header("Foot-Level Slipstream Sweep")]
        [Min(0.2f)]
        [Tooltip("Radius of the foot-level slipstream zone parting resting leaves (meters).")]
        public float sweepRadius = 1.65f;

        [Tooltip("Vertical offset of the foot-level sweep zone (meters).")]
        public float sweepHeightOffset = 0.28f;

        [Min(0.0f)]
        [Tooltip("Peak directional slipstream speed pushing leaves along the disturber's wake (m/s).")]
        public float maxSweepStrength = 9.5f;

        [Header("Editor Scene View Preview")]
        [Tooltip("Allow dragging this disturber in Scene View during Edit Mode to preview live wake wind and leaf disturbance.")]
        public bool editorPreview = true;

        [Range(0.25f, 6.0f)]
        [Tooltip("Seconds to keep simulating Edit Mode leaf settling after wake wind decays to zero.")]
        public float editorSettleDuration = 2.5f;

        [Header("Optional Pre-Assigned Child Zones")]
        [SerializeField] private VividLocalWindZone m_VortexZone;
        [SerializeField] private VividLocalWindZone m_SweepZone;

        private Vector3 m_LastPosition;
        private Vector3 m_SmoothedVelocity;
        private Vector3 m_LastMoveDir = Vector3.forward;
        private float m_WakeIntensity;
        private float m_AccelSurge;
        private bool m_HasLastPosition;

#if UNITY_EDITOR
        private const double EditorStepIntervalSeconds = 1.0 / 60.0;
        private const double EditorImmediateMoveStepSeconds = 0.008;

        private static readonly List<VividWindWakeDisturber> s_EditorInstances = new();
        private static bool s_EditorHookRegistered;
        private static double s_LastEditorTickTime = -1.0;

        private float m_EditorSettleRemaining;

        internal static bool HasAnyEditorPreview
        {
            get
            {
                if (Application.isPlaying)
                    return false;

                for (int i = 0; i < s_EditorInstances.Count; i++)
                {
                    VividWindWakeDisturber d = s_EditorInstances[i];
                    if (d != null && d.isActiveAndEnabled && d.editorPreview)
                        return true;
                }

                return false;
            }
        }

        internal static bool IsEditorPreviewSimulating
        {
            get
            {
                if (Application.isPlaying)
                    return false;

                for (int i = 0; i < s_EditorInstances.Count; i++)
                {
                    VividWindWakeDisturber d = s_EditorInstances[i];
                    if (d != null && d.isActiveAndEnabled && d.editorPreview
                        && (d.m_WakeIntensity > 1e-3f || d.m_EditorSettleRemaining > 0.0f))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        internal float EditorSettleRemaining => m_EditorSettleRemaining;
#endif

        public Vector3 VelocityWS => m_SmoothedVelocity;
        public float Speed => m_SmoothedVelocity.magnitude;
        public float WakeIntensity => m_WakeIntensity;
        public VividLocalWindZone VortexZone => m_VortexZone;
        public VividLocalWindZone SweepZone => m_SweepZone;

        private void OnEnable()
        {
            m_LastPosition = transform.position;
            m_SmoothedVelocity = Vector3.zero;
            m_WakeIntensity = 0.0f;
            m_AccelSurge = 0.0f;
            m_HasLastPosition = true;
            EnsureZones();
            ApplyWakeToZones(0.0f, m_LastMoveDir);

#if UNITY_EDITOR
            m_EditorSettleRemaining = 0.0f;
            RegisterEditorInstance(this);
            if (!Application.isPlaying && editorPreview)
            {
                // Request one render update so persistent ground leaf carpets bootstrap flat on scene open.
                EditorApplication.QueuePlayerLoopUpdate();
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            }
#endif
        }

        private void OnDisable()
        {
#if UNITY_EDITOR
            m_EditorSettleRemaining = 0.0f;
            UnregisterEditorInstance(this);
#endif
            m_SmoothedVelocity = Vector3.zero;
            m_WakeIntensity = 0.0f;
            m_AccelSurge = 0.0f;
            ApplyWakeToZones(0.0f, m_LastMoveDir);
            if (m_VortexZone != null) m_VortexZone.enabled = false;
            if (m_SweepZone != null) m_SweepZone.enabled = false;
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (!Application.isPlaying && !editorPreview)
            {
                ResetStationary();
            }
        }
#endif

        private void LateUpdate()
        {
            if (!Application.isPlaying)
                return;

            float dt = Time.deltaTime;
            if (dt > 1e-5f)
                StepDisturber(dt);
        }

        /// <summary>
        /// Deterministically updates wake velocity and child <see cref="VividLocalWindZone"/> emitters.
        /// Callable from Play Mode LateUpdate, Editor preview scripts, or tests (0 B GC).
        /// </summary>
        public void StepDisturber(float deltaTime)
        {
            if (deltaTime <= 1e-5f)
                return;

            EnsureZones();
            Vector3 currentPos = transform.position;
            if (!m_HasLastPosition)
            {
                m_LastPosition = currentPos;
                m_HasLastPosition = true;
            }

            Vector3 instantVel = (currentPos - m_LastPosition) / deltaTime;
            m_LastPosition = currentPos;

            float prevSpeed = m_SmoothedVelocity.magnitude;
            float instantSpeed = instantVel.magnitude;

            // Asymmetric attack/release velocity tracking:
            // Instant attack on acceleration so leaves respond on frame 0 without sluggish lag;
            // smooth exponential release on deceleration so trailing wake decays naturally.
            if (instantSpeed >= prevSpeed)
            {
                m_SmoothedVelocity = instantVel;
            }
            else
            {
                float velBlend = 1.0f - Mathf.Exp(-Mathf.Max(1.0f, velocitySmoothing) * deltaTime);
                m_SmoothedVelocity = Vector3.Lerp(m_SmoothedVelocity, instantVel, velBlend);
            }

            float speed = m_SmoothedVelocity.magnitude;
            if (speed > 0.05f)
            {
                Vector3 horiz = new Vector3(m_SmoothedVelocity.x, 0.0f, m_SmoothedVelocity.z);
                if (horiz.sqrMagnitude > 1e-4f)
                    m_LastMoveDir = horiz.normalized;
            }

            // Detect sharp positive acceleration bursts (e.g. PBZ dash takeoff) for immediate punchy leaf kick
            float accel = (instantSpeed - prevSpeed) / deltaTime;
            if (accel > 3.0f && instantSpeed > minActivationSpeed)
            {
                float burst = Mathf.Clamp01((accel - 3.0f) / 18.0f) * accelerationBurstBoost;
                m_AccelSurge = Mathf.Max(m_AccelSurge, burst);
            }
            else
            {
                m_AccelSurge *= Mathf.Exp(-8.0f * deltaTime);
                if (m_AccelSurge < 0.005f)
                    m_AccelSurge = 0.0f;
            }

            float targetIntensity = speed <= minActivationSpeed
                ? 0.0f
                : Mathf.Clamp01((speed - minActivationSpeed) / Mathf.Max(0.25f, referenceSpeed - minActivationSpeed));

            // Allow instant surge above 1.0 during high-speed dashes (up to 1.5x)
            if (speed > referenceSpeed)
            {
                targetIntensity = Mathf.Min(1.5f, 1.0f + (speed - referenceSpeed) / Mathf.Max(1.0f, referenceSpeed) * 0.5f);
            }

            float effectiveTarget = targetIntensity > 0.0f ? (targetIntensity + m_AccelSurge) : 0.0f;

            // Instant attack on wake ramp-up (0-frame delay), smooth decay on stop
            if (effectiveTarget >= m_WakeIntensity)
            {
                m_WakeIntensity = effectiveTarget;
            }
            else
            {
                m_WakeIntensity = Mathf.Lerp(m_WakeIntensity, effectiveTarget, 1.0f - Mathf.Exp(-Mathf.Max(0.5f, wakeDecayRate) * deltaTime));
                if (m_WakeIntensity < 0.01f && effectiveTarget <= 0.0f)
                    m_WakeIntensity = 0.0f;
            }

            ApplyWakeToZones(m_WakeIntensity, m_LastMoveDir, Mathf.Clamp01(speed / Mathf.Max(0.5f, referenceSpeed)));

#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                if (m_WakeIntensity > 1e-3f)
                {
                    m_EditorSettleRemaining = Mathf.Max(0.25f, editorSettleDuration);
                }
                else if (m_EditorSettleRemaining > 0.0f)
                {
                    m_EditorSettleRemaining = Mathf.Max(0.0f, m_EditorSettleRemaining - deltaTime);
                }
            }
#endif
        }

        /// <summary>
        /// Resets velocity & wake immediately to stationary zero (useful after teleports or scene resets).
        /// </summary>
        public void ResetStationary()
        {
            m_LastPosition = transform.position;
            m_HasLastPosition = true;
            m_SmoothedVelocity = Vector3.zero;
            m_WakeIntensity = 0.0f;
            m_AccelSurge = 0.0f;
#if UNITY_EDITOR
            m_EditorSettleRemaining = 0.0f;
#endif
            EnsureZones();
            ApplyWakeToZones(0.0f, m_LastMoveDir, 0.0f);
        }

#if UNITY_EDITOR
        private static void RegisterEditorInstance(VividWindWakeDisturber instance)
        {
            if (instance == null)
                return;

            if (!s_EditorInstances.Contains(instance))
                s_EditorInstances.Add(instance);

            if (!s_EditorHookRegistered)
            {
                s_EditorHookRegistered = true;
                s_LastEditorTickTime = EditorApplication.timeSinceStartup;
                EditorApplication.update -= OnEditorUpdate;
                EditorApplication.update += OnEditorUpdate;
                Undo.undoRedoPerformed -= OnEditorUndoRedo;
                Undo.undoRedoPerformed += OnEditorUndoRedo;
            }
        }

        private static void UnregisterEditorInstance(VividWindWakeDisturber instance)
        {
            s_EditorInstances.Remove(instance);
            if (s_EditorInstances.Count == 0 && s_EditorHookRegistered)
            {
                s_EditorHookRegistered = false;
                s_LastEditorTickTime = -1.0;
                EditorApplication.update -= OnEditorUpdate;
                Undo.undoRedoPerformed -= OnEditorUndoRedo;
            }
        }

        private static void OnEditorUndoRedo()
        {
            if (Application.isPlaying)
                return;

            for (int i = s_EditorInstances.Count - 1; i >= 0; i--)
            {
                VividWindWakeDisturber d = s_EditorInstances[i];
                if (d == null)
                {
                    s_EditorInstances.RemoveAt(i);
                    continue;
                }

                d.ResetStationary();
            }
        }

        private static void OnEditorUpdate()
        {
            if (Application.isPlaying || s_EditorInstances.Count == 0)
            {
                s_LastEditorTickTime = -1.0;
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            if (s_LastEditorTickTime < 0.0)
            {
                s_LastEditorTickTime = now;
                return;
            }

            double rawDt = now - s_LastEditorTickTime;
            bool anyMoved = false;
            bool anyActive = false;

            for (int i = s_EditorInstances.Count - 1; i >= 0; i--)
            {
                VividWindWakeDisturber d = s_EditorInstances[i];
                if (d == null)
                {
                    s_EditorInstances.RemoveAt(i);
                    continue;
                }

                if (!d.isActiveAndEnabled || !d.editorPreview)
                    continue;

                if (!d.m_HasLastPosition || (d.transform.position - d.m_LastPosition).sqrMagnitude > 1e-8f)
                    anyMoved = true;

                if (d.m_WakeIntensity > 1e-3f || d.m_EditorSettleRemaining > 0.0f)
                    anyActive = true;
            }

            if (!anyMoved && !anyActive)
            {
                // Keep timestamp fresh while idle so the first drag frame starts with a clean dt (~16 ms)
                s_LastEditorTickTime = now;
                return;
            }

            double minStep = anyMoved ? EditorImmediateMoveStepSeconds : EditorStepIntervalSeconds;
            if (rawDt < minStep)
                return;

            s_LastEditorTickTime = now;
            float dt = Mathf.Clamp((float)rawDt, 1e-4f, 0.05f);

            bool needsRepaint = false;
            for (int i = 0; i < s_EditorInstances.Count; i++)
            {
                VividWindWakeDisturber d = s_EditorInstances[i];
                if (d == null || !d.isActiveAndEnabled || !d.editorPreview)
                    continue;

                d.StepDisturber(dt);
                if (d.m_WakeIntensity > 1e-3f || d.m_EditorSettleRemaining > 0.0f)
                    needsRepaint = true;
            }

            if (needsRepaint || anyActive)
            {
                EditorApplication.QueuePlayerLoopUpdate();
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            }
        }
#endif

        private void EnsureZones()
        {
            if (m_VortexZone == null)
            {
                Transform existing = transform.Find("__WakeVortexZone");
                GameObject go = existing != null ? existing.gameObject : new GameObject("__WakeVortexZone");
                if (existing == null)
                    go.transform.SetParent(transform, false);
                if (!go.TryGetComponent(out m_VortexZone))
                    m_VortexZone = go.AddComponent<VividLocalWindZone>();
                m_VortexZone.mode = VividLocalWindMode.Vortex;
                m_VortexZone.shape = VividLocalWindShape.Sphere;
                m_VortexZone.edgeFalloff = 0.45f;
                m_VortexZone.pulseMagnitude = 0.0f;
            }

            if (m_SweepZone == null)
            {
                Transform existing = transform.Find("__WakeSweepZone");
                GameObject go = existing != null ? existing.gameObject : new GameObject("__WakeSweepZone");
                if (existing == null)
                    go.transform.SetParent(transform, false);
                if (!go.TryGetComponent(out m_SweepZone))
                    m_SweepZone = go.AddComponent<VividLocalWindZone>();
                m_SweepZone.mode = VividLocalWindMode.Directional;
                m_SweepZone.shape = VividLocalWindShape.Sphere;
                m_SweepZone.edgeFalloff = 0.4f;
                m_SweepZone.pulseMagnitude = 0.0f;
            }
        }

        private void ApplyWakeToZones(float intensity, Vector3 moveDir, float speedRatio = 0.0f)
        {
            bool active = isActiveAndEnabled && intensity > 1e-3f;
            Vector3 rootPos = transform.position;

            if (m_VortexZone != null)
            {
                // Center vortex right around feet on initial takeoff, trailing smoothly behind only at full sprint
                float dynamicTrail = vortexTrailDistance * speedRatio;
                m_VortexZone.enabled = active;
                m_VortexZone.transform.position = rootPos - moveDir * dynamicTrail + Vector3.up * vortexHeightOffset;
                m_VortexZone.transform.rotation = Quaternion.identity;
                m_VortexZone.mode = VividLocalWindMode.Vortex;
                m_VortexZone.shape = VividLocalWindShape.Sphere;
                m_VortexZone.radius = vortexRadius;
                m_VortexZone.strength = maxVortexStrength * intensity;
                m_VortexZone.vortexInwardPull = maxVortexInwardPull * intensity;
                m_VortexZone.vortexUpdraft = maxVortexUpdraft * intensity;
                m_VortexZone.turbulence = 1.2f * intensity;
            }

            if (m_SweepZone != null)
            {
                m_SweepZone.enabled = active;
                m_SweepZone.transform.position = rootPos + Vector3.up * sweepHeightOffset;
                if (moveDir.sqrMagnitude > 1e-4f)
                    m_SweepZone.transform.rotation = Quaternion.LookRotation(moveDir, Vector3.up);
                m_SweepZone.mode = VividLocalWindMode.Directional;
                m_SweepZone.shape = VividLocalWindShape.Sphere;
                m_SweepZone.radius = sweepRadius;
                m_SweepZone.strength = maxSweepStrength * intensity;
                m_SweepZone.turbulence = 0.8f * intensity;
            }
        }
    }
}
