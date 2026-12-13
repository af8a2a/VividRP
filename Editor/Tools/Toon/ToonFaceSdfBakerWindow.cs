using System.IO;
using UnityEditor;
using UnityEngine;

namespace VividRP.Editor.Toon
{
    /// <summary>
    /// Artist-facing Editor tool for auto-detecting Face UV1/nose/lip landmarks on any character mesh,
    /// previewing all 4 channels (R:ShadowSDF, G:SpecL, B:SpecR, A:Mask) and simulated highlight sweep,
    /// exporting Linear RGBA8 UNorm PNGs, and one-click applying to <c>ToonSkin</c> materials.
    /// </summary>
    public sealed class ToonFaceSdfBakerWindow : EditorWindow
    {
        private enum PreviewChannelMode
        {
            SimulatedMotion = 0,
            ChannelR_Shadow = 1,
            ChannelG_SpecLeft = 2,
            ChannelB_SpecRight = 3,
            ChannelA_Mask = 4,
            CompositeRGBA = 5,
        }

        private static readonly int[] s_ResolutionValues = { 512, 1024, 2048 };
        private static readonly string[] s_ResolutionLabels = { "512 x 512", "1024 x 1024 (Recommended)", "2048 x 2048" };

        private GameObject m_SourceFaceObject;
        private Mesh m_FaceMesh;
        private Texture2D m_FaceAlbedoMap;
        private Texture2D m_BaseShadowSdfMap;
        private Material m_TargetFaceMaterial;
        private string m_OutputAssetPath = "Assets/T_Character_FaceSDF.png";

        private ToonFaceSdfBakeOptions m_Options = ToonFaceSdfBakeOptions.Default;
        private ToonFaceSdfBakeResult m_LastResult;
        private Texture2D m_PreviewTex;
        private PreviewChannelMode m_PreviewMode = PreviewChannelMode.SimulatedMotion;
        private float m_PreviewAzimuthDeg = 0.0f;
        private string m_StatusMessage = "Assign a Face GameObject or Mesh, then click 'Detect & Preview' or 'Bake & Export'.";
        private Vector2 m_ScrollPos;

        [MenuItem("VividRP/Toon/Face SDF Baker")]
        public static void OpenWindow()
        {
            var window = GetWindow<ToonFaceSdfBakerWindow>("VividRP Face SDF Baker");
            window.minSize = new Vector2(460.0f, 660.0f);
            window.Show();
        }

        private void OnDisable()
        {
            DestroyPreviewTexture();
        }

        private void OnGUI()
        {
            m_ScrollPos = EditorGUILayout.BeginScrollView(m_ScrollPos);

            EditorGUILayout.LabelField("VividRP GFL2-Style 4-Channel Face SDF Baker", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Bakes a 4-channel Linear RGBA8 UNorm Face SDF map (R: Face Shadow SDF, G: Left Nose/Lip Spec SDF, " +
                "B: Right Nose/Lip Spec SDF, A: Face Shadow Mask) aligned to your Face mesh UV1/UV0 and computes " +
                "the recommended _NoseLineCenterUV for ToonSkin.",
                MessageType.Info);

            DrawSourceSection();
            EditorGUILayout.Space(6.0f);
            DrawBakeSettingsSection();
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
                new GUIContent("Target ToonSkin Material", "Optional material to receive _FaceSDFMap and _NoseLineCenterUV in one click."),
                m_TargetFaceMaterial,
                typeof(Material),
                false);
        }

        private void DrawBakeSettingsSection()
        {
            EditorGUILayout.LabelField("2. Bake & Landmark Options", EditorStyles.boldLabel);

            m_Options.Resolution = EditorGUILayout.IntPopup("Resolution", m_Options.Resolution, s_ResolutionLabels, s_ResolutionValues);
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
                m_OutputAssetPath = EditorGUILayout.TextField("Output PNG Path", m_OutputAssetPath);
                if (GUILayout.Button("...", GUILayout.Width(32.0f)))
                {
                    string initDir = string.IsNullOrEmpty(m_OutputAssetPath) ? "Assets" : Path.GetDirectoryName(m_OutputAssetPath);
                    string defaultName = string.IsNullOrEmpty(m_OutputAssetPath) ? "T_FaceSDF.png" : Path.GetFileName(m_OutputAssetPath);
                    string chosen = EditorUtility.SaveFilePanelInProject("Save 4-Channel Face SDF PNG", defaultName, "png", "Choose output path inside Assets/", initDir);
                    if (!string.IsNullOrEmpty(chosen))
                        m_OutputAssetPath = chosen;
                }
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

                    if (GUILayout.Button("Bake & Export RGBA8 PNG", GUILayout.Height(28.0f)))
                        RunBakeAndExport(applyToMaterial: false);
                }

