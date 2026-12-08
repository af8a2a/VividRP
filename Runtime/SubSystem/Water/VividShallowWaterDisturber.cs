using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace VividRP.Runtime
{
    public enum VividShallowWaterDisturberMode
    {
        MovingDisturber = 0,
        StaticObstacle = 1
    }

    /// <summary>
    /// Attaches to any moving character, swordsman, wading creature, projectile, or static pillar/stone
    /// to interact with <see cref="VividShallowWaterSystem"/>:
    ///   - <see cref="VividShallowWaterDisturberMode.MovingDisturber"/>: injects swept-segment bow waves,
    ///     Kelvin V-wakes, entry splashes, and wake foam (zero ripples when stationary).
    ///   - <see cref="VividShallowWaterDisturberMode.StaticObstacle"/>: reflects and diffracts incoming
    ///     shallow-water ripples cleanly around pillars, boulders, and stepping stones.
    /// Supports Play Mode (0 B GC) and live Edit Mode Scene View dragging.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("VividRP/Water/Shallow Water Disturber")]
    public sealed class VividShallowWaterDisturber : MonoBehaviour
    {
        [Header("Interaction Mode & Footprint")]
        public VividShallowWaterDisturberMode mode = VividShallowWaterDisturberMode.MovingDisturber;

        [Min(0.05f)]
        [Tooltip("Horizontal contact radius in water (meters).")]
        public float radius = 0.42f;

        [Tooltip("Vertical contact span relative to Transform pivot (meters): X = bottom, Y = top.")]
        public Vector2 verticalContactRange = new Vector2(-0.25f, 0.65f);

        [Header("Wake & Splash Response (MovingDisturber)")]
        [Min(0.01f)]
        [Tooltip("Minimum horizontal movement speed (m/s) before wake waves activate.")]
        public float minActivationSpeed = 0.08f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Direct bow/trough height displacement strength.")]
        public float displacementStrength = 0.65f;

        [Range(0.0f, 6.0f)]
        [Tooltip("Vertical velocity impulse driving expanding Kelvin V-wakes.")]
        public float wakeStrength = 2.4f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Wake & splash foam injection intensity.")]
        public float foamStrength = 0.85f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Automatic circular splash impulse when entering the water vertically.")]
        public float entrySplashStrength = 1.25f;

        [Header("Editor Scene View Preview")]
        [Tooltip("Allow dragging this disturber in Edit Mode Scene View to generate live ripples and V-wakes.")]
        public bool editorPreview = true;

        [Range(0.5f, 8.0f)]
        [Tooltip("Seconds to keep stepping the GPU water wave simulation after dragging stops so ripples settle to calm.")]
        public float editorSettleDuration = 4.2f;

        private Vector3 m_LastPosition;
        private Vector2 m_SegmentStartXZ;
        private Vector2 m_SegmentEndXZ;
        private Vector2 m_VelocityXZ;
        private float m_Speed;
        private float m_PendingSplash;
        private bool m_HasLastPosition;
        private bool m_WasSubmerged;

#if UNITY_EDITOR
        private const double EditorStepIntervalSeconds = 1.0 / 60.0;
        private const double EditorImmediateMoveStepSeconds = 0.008;

        private static readonly List<VividShallowWaterDisturber> s_EditorInstances = new();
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
                    VividShallowWaterDisturber d = s_EditorInstances[i];
                    if (d != null && d.isActiveAndEnabled && d.mode == VividShallowWaterDisturberMode.MovingDisturber && d.editorPreview)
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
                    VividShallowWaterDisturber d = s_EditorInstances[i];
                    if (d != null && d.isActiveAndEnabled
                        && d.mode == VividShallowWaterDisturberMode.MovingDisturber
                        && d.editorPreview
                        && (d.m_Speed > d.minActivationSpeed || d.m_PendingSplash > 1e-3f || d.m_EditorSettleRemaining > 0.0f))
                    {
                        return true;
                    }
                }

                return false;
            }
        }
