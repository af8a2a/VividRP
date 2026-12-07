using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor
{
    [CustomEditor(typeof(VividGlobalWind))]
    internal sealed class VividGlobalWindEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var wind = (VividGlobalWind)target;
            if (VividWindSceneRegistry.GlobalWindCount > 1)
            {
                EditorGUILayout.HelpBox(
                    $"There are {VividWindSceneRegistry.GlobalWindCount} active VividGlobalWind components registered. Only the highest-priority component in the active scene (priority={wind.priority}) will drive the global wind field.",
                    MessageType.Warning);
            }

            base.OnInspectorGUI();

            EditorGUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("VividWindSystem Summary", EditorStyles.boldLabel);
                var dir = wind.WindDirectionWS;
                var res = VividWindSystem.ClipmapResolution;
                float peakSpeed = wind.windSpeed + wind.gustStrength;
                var nearVoxelCm = new Vector3(
                    (2.0f * wind.nearExtentMeters.x / res.x) * 100.0f,
                    (2.0f * wind.nearExtentMeters.y / res.y) * 100.0f,
                    (2.0f * wind.nearExtentMeters.z / res.z) * 100.0f);
                var farVoxelCm = new Vector3(
                    (2.0f * wind.farExtentMeters.x / res.x) * 100.0f,
                    (2.0f * wind.farExtentMeters.y / res.y) * 100.0f,
                    (2.0f * wind.farExtentMeters.z / res.z) * 100.0f);

                // 2 cascades x ping-pong (4 x 3D R16G16B16A16_SFloat = 8 B/voxel)
                float vramMb = wind.enableDynamicClipmap
                    ? ((long)res.x * res.y * res.z * 8L * 4L) / (1024.0f * 1024.0f)
                    : 0.0f;

                EditorGUILayout.LabelField("Direction (WS)", $"({dir.x:F2}, {dir.y:F2}, {dir.z:F2})");
                EditorGUILayout.LabelField("Speed / Peak Gust", $"{wind.windSpeed:F2} m/s  (Peak: {peakSpeed:F2} m/s)");
                EditorGUILayout.LabelField("Near Clipmap Voxel", $"{nearVoxelCm.x:F0} x {nearVoxelCm.y:F0} x {nearVoxelCm.z:F0} cm  ({res.x}x{res.y}x{res.z})");
                EditorGUILayout.LabelField("Far Clipmap Voxel", $"{farVoxelCm.x:F0} x {farVoxelCm.y:F0} x {farVoxelCm.z:F0} cm  ({res.x}x{res.y}x{res.z})");
                EditorGUILayout.LabelField("Clipmap 3D VRAM", $"{vramMb:F2} MB  (GlobalSDF Deflection: {(wind.enableGlobalSdfDeflection ? "On" : "Off")})");
                EditorGUILayout.LabelField("Active Local Zones", $"{VividWindSceneRegistry.LocalWindZoneCount} / {VividWindSystem.MaxLocalZones}");
            }
        }

        private void OnSceneGUI()
        {
            var wind = (VividGlobalWind)target;
            if (wind == null)
                return;

            var pos = wind.transform.position;
            var dir = wind.WindDirectionWS;
            float arrowLen = Mathf.Clamp(1.5f + wind.windSpeed * 0.35f, 1.5f, 6.0f);

            using (new Handles.DrawingScope(new Color(0.35f, 0.90f, 1.0f, 0.90f)))
            {
                Handles.ArrowHandleCap(0, pos, Quaternion.LookRotation(dir), arrowLen, EventType.Repaint);
                Handles.Label(pos + dir * (arrowLen + 0.3f), $"Global Wind {wind.windSpeed:F1} m/s");
            }
        }
    }

    [CustomEditor(typeof(VividLocalWindZone))]
    internal sealed class VividLocalWindZoneEditor : UnityEditor.Editor
    {
        private readonly BoxBoundsHandle m_BoxBoundsHandle = new();

        private SerializedProperty m_Mode;
        private SerializedProperty m_Shape;
        private SerializedProperty m_Radius;
        private SerializedProperty m_BoxSize;
        private SerializedProperty m_EdgeFalloff;
        private SerializedProperty m_Strength;
        private SerializedProperty m_PulseMagnitude;
        private SerializedProperty m_PulseFrequency;
        private SerializedProperty m_VortexInwardPull;
        private SerializedProperty m_VortexUpdraft;
        private SerializedProperty m_Turbulence;

        private void OnEnable()
        {
            m_Mode = serializedObject.FindProperty(nameof(VividLocalWindZone.mode));
            m_Shape = serializedObject.FindProperty(nameof(VividLocalWindZone.shape));
            m_Radius = serializedObject.FindProperty(nameof(VividLocalWindZone.radius));
            m_BoxSize = serializedObject.FindProperty(nameof(VividLocalWindZone.boxSize));
            m_EdgeFalloff = serializedObject.FindProperty(nameof(VividLocalWindZone.edgeFalloff));
            m_Strength = serializedObject.FindProperty(nameof(VividLocalWindZone.strength));
            m_PulseMagnitude = serializedObject.FindProperty(nameof(VividLocalWindZone.pulseMagnitude));
            m_PulseFrequency = serializedObject.FindProperty(nameof(VividLocalWindZone.pulseFrequency));
            m_VortexInwardPull = serializedObject.FindProperty(nameof(VividLocalWindZone.vortexInwardPull));
            m_VortexUpdraft = serializedObject.FindProperty(nameof(VividLocalWindZone.vortexUpdraft));
            m_Turbulence = serializedObject.FindProperty(nameof(VividLocalWindZone.turbulence));
        }

        public override void OnInspectorGUI()
        {
            var zone = (VividLocalWindZone)target;
            serializedObject.Update();

            using (new EditorGUI.DisabledScope(true))
                EditorGUILayout.ObjectField("Script", MonoScript.FromMonoBehaviour(zone), typeof(VividLocalWindZone), false);

            EditorGUILayout.PropertyField(m_Mode);
            EditorGUILayout.PropertyField(m_Shape);

            var shape = (VividLocalWindShape)m_Shape.enumValueIndex;
            if (shape == VividLocalWindShape.Box)
                EditorGUILayout.PropertyField(m_BoxSize);
            else
                EditorGUILayout.PropertyField(m_Radius);

            EditorGUILayout.PropertyField(m_EdgeFalloff);
            EditorGUILayout.PropertyField(m_Strength);
            EditorGUILayout.PropertyField(m_PulseMagnitude);
            EditorGUILayout.PropertyField(m_PulseFrequency);

            var mode = (VividLocalWindMode)m_Mode.enumValueIndex;
            if (mode == VividLocalWindMode.Vortex)
            {
                EditorGUILayout.PropertyField(m_VortexInwardPull);
                EditorGUILayout.PropertyField(m_VortexUpdraft);
            }

            EditorGUILayout.PropertyField(m_Turbulence);

            serializedObject.ApplyModifiedProperties();
        }

        private void OnSceneGUI()
        {
            var zone = (VividLocalWindZone)target;
            if (zone == null)
                return;

            Color handleColor = zone.mode switch
            {
                VividLocalWindMode.Vortex => new Color(0.75f, 0.45f, 1.0f, 0.90f),
                VividLocalWindMode.Spherical => new Color(1.0f, 0.65f, 0.25f, 0.90f),
                _ => new Color(0.30f, 0.90f, 0.85f, 0.90f)
            };

            var scale = zone.transform.lossyScale;
            if (zone.shape == VividLocalWindShape.Box)
            {
                var worldSize = zone.GetWorldHalfExtentsMeters() * 2.0f;
                m_BoxBoundsHandle.center = Vector3.zero;
                m_BoxBoundsHandle.size = worldSize;
                m_BoxBoundsHandle.SetColor(handleColor);

                var handleMatrix = Matrix4x4.TRS(zone.transform.position, zone.transform.rotation, Vector3.one);
                using (new Handles.DrawingScope(handleColor, handleMatrix))
                {
                    EditorGUI.BeginChangeCheck();
                    m_BoxBoundsHandle.DrawHandle();
                    if (EditorGUI.EndChangeCheck())
                    {
                        Undo.RecordObjects(new Object[] { zone, zone.transform }, "Resize Box Wind Zone");
                        zone.boxSize = new Vector3(
                            Mathf.Max(0.2f, m_BoxBoundsHandle.size.x / Mathf.Max(Mathf.Abs(scale.x), 1e-4f)),
                            Mathf.Max(0.2f, m_BoxBoundsHandle.size.y / Mathf.Max(Mathf.Abs(scale.y), 1e-4f)),
                            Mathf.Max(0.2f, m_BoxBoundsHandle.size.z / Mathf.Max(Mathf.Abs(scale.z), 1e-4f)));
                        if (m_BoxBoundsHandle.center.sqrMagnitude > 1e-10f)
                            zone.transform.position += zone.transform.rotation * m_BoxBoundsHandle.center;
                        EditorUtility.SetDirty(zone);
                    }
                }
            }
            else
            {
                float maxScale = Mathf.Max(Mathf.Abs(scale.x), Mathf.Max(Mathf.Abs(scale.y), Mathf.Abs(scale.z)));
                float invMaxScale = 1.0f / Mathf.Max(maxScale, 1e-4f);
                Handles.color = handleColor;
                EditorGUI.BeginChangeCheck();
                float newRadius = Handles.RadiusHandle(zone.transform.rotation, zone.transform.position, zone.GetWorldRadiusMeters());
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(zone, "Resize Sphere Wind Zone");
                    zone.radius = Mathf.Max(0.2f, newRadius * invMaxScale);
                    EditorUtility.SetDirty(zone);
                }
            }

            // Mode direction/vortex preview
            using (new Handles.DrawingScope(handleColor))
            {
                if (zone.mode == VividLocalWindMode.Directional)
                {
                    float len = Mathf.Clamp(1.0f + Mathf.Abs(zone.strength) * 0.25f, 1.0f, 4.5f);
                    var dir = zone.strength >= 0.0f ? zone.transform.forward : -zone.transform.forward;
                    Handles.ArrowHandleCap(0, zone.transform.position, Quaternion.LookRotation(dir), len, EventType.Repaint);
                }
                else if (zone.mode == VividLocalWindMode.Vortex)
                {
                    Handles.DrawWireDisc(zone.transform.position, zone.transform.up, zone.GetWorldRadiusMeters() * 0.5f);
                    Handles.ArrowHandleCap(0, zone.transform.position, Quaternion.LookRotation(zone.transform.up), 1.5f, EventType.Repaint);
                }
            }
        }
    }
}
