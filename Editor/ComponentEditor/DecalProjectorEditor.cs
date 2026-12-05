using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.SceneManagement;
using VividRP.Runtime;
using VividRP.Runtime.SubSystem.Decal;

namespace VividRP.Editor
{
    [CustomEditor(typeof(DecalProjector))]
    [CanEditMultipleObjects]
    internal sealed class DecalProjectorEditor : UnityEditor.Editor
    {
        private const string k_PrefMaterialExpanded = "VividRP.DecalProjectorEditor.MaterialExpanded";

        private static readonly GUIContent s_MaterialContent = new(
            "Material",
            "Shared VividDecalMaterial asset controlling maps, blend mode, channel write mask, and attenuation.");

        private static readonly GUIContent s_DrawOrderContent = new(
            "Draw Order",
            "Sorting priority for overlapping decals. Higher values render on top of lower values.");

        private static readonly GUIContent s_TintColorContent = new(
            "Tint Color",
            "Per-instance RGB tint multiplied with the assigned VividDecalMaterial Base Color.");

        private static readonly GUIContent s_OpacityContent = new(
            "Opacity",
            "Per-instance opacity multiplier (0 = invisible, 1 = full material opacity).");

        private static readonly GUIContent s_OverrideLayerMaskContent = new(
            "Override Layer Mask",
            "When enabled, overrides the material's Default Layer Mask for this projector instance.");

        private static readonly GUIContent s_DecalLayerMaskContent = new(
            "Decal Layer Mask",
            "8-bit layer mask controlling which surfaces receive this decal.");

        private SerializedProperty m_BoundProxy;
        private SerializedProperty m_Material;
        private SerializedProperty m_DrawOrder;
        private SerializedProperty m_TintColor;
        private SerializedProperty m_Opacity;
        private SerializedProperty m_OverrideLayerMask;
        private SerializedProperty m_DecalLayerMask;

        private SerializedBoundProxyShape m_SerializedShape;
        private UnityEditor.Editor m_CachedMaterialEditor;
        private bool m_MaterialExpanded;
        private readonly List<Object> m_MaterialTargetsScratch = new(4);

        private void OnEnable()
        {
            m_BoundProxy = serializedObject.FindProperty("m_BoundProxy");
            m_Material = serializedObject.FindProperty("m_Material");
            m_DrawOrder = serializedObject.FindProperty("m_DrawOrder");
            m_TintColor = serializedObject.FindProperty("m_TintColor");
            m_Opacity = serializedObject.FindProperty("m_Opacity");
            m_OverrideLayerMask = serializedObject.FindProperty("m_OverrideLayerMask");
            m_DecalLayerMask = serializedObject.FindProperty("m_DecalLayerMask");

            m_SerializedShape = new SerializedBoundProxyShape(m_BoundProxy);
            m_MaterialExpanded = SessionState.GetBool(k_PrefMaterialExpanded, true);
        }

        private void OnDisable()
        {
            DestroyCachedMaterialEditor();
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUI.BeginChangeCheck();

            EditorGUILayout.LabelField("Projection", EditorStyles.boldLabel);
            BoundProxyEditorUtility.DrawInspector(m_SerializedShape, showCenter: false);

            EditorGUILayout.Space(4.0f);
            EditorGUILayout.LabelField("Decal Instance", EditorStyles.boldLabel);
            DrawMaterialSlotWithQuickActions();
            EditorGUILayout.PropertyField(m_DrawOrder, s_DrawOrderContent);
            EditorGUILayout.PropertyField(m_TintColor, s_TintColorContent);
            EditorGUILayout.PropertyField(m_Opacity, s_OpacityContent);
            EditorGUILayout.PropertyField(m_OverrideLayerMask, s_OverrideLayerMaskContent);
            if (m_OverrideLayerMask.boolValue || m_OverrideLayerMask.hasMultipleDifferentValues)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    VividDecalMaterialEditor.DrawByteLayerMaskField(m_DecalLayerMask, s_DecalLayerMaskContent);
                }
            }

            if (EditorGUI.EndChangeCheck())
            {
                serializedObject.ApplyModifiedProperties();
                SceneView.RepaintAll();
                InternalEditorUtility.RepaintAllViews();
            }
            else
            {
                serializedObject.ApplyModifiedProperties();
            }