#endif

        public float HorizontalSpeed => m_Speed;
        public Vector2 HorizontalVelocity => m_VelocityXZ;

        private void OnEnable()
        {
            ResetStationary();
            VividShallowWaterSceneRegistry.Register(this);
#if UNITY_EDITOR
            RegisterEditorInstance(this);
#endif
        }

        private void OnDisable()
        {
#if UNITY_EDITOR
            m_EditorSettleRemaining = 0.0f;
            UnregisterEditorInstance(this);
#endif
            VividShallowWaterSceneRegistry.Unregister(this);
            m_VelocityXZ = Vector2.zero;
            m_Speed = 0.0f;
            m_PendingSplash = 0.0f;
        }

        private void LateUpdate()
        {
            if (!Application.isPlaying || mode != VividShallowWaterDisturberMode.MovingDisturber)
                return;

            float dt = Time.deltaTime;
            if (dt > 1e-5f)
                StepDisturber(dt);
        }

        /// <summary>
        /// Triggers an immediate symmetric circular splash ripple (e.g. footstep, jump landing, or sword strike).
        /// </summary>
        public void TriggerSplash(float intensity = 1.0f)
        {
            if (intensity <= 0.0f)
                return;

            m_PendingSplash = Mathf.Max(m_PendingSplash, Mathf.Clamp(intensity, 0.0f, 3.0f));
            Vector3 pos = transform.position;
            m_SegmentStartXZ = new Vector2(pos.x, pos.z);
            m_SegmentEndXZ = m_SegmentStartXZ;
#if UNITY_EDITOR
            if (!Application.isPlaying && editorPreview)
            {
                m_EditorSettleRemaining = Mathf.Max(m_EditorSettleRemaining, Mathf.Max(0.5f, editorSettleDuration));
                EditorApplication.QueuePlayerLoopUpdate();
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            }
#endif
        }

        /// <summary>
        /// Resets velocity, swept segment, and splash state cleanly to stationary zero.
        /// </summary>
        public void ResetStationary()
        {
            Vector3 pos = transform.position;
            m_LastPosition = pos;
            m_SegmentStartXZ = new Vector2(pos.x, pos.z);
            m_SegmentEndXZ = m_SegmentStartXZ;
            m_VelocityXZ = Vector2.zero;
            m_Speed = 0.0f;
            m_PendingSplash = 0.0f;
            m_HasLastPosition = true;
            m_WasSubmerged = false;
#if UNITY_EDITOR
            m_EditorSettleRemaining = 0.0f;
#endif
        }

        /// <summary>
        /// Deterministically steps swept segment and velocity tracking (0 B GC).
        /// </summary>
        public void StepDisturber(float deltaTime)
        {
            if (deltaTime <= 1e-5f)
                return;

            Vector3 currentPos = transform.position;
            if (!m_HasLastPosition)
            {
                m_LastPosition = currentPos;
                m_HasLastPosition = true;
            }

            Vector3 prevPos = m_LastPosition;
            m_LastPosition = currentPos;

            m_SegmentStartXZ = new Vector2(prevPos.x, prevPos.z);
            m_SegmentEndXZ = new Vector2(currentPos.x, currentPos.z);

            Vector2 deltaXZ = m_SegmentEndXZ - m_SegmentStartXZ;
            float distXZ = deltaXZ.magnitude;
            float instantSpeed = distXZ / deltaTime;

            // Clamp huge single-frame teleports so accidental scene jumps don't create infinite velocity spikes
            if (distXZ > 3.5f)
            {
                m_SegmentStartXZ = m_SegmentEndXZ;
                m_VelocityXZ = Vector2.zero;
                m_Speed = 0.0f;
            }
            else if (instantSpeed >= minActivationSpeed)
            {
                m_VelocityXZ = deltaXZ / deltaTime;
                m_Speed = instantSpeed;
            }
            else
            {
                m_VelocityXZ = Vector2.zero;
                m_Speed = 0.0f;
            }

            // Detect vertical plunge / entry into water for automatic circular splash ring
            float verticalVel = (currentPos.y - prevPos.y) / deltaTime;
            if (entrySplashStrength > 1e-3f && verticalVel < -0.6f)
            {
                float splash = Mathf.Clamp01((-verticalVel - 0.6f) / 4.0f) * entrySplashStrength;
                m_PendingSplash = Mathf.Max(m_PendingSplash, splash);
            }

#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                if (m_Speed >= minActivationSpeed || m_PendingSplash > 1e-3f)
                {
                    m_EditorSettleRemaining = Mathf.Max(0.5f, editorSettleDuration);
                }
                else if (m_EditorSettleRemaining > 0.0f)
                {
                    m_EditorSettleRemaining = Mathf.Max(0.0f, m_EditorSettleRemaining - deltaTime);
                }
            }
