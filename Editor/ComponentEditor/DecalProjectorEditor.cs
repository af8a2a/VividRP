using UnityEditor;
using UnityEngine;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven.VirtualTexture;
using VividRP.Runtime.SubSystem.Decal;

namespace VividRP.Editor
{
    [CustomEditor(typeof(DecalProjector))]
    [CanEditMultipleObjects]
    internal sealed class DecalProjectorEditor : UnityEditor.Editor
    {
        private const float k_SelectedGizmoMinLod = 0.1f;
        private const float k_DetailedGizmoMinLod = 0.5f;
        private const float k_ProjectionArrowScale = 0.25f;
        private const float k_ProjectionPlaneLineThickness = 3.0f;

        private static readonly Color s_GizmoColor = new(0.1f, 0.1f, 0.1f, 0.01f);

        private SerializedProperty m_BoundProxy;
        private SerializedProperty m_BlendDistance;
        private SerializedProperty m_Material;
        private SerializedProperty m_Opacity;
        private SerializedProperty m_DepthFade;
        private SerializedProperty m_OverrideLayerMask;
        private SerializedProperty m_DecalLayerMask;
        private SerializedProperty m_VirtualTextureAsset;
        private SerializedProperty m_DrawOrder;
        private SerializedProperty m_BaseColorTexture;
        private SerializedProperty m_NormalTexture;
        private SerializedProperty m_MetallicTexture;
        private SerializedProperty m_RoughnessTexture;
        private SerializedProperty m_BaseColor;
        private SerializedProperty m_Metallic;
        private SerializedProperty m_Roughness;

        private SerializedBoundProxyShape m_SerializedShape;
        private bool m_ShowLegacyInlineMaterial;

        private void OnEnable()
        {
            m_BoundProxy = serializedObject.FindProperty("m_BoundProxy");
            m_BlendDistance = serializedObject.FindProperty("m_BlendDistance");
            m_Material = serializedObject.FindProperty("m_Material");
            m_Opacity = serializedObject.FindProperty("m_Opacity");
            m_DepthFade = serializedObject.FindProperty("m_DepthFade");
            m_OverrideLayerMask = serializedObject.FindProperty("m_OverrideLayerMask");
            m_DecalLayerMask = serializedObject.FindProperty("m_DecalLayerMask");
            m_VirtualTextureAsset = serializedObject.FindProperty("m_VirtualTextureAsset");
            m_DrawOrder = serializedObject.FindProperty("m_DrawOrder");
            m_BaseColorTexture = serializedObject.FindProperty("m_BaseColorTexture");
            m_NormalTexture = serializedObject.FindProperty("m_NormalTexture");
            m_MetallicTexture = serializedObject.FindProperty("m_MetallicTexture");
            m_RoughnessTexture = serializedObject.FindProperty("m_RoughnessTexture");
            m_BaseColor = serializedObject.FindProperty("m_BaseColor");
            m_Metallic = serializedObject.FindProperty("m_Metallic");
            m_Roughness = serializedObject.FindProperty("m_Roughness");

            m_SerializedShape = new SerializedBoundProxyShape(m_BoundProxy);
            m_ShowLegacyInlineMaterial = m_Material != null && m_Material.objectReferenceValue == null;
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.LabelField("Projection", EditorStyles.boldLabel);
            BoundProxyEditorUtility.DrawInspector(m_SerializedShape, showCenter: false);
            EditorGUILayout.PropertyField(m_BlendDistance);

            EditorGUILayout.PropertyField(m_Material);
            EditorGUILayout.PropertyField(m_DrawOrder);
            EditorGUILayout.PropertyField(m_Opacity);
            EditorGUILayout.PropertyField(m_DepthFade);
            EditorGUILayout.PropertyField(m_OverrideLayerMask);
            if (m_OverrideLayerMask.boolValue || m_OverrideLayerMask.hasMultipleDifferentValues)
            {
                using (new EditorGUI.IndentLevelScope())
                {
                    EditorGUILayout.PropertyField(m_DecalLayerMask);
                }
            }

            EditorGUILayout.Space();
            bool hasMaterialAsset = !m_Material.hasMultipleDifferentValues && m_Material.objectReferenceValue != null;
            if (!hasMaterialAsset)
            {
                EditorGUILayout.LabelField("Legacy Inline Material (Fallback when Material is null)", EditorStyles.boldLabel);
                DrawLegacyInlineFields();
            }
            else
            {
                m_ShowLegacyInlineMaterial = EditorGUILayout.Foldout(
                    m_ShowLegacyInlineMaterial,
                    "Legacy Inline Material (Fallback when Material is null)",
                    true);
                if (m_ShowLegacyInlineMaterial)
                {
                    using (new EditorGUI.IndentLevelScope())
                    {
                        DrawLegacyInlineFields();
                    }
                }
            }

            serializedObject.ApplyModifiedProperties();
        }