            DrawEmbeddedMaterialInspector();
        }

        private void DrawMaterialSlotWithQuickActions()
        {
            bool hasSingleMaterial = !m_Material.hasMultipleDifferentValues && m_Material.objectReferenceValue != null;

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.PropertyField(m_Material, s_MaterialContent);

                if (GUILayout.Button(new GUIContent("New", "Create and assign a new VividDecalMaterial asset."), EditorStyles.miniButton, GUILayout.Width(42.0f)))
                {
                    CreateAndAssignDecalMaterial(cloneSource: null);
                    GUIUtility.ExitGUI();
                }

                if (hasSingleMaterial
                    && GUILayout.Button(new GUIContent("Clone", "Duplicate the assigned VividDecalMaterial asset for this projector."), EditorStyles.miniButton, GUILayout.Width(48.0f)))
                {
                    CreateAndAssignDecalMaterial(cloneSource: m_Material.objectReferenceValue as VividDecalMaterial);
                    GUIUtility.ExitGUI();
                }
            }
        }

        private void DrawEmbeddedMaterialInspector()
        {
            CollectSelectedMaterials(m_MaterialTargetsScratch);

            EditorGUILayout.Space(8.0f);

            if (m_MaterialTargetsScratch.Count == 0)
            {
                DestroyCachedMaterialEditor();
                EditorGUILayout.HelpBox(
                    "No VividDecalMaterial assigned. Create or assign a material to configure surface maps, blend mode, and attenuation below.",
                    MessageType.Info);
                return;
            }

            Object[] materialArray = m_MaterialTargetsScratch.ToArray();
            CreateCachedEditor(materialArray, typeof(VividDecalMaterialEditor), ref m_CachedMaterialEditor);
            if (m_CachedMaterialEditor == null)
                return;

            // Unity MaterialInspector-style full-width collapsible header bar
            bool nextExpanded = EditorGUILayout.InspectorTitlebar(m_MaterialExpanded, materialArray, expandable: true);
            if (nextExpanded != m_MaterialExpanded)
            {
                m_MaterialExpanded = nextExpanded;
                SessionState.SetBool(k_PrefMaterialExpanded, nextExpanded);
            }

            if (!m_MaterialExpanded)
                return;

            bool isNotEditable = false;
            for (int i = 0; i < materialArray.Length; ++i)
            {
                if ((materialArray[i].hideFlags & HideFlags.NotEditable) != 0)
                {
                    isNotEditable = true;
                    break;
                }
            }

            using (new EditorGUI.DisabledScope(isNotEditable))
            {
                using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
                {
                    m_CachedMaterialEditor.OnInspectorGUI();
                }
            }
        }

        private void CollectSelectedMaterials(List<Object> results)
        {
            results.Clear();
            for (int i = 0; i < targets.Length; ++i)
            {
                if (targets[i] is not DecalProjector projector || projector.Material == null)
                    continue;

                if (!results.Contains(projector.Material))
                    results.Add(projector.Material);
            }
        }

        private void CreateAndAssignDecalMaterial(VividDecalMaterial cloneSource)
        {
            string defaultDir = ResolveDefaultMaterialDirectory(cloneSource);
            string baseName = cloneSource != null
                ? cloneSource.name + "_Copy"
                : (target != null ? "Mat_" + target.name : "NewDecalMaterial");

            string savePath = EditorUtility.SaveFilePanelInProject(
                cloneSource != null ? "Clone Vivid Decal Material" : "Create Vivid Decal Material",
                baseName,
                "asset",
                "Choose a location for the VividDecalMaterial asset.",
                defaultDir);

            if (string.IsNullOrEmpty(savePath))
                return;

            VividDecalMaterial newMat = cloneSource != null
                ? Instantiate(cloneSource)
                : CreateInstance<VividDecalMaterial>();
            newMat.name = Path.GetFileNameWithoutExtension(savePath);

            AssetDatabase.CreateAsset(newMat, savePath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            serializedObject.Update();
            m_Material.objectReferenceValue = newMat;
            serializedObject.ApplyModifiedProperties();

            EditorGUIUtility.PingObject(newMat);
            SceneView.RepaintAll();
            InternalEditorUtility.RepaintAllViews();
        }

        private string ResolveDefaultMaterialDirectory(VividDecalMaterial cloneSource)
        {
            if (cloneSource != null)
            {
                string sourcePath = AssetDatabase.GetAssetPath(cloneSource);
                if (!string.IsNullOrEmpty(sourcePath))
                {
                    string dir = Path.GetDirectoryName(sourcePath);
                    if (!string.IsNullOrEmpty(dir))
                        return dir.Replace('\\', '/');
                }
            }

            if (target is DecalProjector projector)
            {
                Scene scene = projector.gameObject.scene;
                if (scene.IsValid() && !string.IsNullOrEmpty(scene.path))
                {
                    string dir = Path.GetDirectoryName(scene.path);
                    if (!string.IsNullOrEmpty(dir))
                        return dir.Replace('\\', '/');
                }
            }

            return "Assets";
        }

        private void DestroyCachedMaterialEditor()
        {
            if (m_CachedMaterialEditor != null)
            {
                DestroyImmediate(m_CachedMaterialEditor);
                m_CachedMaterialEditor = null;
            }
        }

        private void OnSceneGUI()
        {
            var projector = (DecalProjector)target;
            if (projector == null)
                return;

            var so = new SerializedObject(target);
            var shapeProp = so.FindProperty("m_BoundProxy");
            var shape = new SerializedBoundProxyShape(shapeProp);

            BoundProxyEditorUtility.DrawSceneHandles(
                so,
                shape,
                projector.transform,
                undoLabel: "Edit Decal Projector Bounds");
        }
    }
}
