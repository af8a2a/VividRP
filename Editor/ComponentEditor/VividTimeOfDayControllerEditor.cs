using UnityEditor;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor
{
    [CustomEditor(typeof(VividTimeOfDayController), editorForChildClasses: true)]
    public class VividTimeOfDayControllerEditor : UnityEditor.Editor
    {
        private const string CreateMenuPath = "GameObject/Light/VividRP Time Of Day Controller";

        [MenuItem(CreateMenuPath, priority = 10)]
        private static void CreateTimeOfDayController(MenuCommand menuCommand)
        {
            var gameObject = new GameObject("Vivid Time Of Day Controller");
            GameObjectUtility.SetParentAndAlign(gameObject, menuCommand.context as GameObject);
            gameObject.AddComponent<VividTimeOfDayController>();
            Undo.RegisterCreatedObjectUndo(gameObject, "Create Vivid Time Of Day Controller");
            Selection.activeGameObject = gameObject;
        }

        public override void OnInspectorGUI()
        {
            var tod = (VividTimeOfDayController)target;

            float wrapped = Mathf.Repeat(tod.timeOfDay, 24f);
            int hours = Mathf.FloorToInt(wrapped);
            int minutes = Mathf.FloorToInt((wrapped - hours) * 60f);

            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"{tod.GetType().Name}  —  {hours:00}:{minutes:00}", EditorStyles.boldLabel);

                EditorGUI.BeginChangeCheck();
                float newTime = EditorGUILayout.Slider("Time (Hours)", tod.timeOfDay, 0f, 24f);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(tod, "Change Time Of Day");
                    tod.SetTimeOfDay(newTime);
                    EditorUtility.SetDirty(tod);
                    SceneView.RepaintAll();
                }

                EditorGUILayout.Space(2f);
                using (new EditorGUILayout.HorizontalScope())
                {
                    DrawPresetButton(tod, "Dawn 06:30", 6.5f);
                    DrawPresetButton(tod, "Morning 09:30", 9.5f);
                    DrawPresetButton(tod, "Noon 13:00", 13.0f);
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    DrawPresetButton(tod, "Golden 17:15", 17.25f);
                    DrawPresetButton(tod, "Dusk 18:45", 18.75f);
                    DrawPresetButton(tod, "Night 23:00", 23.0f);
                }

                var st = tod.CurrentState;
                EditorGUILayout.Space(4f);
                EditorGUILayout.LabelField(
                    $"Sun: elev {st.sunElevationDeg:F1}° | azim {st.sunAzimuthDeg:F0}° | {st.sunLux:N0} lux   •   Moon: elev {st.moonElevationDeg:F1}° | {st.moonLux:F1} lux",
                    EditorStyles.miniLabel);
                EditorGUILayout.LabelField(
                    $"PP: ExpComp {st.exposureCompensation:+0.00;-0.00} EV | MinEV {st.minEV100:F1} | Fusion HL {st.highlightContrastScale:F2} / SH {st.shadowContrastScale:F2} | Bloom {st.bloomIntensity:F2}",
                    EditorStyles.miniLabel);
                EditorGUILayout.LabelField(
                    $"Night Lights: {st.nightLightFactor * 100f:F0}% ({st.activeSceneLightCount} / {tod.TotalManagedSceneLightCount} active)   •   Turn-on {tod.lightTurnOnSunElevation:F0}° → Full {tod.lightFullOnSunElevation:F0}°",
                    EditorStyles.miniLabel);
            }

            EditorGUILayout.Space(4f);
            DrawDefaultInspector();

            EditorGUILayout.Space(6f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button("Apply Now"))
                {
                    tod.RefreshSceneLightRoots();
                    SceneView.RepaintAll();
                }

                if (GUILayout.Button("Reset Default Keyframes"))
                {
                    Undo.RecordObject(tod, "Reset Time Of Day Keyframes");
                    tod.ResetDefaultKeyframes();
                    EditorUtility.SetDirty(tod);
                    SceneView.RepaintAll();
                }
            }

            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(tod.sceneLightRoots == null || tod.sceneLightRoots.Length == 0))
                {
                    if (GUILayout.Button("Collect Lights From Roots"))
                    {
                        Undo.RecordObject(tod, "Collect Scene Lights From Roots");
                        int added = tod.CollectSceneLightsFromRoots(replaceExisting: false);
                        EditorUtility.SetDirty(tod);
                        Debug.Log($"[VividRP] Collected {added} new scene light(s) into {tod.name}.managedLights (total: {tod.managedLights.Length}).", tod);
                        SceneView.RepaintAll();
                    }
                }

                using (new EditorGUI.DisabledScope(tod.TotalManagedSceneLightCount == 0))
                {
                    if (GUILayout.Button("Restore Lights To Night Intensity"))
                    {
                        tod.RestoreManagedLightsToNightIntensity();
                        SceneView.RepaintAll();
                    }
                }
            }

            if (GUILayout.Button("Save Current Keyframes As Profile Asset..."))
            {
                SaveKeyframesToProfileAsset(tod);
            }
        }

        private static void DrawPresetButton(VividTimeOfDayController tod, string label, float hour)
        {
            if (GUILayout.Button(label))
            {
                Undo.RecordObject(tod, $"Set Time Of Day {label}");
                tod.SetTimeOfDay(hour);
                EditorUtility.SetDirty(tod);
                SceneView.RepaintAll();
            }
        }

        private static void SaveKeyframesToProfileAsset(VividTimeOfDayController tod)
        {
            string path = EditorUtility.SaveFilePanelInProject(
                "Save Vivid Time Of Day Profile",
                $"{tod.gameObject.name}_TODProfile",
                "asset",
                "Choose a location for the VividTimeOfDayProfile asset.");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            VividTimeOfDayKeyframe[] source = tod.GetActiveKeyframes();
            var cloned = new VividTimeOfDayKeyframe[source.Length];
            System.Array.Copy(source, cloned, source.Length);

            var asset = ScriptableObject.CreateInstance<VividTimeOfDayProfile>();
            asset.keyframes = cloned;
            AssetDatabase.CreateAsset(asset, path);
            AssetDatabase.SaveAssets();

            Undo.RecordObject(tod, "Assign Saved Time Of Day Profile");
            tod.profile = asset;
            EditorUtility.SetDirty(tod);
            EditorGUIUtility.PingObject(asset);
        }
    }
}
