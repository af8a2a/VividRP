using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using VividRP.Runtime.SubSystem.Decal;

namespace VividRP.Editor
{
    /// <summary>
    /// MaterialInspector-style custom editor for <see cref="VividDecalMaterial"/>.
    /// Used both standalone in the Project/Inspector window and embedded directly
    /// below <see cref="DecalProjectorEditor"/> for fast per-projector tweaking.
    /// </summary>
    [CustomEditor(typeof(VividDecalMaterial))]
    [CanEditMultipleObjects]
    internal sealed class VividDecalMaterialEditor : UnityEditor.Editor
    {
        private const string k_PrefSurfaceInputs = "VividRP.DecalMaterialEditor.SurfaceInputs";
        private const string k_PrefEmissionCoat = "VividRP.DecalMaterialEditor.EmissionCoat";
        private const string k_PrefProjectionAtten = "VividRP.DecalMaterialEditor.ProjectionAtten";

        private static readonly string[] s_DecalLayerNames =
        {
            "Layer 0", "Layer 1", "Layer 2", "Layer 3",
            "Layer 4", "Layer 5", "Layer 6", "Layer 7",
        };

        private static readonly GUIContent s_BlendModeContent = new(
            "Blend Mode",
            "Standard: alpha-blended PBR surface.\nStain: multiplicative tint & roughness darkening.\nWetness: darkens porosity, lowers roughness, and adds Substrate clear coat.\nEmissiveAdditive: pure additive emissive overlay.");

        private static readonly GUIContent s_ChannelMaskContent = new(
            "Channel Write Mask",
            "Select which Substrate / GBuffer channels this decal material modifies.");

        private static readonly GUIContent s_DefaultLayerMaskContent = new(
            "Default Layer Mask",
            "8-bit decal layer mask (matched against surface decal mask unless overridden on the DecalProjector).");

        private static readonly GUIContent s_BaseMapContent = new(
            "Base Map",
            "sRGB Albedo & Alpha mask (RGB = Color, A = Opacity).");

        private static readonly GUIContent s_NormalMapContent = new(
            "Normal Map",
            "Tangent-space normal map blended via RNM with the underlying surface normal.");

        private static readonly GUIContent s_ORMMapContent = new(
            "ORM Map",
            "Linear packed surface map (R = Ambient Occlusion, G = Roughness, B = Metallic).");

        private static readonly GUIContent s_EmissiveMapContent = new(
            "Emissive Map",
            "sRGB emissive map multiplied by HDR Emissive Color and Emissive Intensity.");

        private static readonly GUIContent s_AngleFadeContent = new(
            "Angle Fade (Deg)",
            "Fades out decal projection on steep grazing angles between surface normal and projector direction (Start .. End degrees).");

        private static readonly GUIContent s_DistanceFadeContent = new(
            "Distance Fade (m)",
            "Camera distance fade-out range in meters. Set End to 0 to disable distance fading.");

        private SerializedProperty m_BlendMode;
        private SerializedProperty m_ChannelWriteMask;
        private SerializedProperty m_DefaultDecalLayerMask;

        private SerializedProperty m_BaseColor;
        private SerializedProperty m_BaseColorMap;
        private SerializedProperty m_NormalMap;
        private SerializedProperty m_NormalScale;
        private SerializedProperty m_ORMMap;
        private SerializedProperty m_Metallic;
        private SerializedProperty m_Roughness;
        private SerializedProperty m_AOStrength;

        private SerializedProperty m_EmissiveColor;
        private SerializedProperty m_EmissiveMap;
        private SerializedProperty m_EmissiveIntensity;
        private SerializedProperty m_WetnessCoatWeight;
        private SerializedProperty m_CoatRoughness;

        private SerializedProperty m_UVScaleBias;
        private SerializedProperty m_EdgeBlendDistance;
        private SerializedProperty m_DepthFade;
        private SerializedProperty m_AngleFadeStartDegrees;
        private SerializedProperty m_AngleFadeEndDegrees;
        private SerializedProperty m_FadeStartDistance;
        private SerializedProperty m_FadeEndDistance;

