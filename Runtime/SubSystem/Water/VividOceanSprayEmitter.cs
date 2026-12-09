using System.Collections.Generic;
using UnityEngine;

namespace VividRP.Runtime
{
    public enum VividOceanSprayEmitterKind
    {
        BowSplash = 1,
        ReefCrash = 2
    }

    /// <summary>
    /// Lightweight zero-GC scene emitter feeding <see cref="VividOceanSpraySystem"/> with explicit
    /// coastal reef / sea-stack surf crash plumes or custom hull splash points (complements automatic
    /// FFT Jacobian breaking crests, <see cref="VividOceanBuoyancyBody"/> bows, and GlobalSDF rock probes).
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("VividRP/Water/Ocean Spray Emitter")]
    public sealed class VividOceanSprayEmitter : MonoBehaviour
    {
        public VividOceanSprayEmitterKind kind = VividOceanSprayEmitterKind.ReefCrash;

        [Min(0.25f)]
        [Tooltip("Emission ring/zone radius around this transform (meters).")]
        public float radius = 3.2f;

        [Range(0.0f, 3.0f)]
        [Tooltip("Relative spray emission intensity.")]
        public float intensity = 1.0f;

        [Tooltip("Optional world Y override for waterline emission height; leave 0 to track ocean seaLevelY.")]
        public float surfaceYOffset = 0.0f;

        private static readonly List<VividOceanSprayEmitter> s_ActiveEmitters = new(16);
        internal static List<VividOceanSprayEmitter> ActiveEmitters => s_ActiveEmitters;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatics()
        {
            s_ActiveEmitters.Clear();
        }

        private void OnEnable()
        {
            if (!s_ActiveEmitters.Contains(this))
                s_ActiveEmitters.Add(this);
        }

        private void OnDisable()
        {
            s_ActiveEmitters.Remove(this);
        }
    }
}
