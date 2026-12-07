using System.Collections.Generic;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor
{
    [CustomEditor(typeof(VividFluidSmokeVolume))]
    internal sealed class VividFluidSmokeVolumeEditor : UnityEditor.Editor
    {
        private readonly BoxBoundsHandle m_BoxBoundsHandle = new();
        private static readonly List<VividFluidSmokeEmitter> s_EmitterScratch = new(16);
        private static readonly List<VividFluidSmokeCollider> s_ColliderScratch = new(16);

        public override void OnInspectorGUI()
        {
            var volume = (VividFluidSmokeVolume)target;
            base.OnInspectorGUI();

            EditorGUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Fluid Smoke Diagnostics (UE 5.7.4 HV + Grid3D_Gas)", EditorStyles.boldLabel);

                var densRes = volume.GetClampedGridResolution();
                var velRes = volume.GetVelocityGridResolution();
                var cacheRes = volume.GetClampedLightingCacheResolution();
                var worldSize = volume.GetWorldBoundsSizeMeters();

                var densVoxelCm = new Vector3(
                    (worldSize.x / densRes.x) * 100.0f,
                    (worldSize.y / densRes.y) * 100.0f,
                    (worldSize.z / densRes.z) * 100.0f);

                // Estimate GPU 3D texture VRAM footprint:
                // DensityTemp ping-pong (+ MacCormack aux x2): R16G16_SFloat = 4 B/voxel
                // Velocity ping-pong (+ aux x2) + SolidSdfVel: R16G16B16A16_SFloat = 8 B/voxel
                // Pressure ping-pong + Divergence: R16_SFloat = 2 B/voxel
                // LightingCache (8 B/voxel) + ExistenceMask (1 B/voxel)
                int densTexCount = volume.advectionMethod == VividFluidAdvectionMethod.MacCormack ? 4 : 2;
                long densBytes = (long)densRes.x * densRes.y * densRes.z * 4L * densTexCount;
                long velBytes = (long)velRes.x * velRes.y * velRes.z * (8L * 5L + 2L * 3L);
                long cacheBytes = (long)cacheRes.x * cacheRes.y * cacheRes.z * 9L;
                float totalMb = (densBytes + velBytes + cacheBytes) / (1024.0f * 1024.0f);

                s_EmitterScratch.Clear();
                s_ColliderScratch.Clear();
                int emitterCount = VividFluidSmokeSceneRegistry.CollectOverlappingEmitters(volume, s_EmitterScratch);
                int colliderCount = VividFluidSmokeSceneRegistry.CollectOverlappingColliders(volume, s_ColliderScratch);

                EditorGUILayout.LabelField("World Bounds", $"{worldSize.x:F2} x {worldSize.y:F2} x {worldSize.z:F2} m");
                EditorGUILayout.LabelField("Density Grid", $"{densRes.x} x {densRes.y} x {densRes.z}  ({densVoxelCm.x:F1} x {densVoxelCm.y:F1} x {densVoxelCm.z:F1} cm/voxel)");
                EditorGUILayout.LabelField("Velocity / Pressure", $"{velRes.x} x {velRes.y} x {velRes.z}  ({volume.velocityResolutionScale})");
                EditorGUILayout.LabelField("HV Lighting Cache", $"{cacheRes.x} x {cacheRes.y} x {cacheRes.z}  (Downsample: {volume.downsampleFactor}, Filter: {volume.filterMode})");
                EditorGUILayout.LabelField("Estimated 3D VRAM", $"{totalMb:F2} MB");
                EditorGUILayout.LabelField("Active Sources", $"{emitterCount} Emitter(s), {colliderCount} Dynamic Collider(s)");
                EditorGUILayout.LabelField(
                    "VolumetricFog Link",
                    volume.injectIntoVolumetricFog
                        ? $"Enabled (Scale = {volume.volumetricFogInjectionScale:F2}x)"
                        : "Off (HV + BeerShadowMap only)");
            }

            EditorGUILayout.Space(4);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Reset Simulation"))
                {
                    volume.RequestSimulationReset();
                    SceneView.RepaintAll();
                }

                if (GUILayout.Button("+ Child Emitter"))
                {
                    var go = new GameObject("Fluid Smoke Emitter");
                    Undo.RegisterCreatedObjectUndo(go, "Create Fluid Smoke Emitter");
                    go.transform.SetParent(volume.transform, false);
                    go.transform.localPosition = new Vector3(0.0f, -volume.boundsSize.y * 0.35f, 0.0f);
                    var emitter = go.AddComponent<VividFluidSmokeEmitter>();
                    emitter.targetVolume = volume;
                    Selection.activeGameObject = go;
                }

                if (GUILayout.Button("+ Child Collider"))
                {
                    var go = new GameObject("Fluid Smoke Collider");
                    Undo.RegisterCreatedObjectUndo(go, "Create Fluid Smoke Collider");
                    go.transform.SetParent(volume.transform, false);
                    go.transform.localPosition = Vector3.zero;
                    var collider = go.AddComponent<VividFluidSmokeCollider>();
                    collider.targetVolume = volume;
                    Selection.activeGameObject = go;
                }
            }
        }

        private void OnSceneGUI()
        {
            var volume = (VividFluidSmokeVolume)target;
            if (volume == null)
                return;

            var handleColor = new Color(0.50f, 0.85f, 1.0f, 0.90f);
            var worldSize = volume.GetWorldBoundsSizeMeters();
            m_BoxBoundsHandle.center = Vector3.zero;
            m_BoxBoundsHandle.size = worldSize;
            m_BoxBoundsHandle.SetColor(handleColor);

            var handleMatrix = Matrix4x4.TRS(volume.transform.position, volume.transform.rotation, Vector3.one);
            using (new Handles.DrawingScope(handleColor, handleMatrix))
            {
                EditorGUI.BeginChangeCheck();
                m_BoxBoundsHandle.DrawHandle();
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObjects(new Object[] { volume, volume.transform }, "Resize Fluid Smoke Volume");

                    var scale = volume.transform.lossyScale;
                    float invX = 1.0f / Mathf.Max(Mathf.Abs(scale.x), 1e-4f);
                    float invY = 1.0f / Mathf.Max(Mathf.Abs(scale.y), 1e-4f);
                    float invZ = 1.0f / Mathf.Max(Mathf.Abs(scale.z), 1e-4f);

                    volume.boundsSize = new Vector3(
                        Mathf.Max(0.25f, m_BoxBoundsHandle.size.x * invX),
                        Mathf.Max(0.25f, m_BoxBoundsHandle.size.y * invY),
                        Mathf.Max(0.25f, m_BoxBoundsHandle.size.z * invZ));

                    if (m_BoxBoundsHandle.center.sqrMagnitude > 1e-10f)
                        volume.transform.position += volume.transform.rotation * m_BoxBoundsHandle.center;

                    EditorUtility.SetDirty(volume);
                }
            }
        }
    }

    [CustomEditor(typeof(VividFluidSmokeEmitter))]
    internal sealed class VividFluidSmokeEmitterEditor : UnityEditor.Editor
    {
        private readonly BoxBoundsHandle m_BoxHandle = new();
        private readonly SphereBoundsHandle m_SphereHandle = new();
        private readonly CapsuleBoundsHandle m_CapsuleHandle = new();

        private SerializedProperty m_TargetVolume;
        private SerializedProperty m_Shape;
        private SerializedProperty m_Radius;
        private SerializedProperty m_BoxSize;
        private SerializedProperty m_CapsuleHeight;
        private SerializedProperty m_EdgeSoftness;
        private SerializedProperty m_DensityRate;
        private SerializedProperty m_Temperature;
        private SerializedProperty m_LocalInitialVelocity;
        private SerializedProperty m_MotionVelocityInheritance;
        private SerializedProperty m_VelocityStrength;
        private SerializedProperty m_NoiseAmplitude;
        private SerializedProperty m_NoiseFrequency;

        private void OnEnable()
        {
            m_TargetVolume = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.targetVolume));
            m_Shape = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.shape));
            m_Radius = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.radius));
            m_BoxSize = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.boxSize));
            m_CapsuleHeight = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.capsuleHeight));
            m_EdgeSoftness = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.edgeSoftness));
            m_DensityRate = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.densityRate));
            m_Temperature = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.temperature));
            m_LocalInitialVelocity = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.localInitialVelocity));
            m_MotionVelocityInheritance = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.motionVelocityInheritance));
            m_VelocityStrength = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.velocityStrength));
            m_NoiseAmplitude = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.noiseAmplitude));
            m_NoiseFrequency = serializedObject.FindProperty(nameof(VividFluidSmokeEmitter.noiseFrequency));
        }

        public override void OnInspectorGUI()
        {
            var emitter = (VividFluidSmokeEmitter)target;
            serializedObject.Update();

            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField("Script", MonoScript.FromMonoBehaviour(emitter), typeof(VividFluidSmokeEmitter), false);

            EditorGUILayout.PropertyField(m_TargetVolume);
            EditorGUILayout.PropertyField(m_Shape);

            var shape = (VividFluidPrimitiveShape)m_Shape.enumValueIndex;
            if (shape == VividFluidPrimitiveShape.Sphere)
            {
                EditorGUILayout.PropertyField(m_Radius);
            }
            else if (shape == VividFluidPrimitiveShape.Box)
            {
                EditorGUILayout.PropertyField(m_BoxSize);
            }
            else
            {
                EditorGUILayout.PropertyField(m_Radius);
                EditorGUILayout.PropertyField(m_CapsuleHeight);
            }

            EditorGUILayout.PropertyField(m_EdgeSoftness);
            EditorGUILayout.PropertyField(m_DensityRate);
            EditorGUILayout.PropertyField(m_Temperature);
            EditorGUILayout.PropertyField(m_LocalInitialVelocity);
            EditorGUILayout.PropertyField(m_MotionVelocityInheritance);
            EditorGUILayout.PropertyField(m_VelocityStrength);
            EditorGUILayout.PropertyField(m_NoiseAmplitude);
            EditorGUILayout.PropertyField(m_NoiseFrequency);

            serializedObject.ApplyModifiedProperties();
        }

        private void OnSceneGUI()
        {
            var emitter = (VividFluidSmokeEmitter)target;
            if (emitter == null)
                return;

            var handleColor = new Color(1.0f, 0.58f, 0.18f, 0.90f);
            var handleMatrix = Matrix4x4.TRS(emitter.transform.position, emitter.transform.rotation, Vector3.one);
            var scale = emitter.transform.lossyScale;
            float maxScale = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            float invMaxScale = 1.0f / Mathf.Max(maxScale, 1e-4f);

            using (new Handles.DrawingScope(handleColor, handleMatrix))
            {
                EditorGUI.BeginChangeCheck();
                if (emitter.shape == VividFluidPrimitiveShape.Sphere)
                {
                    m_SphereHandle.center = Vector3.zero;
                    m_SphereHandle.radius = emitter.GetWorldRadiusMeters();
                    m_SphereHandle.SetColor(handleColor);
                    m_SphereHandle.DrawHandle();
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(emitter, "Resize Smoke Emitter Sphere");
                        emitter.radius = Mathf.Max(0.02f, m_SphereHandle.radius * invMaxScale);
                        EditorUtility.SetDirty(emitter);
                    }
                }
                else if (emitter.shape == VividFluidPrimitiveShape.Box)
                {
                    m_BoxHandle.center = Vector3.zero;
                    m_BoxHandle.size = emitter.GetWorldHalfExtentsMeters() * 2.0f;
                    m_BoxHandle.SetColor(handleColor);
                    m_BoxHandle.DrawHandle();
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObjects(new Object[] { emitter, emitter.transform }, "Resize Smoke Emitter Box");
                        emitter.boxSize = new Vector3(
                            Mathf.Max(0.05f, m_BoxHandle.size.x / Mathf.Max(Mathf.Abs(scale.x), 1e-4f)),
                            Mathf.Max(0.05f, m_BoxHandle.size.y / Mathf.Max(Mathf.Abs(scale.y), 1e-4f)),
                            Mathf.Max(0.05f, m_BoxHandle.size.z / Mathf.Max(Mathf.Abs(scale.z), 1e-4f)));
                        if (m_BoxHandle.center.sqrMagnitude > 1e-10f)
                            emitter.transform.position += emitter.transform.rotation * m_BoxHandle.center;
                        EditorUtility.SetDirty(emitter);
                    }
                }
                else
                {
                    m_CapsuleHandle.center = Vector3.zero;
                    m_CapsuleHandle.radius = emitter.GetWorldRadiusMeters();
                    m_CapsuleHandle.height = Mathf.Max(emitter.capsuleHeight * Mathf.Max(Mathf.Abs(scale.y), 1e-4f), m_CapsuleHandle.radius * 2.0f);
                    m_CapsuleHandle.SetColor(handleColor);
                    m_CapsuleHandle.DrawHandle();
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(emitter, "Resize Smoke Emitter Capsule");
                        emitter.radius = Mathf.Max(0.02f, m_CapsuleHandle.radius * invMaxScale);
                        emitter.capsuleHeight = Mathf.Max(0.05f, m_CapsuleHandle.height / Mathf.Max(Mathf.Abs(scale.y), 1e-4f));
                        EditorUtility.SetDirty(emitter);
                    }
                }

                // Draw injection velocity arrow preview
                if (emitter.localInitialVelocity.sqrMagnitude > 1e-4f)
                {
                    var vel = emitter.localInitialVelocity;
                    float len = Mathf.Clamp(vel.magnitude * 0.5f, 0.25f, 3.0f);
                    Handles.ArrowHandleCap(0, Vector3.zero, Quaternion.LookRotation(vel.normalized), len, EventType.Repaint);
                }
            }
        }
    }

    [CustomEditor(typeof(VividFluidSmokeCollider))]
    internal sealed class VividFluidSmokeColliderEditor : UnityEditor.Editor
    {
        private readonly BoxBoundsHandle m_BoxHandle = new();
        private readonly SphereBoundsHandle m_SphereHandle = new();
        private readonly CapsuleBoundsHandle m_CapsuleHandle = new();

        private SerializedProperty m_TargetVolume;
        private SerializedProperty m_Shape;
        private SerializedProperty m_Radius;
        private SerializedProperty m_BoxSize;
        private SerializedProperty m_CapsuleHeight;
        private SerializedProperty m_PaddingMeters;
        private SerializedProperty m_IsSolid;
        private SerializedProperty m_VelocityScale;
        private SerializedProperty m_DragStrength;

        private void OnEnable()
        {
            m_TargetVolume = serializedObject.FindProperty(nameof(VividFluidSmokeCollider.targetVolume));
            m_Shape = serializedObject.FindProperty(nameof(VividFluidSmokeCollider.shape));
            m_Radius = serializedObject.FindProperty(nameof(VividFluidSmokeCollider.radius));
            m_BoxSize = serializedObject.FindProperty(nameof(VividFluidSmokeCollider.boxSize));
            m_CapsuleHeight = serializedObject.FindProperty(nameof(VividFluidSmokeCollider.capsuleHeight));
            m_PaddingMeters = serializedObject.FindProperty(nameof(VividFluidSmokeCollider.paddingMeters));
            m_IsSolid = serializedObject.FindProperty(nameof(VividFluidSmokeCollider.isSolid));
            m_VelocityScale = serializedObject.FindProperty(nameof(VividFluidSmokeCollider.velocityScale));
            m_DragStrength = serializedObject.FindProperty(nameof(VividFluidSmokeCollider.dragStrength));
        }

        public override void OnInspectorGUI()
        {
            var col = (VividFluidSmokeCollider)target;
            serializedObject.Update();

            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField("Script", MonoScript.FromMonoBehaviour(col), typeof(VividFluidSmokeCollider), false);

            EditorGUILayout.PropertyField(m_TargetVolume);
            EditorGUILayout.PropertyField(m_Shape);

            var shape = (VividFluidPrimitiveShape)m_Shape.enumValueIndex;
            if (shape == VividFluidPrimitiveShape.Sphere)
            {
                EditorGUILayout.PropertyField(m_Radius);
            }
            else if (shape == VividFluidPrimitiveShape.Box)
            {
                EditorGUILayout.PropertyField(m_BoxSize);
            }
            else
            {
                EditorGUILayout.PropertyField(m_Radius);
                EditorGUILayout.PropertyField(m_CapsuleHeight);
            }

            EditorGUILayout.PropertyField(m_PaddingMeters);
            EditorGUILayout.PropertyField(m_IsSolid);
            EditorGUILayout.PropertyField(m_VelocityScale);
            EditorGUILayout.PropertyField(m_DragStrength);

            serializedObject.ApplyModifiedProperties();
        }

        private void OnSceneGUI()
        {
            var col = (VividFluidSmokeCollider)target;
            if (col == null)
                return;

            var handleColor = col.isSolid
                ? new Color(0.25f, 0.92f, 0.55f, 0.90f)
                : new Color(0.95f, 0.85f, 0.25f, 0.90f);
            var handleMatrix = Matrix4x4.TRS(col.transform.position, col.transform.rotation, Vector3.one);
            var scale = col.transform.lossyScale;
            float maxScale = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
            float invMaxScale = 1.0f / Mathf.Max(maxScale, 1e-4f);

            using (new Handles.DrawingScope(handleColor, handleMatrix))
            {
                EditorGUI.BeginChangeCheck();
                if (col.shape == VividFluidPrimitiveShape.Sphere)
                {
                    m_SphereHandle.center = Vector3.zero;
                    m_SphereHandle.radius = col.GetWorldRadiusMeters();
                    m_SphereHandle.SetColor(handleColor);
                    m_SphereHandle.DrawHandle();
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(col, "Resize Smoke Collider Sphere");
                        col.radius = Mathf.Max(0.02f, m_SphereHandle.radius * invMaxScale);
                        EditorUtility.SetDirty(col);
                    }
                }
                else if (col.shape == VividFluidPrimitiveShape.Box)
                {
                    m_BoxHandle.center = Vector3.zero;
                    m_BoxHandle.size = col.GetWorldHalfExtentsMeters() * 2.0f;
                    m_BoxHandle.SetColor(handleColor);
                    m_BoxHandle.DrawHandle();
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObjects(new Object[] { col, col.transform }, "Resize Smoke Collider Box");
                        col.boxSize = new Vector3(
                            Mathf.Max(0.05f, m_BoxHandle.size.x / Mathf.Max(Mathf.Abs(scale.x), 1e-4f)),
                            Mathf.Max(0.05f, m_BoxHandle.size.y / Mathf.Max(Mathf.Abs(scale.y), 1e-4f)),
                            Mathf.Max(0.05f, m_BoxHandle.size.z / Mathf.Max(Mathf.Abs(scale.z), 1e-4f)));
                        if (m_BoxHandle.center.sqrMagnitude > 1e-10f)
                            col.transform.position += col.transform.rotation * m_BoxHandle.center;
                        EditorUtility.SetDirty(col);
                    }
                }
                else
                {
                    m_CapsuleHandle.center = Vector3.zero;
                    m_CapsuleHandle.radius = col.GetWorldRadiusMeters();
                    m_CapsuleHandle.height = Mathf.Max(col.capsuleHeight * Mathf.Max(Mathf.Abs(scale.y), 1e-4f), m_CapsuleHandle.radius * 2.0f);
                    m_CapsuleHandle.SetColor(handleColor);
                    m_CapsuleHandle.DrawHandle();
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObject(col, "Resize Smoke Collider Capsule");
                        col.radius = Mathf.Max(0.02f, m_CapsuleHandle.radius * invMaxScale);
                        col.capsuleHeight = Mathf.Max(0.05f, m_CapsuleHandle.height / Mathf.Max(Mathf.Abs(scale.y), 1e-4f));
                        EditorUtility.SetDirty(col);
                    }
                }
            }
        }
    }
}