        private bool m_ShowSurfaceInputs;
        private bool m_ShowEmissionCoat;
        private bool m_ShowProjectionAtten;

        private void OnEnable()
        {
            m_BlendMode = serializedObject.FindProperty("m_BlendMode");
            m_ChannelWriteMask = serializedObject.FindProperty("m_ChannelWriteMask");
            m_DefaultDecalLayerMask = serializedObject.FindProperty("m_DefaultDecalLayerMask");

            m_BaseColor = serializedObject.FindProperty("m_BaseColor");
            m_BaseColorMap = serializedObject.FindProperty("m_BaseColorMap");
            m_NormalMap = serializedObject.FindProperty("m_NormalMap");
            m_NormalScale = serializedObject.FindProperty("m_NormalScale");
            m_ORMMap = serializedObject.FindProperty("m_ORMMap");
            m_Metallic = serializedObject.FindProperty("m_Metallic");
            m_Roughness = serializedObject.FindProperty("m_Roughness");
            m_AOStrength = serializedObject.FindProperty("m_AOStrength");

            m_EmissiveColor = serializedObject.FindProperty("m_EmissiveColor");
            m_EmissiveMap = serializedObject.FindProperty("m_EmissiveMap");
            m_EmissiveIntensity = serializedObject.FindProperty("m_EmissiveIntensity");
            m_WetnessCoatWeight = serializedObject.FindProperty("m_WetnessCoatWeight");
            m_CoatRoughness = serializedObject.FindProperty("m_CoatRoughness");

            m_UVScaleBias = serializedObject.FindProperty("m_UVScaleBias");
            m_EdgeBlendDistance = serializedObject.FindProperty("m_EdgeBlendDistance");
            m_DepthFade = serializedObject.FindProperty("m_DepthFade");
            m_AngleFadeStartDegrees = serializedObject.FindProperty("m_AngleFadeStartDegrees");
            m_AngleFadeEndDegrees = serializedObject.FindProperty("m_AngleFadeEndDegrees");
            m_FadeStartDistance = serializedObject.FindProperty("m_FadeStartDistance");
            m_FadeEndDistance = serializedObject.FindProperty("m_FadeEndDistance");

            m_ShowSurfaceInputs = SessionState.GetBool(k_PrefSurfaceInputs, true);
            m_ShowEmissionCoat = SessionState.GetBool(k_PrefEmissionCoat, true);
            m_ShowProjectionAtten = SessionState.GetBool(k_PrefProjectionAtten, true);
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUI.BeginChangeCheck();

            DrawSurfaceOptionsHeader();
            DrawSurfaceInputsSection();
            DrawEmissionAndCoatSection();
            DrawProjectionAndAttenuationSection();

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
        }

        private void DrawSurfaceOptionsHeader()
        {
            EditorGUILayout.PropertyField(m_BlendMode, s_BlendModeContent);
            EditorGUILayout.PropertyField(m_ChannelWriteMask, s_ChannelMaskContent);
            DrawByteLayerMaskField(m_DefaultDecalLayerMask, s_DefaultLayerMaskContent);
            EditorGUILayout.Space(4.0f);
        }

