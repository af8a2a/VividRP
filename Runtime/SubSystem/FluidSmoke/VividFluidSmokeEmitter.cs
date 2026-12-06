using UnityEngine;

namespace VividRP.Runtime
{
    public enum VividFluidPrimitiveShape
    {
        Sphere = 0,
        Box = 1,
        Capsule = 2
    }

    /// <summary>
    /// Interactive fluid smoke emitter aligned with UE <c>Grid3D_Gas_SphereSource</c> / <c>ImplicitSource</c>.
    /// Injects density, temperature, and momentum (including optional transform motion velocity) into overlapping
    /// <see cref="VividFluidSmokeVolume"/> instances.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("VividRP/Fluid Smoke/Fluid Smoke Emitter")]
    public sealed class VividFluidSmokeEmitter : MonoBehaviour
    {
        [Header("Binding")]
        [Tooltip("Optional target volume. When null, injects into all overlapping VividFluidSmokeVolume instances in the same scene.")]
        public VividFluidSmokeVolume targetVolume;

        [Header("Shape")]
        public VividFluidPrimitiveShape shape = VividFluidPrimitiveShape.Sphere;

        [Min(0.01f)]
        [Tooltip("Radius in local meters (Sphere and Capsule).")]
        public float radius = 0.5f;

        [Tooltip("Full box dimensions in local meters (Box shape).")]
        public Vector3 boxSize = new Vector3(1.0f, 0.5f, 1.0f);

        [Min(0.02f)]
        [Tooltip("Total capsule height along local +Y axis in meters (Capsule shape).")]
        public float capsuleHeight = 1.5f;

        [Range(0.0f, 1.0f)]
        [Tooltip("Smooth radial/edge falloff fraction inside the emitter shape.")]
        public float edgeSoftness = 0.35f;

        [Header("Injection")]
        [Min(0.0f)]
        [Tooltip("Smoke density injected per second.")]
        public float densityRate = 3.0f;

        [Tooltip("Target thermal temperature injected into the smoke (drives +Y buoyancy).")]
        public float temperature = 2.0f;

        [Tooltip("Additional constant injection velocity in emitter local space (m/s).")]
        public Vector3 localInitialVelocity = new Vector3(0.0f, 1.0f, 0.0f);

        [Range(0.0f, 2.0f)]
        [Tooltip("Multiplier applied to emitter world-space motion velocity when moving through the volume.")]
        public float motionVelocityInheritance = 1.0f;

        [Range(0.0f, 1.0f)]
        [Tooltip("Velocity injection blend strength per step.")]
        public float velocityStrength = 1.0f;

        [Min(0.0f)]
        [Tooltip("Procedural density/velocity turbulence amplitude inside the source.")]
        public float noiseAmplitude = 0.35f;

        [Min(0.0f)]
        [Tooltip("Procedural source noise spatial frequency (1/m).")]
        public float noiseFrequency = 2.0f;

        private Vector3 m_PrevWorldPosition;
        private Vector3 m_WorldMotionVelocity;
        private int m_LastMotionSimTick = -1;
        private bool m_HasPrevPosition;

        public Vector3 WorldMotionVelocity => m_WorldMotionVelocity;

        /// <summary>
        /// Updates per-simulation-tick world velocity exactly once per tick, immune to multi-camera rendering.
        /// </summary>
        public void UpdateMotionState(int simTick, float dt)
        {
            if (m_LastMotionSimTick == simTick)
                return;

            var currentPos = transform.position;
            if (!m_HasPrevPosition || dt <= 1e-6f)
            {
                m_WorldMotionVelocity = Vector3.zero;
                m_HasPrevPosition = true;
            }
            else
            {
                m_WorldMotionVelocity = (currentPos - m_PrevWorldPosition) / dt;
            }

            m_PrevWorldPosition = currentPos;
            m_LastMotionSimTick = simTick;
        }

        public float GetWorldRadiusMeters()
        {
            var scale = transform.lossyScale;
            var maxScale = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            return Mathf.Max(radius, 0.01f) * Mathf.Max(maxScale, 1e-4f);
        }

        public Vector3 GetWorldHalfExtentsMeters()
        {
            var scale = transform.lossyScale;
            return new Vector3(
                Mathf.Max(boxSize.x, 0.02f) * Mathf.Max(Mathf.Abs(scale.x), 1e-4f) * 0.5f,
                Mathf.Max(boxSize.y, 0.02f) * Mathf.Max(Mathf.Abs(scale.y), 1e-4f) * 0.5f,
                Mathf.Max(boxSize.z, 0.02f) * Mathf.Max(Mathf.Abs(scale.z), 1e-4f) * 0.5f);
        }

        public float GetWorldCapsuleSegmentHalfHeightMeters()
        {
            var scaleY = Mathf.Max(Mathf.Abs(transform.lossyScale.y), 1e-4f);
            var totalHalfHeight = Mathf.Max(capsuleHeight, 0.02f) * scaleY * 0.5f;
            var worldRadius = GetWorldRadiusMeters();
            return Mathf.Max(totalHalfHeight - worldRadius, 0.0f);
        }

