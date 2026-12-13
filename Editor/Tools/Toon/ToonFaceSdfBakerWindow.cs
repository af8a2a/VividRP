using System.IO;
using UnityEditor;
using UnityEngine;

namespace VividRP.Editor.Toon
{
    /// <summary>
    /// Artist-facing Editor tool for auto-detecting Face UV1/nose/lip landmarks on any character mesh,
    /// baking both the 4-channel GFL2 <c>_FaceSDFMap</c> and Phase 2 <c>3e-NonNeg</c> <c>_FaceSDFOmniMap</c>,
    /// previewing full 3D spherical lighting (Azimuth x Pitch + beauty-clamp sliders) and individual channels,
    /// exporting Linear RGBA8 UNorm PNGs, and one-click applying to <c>ToonSkin</c> materials.
    /// </summary>
    public sealed class ToonFaceSdfBakerWindow : EditorWindow
    {
        private enum PreviewChannelMode
        {
            [InspectorName("Combined 3D Omni Lit")]
            Combined3DOmniLit = 0,
            [InspectorName("Legacy Horizon Only")]
            LegacyHorizonOnly = 1,
            [InspectorName("Top Sweep (R)")]
            OmniTopSweepR = 2,
            [InspectorName("Bottom Sweep (G)")]
            OmniBottomSweepG = 3,
            [InspectorName("Bent Normal (BA)")]
            OmniBentNormalBA = 4,
            [InspectorName("Base: Nose/Lip Spec Motion")]
            SimulatedMotion = 5,
            [InspectorName("Base R: Shadow SDF")]
            ChannelR_Shadow = 6,
            [InspectorName("Base G: Spec Left")]
            ChannelG_SpecLeft = 7,
            [InspectorName("Base B: Spec Right")]
            ChannelB_SpecRight = 8,
            [InspectorName("Base A: Shadow Mask")]
            ChannelA_Mask = 9,
            [InspectorName("Base Composite RGBA")]
            CompositeRGBA = 10,
        }

        private static readonly int[] s_ResolutionValues = { 512, 1024, 2048 };
        private static readonly string[] s_ResolutionLabels = { "512 x 512", "1024 x 1024 (Recommended)", "2048 x 2048" };
        private static readonly int[] s_OmniResolutionValues = { 256, 512, 1024 };
        private static readonly string[] s_OmniResolutionLabels = { "256 x 256 (NPC / Lightweight)", "512 x 512 (Recommended)", "1024 x 1024 (Hero)" };

        private GameObject m_SourceFaceObject;
        private Mesh m_FaceMesh;
        private Texture2D m_FaceAlbedoMap;
        private Texture2D m_BaseShadowSdfMap;
        private Texture2D m_TopSweepOverrideMap;
        private Texture2D m_BottomSweepOverrideMap;
        private Material m_TargetFaceMaterial;
        private string m_OutputAssetPath = "Assets/T_Character_FaceSDF.png";
        private string m_OmniOutputAssetPath = "Assets/T_Character_FaceSDFOmni.png";

        private ToonFaceSdfBakeOptions m_Options = ToonFaceSdfBakeOptions.Default;
        private ToonFaceSdfBakeResult m_LastResult;
        private Texture2D m_PreviewTex;
        private PreviewChannelMode m_PreviewMode = PreviewChannelMode.Combined3DOmniLit;
        private float m_PreviewAzimuthDeg = -35.0f;
        private float m_PreviewPitchDeg = 20.0f;
        private float m_PreviewMaxUpSin = 1.0f;
        private float m_PreviewMaxDownSin = 1.0f;
        private string m_StatusMessage = "Assign a Face GameObject or Mesh, then click 'Detect & Preview' or 'Bake & Export'.";
        private Vector2 m_ScrollPos;

        [MenuItem("VividRP/Toon/Face SDF Baker")]
        public static void OpenWindow()
        {
            var window = GetWindow<ToonFaceSdfBakerWindow>("VividRP Face SDF Baker");
            window.minSize = new Vector2(480.0f, 740.0f);
            window.Show();
        }

        private void OnDisable()
        {
            DestroyPreviewTexture();
        }