                using (new EditorGUI.DisabledScope(m_TargetFaceMaterial == null))
                {
                    if (GUILayout.Button("Bake, Export & Apply to ToonSkin Material", GUILayout.Height(30.0f)))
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
                            ToonFaceSdfBaker.ApplyToMaterial(m_TargetFaceMaterial, null, in lm, out m_StatusMessage);
                        }
                    }
                }
            }
        }

        private void DrawPreviewSection()
        {
            EditorGUILayout.LabelField("4-Channel & Motion Preview", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            m_PreviewMode = (PreviewChannelMode)EditorGUILayout.EnumPopup("Preview Mode", m_PreviewMode);
            if (m_PreviewMode == PreviewChannelMode.SimulatedMotion)
                m_PreviewAzimuthDeg = EditorGUILayout.Slider("Simulated Light/View Azimuth (deg)", m_PreviewAzimuthDeg, -65.0f, 65.0f);
            if (EditorGUI.EndChangeCheck() || m_PreviewTex == null)
                RebuildPreviewTexture();

            if (m_PreviewTex != null)
            {
                float previewSize = Mathf.Min(position.width - 36.0f, 320.0f);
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
            }

            if (string.IsNullOrEmpty(m_OutputAssetPath) || m_OutputAssetPath == "Assets/T_Character_FaceSDF.png")
            {
                string meshPath = AssetDatabase.GetAssetPath(m_FaceMesh);
                string dir = !string.IsNullOrEmpty(meshPath) ? Path.GetDirectoryName(meshPath)?.Replace('\\', '/') : "Assets";
                m_OutputAssetPath = $"{dir}/T_{m_FaceMesh.name}_FaceSDF.png";
            }

            m_StatusMessage = $"Auto-populated Face Mesh '{m_FaceMesh.name}' from '{go.name}'.";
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
            m_LastResult = ToonFaceSdfBaker.Bake(m_FaceMesh, m_FaceAlbedoMap, m_BaseShadowSdfMap, in m_Options);
            m_StatusMessage = m_LastResult.Diagnostic;
            RebuildPreviewTexture();
        }

        private void RunBakeAndExport(bool applyToMaterial)
        {
            m_LastResult = ToonFaceSdfBaker.Bake(m_FaceMesh, m_FaceAlbedoMap, m_BaseShadowSdfMap, in m_Options);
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
            if (applyToMaterial && m_TargetFaceMaterial != null)
            {
                ToonFaceSdfBaker.ApplyToMaterial(m_TargetFaceMaterial, exported, in m_LastResult.Landmarks, out string applyDiag);
                msg += "\n" + applyDiag;
            }

            m_StatusMessage = msg;
            RebuildPreviewTexture();
            EditorGUIUtility.PingObject(exported);
        }

        private void RebuildPreviewTexture()
        {
            DestroyPreviewTexture();
            if (m_LastResult == null || m_LastResult.Pixels == null)
                return;

            int srcRes = m_LastResult.Resolution;
            int pvRes = Mathf.Min(srcRes, 512);
            int stride = Mathf.Max(1, srcRes / pvRes);
            var outPixels = new Color32[pvRes * pvRes];
            Color32[] src = m_LastResult.Pixels;
            Vector4 slit = m_LastResult.Landmarks.RecommendedNoseLineCenterUV;
            float invPv = 1.0f / (pvRes - 1);

            for (int y = 0; y < pvRes; y++)
            {
                int sy = Mathf.Min(y * stride, srcRes - 1);
                float v = y * invPv;
                for (int x = 0; x < pvRes; x++)
                {
                    int sx = Mathf.Min(x * stride, srcRes - 1);
                    Color32 c = src[sy * srcRes + sx];
                    switch (m_PreviewMode)
                    {
                        case PreviewChannelMode.ChannelR_Shadow:
                            outPixels[y * pvRes + x] = new Color32(c.r, 0, 0, 255);
                            break;
                        case PreviewChannelMode.ChannelG_SpecLeft:
                            outPixels[y * pvRes + x] = new Color32(c.g, c.g, c.g, 255);
                            break;
                        case PreviewChannelMode.ChannelB_SpecRight:
                            outPixels[y * pvRes + x] = new Color32(c.b, c.b, c.b, 255);
                            break;
                        case PreviewChannelMode.ChannelA_Mask:
                            outPixels[y * pvRes + x] = new Color32(c.a, c.a, c.a, 255);
                            break;
                        case PreviewChannelMode.CompositeRGBA:
                            outPixels[y * pvRes + x] = new Color32(c.r, c.g, c.b, 255);
                            break;
                        case PreviewChannelMode.SimulatedMotion:
                        default:
                        {
                            float u = x * invPv;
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
                            outPixels[y * pvRes + x] = new Color32(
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