#endif
        }

        internal VividShallowWaterDisturberGpuData PackGpuDataAndConsumeFrame(float waterSurfaceY, bool consumeTransient)
        {
            Vector3 pos = transform.position;
            float minY = pos.y + Mathf.Min(verticalContactRange.x, verticalContactRange.y);
            float maxY = pos.y + Mathf.Max(verticalContactRange.x, verticalContactRange.y);

            // Smooth immersion weight: 1 when body intersects water surface Y, 0 when completely above/below
            float submerged = 0.0f;
            if (waterSurfaceY >= minY - 0.05f && waterSurfaceY <= maxY + 0.05f)
            {
                float intoBottom = Mathf.Clamp01((waterSurfaceY - (minY - 0.05f)) / 0.12f);
                float intoTop = Mathf.Clamp01(((maxY + 0.05f) - waterSurfaceY) / 0.12f);
                submerged = Mathf.Min(intoBottom, intoTop);
            }

            bool isSubmergedNow = submerged > 0.15f;
            float splash = m_PendingSplash;
            if (mode == VividShallowWaterDisturberMode.MovingDisturber && isSubmergedNow && !m_WasSubmerged && m_Speed > minActivationSpeed)
            {
                splash = Mathf.Max(splash, Mathf.Clamp01(m_Speed / 4.0f) * entrySplashStrength * 0.65f);
            }
            if (consumeTransient)
            {
                m_WasSubmerged = isSubmergedNow;
                m_PendingSplash = 0.0f;
            }

            float scaleXZ = Mathf.Max(Mathf.Abs(transform.lossyScale.x), Mathf.Abs(transform.lossyScale.z));
            float worldRadius = Mathf.Max(radius * Mathf.Max(scaleXZ, 0.01f), 0.05f);

            if (mode == VividShallowWaterDisturberMode.StaticObstacle)
            {
                return new VividShallowWaterDisturberGpuData
                {
                    segmentXZ = new Vector4(pos.x, pos.z, pos.x, pos.z),
                    velAndRadius = new Vector4(0.0f, 0.0f, worldRadius, 0.0f),
                    strengthParams = Vector4.zero,
                    modeAndHeight = new Vector4(1.0f, submerged, 0.0f, 0.0f)
                };
            }

            Vector2 segStart = m_Speed > 0.0f ? m_SegmentStartXZ : new Vector2(pos.x, pos.z);
            Vector2 segEnd = new Vector2(pos.x, pos.z);
            if (consumeTransient)
                m_SegmentStartXZ = segEnd;

            return new VividShallowWaterDisturberGpuData
            {
                segmentXZ = new Vector4(segStart.x, segStart.y, segEnd.x, segEnd.y),
                velAndRadius = new Vector4(m_VelocityXZ.x, m_VelocityXZ.y, worldRadius, m_Speed),
                strengthParams = new Vector4(displacementStrength, wakeStrength, foamStrength, splash),
                modeAndHeight = new Vector4(0.0f, submerged, 0.0f, 0.0f)
            };
        }

        private void OnDrawGizmosSelected()
        {
            float scaleXZ = Mathf.Max(Mathf.Abs(transform.lossyScale.x), Mathf.Abs(transform.lossyScale.z));
            float r = Mathf.Max(radius * Mathf.Max(scaleXZ, 0.01f), 0.05f);
            Gizmos.color = mode == VividShallowWaterDisturberMode.StaticObstacle
                ? new Color(0.95f, 0.55f, 0.15f, 0.8f)
                : new Color(0.20f, 0.90f, 1.0f, 0.85f);
            Gizmos.DrawWireSphere(transform.position, r);
        }

#if UNITY_EDITOR
        private static void RegisterEditorInstance(VividShallowWaterDisturber instance)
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

        private static void UnregisterEditorInstance(VividShallowWaterDisturber instance)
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
                VividShallowWaterDisturber d = s_EditorInstances[i];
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
                VividShallowWaterDisturber d = s_EditorInstances[i];
                if (d == null)
                {
                    s_EditorInstances.RemoveAt(i);
                    continue;
                }

                if (!d.isActiveAndEnabled || d.mode != VividShallowWaterDisturberMode.MovingDisturber || !d.editorPreview)
                    continue;

                if (!d.m_HasLastPosition || (d.transform.position - d.m_LastPosition).sqrMagnitude > 1e-8f)
                    anyMoved = true;

                if (d.m_Speed >= d.minActivationSpeed || d.m_PendingSplash > 1e-3f || d.m_EditorSettleRemaining > 0.0f)
                    anyActive = true;
            }

            if (!anyMoved && !anyActive)
            {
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
                VividShallowWaterDisturber d = s_EditorInstances[i];
                if (d == null || !d.isActiveAndEnabled || d.mode != VividShallowWaterDisturberMode.MovingDisturber || !d.editorPreview)
                    continue;

                d.StepDisturber(dt);
                if (d.m_Speed >= d.minActivationSpeed || d.m_PendingSplash > 1e-3f || d.m_EditorSettleRemaining > 0.0f)
                    needsRepaint = true;
            }

            if (needsRepaint || anyActive)
            {
                EditorApplication.QueuePlayerLoopUpdate();
                UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
            }
        }
#endif
    }
}
