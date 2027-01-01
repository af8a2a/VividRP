using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;

namespace VividRP.Samples.MaterialLookDev.Editor
{
    [CustomEditor(typeof(MaterialLookDev))]
    public sealed class MaterialLookDevEditor : UnityEditor.Editor
    {
        private const string ScenePath = "Packages/com.vivid.render-pipelines/Samples/MaterialLookDev/MaterialLookDev.unity";
        private static readonly string[] Environments = { "Daylight", "Overcast", "Interior", "Threshold" };
        private bool editStage;

        [MenuItem("VividRP/LookDev/Open Material LookDev")]
        private static void OpenStage()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
                return;
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;
            var scene = EditorSceneManager.OpenScene(ScenePath);
            foreach (var root in scene.GetRootGameObjects())
            {
                if (root.TryGetComponent<MaterialLookDev>(out _))
                    Selection.activeGameObject = root;
            }
        }

        public override void OnInspectorGUI()
        {
            var rig = (MaterialLookDev)target;
            serializedObject.Update();
            var environment = serializedObject.FindProperty("environment");
            environment.enumValueIndex = GUILayout.Toolbar(environment.enumValueIndex, Environments, GUILayout.Height(25));
            Field("view");
            Field("showReferences");
            using (new EditorGUI.DisabledScope(rig.showReferences || rig.view == MaterialLookDev.View.Materials || rig.view == MaterialLookDev.View.Calibration))
                Field("focusOnReceiver");
            if (rig.view == MaterialLookDev.View.Walkthrough)
            {
                Field("travel");
                Field("playWalkthrough");
                Field("duration");
                if (Application.isPlaying && GUILayout.Button("Replay from terrace"))
                {
                    serializedObject.FindProperty("travel").floatValue = 0f;
                    serializedObject.FindProperty("playWalkthrough").boolValue = true;
                }
            }

            Field("metering");
            if (rig.metering == MaterialLookDev.Metering.Locked)
                Field("lockedEV100");
            Field("compensation");
            Field("balancePerEnvironment");
            if (!rig.balancePerEnvironment)
                Field("temperature");
            Field("tint");
            Field("toneMapping");
            Field("indirectDiffuse");
            using (new EditorGUI.DisabledScope(!rig.indirectDiffuse))
            {
                Field("reflections");
                Field("nearOcclusion");
                using (new EditorGUI.DisabledScope(!rig.nearOcclusion))
                {
                    Field("geometryContacts");
                    Field("screenSpaceContactRadius");
                }
            }
            Field("shadows");
            using (new EditorGUI.DisabledScope(!rig.shadows))
                Field("softShadows");

            EditorGUILayout.Space();
            editStage = EditorGUILayout.Foldout(editStage, "Light rigs and camera framing", true);
            if (editStage)
            {
                Field("stageCamera");
                Field("samples");
                Field("referenceKit");
                Field("ceramics");
                Field("stillLife");
                Field("daylight");
                Field("overcast");
                Field("interior");
                Field("threshold");
                Field("receiver");
                Field("materials");
                Field("calibration");
                Field("detail");
                Field("terrace");
            }
            if (serializedObject.ApplyModifiedProperties())
                rig.Apply();

            var pipeline = GraphicsSettings.currentRenderPipeline as VividRenderPipelineAsset;
            if (!rig.IsConfigured)
                EditorGUILayout.HelpBox("Assign a stage camera and all four lighting groups.", MessageType.Error);
            else if (!pipeline || QualitySettings.activeColorSpace != ColorSpace.Linear || pipeline.SupportProbeVolume || !pipeline.EnableGPUDriven)
                EditorGUILayout.HelpBox("Use VividRP with Linear color, GPU Driven and Realtime GI for the pavilion and its surface cache.", MessageType.Warning);
            else
            {
                string meter = rig.metering == MaterialLookDev.Metering.Histogram ? "Histogram" : $"EV100 {rig.ManualEV100:0.00}";
                EditorGUILayout.HelpBox($"{meter}   /   WB {rig.WhiteBalanceOffset:+0;-0;0}   /   {rig.toneMapping}\nLinear   /   {pipeline.ColorGradingSpace} grading   /   {pipeline.GlobalIlluminationMode}", MessageType.Info);
            }
            using (new EditorGUI.DisabledScope(!rig.IsConfigured || !rig.isActiveAndEnabled || EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("Export four lighting presets (1920 × 1080)"))
                {
                    string folder = EditorUtility.OpenFolderPanel("Export lighting comparison", "", "");
                    if (!string.IsNullOrEmpty(folder))
                        MaterialLookDevCapture.Export(rig, folder);
                }
            }
        }

        private void Field(string name) => EditorGUILayout.PropertyField(serializedObject.FindProperty(name), true);
    }
}