        private void OnGUI()
        {
            m_ScrollPos = EditorGUILayout.BeginScrollView(m_ScrollPos);

            EditorGUILayout.LabelField("VividRP GFL2 + 3e-NonNeg Omnidirectional Face SDF Baker", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Bakes the 4-channel Linear RGBA8 UNorm _FaceSDFMap (R: Horizon Shadow SDF, G/B: Nose/Lip Spec SDF, " +
                "A: Shadow Mask) plus the optional Phase 2 3e-NonNeg _FaceSDFOmniMap (R: Top Sweep, G: Bottom Sweep, " +
                "BA: Octahedral Head-Space Bent Normal) in pure C#.",
                MessageType.Info);

            DrawSourceSection();
            EditorGUILayout.Space(6.0f);
            DrawBakeSettingsSection();
            EditorGUILayout.Space(6.0f);
            DrawOmniSettingsSection();
            EditorGUILayout.Space(8.0f);
            DrawActionButtons();

            if (m_LastResult != null && m_LastResult.Pixels != null)
            {
                EditorGUILayout.Space(8.0f);
                DrawLandmarksSummary();
                EditorGUILayout.Space(6.0f);
                DrawPreviewSection();
            }

            if (!string.IsNullOrEmpty(m_StatusMessage))
            {
                EditorGUILayout.Space(6.0f);
                EditorGUILayout.HelpBox(m_StatusMessage, MessageType.None);
            }

            EditorGUILayout.EndScrollView();
        }

        private void DrawSourceSection()
        {
            EditorGUILayout.LabelField("1. Source Character Face Inputs", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            m_SourceFaceObject = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Face GameObject (Auto-Fill)", "Drag a Face child GameObject or character root to auto-populate Mesh, Material, and Albedo."),
                m_SourceFaceObject,
                typeof(GameObject),
                true);
            if (EditorGUI.EndChangeCheck() && m_SourceFaceObject != null)
                AutoPopulateFromGameObject(m_SourceFaceObject);

            m_FaceMesh = (Mesh)EditorGUILayout.ObjectField("Face Mesh", m_FaceMesh, typeof(Mesh), false);
            m_FaceAlbedoMap = (Texture2D)EditorGUILayout.ObjectField(
                new GUIContent("Face Albedo (Optional)", "Used to detect the exact rosy lip line automatically; falls back to 3D geometry when empty."),
                m_FaceAlbedoMap,
                typeof(Texture2D),
                false);
            m_BaseShadowSdfMap = (Texture2D)EditorGUILayout.ObjectField(
                new GUIContent("Base Shadow SDF (Optional)", "Optional pre-baked shadow SDF blended into R; when empty, synthesized from Face 3D normals."),
                m_BaseShadowSdfMap,
                typeof(Texture2D),
                false);
            m_TargetFaceMaterial = (Material)EditorGUILayout.ObjectField(
                new GUIContent("Target ToonSkin Material", "Optional material to receive _FaceSDFMap, _FaceSDFOmniMap, and _NoseLineCenterUV in one click."),
                m_TargetFaceMaterial,
                typeof(Material),
                false);
        }

        private void DrawBakeSettingsSection()
        {
            EditorGUILayout.LabelField("2. Base _FaceSDFMap & Landmark Options", EditorStyles.boldLabel);

            m_Options.Resolution = EditorGUILayout.IntPopup("Base Map Resolution", m_Options.Resolution, s_ResolutionLabels, s_ResolutionValues);
            m_Options.UseUv1 = EditorGUILayout.Toggle("Prefer UV1 (Fallback UV0)", m_Options.UseUv1);
            m_Options.AutoDetectFaceBasis = EditorGUILayout.Toggle("Auto-Detect Face Forward", m_Options.AutoDetectFaceBasis);
            if (!m_Options.AutoDetectFaceBasis)
            {
                EditorGUI.indentLevel++;
                m_Options.LocalFaceForward = EditorGUILayout.Vector3Field("Local Face Forward", m_Options.LocalFaceForward);
                m_Options.LocalFaceUp = EditorGUILayout.Vector3Field("Local Face Up", m_Options.LocalFaceUp);
                EditorGUI.indentLevel--;
            }

            m_Options.AutoDetectLandmarks = EditorGUILayout.Toggle("Auto-Detect Nose & Lip UV", m_Options.AutoDetectLandmarks);
            if (!m_Options.AutoDetectLandmarks)
            {
                EditorGUI.indentLevel++;
                m_Options.ManualNoseTipUV = EditorGUILayout.Vector2Field("Nose Highlight UV", m_Options.ManualNoseTipUV);
                m_Options.ManualLowerLipUV = EditorGUILayout.Vector2Field("Lower Lip UV", m_Options.ManualLowerLipUV);
                EditorGUI.indentLevel--;
            }

            m_Options.NoseSpecRadiusUV = EditorGUILayout.Vector2Field("Nose Spec Radius (UV)", m_Options.NoseSpecRadiusUV);
            m_Options.LipSpecRadiusUV = EditorGUILayout.Vector2Field("Lower Lip Spec Radius (UV)", m_Options.LipSpecRadiusUV);
            m_Options.NoseTeardropTaper = EditorGUILayout.Slider("Nose Teardrop Taper", m_Options.NoseTeardropTaper, 0.0f, 0.85f);
            m_Options.NoseRidgeShadowStrength = EditorGUILayout.Slider("R Nose-Ridge Shadow Depth", m_Options.NoseRidgeShadowStrength, 0.0f, 0.35f);
            m_Options.NoseSlitGapScale = EditorGUILayout.Slider("Nose Slit Gap Scale", m_Options.NoseSlitGapScale, 0.8f, 2.2f);
            m_Options.NoseSlitHalfSizeUV = EditorGUILayout.Vector2Field("Nose Slit Half-Size (UV)", m_Options.NoseSlitHalfSizeUV);

            EditorGUILayout.Space(4.0f);
            using (new EditorGUILayout.HorizontalScope())
            {
                m_OutputAssetPath = EditorGUILayout.TextField("Base Output PNG Path", m_OutputAssetPath);
                if (GUILayout.Button("...", GUILayout.Width(32.0f)))
                {
                    string initDir = string.IsNullOrEmpty(m_OutputAssetPath) ? "Assets" : Path.GetDirectoryName(m_OutputAssetPath);
                    string defaultName = string.IsNullOrEmpty(m_OutputAssetPath) ? "T_FaceSDF.png" : Path.GetFileName(m_OutputAssetPath);
                    string chosen = EditorUtility.SaveFilePanelInProject("Save 4-Channel Face SDF PNG", defaultName, "png", "Choose output path inside Assets/", initDir);
                    if (!string.IsNullOrEmpty(chosen))
                    {
                        m_OutputAssetPath = chosen;
                        m_OmniOutputAssetPath = DeriveOmniPathFromBasePath(chosen);
                    }
                }
            }
        }

        private void DrawOmniSettingsSection()
        {
            EditorGUILayout.LabelField("3. Phase 2 Omnidirectional _FaceSDFOmniMap (3e-NonNeg)", EditorStyles.boldLabel);

            m_Options.BakeOmniMap = EditorGUILayout.Toggle(
                new GUIContent("Bake Omni Map", "Bake 2nd Linear Uncompressed RGBA8 PNG (R:TopSweep, G:BotSweep, BA:OctBentNormal) using pure-C# BVH raytracing."),
                m_Options.BakeOmniMap);

            using (new EditorGUI.DisabledScope(!m_Options.BakeOmniMap))
            {
                EditorGUI.indentLevel++;
                m_Options.OmniResolution = EditorGUILayout.IntPopup("Omni Resolution", m_Options.OmniResolution, s_OmniResolutionLabels, s_OmniResolutionValues);
                m_Options.StylizeNormalSmoothness = EditorGUILayout.Slider(
                    new GUIContent("Stylize Normal Smoothness", "Blend between raw mesh normals and fitted head ellipsoid proxy normal for anime-clean shadows."),
                    m_Options.StylizeNormalSmoothness, 0.0f, 1.0f);
                m_Options.UnderEyeBeautySoften = EditorGUILayout.Slider(
                    new GUIContent("Under-Eye Beauty Soften", "Gently softens harsh overhead orbital/raccoon-eye occlusion around the eye sockets."),
                    m_Options.UnderEyeBeautySoften, 0.0f, 1.0f);
                m_Options.UnderNoseBeautySoften = EditorGUILayout.Slider(
                    new GUIContent("Under-Nose Beauty Soften", "Gently softens harsh overhead under-nose shadow triangle and uplight nose underside."),
                    m_Options.UnderNoseBeautySoften, 0.0f, 1.0f);

                m_TopSweepOverrideMap = (Texture2D)EditorGUILayout.ObjectField(
                    new GUIContent("Top Sweep Override (Optional)", "Optional hand-painted grayscale override blended into R (S_top_sw)."),
                    m_TopSweepOverrideMap,
                    typeof(Texture2D),
                    false);
                m_BottomSweepOverrideMap = (Texture2D)EditorGUILayout.ObjectField(
                    new GUIContent("Bottom Sweep Override (Optional)", "Optional hand-painted grayscale override blended into G (S_bot_sw)."),
                    m_BottomSweepOverrideMap,
                    typeof(Texture2D),
                    false);
                if (m_TopSweepOverrideMap != null || m_BottomSweepOverrideMap != null)
                {
                    m_Options.OmniOverrideBlendWeight = EditorGUILayout.Slider("Override Blend Weight", m_Options.OmniOverrideBlendWeight, 0.0f, 1.0f);
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    m_OmniOutputAssetPath = EditorGUILayout.TextField("Omni Output PNG Path", m_OmniOutputAssetPath);
                    if (GUILayout.Button("...", GUILayout.Width(32.0f)))
                    {
                        string initDir = string.IsNullOrEmpty(m_OmniOutputAssetPath) ? "Assets" : Path.GetDirectoryName(m_OmniOutputAssetPath);
                        string defaultName = string.IsNullOrEmpty(m_OmniOutputAssetPath) ? "T_FaceSDFOmni.png" : Path.GetFileName(m_OmniOutputAssetPath);
                        string chosen = EditorUtility.SaveFilePanelInProject("Save Omnidirectional Face SDF PNG", defaultName, "png", "Choose output path inside Assets/", initDir);
                        if (!string.IsNullOrEmpty(chosen))
                            m_OmniOutputAssetPath = chosen;
                    }
                }
                EditorGUI.indentLevel--;
            }
        }

        private void DrawActionButtons()
        {
            using (new EditorGUI.DisabledScope(m_FaceMesh == null))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Detect & Preview (In-Memory)", GUILayout.Height(28.0f)))
                        RunBakePreview();

                    string exportLabel = m_Options.BakeOmniMap ? "Bake & Export Base + Omni PNGs" : "Bake & Export RGBA8 PNG";
                    if (GUILayout.Button(exportLabel, GUILayout.Height(28.0f)))
                        RunBakeAndExport(applyToMaterial: false);
                }

                using (new EditorGUI.DisabledScope(m_TargetFaceMaterial == null))
                {
                    string applyLabel = m_Options.BakeOmniMap
                        ? "Bake, Export & Apply Both Maps to ToonSkin Material"
                        : "Bake, Export & Apply to ToonSkin Material";
                    if (GUILayout.Button(applyLabel, GUILayout.Height(30.0f)))
                        RunBakeAndExport(applyToMaterial: true);
                }
            }
        }