        private void DrawLegacyInlineFields()
        {
            EditorGUILayout.PropertyField(m_BaseColor);
            EditorGUILayout.PropertyField(m_BaseColorTexture);
            EditorGUILayout.PropertyField(m_NormalTexture);
            EditorGUILayout.PropertyField(m_Metallic);
            EditorGUILayout.PropertyField(m_MetallicTexture);
            EditorGUILayout.PropertyField(m_Roughness);
            EditorGUILayout.PropertyField(m_RoughnessTexture);
            if (m_VirtualTextureAsset.objectReferenceValue != null || m_VirtualTextureAsset.hasMultipleDifferentValues)
            {
                EditorGUILayout.PropertyField(
                    m_VirtualTextureAsset,
                    new GUIContent(
                        "Virtual Texture Asset (Deprecated)",
                        "Deprecated Terrain RVT decal asset retained for backward compatibility."));
                DrawVirtualTextureAssetValidation();
            }
        }

        private void DrawVirtualTextureAssetValidation()
        {
            if (m_VirtualTextureAsset.hasMultipleDifferentValues
                || m_VirtualTextureAsset.objectReferenceValue is not VividVirtualTextureAsset asset)
            {
                return;
            }

            string assetPath = AssetDatabase.GetAssetPath(asset);
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.TextField("Resolved VVT Asset", assetPath);
                EditorGUILayout.TextField("BaseColor Source", asset.SourceTexturePath);
            }

            if (VirtualTextureGPUDrivenTextureBackend.IsCompatibleStreamedAsset(
                    asset,
                    VirtualTextureGPUDrivenTextureBackend.ResolveActivePhysicalPoolQuality(),
                    out string validationMessage))
            {
                return;
            }

            EditorGUILayout.HelpBox(
                validationMessage
                + " Rebuild the asset before it can be sampled by Terrain RVT decals.",
                MessageType.Warning);

            VividVirtualTextureAssetImporter importer =
                AssetImporter.GetAtPath(assetPath) as VividVirtualTextureAssetImporter;
            using (new EditorGUI.DisabledScope(importer == null || importer.SourceTexture == null))
            {
                if (!GUILayout.Button("Rebuild For Terrain RVT Decals"))
                    return;

                Undo.RecordObject(importer, "Rebuild VVT For Terrain RVT Decals");
                Undo.RecordObjects(targets, "Preserve Terrain RVT Decal Asset");
                if (!importer.TryRebuildForGPUDrivenSurface(
                        out VividVirtualTextureAsset rebuiltAsset,
                        out string reason))
                {
                    Debug.LogWarning(
                        $"[VividRP] Could not rebuild '{asset.name}' for Terrain RVT decals: {reason}",
                        asset);
                }
                else
                {
                    serializedObject.Update();
                    m_VirtualTextureAsset.objectReferenceValue = rebuiltAsset;
                    serializedObject.ApplyModifiedProperties();
                }
                GUIUtility.ExitGUI();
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
