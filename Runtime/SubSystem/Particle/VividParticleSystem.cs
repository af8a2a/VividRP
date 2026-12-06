using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace VividRP.Runtime.Particle
{
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Vivid Particle System")]
    public sealed class VividParticleSystem : MonoBehaviour
    {
        internal const float FixedSimulationStep = 1.0f / 60.0f;

        [SerializeField]
        private VividParticleSystemAsset m_Asset;

        [SerializeField]
        private VividParticleMainModule m_Main = VividParticleMainModule.CreateDefault();

        [SerializeField]
        private VividParticleEmissionModule m_Emission = VividParticleEmissionModule.CreateDefault();

        [SerializeField]
        private VividParticleShapeModule m_Shape = VividParticleShapeModule.CreateDefault();

        [SerializeField]
        private VividParticleForceOverLifetimeModule m_ForceOverLifetime =
            VividParticleForceOverLifetimeModule.CreateDefault();

        [SerializeField]
        private VividParticleExternalForcesModule m_ExternalForces =
            VividParticleExternalForcesModule.CreateDefault();

        [SerializeField]
        private VividParticleCollisionModule m_Collision =
            VividParticleCollisionModule.CreateDefault();

        [SerializeField]
        private VividParticleTriggerModule m_Trigger =
            VividParticleTriggerModule.CreateDefault();

        [SerializeField]
        private VividParticleVelocityOverLifetimeModule m_VelocityOverLifetime =
            VividParticleVelocityOverLifetimeModule.CreateDefault();

        [SerializeField]
        private VividParticleInheritVelocityModule m_InheritVelocity =
            VividParticleInheritVelocityModule.CreateDefault();

        [SerializeField]
        private VividParticleLifetimeByEmitterSpeedModule m_LifetimeByEmitterSpeed =
            VividParticleLifetimeByEmitterSpeedModule.CreateDefault();

        [SerializeField]
        private VividParticleLimitVelocityOverLifetimeModule m_LimitVelocityOverLifetime =
            VividParticleLimitVelocityOverLifetimeModule.CreateDefault();

        [SerializeField]
        private VividParticleColorOverLifetimeModule m_ColorOverLifetime =
            VividParticleColorOverLifetimeModule.CreateDefault();

        [SerializeField]
        private VividParticleColorBySpeedModule m_ColorBySpeed =
            VividParticleColorBySpeedModule.CreateDefault();

        [SerializeField]
        private VividParticleSizeOverLifetimeModule m_SizeOverLifetime =
            VividParticleSizeOverLifetimeModule.CreateDefault();

        [SerializeField]
        private VividParticleSizeBySpeedModule m_SizeBySpeed =
            VividParticleSizeBySpeedModule.CreateDefault();

        [SerializeField]
        private VividParticleRotationOverLifetimeModule m_RotationOverLifetime =
            VividParticleRotationOverLifetimeModule.CreateDefault();

        [SerializeField]
        private VividParticleRotationBySpeedModule m_RotationBySpeed =
            VividParticleRotationBySpeedModule.CreateDefault();

        [SerializeField]
        private VividParticleNoiseModule m_Noise = VividParticleNoiseModule.CreateDefault();

        [SerializeField]
        private VividParticleCustomDataModule m_CustomData =
            VividParticleCustomDataModule.CreateDefault();

        [SerializeField]
        private VividParticleTextureSheetAnimationModule m_TextureSheetAnimation =
            VividParticleTextureSheetAnimationModule.CreateDefault();

        [SerializeField]
        private VividParticleSubEmittersModule m_SubEmitters =
            VividParticleSubEmittersModule.CreateDefault();

        [SerializeField]
        private VividParticleTrailsModule m_Trails = VividParticleTrailsModule.CreateDefault();

        [SerializeField]
        private VividParticleLightsModule m_Lights = VividParticleLightsModule.CreateDefault();

        [SerializeField]
        private VividParticleRendererModule m_Renderer = VividParticleRendererModule.CreateDefault();

        private bool m_IsPlaying;
        private bool m_IsPaused;
        private bool m_StopEmitting;

        public VividParticleSystemAsset asset
        {
            get => m_Asset;
            set
            {
                if (m_Asset == value)
                    return;

                VividParticleSystemManager.Drain(this);
                m_Asset = value;
                CopySettingsFromAsset();
                VividParticleSystemManager.MarkRendererDirty(this);
            }
        }

        public VividParticleMainModule main => m_Main ??= VividParticleMainModule.CreateDefault();

        public VividParticleEmissionModule emission => m_Emission ??= VividParticleEmissionModule.CreateDefault();

        public VividParticleShapeModule shape => m_Shape ??= VividParticleShapeModule.CreateDefault();

        public VividParticleForceOverLifetimeModule forceOverLifetime =>
            m_ForceOverLifetime ??= VividParticleForceOverLifetimeModule.CreateDefault();

        public VividParticleExternalForcesModule externalForces =>
            m_ExternalForces ??= VividParticleExternalForcesModule.CreateDefault();

        public VividParticleCollisionModule collision =>
            m_Collision ??= VividParticleCollisionModule.CreateDefault();

        public VividParticleTriggerModule trigger =>
            m_Trigger ??= VividParticleTriggerModule.CreateDefault();

        public VividParticleVelocityOverLifetimeModule velocityOverLifetime =>
            m_VelocityOverLifetime ??= VividParticleVelocityOverLifetimeModule.CreateDefault();

        public VividParticleInheritVelocityModule inheritVelocity =>
            m_InheritVelocity ??= VividParticleInheritVelocityModule.CreateDefault();

        public VividParticleLifetimeByEmitterSpeedModule lifetimeByEmitterSpeed =>
            m_LifetimeByEmitterSpeed ??= VividParticleLifetimeByEmitterSpeedModule.CreateDefault();

        public VividParticleLimitVelocityOverLifetimeModule limitVelocityOverLifetime =>
            m_LimitVelocityOverLifetime ??= VividParticleLimitVelocityOverLifetimeModule.CreateDefault();

        public VividParticleColorOverLifetimeModule colorOverLifetime =>
            m_ColorOverLifetime ??= VividParticleColorOverLifetimeModule.CreateDefault();

        public VividParticleColorBySpeedModule colorBySpeed =>
            m_ColorBySpeed ??= VividParticleColorBySpeedModule.CreateDefault();

        public VividParticleSizeOverLifetimeModule sizeOverLifetime =>
            m_SizeOverLifetime ??= VividParticleSizeOverLifetimeModule.CreateDefault();

        public VividParticleSizeBySpeedModule sizeBySpeed =>
            m_SizeBySpeed ??= VividParticleSizeBySpeedModule.CreateDefault();

        public VividParticleRotationOverLifetimeModule rotationOverLifetime =>
            m_RotationOverLifetime ??= VividParticleRotationOverLifetimeModule.CreateDefault();

        public VividParticleRotationBySpeedModule rotationBySpeed =>
            m_RotationBySpeed ??= VividParticleRotationBySpeedModule.CreateDefault();

        public VividParticleNoiseModule noise => m_Noise ??= VividParticleNoiseModule.CreateDefault();

        public VividParticleCustomDataModule customData =>
            m_CustomData ??= VividParticleCustomDataModule.CreateDefault();

        public VividParticleTextureSheetAnimationModule textureSheetAnimation =>
            m_TextureSheetAnimation ??= VividParticleTextureSheetAnimationModule.CreateDefault();

        public VividParticleSubEmittersModule subEmitters =>
            m_SubEmitters ??= VividParticleSubEmittersModule.CreateDefault();

        public VividParticleTrailsModule trails =>
            m_Trails ??= VividParticleTrailsModule.CreateDefault();

        public VividParticleLightsModule lights =>
            m_Lights ??= VividParticleLightsModule.CreateDefault();

        public VividParticleRendererModule rendererModule => m_Renderer ??= VividParticleRendererModule.CreateDefault();

        public int particleCount => VividParticleSystemManager.GetParticleCount(this);

        public bool isPlaying => m_IsPlaying;

        public bool isPaused => m_IsPaused;

        public float time => VividParticleSystemManager.GetTime(this);

        public void Play(bool withChildren = true)
        {
            ApplyToHierarchy(withChildren, system => system.PlaySelf());
        }

        public void Stop(
            bool withChildren = true,
            VividParticleSystemStopBehavior stopBehavior = VividParticleSystemStopBehavior.StopEmitting)
        {
            ApplyToHierarchy(withChildren, system => system.StopSelf(stopBehavior));
        }

        public void Pause(bool withChildren = true)
        {
            ApplyToHierarchy(withChildren, system => system.PauseSelf());
        }

        public void Simulate(
            float t,
            bool withChildren = true,
            bool restart = true,
            bool fixedTimeStep = true)
        {
            ApplyToHierarchy(withChildren, system => system.SimulateSelf(t, restart, fixedTimeStep));
        }

        public void Emit(int count)
        {
            EmitInternal(count);
            RequestEditorRenderUpdate();
        }

        public void TriggerSubEmitter(int subEmitterIndex, int count = 1)
        {
            VividParticleSystemManager.TriggerSubEmitter(this, subEmitterIndex, count);
            RequestEditorRenderUpdate();
        }

        public int GetCollisionEvents(List<VividParticleCollisionEvent> collisionEvents)
        {
            if (collisionEvents == null)
                throw new ArgumentNullException(nameof(collisionEvents));
            return VividParticleSystemManager.GetCollisionEvents(this, collisionEvents);
        }

        public int GetTriggerEvents(
            VividParticleTriggerEventType eventType,
            List<VividParticleTriggerEvent> triggerEvents)
        {
            if (triggerEvents == null)
                throw new ArgumentNullException(nameof(triggerEvents));
            return VividParticleSystemManager.GetTriggerEvents(this, eventType, triggerEvents);
        }

        internal int aliveParticleCount => VividParticleSystemManager.GetParticleCount(this);

        internal Bounds worldBounds => VividParticleSystemManager.GetWorldBounds(this);

        internal bool shouldRender => isActiveAndEnabled
            && rendererModule.enabled
            && rendererModule.renderMode != VividParticleRenderMode.None
            && (rendererModule.renderMode != VividParticleRenderMode.Mesh || rendererModule.hasRenderMesh)
            && aliveParticleCount > 0;

        internal bool requiresAutomaticUpdate => !m_IsPaused
            && (m_IsPlaying || (m_StopEmitting && aliveParticleCount > 0));

        internal int maxParticles => main.maxParticles;

        internal int particleStoragePageSize => VividParticleSystemManager.GetParticleStoragePageSize(this);

        internal int particleStorageCapacity => VividParticleSystemManager.GetParticleStorageCapacity(this);

        internal int particleStoragePageCount => VividParticleSystemManager.GetParticleStoragePageCount(this);

        internal int particleStorageActiveCount => VividParticleSystemManager.GetParticleCount(this);

        internal bool usesEcsParticleStorage => VividParticleSystemManager.UsesEcsStorage(this);

        internal bool stopEmitting => m_StopEmitting;

        internal Matrix4x4 localToWorldMatrixSnapshot => transform.localToWorldMatrix;

        internal Quaternion worldRotationSnapshot => transform.rotation;

        internal Matrix4x4 GetParticleObjectToWorldMatrix(int particleIndex)
        {
            return VividParticleSystemManager.GetParticleObjectToWorldMatrix(this, particleIndex);
        }

        internal Color GetParticleRenderColor(int particleIndex)
        {
            return VividParticleSystemManager.GetParticleRenderColor(this, particleIndex);
        }

        internal void UpdateAutomatic(float deltaTime)
        {
            VividParticleSystemManager.UpdateSystem(this, deltaTime);
        }

        internal void EmitInternal(int count)
        {
            VividParticleSystemManager.Emit(this, count);
        }

        internal void SimulateDelta(float deltaTime, bool allowEmission)
        {
            VividParticleSystemManager.SimulateDeltaImmediate(this, deltaTime, allowEmission);
        }

        internal bool CompleteStopEmittingIfEmpty(int aliveCount)
        {
            if (!m_StopEmitting || aliveCount > 0)
                return false;

            m_StopEmitting = false;
            return true;
        }

        internal VividParticleSystemFrameSnapshot CaptureFrameSnapshot(float deltaTime)
        {
            VividParticleBurst[] burstBuffer = Array.Empty<VividParticleBurst>();
            return CaptureFrameSnapshot(deltaTime, ref burstBuffer);
        }

        internal VividParticleSystemFrameSnapshot CaptureFrameSnapshot(
            float deltaTime,
            ref VividParticleBurst[] burstBuffer)
        {
            EnsureModules();
            ValidateModules();

            VividParticleBurst[] bursts = CopyBurstsToSnapshotBuffer(emission.bursts, ref burstBuffer);

            return new VividParticleSystemFrameSnapshot(
                deltaTime,
                isActiveAndEnabled,
                m_IsPlaying,
                m_IsPaused,
                m_StopEmitting,
                main.duration,
                main.loop,
                main.startLifetime,
                main.startSpeed,
                main.startSize,
                main.startColor,
                main.gravityModifier,
                main.simulationSpace,
                main.maxParticles,
                main.randomSeed,
                main.useAutoRandomSeed,
                emission.enabled,
                emission.rateOverTime,
                bursts,
                shape.enabled,
                shape.shapeType,
                shape.radius,
                shape.boxSize,
                shape.angle,
                forceOverLifetime.enabled,
                forceOverLifetime.force,
                forceOverLifetime.space,
                rendererModule.enabled,
                rendererModule.renderMode,
                rendererModule.material,
                rendererModule.renderMesh,
                rendererModule.meshCount,
                rendererModule.color,
                rendererModule.sizeScale,
                rendererModule.stretchLengthScale,
                rendererModule.stretchSpeedScale,
                rendererModule.renderQueueOffset,
                gameObject.layer,
                transform.position,
                transform.localToWorldMatrix,
                transform.rotation,
                GetEntityId().GetHashCode(),
                rendererModule.meshWeightingsForSnapshot,
                rendererModule.meshWeightingsHash,
                shape.donutRadius,
                shape.arc,
                shape.radiusThickness,
                shape.mesh,
                shape.meshShapeType);
        }

        private static VividParticleBurst[] CopyBurstsToSnapshotBuffer(
            VividParticleBurst[] sourceBursts,
            ref VividParticleBurst[] burstBuffer)
        {
            int burstCount = sourceBursts?.Length ?? 0;
            if (burstCount <= 0)
                return Array.Empty<VividParticleBurst>();

            if (burstBuffer == null || burstBuffer.Length != burstCount)
                burstBuffer = new VividParticleBurst[burstCount];

            Array.Copy(sourceBursts, burstBuffer, burstCount);
            return burstBuffer;
        }

        internal static void SampleShape(
            VividParticleShapeModule shape,
            System.Random random,
            out Vector3 localPosition,
            out Vector3 localDirection)
        {
            random ??= new System.Random(1);
            if (shape == null || !shape.enabled)
            {
                localPosition = Vector3.zero;
                localDirection = Vector3.forward;
                return;
            }

            switch (shape.shapeType)
            {
                case VividParticleShapeType.Sphere:
                    localPosition = SampleInsideUnitSphere(random) * shape.radius;
                    localDirection = localPosition.sqrMagnitude > 0.000001f
                        ? localPosition.normalized
                        : SampleUnitVector(random);
                    break;
                case VividParticleShapeType.Box:
                    localPosition = new Vector3(
                        RandomRange(random, -shape.boxSize.x * 0.5f, shape.boxSize.x * 0.5f),
                        RandomRange(random, -shape.boxSize.y * 0.5f, shape.boxSize.y * 0.5f),
                        RandomRange(random, -shape.boxSize.z * 0.5f, shape.boxSize.z * 0.5f));
                    localDirection = Vector3.forward;
                    break;
                case VividParticleShapeType.Cone:
                    float diskRadius = Mathf.Max(0.0f, shape.radius);
                    Vector2 disk = SampleInsideUnitCircle(random) * diskRadius;
                    localPosition = new Vector3(disk.x, disk.y, 0.0f);
                    localDirection = SampleConeDirection(random, shape.angle);
                    break;
                case VividParticleShapeType.Hemisphere:
                {
                    Vector3 hemiDir = SampleUnitVector(random);
                    hemiDir.z = Mathf.Abs(hemiDir.z);
                    float hemiR = Mathf.Max(0.0f, shape.radius) * Mathf.Lerp(1.0f, Mathf.Pow((float)random.NextDouble(), 1.0f / 3.0f), Mathf.Clamp01(shape.radiusThickness));
                    localPosition = hemiDir * hemiR;
                    localDirection = hemiDir.sqrMagnitude > 0.000001f ? hemiDir.normalized : Vector3.forward;
                    break;
                }
                case VividParticleShapeType.Circle:
                {
                    float arcRad = Mathf.Clamp(shape.arc, 0.0f, 360.0f) * Mathf.Deg2Rad;
                    float theta = RandomRange(random, 0.0f, Mathf.Max(0.0001f, arcRad));
                    float circR = Mathf.Max(0.0f, shape.radius) * Mathf.Lerp(1.0f, Mathf.Sqrt((float)random.NextDouble()), Mathf.Clamp01(shape.radiusThickness));
                    localPosition = new Vector3(Mathf.Cos(theta) * circR, Mathf.Sin(theta) * circR, 0.0f);
                    localDirection = localPosition.sqrMagnitude > 0.000001f ? localPosition.normalized : Vector3.right;
                    break;
                }
                case VividParticleShapeType.Edge:
                    float edgeHalf = Mathf.Max(0.0f, shape.radius);
                    localPosition = new Vector3(RandomRange(random, -edgeHalf, edgeHalf), 0.0f, 0.0f);
                    localDirection = Vector3.up;
                    break;
                case VividParticleShapeType.Donut:
                {
                    float arcRad = Mathf.Clamp(shape.arc, 0.0f, 360.0f) * Mathf.Deg2Rad;
                    float theta = RandomRange(random, 0.0f, Mathf.Max(0.0001f, arcRad));
                    float cosT = Mathf.Cos(theta);
                    float sinT = Mathf.Sin(theta);
                    Vector3 radial = new(cosT, sinT, 0.0f);
                    Vector2 tube = SampleInsideUnitCircle(random) * Mathf.Max(0.0f, shape.donutRadius);
                    Vector3 offset = radial * tube.x + new Vector3(0.0f, 0.0f, tube.y);
                    localPosition = radial * Mathf.Max(0.0f, shape.radius) + offset;
                    localDirection = offset.sqrMagnitude > 0.000001f ? offset.normalized : radial;
                    break;
                }
                case VividParticleShapeType.Mesh:
                    SampleManagedMeshShape(shape.mesh, shape.meshShapeType, random, out localPosition, out localDirection);
                    break;
                default:
                    localPosition = Vector3.zero;
                    localDirection = Vector3.forward;
                    break;
            }
        }

        private static unsafe void SampleManagedMeshShape(
            Mesh mesh,
            VividParticleMeshShapeType meshShapeType,
            System.Random random,
            out Vector3 localPosition,
            out Vector3 localDirection)
        {
            VividParticleNativeShapeMeshView view = VividParticleShapeMeshCache.GetView(mesh);
            if (!view.IsValid)
            {
                localPosition = Vector3.zero;
                localDirection = Vector3.forward;
                return;
            }

            if (meshShapeType == VividParticleMeshShapeType.Vertex || view.TriangleCount <= 0 || view.Triangles == null)
            {
                int idx = random.Next(0, view.VertexCount);
                Unity.Mathematics.float3 p = view.Vertices[idx];
                Unity.Mathematics.float3 n = view.Normals != null ? view.Normals[idx] : new Unity.Mathematics.float3(0.0f, 1.0f, 0.0f);
                localPosition = new Vector3(p.x, p.y, p.z);
                localDirection = new Vector3(n.x, n.y, n.z).normalized;
                return;
            }

            float u = (float)random.NextDouble();
            int lo = 0;
            int hi = view.TriangleCount - 1;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (view.TriangleAreaCdf[mid] < u)
                    lo = mid + 1;
                else
                    hi = mid;
            }
            Unity.Mathematics.int3 tri = view.Triangles[lo];
            Unity.Mathematics.float3 p0 = view.Vertices[tri.x];
            Unity.Mathematics.float3 p1 = view.Vertices[tri.y];
            Unity.Mathematics.float3 p2 = view.Vertices[tri.z];
            Unity.Mathematics.float3 n0 = view.Normals[tri.x];
            Unity.Mathematics.float3 n1 = view.Normals[tri.y];
            Unity.Mathematics.float3 n2 = view.Normals[tri.z];
            float r1 = Mathf.Sqrt((float)random.NextDouble());
            float r2 = (float)random.NextDouble();
            float w0 = 1.0f - r1;
            float w1 = r1 * (1.0f - r2);
            float w2 = r1 * r2;
            Unity.Mathematics.float3 pos = p0 * w0 + p1 * w1 + p2 * w2;
            Unity.Mathematics.float3 nrm = Unity.Mathematics.math.normalizesafe(n0 * w0 + n1 * w1 + n2 * w2, new Unity.Mathematics.float3(0.0f, 1.0f, 0.0f));
            localPosition = new Vector3(pos.x, pos.y, pos.z);
            localDirection = new Vector3(nrm.x, nrm.y, nrm.z);
        }

        private void Reset()
        {
            CopySettingsFromAsset();
        }

        private void OnEnable()
        {
            EnsureModules();
            ValidateModules();
            VividParticleSystemManager.Register(this);

            if (main.playOnAwake)
                Play(withChildren: false);
        }

        private void OnDisable()
        {
            VividParticleSystemManager.Unregister(this);
            m_IsPlaying = false;
            m_IsPaused = false;
            m_StopEmitting = false;
        }

        private void OnDestroy()
        {
            VividParticleSystemManager.Unregister(this);
        }

        private void OnValidate()
        {
            EnsureModules();
            ValidateModules();
            VividParticleSystemManager.NotifySettingsChanged(this);
            VividParticleSystemManager.MarkRendererDirty(this);
        }

        private void CopySettingsFromAsset()
        {
            EnsureModules();
            m_Asset?.CopyModulesTo(
                m_Main,
                m_Emission,
                m_Shape,
                m_ForceOverLifetime,
                m_ExternalForces,
                m_Collision,
                m_Trigger,
                m_VelocityOverLifetime,
                m_InheritVelocity,
                m_LifetimeByEmitterSpeed,
                m_LimitVelocityOverLifetime,
                m_ColorOverLifetime,
                m_ColorBySpeed,
                m_SizeOverLifetime,
                m_SizeBySpeed,
                m_RotationOverLifetime,
                m_RotationBySpeed,
                m_Noise,
                m_CustomData,
                m_TextureSheetAnimation,
                m_SubEmitters,
                m_Trails,
                m_Lights,
                m_Renderer);
            ValidateModules();
            VividParticleSystemManager.NotifySettingsChanged(this);
        }

        private void PlaySelf()
        {
            EnsureModules();
            ValidateModules();
            VividParticleSystemManager.Drain(this);

            if (!main.loop && time >= main.duration && particleCount == 0)
                VividParticleSystemManager.ResetSimulation(this, clearParticles: true);

            m_IsPlaying = true;
            m_IsPaused = false;
            m_StopEmitting = false;
            VividParticleSystemManager.NotifySimulationStateChanged(this);
            VividParticleSystemManager.ResetEditorUpdateTime(this);
            RequestEditorRenderUpdate();
        }

        private void StopSelf(VividParticleSystemStopBehavior stopBehavior)
        {
            VividParticleSystemManager.Drain(this);
            m_IsPlaying = false;
            m_IsPaused = false;

            if (stopBehavior == VividParticleSystemStopBehavior.StopEmittingAndClear)
            {
                m_StopEmitting = false;
                VividParticleSystemManager.NotifySimulationStateChanged(this);
                VividParticleSystemManager.ResetSimulation(this, clearParticles: true);
                VividParticleSystemManager.UpdateRendering(this);
                RequestEditorRenderUpdate();
                return;
            }

            m_StopEmitting = particleCount > 0;
            VividParticleSystemManager.NotifySimulationStateChanged(this);
            VividParticleSystemManager.ResetEditorUpdateTime(this);
            RequestEditorRenderUpdate();
        }

        private void PauseSelf()
        {
            VividParticleSystemManager.Drain(this);
            m_IsPaused = true;
            m_IsPlaying = false;
            VividParticleSystemManager.NotifySimulationStateChanged(this);
            VividParticleSystemManager.ResetEditorUpdateTime(this);
            RequestEditorRenderUpdate();
        }

        private void SimulateSelf(float t, bool restart, bool fixedTimeStep)
        {
            VividParticleSystemManager.Simulate(this, t, restart, fixedTimeStep);
            VividParticleSystemManager.ResetEditorUpdateTime(this);
            RequestEditorRenderUpdate();
        }

        private void ApplyToHierarchy(bool withChildren, Action<VividParticleSystem> action)
        {
            if (!withChildren)
            {
                action(this);
                return;
            }

            var systems = GetComponentsInChildren<VividParticleSystem>(true);
            for (int index = 0; index < systems.Length; index++)
            {
                if (systems[index] != null)
                    action(systems[index]);
            }
        }

        private void EnsureModules()
        {
            m_Main ??= VividParticleMainModule.CreateDefault();
            m_Emission ??= VividParticleEmissionModule.CreateDefault();
            m_Shape ??= VividParticleShapeModule.CreateDefault();
            m_ForceOverLifetime ??= VividParticleForceOverLifetimeModule.CreateDefault();
            m_ExternalForces ??= VividParticleExternalForcesModule.CreateDefault();
            m_Collision ??= VividParticleCollisionModule.CreateDefault();
            m_Trigger ??= VividParticleTriggerModule.CreateDefault();
            m_VelocityOverLifetime ??= VividParticleVelocityOverLifetimeModule.CreateDefault();
            m_InheritVelocity ??= VividParticleInheritVelocityModule.CreateDefault();
            m_LifetimeByEmitterSpeed ??= VividParticleLifetimeByEmitterSpeedModule.CreateDefault();
            m_LimitVelocityOverLifetime ??= VividParticleLimitVelocityOverLifetimeModule.CreateDefault();
            m_ColorOverLifetime ??= VividParticleColorOverLifetimeModule.CreateDefault();
            m_ColorBySpeed ??= VividParticleColorBySpeedModule.CreateDefault();
            m_SizeOverLifetime ??= VividParticleSizeOverLifetimeModule.CreateDefault();
            m_SizeBySpeed ??= VividParticleSizeBySpeedModule.CreateDefault();
            m_RotationOverLifetime ??= VividParticleRotationOverLifetimeModule.CreateDefault();
            m_RotationBySpeed ??= VividParticleRotationBySpeedModule.CreateDefault();
            m_Noise ??= VividParticleNoiseModule.CreateDefault();
            m_CustomData ??= VividParticleCustomDataModule.CreateDefault();
            m_TextureSheetAnimation ??= VividParticleTextureSheetAnimationModule.CreateDefault();
            m_SubEmitters ??= VividParticleSubEmittersModule.CreateDefault();
            m_Trails ??= VividParticleTrailsModule.CreateDefault();
            m_Lights ??= VividParticleLightsModule.CreateDefault();
            m_Renderer ??= VividParticleRendererModule.CreateDefault();
            BindModuleCallbacks();
        }

        private void BindModuleCallbacks()
        {
            m_Main.SetChangeCallback(OnSimulationModuleChanged);
            m_Emission.SetChangeCallback(OnSimulationModuleChanged);
            m_Shape.SetChangeCallback(OnSimulationModuleChanged);
            m_ForceOverLifetime.SetChangeCallback(OnSimulationModuleChanged);
            m_ExternalForces.SetChangeCallback(OnSimulationModuleChanged);
            m_Collision.SetChangeCallback(OnSimulationModuleChanged);
            m_Trigger.SetChangeCallback(OnSimulationModuleChanged);
            m_VelocityOverLifetime.SetChangeCallback(OnVelocityOverLifetimeModuleChanged);
            m_InheritVelocity.SetChangeCallback(OnVelocityOverLifetimeModuleChanged);
            m_LifetimeByEmitterSpeed.SetChangeCallback(OnSimulationModuleChanged);
            m_LimitVelocityOverLifetime.SetChangeCallback(OnSimulationModuleChanged);
            m_ColorOverLifetime.SetChangeCallback(OnColorOverLifetimeModuleChanged);
            m_ColorBySpeed.SetChangeCallback(OnColorOverLifetimeModuleChanged);
            m_SizeOverLifetime.SetChangeCallback(OnSizeOverLifetimeModuleChanged);
            m_SizeBySpeed.SetChangeCallback(OnSizeOverLifetimeModuleChanged);
            m_RotationOverLifetime.SetChangeCallback(OnRotationOverLifetimeModuleChanged);
            m_RotationBySpeed.SetChangeCallback(OnRotationOverLifetimeModuleChanged);
            m_Noise.SetChangeCallback(OnSimulationModuleChanged);
            m_CustomData.SetChangeCallback(OnCustomDataModuleChanged);
            m_TextureSheetAnimation.SetChangeCallback(OnTextureSheetAnimationModuleChanged);
            m_SubEmitters.SetChangeCallback(OnSimulationModuleChanged);
            m_Trails.SetChangeCallback(OnTrailsModuleChanged);
            m_Lights.SetChangeCallback(OnLightsModuleChanged);
            m_Renderer.SetChangeCallback(OnRendererModuleChanged);
        }

        private void OnSimulationModuleChanged()
        {
            VividParticleSystemManager.NotifySettingsChanged(this);
            RequestEditorRenderUpdate();
        }

        private void OnRendererModuleChanged()
        {
            VividParticleSystemManager.MarkRendererModuleDirty(this);
            RequestEditorRenderUpdate();
        }

        private void OnColorOverLifetimeModuleChanged()
        {
            VividParticleSystemManager.NotifySettingsChanged(this);
            VividParticleSystemManager.MarkParticleDataDirty(
                this,
                VividParticleSystemManager.UploadColumnBaseColorMask);
            RequestEditorRenderUpdate();
        }

        private void OnVelocityOverLifetimeModuleChanged()
        {
            VividParticleSystemManager.NotifySettingsChanged(this);
            VividParticleSystemManager.MarkParticleDataDirty(
                this,
                VividParticleSystemManager.UploadColumnVelocityStretchMask);
            RequestEditorRenderUpdate();
        }

        private void OnSizeOverLifetimeModuleChanged()
        {
            VividParticleSystemManager.NotifySettingsChanged(this);
            VividParticleSystemManager.MarkParticleDataDirty(
                this,
                VividParticleSystemManager.UploadColumnPositionSizeMask
                | VividParticleSystemManager.UploadColumnScaleMask);
            RequestEditorRenderUpdate();
        }

        private void OnRotationOverLifetimeModuleChanged()
        {
            VividParticleSystemManager.NotifySettingsChanged(this);
            VividParticleSystemManager.MarkParticleDataDirty(
                this,
                VividParticleSystemManager.UploadColumnRotationMask);
            RequestEditorRenderUpdate();
        }

        private void OnTextureSheetAnimationModuleChanged()
        {
            VividParticleSystemManager.NotifySettingsChanged(this);
            VividParticleSystemManager.MarkParticleDataDirty(
                this,
                VividParticleSystemManager.UploadColumnUVMask);
            RequestEditorRenderUpdate();
        }

        private void OnCustomDataModuleChanged()
        {
            VividParticleSystemManager.NotifySettingsChanged(this);
            VividParticleSystemManager.MarkRendererDirty(this);
            VividParticleSystemManager.MarkParticleDataDirty(
                this,
                VividParticleSystemManager.UploadColumnCustomData1Mask
                | VividParticleSystemManager.UploadColumnCustomData2Mask);
            RequestEditorRenderUpdate();
        }

        private void OnLightsModuleChanged()
        {
            VividParticleSystemManager.NotifySettingsChanged(this);
            RequestEditorRenderUpdate();
        }

        private void OnTrailsModuleChanged()
        {
            VividParticleSystemManager.NotifySettingsChanged(this);
            VividParticleSystemManager.MarkRendererDirty(this);
            RequestEditorRenderUpdate();
        }

        private void ValidateModules()
        {
            main.Validate();
            emission.Validate();
            shape.Validate();
            forceOverLifetime.Validate();
            externalForces.Validate();
            collision.Validate();
            trigger.Validate();
            velocityOverLifetime.Validate();
            inheritVelocity.Validate();
            lifetimeByEmitterSpeed.Validate();
            limitVelocityOverLifetime.Validate();
            colorOverLifetime.Validate();
            colorBySpeed.Validate();
            sizeOverLifetime.Validate();
            sizeBySpeed.Validate();
            rotationOverLifetime.Validate();
            rotationBySpeed.Validate();
            noise.Validate();
            customData.Validate();
            textureSheetAnimation.Validate();
            subEmitters.Validate();
            trails.Validate();
            lights.Validate();
            rendererModule.Validate();
        }

        private static void RequestEditorRenderUpdate()
        {
#if UNITY_EDITOR
            if (Application.isPlaying)
                return;

            EditorApplication.QueuePlayerLoopUpdate();
            UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
#endif
        }

        private static Vector3 SampleInsideUnitSphere(System.Random random)
        {
            Vector3 value;
            do
            {
                value = new Vector3(
                    RandomRange(random, -1.0f, 1.0f),
                    RandomRange(random, -1.0f, 1.0f),
                    RandomRange(random, -1.0f, 1.0f));
            }
            while (value.sqrMagnitude > 1.0f);

            return value;
        }

        private static Vector2 SampleInsideUnitCircle(System.Random random)
        {
            Vector2 value;
            do
            {
                value = new Vector2(
                    RandomRange(random, -1.0f, 1.0f),
                    RandomRange(random, -1.0f, 1.0f));
            }
            while (value.sqrMagnitude > 1.0f);

            return value;
        }

        private static Vector3 SampleUnitVector(System.Random random)
        {
            Vector3 value = SampleInsideUnitSphere(random);
            return value.sqrMagnitude > 0.000001f ? value.normalized : Vector3.forward;
        }

        private static Vector3 SampleConeDirection(System.Random random, float angle)
        {
            float clampedAngle = Mathf.Clamp(angle, 0.0f, 89.0f) * Mathf.Deg2Rad;
            float cosMin = Mathf.Cos(clampedAngle);
            float cosTheta = RandomRange(random, cosMin, 1.0f);
            float sinTheta = Mathf.Sqrt(Mathf.Max(0.0f, 1.0f - cosTheta * cosTheta));
            float phi = RandomRange(random, 0.0f, Mathf.PI * 2.0f);
            return new Vector3(
                Mathf.Cos(phi) * sinTheta,
                Mathf.Sin(phi) * sinTheta,
                cosTheta).normalized;
        }

        private static float RandomRange(System.Random random, float minInclusive, float maxInclusive)
        {
            return minInclusive + (float)random.NextDouble() * (maxInclusive - minInclusive);
        }
    }
}