        private void DrawSurfaceInputsSection()
        {
            bool nextOpen = EditorGUILayout.BeginFoldoutHeaderGroup(m_ShowSurfaceInputs, "Surface Inputs");
            if (nextOpen != m_ShowSurfaceInputs)
            {
                m_ShowSurfaceInputs = nextOpen;
                SessionState.SetBool(k_PrefSurfaceInputs, nextOpen);
            }

            if (m_ShowSurfaceInputs)
            {
                EditorGUI.indentLevel++;

                VividDecalChannelWriteMask mask = (VividDecalChannelWriteMask)m_ChannelWriteMask.intValue;
                bool multiMask = m_ChannelWriteMask.hasMultipleDifferentValues;

                // MaterialInspector-style compact single-line texture rows.
                // Base Map's alpha channel defines the decal shape/mask across all blend modes (including Wetness/Stain).
                DrawTextureSingleLineWithColor(s_BaseMapContent, m_BaseColorMap, m_BaseColor, showAlpha: true, hdr: false);

                using (new EditorGUI.DisabledScope(!multiMask && (mask & VividDecalChannelWriteMask.Normal) == 0))
                {
                    DrawTextureSingleLineWithFloat(s_NormalMapContent, m_NormalMap, m_NormalScale, 0.0f, 4.0f);
                }

                bool usesOrm = multiMask || (mask & (VividDecalChannelWriteMask.Roughness
                    | VividDecalChannelWriteMask.Metallic
                    | VividDecalChannelWriteMask.AmbientOcclusion)) != 0;
                using (new EditorGUI.DisabledScope(!usesOrm))
                {
                    DrawTextureSingleLine(s_ORMMapContent, m_ORMMap, null);
                }

                using (new EditorGUI.DisabledScope(!multiMask && (mask & VividDecalChannelWriteMask.Metallic) == 0))
                {
                    EditorGUILayout.PropertyField(m_Metallic);
                }

                using (new EditorGUI.DisabledScope(!multiMask && (mask & VividDecalChannelWriteMask.Roughness) == 0))
                {
                    EditorGUILayout.PropertyField(m_Roughness);
                }

                using (new EditorGUI.DisabledScope(!multiMask && (mask & VividDecalChannelWriteMask.AmbientOcclusion) == 0))
                {
                    EditorGUILayout.PropertyField(m_AOStrength, new GUIContent("AO Strength"));
                }

                EditorGUILayout.Space(4.0f);
                DrawTilingAndOffset(m_UVScaleBias);

                EditorGUI.indentLevel--;
                EditorGUILayout.Space(4.0f);
            }

            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        private void DrawEmissionAndCoatSection()
        {
            bool nextOpen = EditorGUILayout.BeginFoldoutHeaderGroup(m_ShowEmissionCoat, "Emission & Wetness Coat");
            if (nextOpen != m_ShowEmissionCoat)
            {
                m_ShowEmissionCoat = nextOpen;
                SessionState.SetBool(k_PrefEmissionCoat, nextOpen);
            }

            if (m_ShowEmissionCoat)
            {
                EditorGUI.indentLevel++;

                VividDecalChannelWriteMask mask = (VividDecalChannelWriteMask)m_ChannelWriteMask.intValue;
                VividDecalBlendMode blendMode = (VividDecalBlendMode)m_BlendMode.enumValueIndex;
                bool multiMask = m_ChannelWriteMask.hasMultipleDifferentValues || m_BlendMode.hasMultipleDifferentValues;

                bool emissiveActive = multiMask
                    || (mask & VividDecalChannelWriteMask.Emissive) != 0
                    || blendMode == VividDecalBlendMode.EmissiveAdditive;
                using (new EditorGUI.DisabledScope(!emissiveActive))
                {
                    DrawTextureSingleLineWithColor(s_EmissiveMapContent, m_EmissiveMap, m_EmissiveColor, showAlpha: false, hdr: true);
                    EditorGUILayout.PropertyField(m_EmissiveIntensity, new GUIContent("Emissive Intensity"));
                }

                EditorGUILayout.Space(2.0f);

                bool coatActive = multiMask
                    || (mask & VividDecalChannelWriteMask.WetnessCoat) != 0
                    || blendMode == VividDecalBlendMode.Wetness;
                using (new EditorGUI.DisabledScope(!coatActive))
                {
                    EditorGUILayout.PropertyField(m_WetnessCoatWeight, new GUIContent("Wetness Coat Weight"));
                    EditorGUILayout.PropertyField(m_CoatRoughness, new GUIContent("Coat Roughness"));
                }

                EditorGUI.indentLevel--;
                EditorGUILayout.Space(4.0f);
            }

            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        private void DrawProjectionAndAttenuationSection()
        {
            bool nextOpen = EditorGUILayout.BeginFoldoutHeaderGroup(m_ShowProjectionAtten, "Projection & Attenuation");
            if (nextOpen != m_ShowProjectionAtten)
            {
                m_ShowProjectionAtten = nextOpen;
                SessionState.SetBool(k_PrefProjectionAtten, nextOpen);
            }

            if (m_ShowProjectionAtten)
            {
                EditorGUI.indentLevel++;

                EditorGUILayout.PropertyField(m_EdgeBlendDistance, new GUIContent("Edge Blend Distance"));
                EditorGUILayout.PropertyField(m_DepthFade, new GUIContent("Depth Fade"));
                DrawAngleFadeRange();
                DrawDistanceFadeRange();

                EditorGUI.indentLevel--;
                EditorGUILayout.Space(4.0f);
            }

            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        private void DrawAngleFadeRange()
        {
            Rect row = EditorGUILayout.GetControlRect();
            row = EditorGUI.IndentedRect(row);

            int prevIndent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;

            float labelWidth = Mathf.Max(EditorGUIUtility.labelWidth - prevIndent * 15.0f, 80.0f);
            Rect labelRect = new(row.x, row.y, labelWidth, row.height);
            Rect fieldRect = new(row.x + labelWidth, row.y, Mathf.Max(0.0f, row.width - labelWidth), row.height);

            EditorGUI.LabelField(labelRect, s_AngleFadeContent);

            const float numWidth = 42.0f;
            const float gap = 4.0f;
            Rect minRect = new(fieldRect.x, fieldRect.y, numWidth, fieldRect.height);
            Rect maxRect = new(fieldRect.xMax - numWidth, fieldRect.y, numWidth, fieldRect.height);
            Rect sliderRect = new(
                minRect.xMax + gap,
                fieldRect.y,
                Mathf.Max(20.0f, maxRect.x - minRect.xMax - gap * 2.0f),
                fieldRect.height);

            EditorGUI.showMixedValue = m_AngleFadeStartDegrees.hasMultipleDifferentValues
                || m_AngleFadeEndDegrees.hasMultipleDifferentValues;

            float start = m_AngleFadeStartDegrees.floatValue;
            float end = m_AngleFadeEndDegrees.floatValue;

            EditorGUI.BeginChangeCheck();
            start = EditorGUI.FloatField(minRect, start);
            EditorGUI.MinMaxSlider(sliderRect, ref start, ref end, 0.0f, 90.0f);
            end = EditorGUI.FloatField(maxRect, end);

            EditorGUI.showMixedValue = false;
            EditorGUI.indentLevel = prevIndent;

            if (EditorGUI.EndChangeCheck())
            {
                start = Mathf.Clamp(Mathf.Round(start * 10.0f) * 0.1f, 0.0f, 90.0f);
                end = Mathf.Clamp(Mathf.Round(end * 10.0f) * 0.1f, start, 90.0f);
                m_AngleFadeStartDegrees.floatValue = start;
                m_AngleFadeEndDegrees.floatValue = end;
            }
        }

        private void DrawDistanceFadeRange()
        {
            Rect row = EditorGUILayout.GetControlRect();
            row = EditorGUI.IndentedRect(row);

            int prevIndent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;

            float labelWidth = Mathf.Max(EditorGUIUtility.labelWidth - prevIndent * 15.0f, 80.0f);
            Rect labelRect = new(row.x, row.y, labelWidth, row.height);
            Rect fieldRect = new(row.x + labelWidth, row.y, Mathf.Max(0.0f, row.width - labelWidth), row.height);

            EditorGUI.LabelField(labelRect, s_DistanceFadeContent);

            float prevLabelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = 34.0f;

            const float gap = 6.0f;
            float half = Mathf.Max(40.0f, (fieldRect.width - gap) * 0.5f);
            Rect startRect = new(fieldRect.x, fieldRect.y, half, fieldRect.height);
            Rect endRect = new(fieldRect.x + half + gap, fieldRect.y, half, fieldRect.height);

            EditorGUI.BeginChangeCheck();
            EditorGUI.showMixedValue = m_FadeStartDistance.hasMultipleDifferentValues;
            float startVal = EditorGUI.FloatField(startRect, "Start", m_FadeStartDistance.floatValue);
            if (EditorGUI.EndChangeCheck())
                m_FadeStartDistance.floatValue = Mathf.Max(0.0f, startVal);

            EditorGUI.BeginChangeCheck();
            EditorGUI.showMixedValue = m_FadeEndDistance.hasMultipleDifferentValues;
            float endVal = EditorGUI.FloatField(endRect, "End", m_FadeEndDistance.floatValue);
            if (EditorGUI.EndChangeCheck())
                m_FadeEndDistance.floatValue = Mathf.Max(0.0f, endVal);

            EditorGUI.showMixedValue = false;
            EditorGUIUtility.labelWidth = prevLabelWidth;
            EditorGUI.indentLevel = prevIndent;
        }

        /// <summary>
        /// Draws a Unity MaterialInspector-style compact single-line texture slot:
        /// [18px Thumbnail + Picker] Label ............ [Optional Color / Extra Control]
        /// </summary>
        private static void DrawTextureSingleLine(
            GUIContent label,
            SerializedProperty textureProp,
            SerializedProperty extraProp)
        {
            Rect row = EditorGUILayout.GetControlRect(true, EditorGUIUtility.singleLineHeight);
            row = EditorGUI.IndentedRect(row);

            int prevIndent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;

            const float thumbSize = 18.0f;
            const float pickerGap = 16.0f;
            float labelWidth = Mathf.Max(EditorGUIUtility.labelWidth - prevIndent * 15.0f, 80.0f);

            Rect thumbRect = new(row.x, row.y, thumbSize, thumbSize);
            Rect labelRect = new(thumbRect.xMax + pickerGap, row.y, Mathf.Max(40.0f, labelWidth - thumbSize - pickerGap), row.height);
            Rect controlRect = new(row.x + labelWidth, row.y, Mathf.Max(0.0f, row.width - labelWidth), row.height);

            EditorGUI.BeginProperty(thumbRect, GUIContent.none, textureProp);
            EditorGUI.showMixedValue = textureProp.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            Object nextTex = EditorGUI.ObjectField(thumbRect, textureProp.objectReferenceValue, typeof(Texture2D), false);
            if (EditorGUI.EndChangeCheck())
                textureProp.objectReferenceValue = nextTex;
            EditorGUI.showMixedValue = false;
            EditorGUI.EndProperty();

            EditorGUI.LabelField(labelRect, label);

            if (extraProp != null)
            {
                EditorGUI.PropertyField(controlRect, extraProp, GUIContent.none);
            }
            else if (textureProp.objectReferenceValue != null && !textureProp.hasMultipleDifferentValues)
            {
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUI.LabelField(controlRect, textureProp.objectReferenceValue.name, EditorStyles.miniLabel);
                }
            }

            EditorGUI.indentLevel = prevIndent;
        }

        private static void DrawTextureSingleLineWithColor(
            GUIContent label,
            SerializedProperty textureProp,
            SerializedProperty colorProp,
            bool showAlpha,
            bool hdr)
        {
            Rect row = EditorGUILayout.GetControlRect(true, EditorGUIUtility.singleLineHeight);
            row = EditorGUI.IndentedRect(row);

            int prevIndent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;

            const float thumbSize = 18.0f;
            const float pickerGap = 16.0f;
            float labelWidth = Mathf.Max(EditorGUIUtility.labelWidth - prevIndent * 15.0f, 80.0f);

            Rect thumbRect = new(row.x, row.y, thumbSize, thumbSize);
            Rect labelRect = new(thumbRect.xMax + pickerGap, row.y, Mathf.Max(40.0f, labelWidth - thumbSize - pickerGap), row.height);
            Rect controlRect = new(row.x + labelWidth, row.y, Mathf.Max(0.0f, row.width - labelWidth), row.height);

            EditorGUI.BeginProperty(thumbRect, GUIContent.none, textureProp);
            EditorGUI.showMixedValue = textureProp.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            Object nextTex = EditorGUI.ObjectField(thumbRect, textureProp.objectReferenceValue, typeof(Texture2D), false);
            if (EditorGUI.EndChangeCheck())
                textureProp.objectReferenceValue = nextTex;
            EditorGUI.showMixedValue = false;
            EditorGUI.EndProperty();

            EditorGUI.LabelField(labelRect, label);

            EditorGUI.BeginProperty(controlRect, GUIContent.none, colorProp);
            EditorGUI.showMixedValue = colorProp.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            Color nextColor = EditorGUI.ColorField(controlRect, GUIContent.none, colorProp.colorValue, showEyedropper: true, showAlpha: showAlpha, hdr: hdr);
            if (EditorGUI.EndChangeCheck())
                colorProp.colorValue = nextColor;
            EditorGUI.showMixedValue = false;
            EditorGUI.EndProperty();

            EditorGUI.indentLevel = prevIndent;
        }

        private static void DrawTextureSingleLineWithFloat(
            GUIContent label,
            SerializedProperty textureProp,
            SerializedProperty floatProp,
            float minValue,
            float maxValue)
        {
            Rect row = EditorGUILayout.GetControlRect(true, EditorGUIUtility.singleLineHeight);
            row = EditorGUI.IndentedRect(row);

            int prevIndent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;

            const float thumbSize = 18.0f;
            const float pickerGap = 16.0f;
            float labelWidth = Mathf.Max(EditorGUIUtility.labelWidth - prevIndent * 15.0f, 80.0f);

            Rect thumbRect = new(row.x, row.y, thumbSize, thumbSize);
            Rect labelRect = new(thumbRect.xMax + pickerGap, row.y, Mathf.Max(40.0f, labelWidth - thumbSize - pickerGap), row.height);
            Rect controlRect = new(row.x + labelWidth, row.y, Mathf.Max(0.0f, row.width - labelWidth), row.height);

            EditorGUI.BeginProperty(thumbRect, GUIContent.none, textureProp);
            EditorGUI.showMixedValue = textureProp.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            Object nextTex = EditorGUI.ObjectField(thumbRect, textureProp.objectReferenceValue, typeof(Texture2D), false);
            if (EditorGUI.EndChangeCheck())
                textureProp.objectReferenceValue = nextTex;
            EditorGUI.showMixedValue = false;
            EditorGUI.EndProperty();

            EditorGUI.LabelField(labelRect, label);

            EditorGUI.BeginProperty(controlRect, GUIContent.none, floatProp);
            EditorGUI.showMixedValue = floatProp.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            float nextVal = EditorGUI.Slider(controlRect, floatProp.floatValue, minValue, maxValue);
            if (EditorGUI.EndChangeCheck())
                floatProp.floatValue = Mathf.Clamp(nextVal, minValue, maxValue);
            EditorGUI.showMixedValue = false;
            EditorGUI.EndProperty();

            EditorGUI.indentLevel = prevIndent;
        }

        private static void DrawTilingAndOffset(SerializedProperty uvScaleBiasProp)
        {
            Vector4 val = uvScaleBiasProp.vector4Value;
            Vector2 tiling = new(val.x, val.y);
            Vector2 offset = new(val.z, val.w);

            EditorGUI.showMixedValue = uvScaleBiasProp.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            tiling = EditorGUILayout.Vector2Field("Tiling", tiling);
            offset = EditorGUILayout.Vector2Field("Offset", offset);
            EditorGUI.showMixedValue = false;

            if (EditorGUI.EndChangeCheck())
            {
                uvScaleBiasProp.vector4Value = new Vector4(tiling.x, tiling.y, offset.x, offset.y);
            }
        }

        internal static void DrawByteLayerMaskField(SerializedProperty byteProp, GUIContent label)
        {
            EditorGUI.BeginProperty(EditorGUILayout.GetControlRect(false, 0.0f), label, byteProp);
            EditorGUI.showMixedValue = byteProp.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            int currentMask = byteProp.intValue & 0xFF;
            int nextMask = EditorGUILayout.MaskField(label, currentMask, s_DecalLayerNames);
            if (EditorGUI.EndChangeCheck())
            {
                byteProp.intValue = nextMask & 0xFF;
            }
            EditorGUI.showMixedValue = false;
            EditorGUI.EndProperty();
        }
    }
}