        private void DrawLandmarksSummary()
        {
            var lm = m_LastResult.Landmarks;
            EditorGUILayout.LabelField("Detected Landmarks & Recommended Parameters", EditorStyles.boldLabel);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"UV Channel: {(lm.UsedUv1 ? "UV1 (_FaceSDFUseUV1 = 1)" : "UV0 (_FaceSDFUseUV1 = 0)")}  |  _FaceSDFFlipX: {(lm.SuggestedFlipHorizontal ? 1 : 0)}");
                EditorGUILayout.LabelField($"Nose Peak UV: ({lm.NosePeakUV.x:F4}, {lm.NosePeakUV.y:F4})  ->  Highlight: ({lm.NoseHighlightCenterUV.x:F4}, {lm.NoseHighlightCenterUV.y:F4})");
                EditorGUILayout.LabelField($"Mouth Line UV: ({lm.MouthLineUV.x:F4}, {lm.MouthLineUV.y:F4})  ->  Lower Lip: ({lm.LowerLipCenterUV.x:F4}, {lm.LowerLipCenterUV.y:F4})");
                EditorGUILayout.LabelField($"Omni Map: {(m_LastResult.OmniPixels != null ? $"{m_LastResult.OmniResolution}x{m_LastResult.OmniResolution} 3e-NonNeg Ready" : "Not Baked")}");
                EditorGUILayout.Vector4Field("Recommended _NoseLineCenterUV", lm.RecommendedNoseLineCenterUV);

                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Copy Detected UVs to Manual Override"))
                    {
                        m_Options.ManualNoseTipUV = lm.NoseHighlightCenterUV;
                        m_Options.ManualLowerLipUV = lm.LowerLipCenterUV;
                        m_Options.AutoDetectLandmarks = false;
                    }
                    using (new EditorGUI.DisabledScope(m_TargetFaceMaterial == null))
                    {
                        if (GUILayout.Button("Apply _NoseLineCenterUV Only"))
                        {
                            ToonFaceSdfBaker.ApplyToMaterial(m_TargetFaceMaterial, null, null, in lm, out m_StatusMessage);
                        }
                    }
                }
            }
        }

        private void DrawPreviewSection()
        {
            EditorGUILayout.LabelField("3D Spherical Lighting & Channel Preview", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            m_PreviewMode = (PreviewChannelMode)EditorGUILayout.EnumPopup("Preview Mode", m_PreviewMode);

            bool showSphericalControls = m_PreviewMode == PreviewChannelMode.Combined3DOmniLit
                || m_PreviewMode == PreviewChannelMode.LegacyHorizonOnly;
            if (showSphericalControls)
            {
                m_PreviewAzimuthDeg = EditorGUILayout.Slider("Light Azimuth (deg)", m_PreviewAzimuthDeg, -180.0f, 180.0f);
                m_PreviewPitchDeg = EditorGUILayout.Slider("Light Pitch (deg)", m_PreviewPitchDeg, -90.0f, 90.0f);
                if (m_PreviewMode == PreviewChannelMode.Combined3DOmniLit)
                {
                    m_PreviewMaxUpSin = EditorGUILayout.Slider(
                        new GUIContent("Preview MaxUpSin (Beauty Clamp)", "Soft-clamps zenith overhead pitch (1.0 = full +90 deg; ~0.70 = anime beauty clamp)."),
                        m_PreviewMaxUpSin, 0.05f, 1.0f);
                    m_PreviewMaxDownSin = EditorGUILayout.Slider(
                        new GUIContent("Preview MaxDownSin (Beauty Clamp)", "Soft-clamps nadir under-chin pitch (1.0 = full -90 deg; ~0.55 = anime beauty clamp)."),
                        m_PreviewMaxDownSin, 0.05f, 1.0f);
                }
            }
            else if (m_PreviewMode == PreviewChannelMode.SimulatedMotion)
            {
                m_PreviewAzimuthDeg = EditorGUILayout.Slider("Simulated Light/View Azimuth (deg)", m_PreviewAzimuthDeg, -65.0f, 65.0f);
            }

            if (EditorGUI.EndChangeCheck() || m_PreviewTex == null)
                RebuildPreviewTexture();

            if (m_PreviewTex != null)
            {
                float previewSize = Mathf.Min(position.width - 36.0f, 340.0f);
                Rect rect = GUILayoutUtility.GetRect(previewSize, previewSize, GUILayout.ExpandWidth(false));
                rect.x = (position.width - previewSize) * 0.5f;
                EditorGUI.DrawPreviewTexture(rect, m_PreviewTex, null, ScaleMode.ScaleToFit);
            }
        }

        private void AutoPopulateFromGameObject(GameObject go)
        {
            Renderer targetRenderer = null;
            Mesh foundMesh = null;

            // Prefer a renderer whose material uses ToonSkin (Face mode) or whose name contains "Face"
            foreach (var r in go.GetComponentsInChildren<Renderer>(includeInactive: true))
            {
                Mesh m = ExtractMesh(r);
                if (m == null) continue;
                Material mat = r.sharedMaterial;
                bool isFaceMat = mat != null && mat.shader != null && mat.shader.name.Contains("ToonSkin")
                    && (!mat.HasProperty("_ToonSkinMode") || mat.GetFloat("_ToonSkinMode") < 0.5f);
                if (isFaceMat || r.name.IndexOf("Face", System.StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    targetRenderer = r;
                    foundMesh = m;
                    break;
                }
            }

            if (foundMesh == null)
            {
                var first = go.GetComponentInChildren<Renderer>(includeInactive: true);
                if (first != null)
                {
                    targetRenderer = first;
                    foundMesh = ExtractMesh(first);
                }
            }

            if (foundMesh == null)
            {
                m_StatusMessage = $"No MeshFilter or SkinnedMeshRenderer found on '{go.name}'.";
                return;
            }

            m_FaceMesh = foundMesh;
            bool foundExistingOmniPath = false;
            if (targetRenderer != null && targetRenderer.sharedMaterial != null)
            {
                Material mat = targetRenderer.sharedMaterial;
                m_TargetFaceMaterial = mat;
                if (mat.HasProperty("_BaseMap"))
                    m_FaceAlbedoMap = mat.GetTexture("_BaseMap") as Texture2D;
                if (mat.HasProperty("_FaceSDFMap"))
                {
                    var existingSdf = mat.GetTexture("_FaceSDFMap") as Texture2D;
                    if (existingSdf != null)
                    {
                        string existingPath = AssetDatabase.GetAssetPath(existingSdf);
                        if (!string.IsNullOrEmpty(existingPath) && existingPath.StartsWith("Assets/"))
                            m_OutputAssetPath = existingPath;
                    }
                }
                if (mat.HasProperty("_FaceSDFOmniMap"))
                {
                    var existingOmni = mat.GetTexture("_FaceSDFOmniMap") as Texture2D;
                    if (existingOmni != null)
                    {
                        string existingOmniPath = AssetDatabase.GetAssetPath(existingOmni);
                        if (!string.IsNullOrEmpty(existingOmniPath) && existingOmniPath.StartsWith("Assets/"))
                        {
                            m_OmniOutputAssetPath = existingOmniPath;
                            foundExistingOmniPath = true;
                        }
                    }
                }
            }

            if (string.IsNullOrEmpty(m_OutputAssetPath) || m_OutputAssetPath == "Assets/T_Character_FaceSDF.png")
            {
                string meshPath = AssetDatabase.GetAssetPath(m_FaceMesh);
                string dir = !string.IsNullOrEmpty(meshPath) ? Path.GetDirectoryName(meshPath)?.Replace('\\', '/') : "Assets";
                m_OutputAssetPath = $"{dir}/T_{m_FaceMesh.name}_FaceSDF.png";
            }

            if (!foundExistingOmniPath)
                m_OmniOutputAssetPath = DeriveOmniPathFromBasePath(m_OutputAssetPath);

            m_StatusMessage = $"Auto-populated Face Mesh '{m_FaceMesh.name}' from '{go.name}'.";
        }

        private static string DeriveOmniPathFromBasePath(string basePath)
        {
            if (string.IsNullOrEmpty(basePath))
                return "Assets/T_Character_FaceSDFOmni.png";

            string dir = Path.GetDirectoryName(basePath)?.Replace('\\', '/');
            string stem = Path.GetFileNameWithoutExtension(basePath);
            string omniStem = stem.EndsWith("_FaceSDF", System.StringComparison.OrdinalIgnoreCase)
                ? stem + "Omni"
                : stem + "_Omni";
            return string.IsNullOrEmpty(dir) ? $"Assets/{omniStem}.png" : $"{dir}/{omniStem}.png";
        }

        private static Mesh ExtractMesh(Renderer r)
        {
            if (r is SkinnedMeshRenderer smr)
                return smr.sharedMesh;
            var mf = r.GetComponent<MeshFilter>();
            return mf != null ? mf.sharedMesh : null;
        }

        private void RunBakePreview()
        {
            m_LastResult = ToonFaceSdfBaker.Bake(
                m_FaceMesh,
                m_FaceAlbedoMap,
                m_BaseShadowSdfMap,
                in m_Options,
                m_TopSweepOverrideMap,
                m_BottomSweepOverrideMap);
            m_StatusMessage = m_LastResult.Diagnostic;
            RebuildPreviewTexture();
        }

        private void RunBakeAndExport(bool applyToMaterial)
        {
            m_LastResult = ToonFaceSdfBaker.Bake(
                m_FaceMesh,
                m_FaceAlbedoMap,
                m_BaseShadowSdfMap,
                in m_Options,
                m_TopSweepOverrideMap,
                m_BottomSweepOverrideMap);
            if (m_LastResult.Pixels == null)
            {
                m_StatusMessage = m_LastResult.Diagnostic;
                return;
            }

            Texture2D exported = ToonFaceSdfBaker.ExportPngAsset(m_LastResult, m_OutputAssetPath, out string exportDiag);
            if (exported == null)
            {
                m_StatusMessage = $"{m_LastResult.Diagnostic}\n{exportDiag}";
                return;
            }

            string msg = $"{m_LastResult.Diagnostic}\n{exportDiag}";
            Texture2D exportedOmni = null;
            if (m_Options.BakeOmniMap && m_LastResult.OmniPixels != null)
            {
                exportedOmni = ToonFaceSdfBaker.ExportOmniPngAsset(m_LastResult, m_OmniOutputAssetPath, out string omniExportDiag);
                msg += "\n" + omniExportDiag;
            }

            if (applyToMaterial && m_TargetFaceMaterial != null)
            {
                ToonFaceSdfBaker.ApplyToMaterial(
                    m_TargetFaceMaterial,
                    exported,
                    exportedOmni,
                    in m_LastResult.Landmarks,
                    out string applyDiag);
                msg += "\n" + applyDiag;
            }

            m_StatusMessage = msg;
            RebuildPreviewTexture();
            EditorGUIUtility.PingObject(exportedOmni != null ? exportedOmni : exported);
        }

        private void RebuildPreviewTexture()
        {
            DestroyPreviewTexture();
            if (m_LastResult == null || m_LastResult.Pixels == null)
                return;

            int srcRes = m_LastResult.Resolution;
            int pvRes = Mathf.Min(srcRes, 512);
            var outPixels = new Color32[pvRes * pvRes];
            Color32[] baseSrc = m_LastResult.Pixels;
            Color32[] omniSrc = m_LastResult.OmniPixels;
            int omniRes = m_LastResult.OmniResolution;
            bool hasOmni = omniSrc != null && omniRes > 0 && omniSrc.Length == omniRes * omniRes;

            Vector4 slit = m_LastResult.Landmarks.RecommendedNoseLineCenterUV;
            bool flipHorizontal = m_LastResult.Landmarks.SuggestedFlipHorizontal;
            float invPv = 1.0f / (pvRes - 1);

            float azRad = m_PreviewAzimuthDeg * Mathf.Deg2Rad;
            float pitchRad = m_PreviewPitchDeg * Mathf.Deg2Rad;
            float cosP = Mathf.Cos(pitchRad);
            // Negative azimuth = viewer-left (+headRight); positive azimuth = viewer-right (-headRight).
            Vector3 lightDirHS = new Vector3(-Mathf.Sin(azRad) * cosP, Mathf.Sin(pitchRad), Mathf.Cos(azRad) * cosP);
            const float previewSoftness = 0.045f;

            for (int y = 0; y < pvRes; y++)
            {
                float v = y * invPv;
                int syBase = Mathf.Clamp(Mathf.RoundToInt(v * (srcRes - 1)), 0, srcRes - 1);
                int syOmni = hasOmni ? Mathf.Clamp(Mathf.RoundToInt(v * (omniRes - 1)), 0, omniRes - 1) : 0;
                int rowOut = y * pvRes;

                for (int x = 0; x < pvRes; x++)
                {
                    float u = x * invPv;
                    int sxBase = Mathf.Clamp(Mathf.RoundToInt(u * (srcRes - 1)), 0, srcRes - 1);
                    Color32 c = baseSrc[syBase * srcRes + sxBase];

                    switch (m_PreviewMode)
                    {
                        case PreviewChannelMode.Combined3DOmniLit:
                        {
                            int sxBaseFlip = Mathf.Clamp(Mathf.RoundToInt((1.0f - u) * (srcRes - 1)), 0, srcRes - 1);
                            Color32 cFlip = baseSrc[syBase * srcRes + sxBaseFlip];

                            Vector4 omniSample;
                            if (hasOmni)
                            {
                                int sxOmni = Mathf.Clamp(Mathf.RoundToInt(u * (omniRes - 1)), 0, omniRes - 1);
                                Color32 o = omniSrc[syOmni * omniRes + sxOmni];
                                omniSample = new Vector4(o.r / 255.0f, o.g / 255.0f, o.b / 255.0f, o.a / 255.0f);
                            }
                            else
                            {
                                omniSample = new Vector4(ToonFaceSdfBaker.OmniPoleThreshold, ToonFaceSdfBaker.OmniPoleThreshold, 0.5f, 0.5f);
                            }

                            float lit = ToonFaceSdfBaker.EvaluateFaceSdfOmniCpu(
                                c.r / 255.0f,
                                cFlip.r / 255.0f,
                                c.a / 255.0f,
                                cFlip.a / 255.0f,
                                omniSample,
                                lightDirHS,
                                previewSoftness,
                                flipHorizontal,
                                pitchStrength: 1.0f,
                                maxUpSin: m_PreviewMaxUpSin,
                                maxDownSin: m_PreviewMaxDownSin,
                                out _);

                            outPixels[rowOut + x] = ShadePreviewSkinPixel(c, u, v, slit, lit, m_PreviewAzimuthDeg, cosP);
                            break;
                        }
                        case PreviewChannelMode.LegacyHorizonOnly:
                        {
                            int sxBaseFlip = Mathf.Clamp(Mathf.RoundToInt((1.0f - u) * (srcRes - 1)), 0, srcRes - 1);
                            Color32 cFlip = baseSrc[syBase * srcRes + sxBaseFlip];
                            float lit = ToonFaceSdfBaker.EvaluateFaceSdfLegacyHorizonCpu(
                                c.r / 255.0f,
                                cFlip.r / 255.0f,
                                c.a / 255.0f,
                                cFlip.a / 255.0f,
                                lightDirHS,
                                previewSoftness,
                                flipHorizontal);

                            outPixels[rowOut + x] = ShadePreviewSkinPixel(c, u, v, slit, lit, m_PreviewAzimuthDeg, cosP);
                            break;
                        }
                        case PreviewChannelMode.OmniTopSweepR:
                        {
                            byte val = 199;
                            if (hasOmni)
                            {
                                int sxOmni = Mathf.Clamp(Mathf.RoundToInt(u * (omniRes - 1)), 0, omniRes - 1);
                                val = omniSrc[syOmni * omniRes + sxOmni].r;
                            }
                            outPixels[rowOut + x] = new Color32(val, val, val, 255);
                            break;
                        }
                        case PreviewChannelMode.OmniBottomSweepG:
                        {
                            byte val = 199;
                            if (hasOmni)
                            {
                                int sxOmni = Mathf.Clamp(Mathf.RoundToInt(u * (omniRes - 1)), 0, omniRes - 1);
                                val = omniSrc[syOmni * omniRes + sxOmni].g;
                            }
                            outPixels[rowOut + x] = new Color32(val, val, val, 255);
                            break;
                        }
                        case PreviewChannelMode.OmniBentNormalBA:
                        {
                            Vector3 nb = Vector3.forward;
                            if (hasOmni)
                            {
                                int sxOmni = Mathf.Clamp(Mathf.RoundToInt(u * (omniRes - 1)), 0, omniRes - 1);
                                Color32 o = omniSrc[syOmni * omniRes + sxOmni];
                                nb = ToonFaceSdfBaker.OctDecodeNormal(new Vector2(o.b / 255.0f, o.a / 255.0f));
                            }
                            outPixels[rowOut + x] = new Color32(
                                (byte)Mathf.Clamp(Mathf.RoundToInt((nb.x * 0.5f + 0.5f) * 255.0f), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt((nb.y * 0.5f + 0.5f) * 255.0f), 0, 255),
                                (byte)Mathf.Clamp(Mathf.RoundToInt((nb.z * 0.5f + 0.5f) * 255.0f), 0, 255),
                                255);
                            break;
                        }
                        case PreviewChannelMode.ChannelR_Shadow:
                            outPixels[rowOut + x] = new Color32(c.r, 0, 0, 255);
                            break;
                        case PreviewChannelMode.ChannelG_SpecLeft:
                            outPixels[rowOut + x] = new Color32(c.g, c.g, c.g, 255);
                            break;
                        case PreviewChannelMode.ChannelB_SpecRight:
                            outPixels[rowOut + x] = new Color32(c.b, c.b, c.b, 255);
                            break;
                        case PreviewChannelMode.ChannelA_Mask:
                            outPixels[rowOut + x] = new Color32(c.a, c.a, c.a, 255);
                            break;
                        case PreviewChannelMode.CompositeRGBA:
                            outPixels[rowOut + x] = new Color32(c.r, c.g, c.b, 255);
                            break;
                        case PreviewChannelMode.SimulatedMotion:
                        default:
                        {
                            float specL = c.g * (1.0f / 255.0f);
                            float specR = c.b * (1.0f / 255.0f);
                            float spec = ToonFaceSdfBaker.EvaluateSpecSdfCpu(specL, specR, m_PreviewAzimuthDeg);
                            // Preview delicate nose slit position beneath highlight
                            float nx = (u - slit.x) / Mathf.Max(slit.z, 1e-4f);
                            float ny = (v - slit.y) / Mathf.Max(slit.w, 1e-4f);
                            float taper = Mathf.Pow(Mathf.Clamp01(1.0f - ny * ny), 0.72f);
                            float slitVis = (Mathf.Abs(ny) < 1.0f && Mathf.Abs(nx) < taper) ? 0.65f : 0.0f;

                            float bg = (c.a > 128) ? 0.84f : 0.16f;
                            float rr = Mathf.Clamp01(bg * 0.98f * (1.0f - slitVis * 0.40f) + spec * 0.45f);
                            float gg = Mathf.Clamp01(bg * 0.85f * (1.0f - slitVis * 0.62f) + spec * 0.45f);
                            float bb = Mathf.Clamp01(bg * 0.84f * (1.0f - slitVis * 0.62f) + spec * 0.45f);
                            outPixels[rowOut + x] = new Color32(
                                (byte)(rr * 255.0f),
                                (byte)(gg * 255.0f),
                                (byte)(bb * 255.0f),
                                255);
                            break;
                        }
                    }
                }
            }

            m_PreviewTex = new Texture2D(pvRes, pvRes, TextureFormat.RGBA32, mipChain: false, linear: false)
            {
                name = "ToonFaceSdfBaker_Preview",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            m_PreviewTex.SetPixels32(outPixels);
            m_PreviewTex.Apply(updateMipmaps: false, makeNoLongerReadable: false);
        }

        private static Color32 ShadePreviewSkinPixel(
            Color32 baseSample,
            float u,
            float v,
            Vector4 slit,
            float litFactor,
            float azimuthDeg,
            float cosPitch)
        {
            if (baseSample.a < 16)
                return new Color32(36, 36, 40, 255);

            // Warm anime lit skin vs cool shadow tint for crisp readability in preview
            float r = Mathf.Lerp(0.56f, 0.97f, litFactor);
            float g = Mathf.Lerp(0.45f, 0.85f, litFactor);
            float b = Mathf.Lerp(0.52f, 0.81f, litFactor);

            // Overlay nose/lip specular attenuated by litFactor and pitch cosine
            float spec = ToonFaceSdfBaker.EvaluateSpecSdfCpu(baseSample.g / 255.0f, baseSample.b / 255.0f, azimuthDeg)
                * litFactor * Mathf.Clamp01(cosPitch * 1.4f);

            // Subtle nose-tip slit guide
            float nx = (u - slit.x) / Mathf.Max(slit.z, 1e-4f);
            float ny = (v - slit.y) / Mathf.Max(slit.w, 1e-4f);
            float taper = Mathf.Pow(Mathf.Clamp01(1.0f - ny * ny), 0.72f);
            float slitVis = (Mathf.Abs(ny) < 1.0f && Mathf.Abs(nx) < taper) ? 0.45f : 0.0f;

            float rr = Mathf.Clamp01(r * (1.0f - slitVis * 0.35f) + spec * 0.35f);
            float gg = Mathf.Clamp01(g * (1.0f - slitVis * 0.55f) + spec * 0.35f);
            float bb = Mathf.Clamp01(b * (1.0f - slitVis * 0.55f) + spec * 0.35f);
            return new Color32(
                (byte)Mathf.Clamp(Mathf.RoundToInt(rr * 255.0f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(gg * 255.0f), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(bb * 255.0f), 0, 255),
                255);
        }

        private void DestroyPreviewTexture()
        {
            if (m_PreviewTex != null)
            {
                DestroyImmediate(m_PreviewTex);
                m_PreviewTex = null;
            }
        }
    }
}