        public Bounds ComputeWorldBounds()
        {
            if (shape == VividFluidPrimitiveShape.Sphere)
            {
                var r = GetWorldRadiusMeters();
                return new Bounds(transform.position, new Vector3(r * 2.0f, r * 2.0f, r * 2.0f));
            }

            if (shape == VividFluidPrimitiveShape.Capsule)
            {
                var r = GetWorldRadiusMeters();
                var halfSeg = GetWorldCapsuleSegmentHalfHeightMeters();
                var axisY = transform.rotation * Vector3.up;
                var ext = new Vector3(
                    Mathf.Abs(axisY.x) * halfSeg + r,
                    Mathf.Abs(axisY.y) * halfSeg + r,
                    Mathf.Abs(axisY.z) * halfSeg + r);
                return new Bounds(transform.position, ext * 2.0f);
            }

            var halfExt = GetWorldHalfExtentsMeters();
            var rot = Matrix4x4.Rotate(transform.rotation);
            var absExt = new Vector3(
                Mathf.Abs(rot.m00) * halfExt.x + Mathf.Abs(rot.m01) * halfExt.y + Mathf.Abs(rot.m02) * halfExt.z,
                Mathf.Abs(rot.m10) * halfExt.x + Mathf.Abs(rot.m11) * halfExt.y + Mathf.Abs(rot.m12) * halfExt.z,
                Mathf.Abs(rot.m20) * halfExt.x + Mathf.Abs(rot.m21) * halfExt.y + Mathf.Abs(rot.m22) * halfExt.z);
            return new Bounds(transform.position, absExt * 2.0f);
        }

        public bool IsContributing()
        {
            return densityRate > 0.0f || Mathf.Abs(temperature) > 1e-4f || localInitialVelocity.sqrMagnitude > 1e-6f;
        }

        public VividFluidSmokeEmitterGpuData PackGpuData(Matrix4x4 volumeMeterWorldToLocal)
        {
            var localCenter = volumeMeterWorldToLocal.MultiplyPoint3x4(transform.position);
            var axisX = volumeMeterWorldToLocal.MultiplyVector(transform.rotation * Vector3.right).normalized;
            var axisY = volumeMeterWorldToLocal.MultiplyVector(transform.rotation * Vector3.up).normalized;

            var worldVelocity = transform.rotation * localInitialVelocity + m_WorldMotionVelocity * motionVelocityInheritance;
            var localVelocity = volumeMeterWorldToLocal.MultiplyVector(worldVelocity);

            var halfExtents = GetWorldHalfExtentsMeters();
            var worldRadius = GetWorldRadiusMeters();
            var capsuleHalfSeg = GetWorldCapsuleSegmentHalfHeightMeters();

            return new VividFluidSmokeEmitterGpuData
            {
                localCenterAndShape = new Vector4(localCenter.x, localCenter.y, localCenter.z, (float)shape),
                localAxisXAndRadius = new Vector4(axisX.x, axisX.y, axisX.z, worldRadius),
                localAxisYAndHalfHeight = new Vector4(axisY.x, axisY.y, axisY.z, capsuleHalfSeg),
                localHalfExtentsAndSoftness = new Vector4(halfExtents.x, halfExtents.y, halfExtents.z, Mathf.Clamp01(edgeSoftness)),
                localVelocityAndDensityRate = new Vector4(localVelocity.x, localVelocity.y, localVelocity.z, Mathf.Max(densityRate, 0.0f)),
                tempAndNoiseParams = new Vector4(temperature, Mathf.Max(noiseAmplitude, 0.0f), Mathf.Max(noiseFrequency, 0.0f), Mathf.Clamp01(velocityStrength))
            };
        }

        private void OnEnable()
        {
            m_HasPrevPosition = false;
            m_LastMotionSimTick = -1;
            m_WorldMotionVelocity = Vector3.zero;
            VividFluidSmokeSceneRegistry.Register(this);
        }

        private void OnDisable()
        {
            VividFluidSmokeSceneRegistry.Unregister(this);
        }

#if UNITY_EDITOR
        private void OnDrawGizmosSelected()
        {
            var prevMatrix = Gizmos.matrix;
            Gizmos.matrix = Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one);
            Gizmos.color = new Color(1.0f, 0.65f, 0.2f, 0.9f);
            if (shape == VividFluidPrimitiveShape.Sphere)
            {
                Gizmos.DrawWireSphere(Vector3.zero, GetWorldRadiusMeters());
            }
            else if (shape == VividFluidPrimitiveShape.Box)
            {
                Gizmos.DrawWireCube(Vector3.zero, GetWorldHalfExtentsMeters() * 2.0f);
            }
            else
            {
                var r = GetWorldRadiusMeters();
                var halfSeg = GetWorldCapsuleSegmentHalfHeightMeters();
                Gizmos.DrawWireSphere(new Vector3(0.0f, halfSeg, 0.0f), r);
                Gizmos.DrawWireSphere(new Vector3(0.0f, -halfSeg, 0.0f), r);
                Gizmos.DrawLine(new Vector3(r, -halfSeg, 0.0f), new Vector3(r, halfSeg, 0.0f));
                Gizmos.DrawLine(new Vector3(-r, -halfSeg, 0.0f), new Vector3(-r, halfSeg, 0.0f));
            }
            Gizmos.matrix = prevMatrix;
        }
#endif
    }
}
