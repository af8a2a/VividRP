using UnityEditor;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor
{
    [CustomEditor(typeof(VividSkyAtmosphere))]
    internal sealed class VividSkyAtmosphereEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var atmos = (VividSkyAtmosphere)target;
            var countInScene = VividEnvironmentSceneRegistry.CountActiveInSameScene(atmos);
            if (countInScene > 1)
            {
                EditorGUILayout.HelpBox(
                    $"There are {countInScene} active VividSkyAtmosphere components in this scene. Only the highest-priority component (priority={atmos.priority}) will be rendered.",
                    MessageType.Warning);
            }

            base.OnInspectorGUI();

            EditorGUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                var setup = atmos.BuildSetup();
                EditorGUILayout.LabelField("Physical Summary (UE 5.7.4)", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("Planet Radius", $"{setup.bottomRadiusKm:F1} km  (Top: {setup.topRadiusKm:F1} km)");
                EditorGUILayout.LabelField("Planet Center", $"{setup.PlanetCenterMeters.x:F0}, {setup.PlanetCenterMeters.y:F0}, {setup.PlanetCenterMeters.z:F0} m");
                var tz = setup.GetTransmittanceAtGroundLevel(Vector3.up);
                EditorGUILayout.LabelField("Zenith Transmittance", $"R={tz.r:F3}  G={tz.g:F3}  B={tz.b:F3}");
            }

            var hasSkyLight = VividEnvironmentSceneRegistry.ResolveSkyLight(null) != null;
            if (!hasSkyLight)
            {
                EditorGUILayout.Space(4);
                EditorGUILayout.HelpBox(
                    "No VividSkyLight found in scene. SkyAtmosphere will use default CapturedScene IBL, or add a VividSkyLight for explicit intensity/resolution/lower-hemisphere control.",
                    MessageType.Info);
                if (GUILayout.Button("Create Companion VividSkyLight"))
                {
                    var go = new GameObject("Vivid Sky Light");
                    Undo.RegisterCreatedObjectUndo(go, "Create Vivid Sky Light");
                    go.AddComponent<VividSkyLight>();
                    Selection.activeGameObject = go;
                }
            }
        }
    }

    [CustomEditor(typeof(VividSkyLight))]
    internal sealed class VividSkyLightEditor : UnityEditor.Editor
    {
        private SerializedProperty m_Priority;
        private SerializedProperty m_SourceType;
        private SerializedProperty m_Cubemap;
        private SerializedProperty m_SourceCubemapAngleDeg;
        private SerializedProperty m_RenderCubemapAsSkyBackground;
        private SerializedProperty m_Intensity;
        private SerializedProperty m_LightColor;
        private SerializedProperty m_VolumetricScatteringIntensity;
        private SerializedProperty m_RealTimeCapture;
        private SerializedProperty m_CubemapResolution;
        private SerializedProperty m_LowerHemisphereIsSolidColor;
        private SerializedProperty m_LowerHemisphereColor;
        private SerializedProperty m_SpecularQuality;

        private void OnEnable()
        {
            m_Priority = serializedObject.FindProperty("priority");
            m_SourceType = serializedObject.FindProperty("sourceType");
            m_Cubemap = serializedObject.FindProperty("cubemap");
            m_SourceCubemapAngleDeg = serializedObject.FindProperty("sourceCubemapAngleDeg");
            m_RenderCubemapAsSkyBackground = serializedObject.FindProperty("renderCubemapAsSkyBackground");
            m_Intensity = serializedObject.FindProperty("intensity");
            m_LightColor = serializedObject.FindProperty("lightColor");
            m_VolumetricScatteringIntensity = serializedObject.FindProperty("volumetricScatteringIntensity");
            m_RealTimeCapture = serializedObject.FindProperty("realTimeCapture");
            m_CubemapResolution = serializedObject.FindProperty("cubemapResolution");
            m_LowerHemisphereIsSolidColor = serializedObject.FindProperty("lowerHemisphereIsSolidColor");
            m_LowerHemisphereColor = serializedObject.FindProperty("lowerHemisphereColor");
            m_SpecularQuality = serializedObject.FindProperty("specularQuality");
        }

        public override void OnInspectorGUI()
        {
            var skyLight = (VividSkyLight)target;
            var countInScene = VividEnvironmentSceneRegistry.CountActiveInSameScene(skyLight);
            if (countInScene > 1)
            {
                EditorGUILayout.HelpBox(
                    $"There are {countInScene} active VividSkyLight components in this scene. Only the highest-priority component will drive IBL/SH.",
                    MessageType.Warning);
            }

            serializedObject.Update();

            EditorGUILayout.PropertyField(m_Priority);
            EditorGUILayout.PropertyField(m_SourceType);

            var isSpecified = (VividSkyLightSourceType)m_SourceType.enumValueIndex == VividSkyLightSourceType.SpecifiedCubemap;
            if (isSpecified)
            {
                EditorGUILayout.PropertyField(m_Cubemap);
                EditorGUILayout.PropertyField(m_SourceCubemapAngleDeg);
                EditorGUILayout.PropertyField(m_RenderCubemapAsSkyBackground);
            }
            else
            {
                if (VividEnvironmentSceneRegistry.ResolveSkyAtmosphere(null) == null)
                {
                    EditorGUILayout.HelpBox(
                        "CapturedScene mode captures VividSkyAtmosphere (without sun disk). Add a VividSkyAtmosphere component or switch Source Type to SpecifiedCubemap.",
                        MessageType.Info);
                }

                EditorGUILayout.PropertyField(m_RealTimeCapture);
                EditorGUILayout.PropertyField(m_CubemapResolution);
                EditorGUILayout.PropertyField(m_LowerHemisphereIsSolidColor);
                if (m_LowerHemisphereIsSolidColor.boolValue)
                    EditorGUILayout.PropertyField(m_LowerHemisphereColor);
            }

            EditorGUILayout.PropertyField(m_Intensity);
            EditorGUILayout.PropertyField(m_LightColor);
            EditorGUILayout.PropertyField(m_VolumetricScatteringIntensity);
            EditorGUILayout.PropertyField(m_SpecularQuality);

            serializedObject.ApplyModifiedProperties();

            if (!isSpecified)
            {
                EditorGUILayout.Space(6);
                if (GUILayout.Button("Recapture SkyLight Now"))
                {
                    skyLight.Recapture();
                    SkyManager.RequestUpdate();
                    SceneView.RepaintAll();
                }
            }
        }
    }

    [CustomEditor(typeof(VividExponentialHeightFog))]
    internal sealed class VividExponentialHeightFogEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var fog = (VividExponentialHeightFog)target;
            var countInScene = VividEnvironmentSceneRegistry.CountActiveInSameScene(fog);
            if (countInScene > 1)
            {
                EditorGUILayout.HelpBox(
                    $"There are {countInScene} active VividExponentialHeightFog components in this scene. Only the highest-priority component will be rendered.",
                    MessageType.Warning);
            }

            base.OnInspectorGUI();

            EditorGUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Unity Meter Conversion Summary", EditorStyles.boldLabel);
                var halfHeightMeters = 1.0f / Mathf.Max(fog.PrimaryHeightFalloffPerMeter, 1e-5f);
                EditorGUILayout.LabelField("Primary Density", $"{fog.PrimaryDensityPerMeter:F5} / m  (Base Y = {fog.PrimaryHeightMeters:F1} m)");
                EditorGUILayout.LabelField("Half-Density Altitude", $"{halfHeightMeters:F1} m above Base Y");
                if (fog.enableVolumetricFog)
                {
                    EditorGUILayout.LabelField(
                        "Volumetric Froxel Range",
                        $"{fog.volumetricFogStartDistanceMeters:F1} .. {fog.volumetricFogViewDistanceMeters:F1} m  (PixelSize={fog.gridPixelSize}, Z={fog.gridSizeZ})");
                }
            }
        }
    }

    [CustomEditor(typeof(VividLocalFogVolume))]
    internal sealed class VividLocalFogVolumeEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var lfv = (VividLocalFogVolume)target;
            base.OnInspectorGUI();

            EditorGUILayout.Space(6);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Local Fog Volume Summary", EditorStyles.boldLabel);
                EditorGUILayout.LabelField("World Sphere Radius", $"{lfv.GetUniformScaleMeters():F2} m  (Base = {VividLocalFogVolume.BaseVolumeRadiusMeters:F1} m * maxScale)");
                EditorGUILayout.LabelField("Dual-Path Mode", "Voxelized in VolumetricFog near-field; analytical in HeightFog far-field.");
            }
        }

        private void OnSceneGUI()
        {
            var lfv = (VividLocalFogVolume)target;
            if (lfv == null)
                return;

            var center = lfv.transform.position;
            var currentRadius = lfv.GetUniformScaleMeters();

            Handles.color = new Color(0.45f, 0.85f, 1.0f, 0.8f);
            EditorGUI.BeginChangeCheck();
            var newRadius = Handles.RadiusHandle(lfv.transform.rotation, center, currentRadius);
            if (EditorGUI.EndChangeCheck())
            {
                Undo.RecordObject(lfv.transform, "Resize Local Fog Volume");
                var uniformScale = Mathf.Max(0.01f, newRadius / VividLocalFogVolume.BaseVolumeRadiusMeters);
                lfv.transform.localScale = Vector3.one * uniformScale;
            }
        }
    }
}
