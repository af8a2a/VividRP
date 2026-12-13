using System.IO;
using UnityEditor;
using UnityEngine;
using VividRP.Runtime;

namespace VividRP.Editor.Toon
{
    /// <summary>
    /// Artist-facing Editor tool for baking seamless 360-degree cylindrical <c>UV1</c>,
    /// object-space root-to-tip comb flow <c>UV2</c>, fur length / bare-skin masks (<c>COLOR</c>),
    /// and welded smooth normals (<c>UV7</c>) for <c>VividRP/Material/Toon/ToonFur</c>.
    /// </summary>
    public sealed class ToonFurMeshBakerWindow : EditorWindow
    {
        private GameObject m_SourceObject;
        private Mesh m_SourceMesh;
        private Texture2D m_AlbedoMap;
        private Material m_TargetFurMaterial;
        private string m_OutputAssetPath = "Assets/Baked_FurUV1_UV7.asset";

        private ToonFurBakePreset m_Preset = ToonFurBakePreset.TailSpine;
        private ToonFurMeshBakeOptions m_Options = ToonFurMeshBakeOptions.CreatePreset(ToonFurBakePreset.TailSpine);
        private int m_TargetShellCount = 28;
        private bool m_SyncMaterialTiling = true;
        private bool m_ShowAdvanced;

        private ToonFurMeshBakeReport m_LastReport;
        private bool m_HasReport;
        private string m_StatusMessage = "Drag a Tail / Ear / Tuft GameObject or Mesh, choose a preset, then Bake.";
        private Vector2 m_ScrollPos;

        [MenuItem("VividRP/Toon/Fur Shell Mesh Baker")]
        public static void OpenWindow()
        {
            var window = GetWindow<ToonFurMeshBakerWindow>("VividRP Fur Shell Mesh Baker");
            window.minSize = new Vector2(450.0f, 620.0f);
            window.Show();
        }

        private void OnGUI()
        {
            m_ScrollPos = EditorGUILayout.BeginScrollView(m_ScrollPos);

            EditorGUILayout.LabelField("VividRP ToonFur Shell Mesh Baker", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Bakes geodesic spine / conical 360-degree seamless cylindrical UV1 (with seam unwrap), " +
                "object-space combed flow UV2, fur length & bare-skin masks in COLOR.RGBA, and welded smooth " +
                "normals in UV7 while keeping UV0 intact and UV4 untouched for MotionVectors.",
                MessageType.Info);

            DrawSourceSection();
            EditorGUILayout.Space(6.0f);
            DrawPresetAndOptionsSection();
            EditorGUILayout.Space(8.0f);
            DrawActionButtons();

            if (m_HasReport)
            {
                EditorGUILayout.Space(8.0f);
                DrawReportSummary();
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
            EditorGUILayout.LabelField("1. Source Geometry & Material", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            m_SourceObject = (GameObject)EditorGUILayout.ObjectField(
                new GUIContent("Scene Object (Auto-Fill)", "Drag a Tail / CatEar / Tuft GameObject to auto-populate Mesh, Albedo, Material, and output path."),
                m_SourceObject,
                typeof(GameObject),
                true);
            if (EditorGUI.EndChangeCheck() && m_SourceObject != null)
                AutoPopulateFromObject(m_SourceObject);

            m_SourceMesh = (Mesh)EditorGUILayout.ObjectField("Source Mesh", m_SourceMesh, typeof(Mesh), false);
            m_AlbedoMap = (Texture2D)EditorGUILayout.ObjectField(
                new GUIContent("Albedo Map (Bare-Skin Mask)", "Optional albedo texture used by EarPinna preset to detect bare pink inner-ear skin."),
                m_AlbedoMap,
                typeof(Texture2D),
                false);
            m_TargetFurMaterial = (Material)EditorGUILayout.ObjectField(
                new GUIContent("Target ToonFur Material", "Optional ToonFur material to assign and sync recommended _StrandTiling."),
                m_TargetFurMaterial,
                typeof(Material),
                false);

            using (new EditorGUILayout.HorizontalScope())
            {
                m_OutputAssetPath = EditorGUILayout.TextField("Output Mesh Asset", m_OutputAssetPath);
                if (GUILayout.Button("...", GUILayout.Width(32.0f)))
                {
                    string initDir = string.IsNullOrEmpty(m_OutputAssetPath) ? "Assets" : Path.GetDirectoryName(m_OutputAssetPath);
                    string defName = string.IsNullOrEmpty(m_OutputAssetPath) ? "Baked_FurUV1_UV7.asset" : Path.GetFileName(m_OutputAssetPath);
                    string chosen = EditorUtility.SaveFilePanelInProject("Save Baked Fur Mesh Asset", defName, "asset", "Choose output path inside Assets/", initDir);
                    if (!string.IsNullOrEmpty(chosen))
                        m_OutputAssetPath = chosen;
                }
            }
        }

        private void DrawPresetAndOptionsSection()
        {
            EditorGUILayout.LabelField("2. Bake Preset & Options", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            m_Preset = (ToonFurBakePreset)EditorGUILayout.EnumPopup("Bake Preset", m_Preset);
            if (EditorGUI.EndChangeCheck())
            {
                m_Options = ToonFurMeshBakeOptions.CreatePreset(m_Preset);
                m_TargetShellCount = m_Preset == ToonFurBakePreset.TailSpine ? 32 :
                                     m_Preset == ToonFurBakePreset.EarPinna ? 20 : 28;
            }

            if (m_Preset == ToonFurBakePreset.TailSpine)
            {
                m_Options.DropSmallSpikeComponents = EditorGUILayout.Toggle("Drop Sculpted Spike Clusters", m_Options.DropSmallSpikeComponents);
                if (m_Options.DropSmallSpikeComponents)
                    m_Options.MaxSpikeTriangles = EditorGUILayout.IntField("Max Spike Triangle Count", m_Options.MaxSpikeTriangles);
                m_Options.RootSeedDirectionOS = EditorGUILayout.Vector3Field("Root Seed Direction (OS)", m_Options.RootSeedDirectionOS);
                m_Options.TaubinSmoothingPasses = EditorGUILayout.IntSlider("Taubin Smoothing Passes", m_Options.TaubinSmoothingPasses, 0, 10);
                m_Options.StabilizeTipPole = EditorGUILayout.Toggle("Stabilize Tip UV Pole", m_Options.StabilizeTipPole);
            }
            else if (m_Preset == ToonFurBakePreset.EarPinna)
            {
                m_Options.EnableBareSkinMask = EditorGUILayout.Toggle("Bare Inner-Skin Mask (COLOR.r=0)", m_Options.EnableBareSkinMask);
                if (m_Options.EnableBareSkinMask)
                {
                    EditorGUI.indentLevel++;
                    m_Options.BareSkinFacingOS = EditorGUILayout.Vector3Field("Bare Skin Facing (OS)", m_Options.BareSkinFacingOS);
                    m_Options.BareSkinCutoff = EditorGUILayout.Slider("Bare Skin Mask Cutoff", m_Options.BareSkinCutoff, 0.05f, 0.80f);
                    m_Options.BareSkinSmoothPasses = EditorGUILayout.IntSlider("Mask Feather Passes", m_Options.BareSkinSmoothPasses, 0, 12);
                    EditorGUI.indentLevel--;
                }
                m_Options.TuftGrowthBiasOS = EditorGUILayout.Vector3Field("Ear Growth Axis Bias (OS)", m_Options.TuftGrowthBiasOS);
                m_Options.MirrorAxisBySideX = EditorGUILayout.Toggle("Mirror Axis Across X=0", m_Options.MirrorAxisBySideX);
            }
            else
            {
                m_Options.TaubinSmoothingPasses = EditorGUILayout.IntSlider("Taubin Cushion Smoothing", m_Options.TaubinSmoothingPasses, 0, 8);
                m_Options.TuftGrowthBiasOS = EditorGUILayout.Vector3Field("Tuft Sweep Bias (OS)", m_Options.TuftGrowthBiasOS);
                m_Options.MirrorAxisBySideX = EditorGUILayout.Toggle("Mirror Sweep Across X=0", m_Options.MirrorAxisBySideX);
                m_Options.EnableBackFaceAntiClip = EditorGUILayout.Toggle("Back-Face Anti-Clip Taper", m_Options.EnableBackFaceAntiClip);
                if (m_Options.EnableBackFaceAntiClip)
                {
                    EditorGUI.indentLevel++;
                    m_Options.FrontFacingOS = EditorGUILayout.Vector3Field("Visible Front Axis (OS)", m_Options.FrontFacingOS);
                    m_Options.BackFaceLengthScale = EditorGUILayout.Slider("Back-Face Length Scale", m_Options.BackFaceLengthScale, 0.0f, 1.0f);
                    EditorGUI.indentLevel--;
                }
            }

            m_Options.BakeUv7SmoothNormals = EditorGUILayout.Toggle("Bake UV7 Smooth Normals", m_Options.BakeUv7SmoothNormals);

            m_ShowAdvanced = EditorGUILayout.Foldout(m_ShowAdvanced, "Advanced Length Curve & Mount Settings", true);
            if (m_ShowAdvanced)
            {
                EditorGUI.indentLevel++;
                m_Options.WeldPrecision = EditorGUILayout.FloatField("Weld Precision (steps/m)", m_Options.WeldPrecision);
                m_Options.NormalSmoothPasses = EditorGUILayout.IntSlider("Normal Smooth Passes", m_Options.NormalSmoothPasses, 0, 6);
                m_Options.RootLengthScale = EditorGUILayout.Slider("Root Length Scale", m_Options.RootLengthScale, 0.0f, 1.0f);
                m_Options.MidLengthScale = EditorGUILayout.Slider("Mid Shaft Length Scale", m_Options.MidLengthScale, 0.2f, 1.5f);
                m_Options.PlumeLengthBoost = EditorGUILayout.Slider("Plume Swell Boost", m_Options.PlumeLengthBoost, 0.0f, 1.0f);
                m_Options.TipLengthScale = EditorGUILayout.Slider("Tip Length Scale", m_Options.TipLengthScale, 0.2f, 1.2f);
                m_Options.RootTransitionEnd = EditorGUILayout.Slider("Root Transition End (s)", m_Options.RootTransitionEnd, 0.04f, 0.60f);
                m_Options.RootSocketAO = EditorGUILayout.Slider("Root Socket AO (COLOR.b)", m_Options.RootSocketAO, 0.3f, 1.0f);
                m_TargetShellCount = EditorGUILayout.IntSlider("Mount Shell Count", m_TargetShellCount, VividFurShellRenderer.MinShellCount, VividFurShellRenderer.MaxShellCount);
                m_SyncMaterialTiling = EditorGUILayout.Toggle("Sync Recommended _StrandTiling", m_SyncMaterialTiling);
                EditorGUI.indentLevel--;
            }
        }

        private void DrawActionButtons()
        {
            using (new EditorGUI.DisabledScope(m_SourceMesh == null))
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Analyze & Dry-Run Bake", GUILayout.Height(28.0f)))
                        RunDryRun();

                    if (GUILayout.Button("Bake & Save Mesh Asset", GUILayout.Height(28.0f)))
                        RunBakeAndSave(mountToSceneObject: false);
                }

                using (new EditorGUI.DisabledScope(m_SourceObject == null))
                {
                    if (GUILayout.Button("Bake, Save & Mount VividFurShellRenderer", GUILayout.Height(30.0f)))
                        RunBakeAndSave(mountToSceneObject: true);
                }
            }
        }

        private void DrawReportSummary()
        {
            EditorGUILayout.LabelField("Bake Diagnostics & Recommended Parameters", EditorStyles.boldLabel);
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"Geometry: {m_LastReport.SourceVertexCount} -> {m_LastReport.OutputVertexCount} verts | {m_LastReport.SourceTriangleCount} -> {m_LastReport.OutputTriangleCount} tris");
                EditorGUILayout.LabelField($"Components: {m_LastReport.ProcessedComponentCount} kept | {m_LastReport.DroppedSpikeComponentCount} spikes dropped ({m_LastReport.DroppedSpikeTriangleCount} tris)");
                EditorGUILayout.LabelField($"Cylindrical UV1: {m_LastReport.SeamCloneCount} seam clones | {m_LastReport.UnwrappedSeamTriangleCount} unwrapped tris | BareSkin verts: {m_LastReport.BareSkinVertexCount}");
                EditorGUILayout.LabelField($"Measured L/C: {m_LastReport.MeasuredArcLength:F3}m / {m_LastReport.MeasuredMeanCircumference:F3}m (aspect {m_LastReport.MeasuredAspectRatio:F2})");
                EditorGUILayout.Vector2Field("Recommended _StrandTiling", m_LastReport.RecommendedStrandTiling);
                EditorGUILayout.LabelField($"Validation: UV7 Smooth Normals={(m_LastReport.Uv7Baked ? "PASS" : "SKIPPED")} | UV4 MotionVectors Untouched={(m_LastReport.Uv4Preserved ? "PASS" : "WARN")}");
            }
        }

        private void AutoPopulateFromObject(GameObject go)
        {
            Mesh foundMesh = null;
            Material foundMat = null;

            if (go.TryGetComponent(out VividFurShellRenderer sr) && sr.Mesh != null)
            {
                foundMesh = sr.Mesh;
                foundMat = sr.Material;
            }
            else if (go.TryGetComponent(out MeshFilter mf) && mf.sharedMesh != null)
            {
                foundMesh = mf.sharedMesh;
                if (go.TryGetComponent(out MeshRenderer mr))
                    foundMat = mr.sharedMaterial;
            }
            else if (go.TryGetComponent(out SkinnedMeshRenderer smr) && smr.sharedMesh != null)
            {
                foundMesh = smr.sharedMesh;
                foundMat = smr.sharedMaterial;
            }

            if (foundMesh == null)
            {
                m_StatusMessage = $"No Mesh found directly on '{go.name}'.";
                return;
            }

            m_SourceMesh = foundMesh;
            if (foundMat != null)
            {
                if (foundMat.HasProperty("_BaseMap"))
                    m_AlbedoMap = foundMat.GetTexture("_BaseMap") as Texture2D;
                if (foundMat.shader != null && foundMat.shader.name.Contains("ToonFur"))
                    m_TargetFurMaterial = foundMat;
            }

            string meshPath = AssetDatabase.GetAssetPath(foundMesh);
            string dir = !string.IsNullOrEmpty(meshPath) ? Path.GetDirectoryName(meshPath)?.Replace('\\', '/') : "Assets";
            m_OutputAssetPath = $"{dir}/{foundMesh.name}_FurUV1_UV7.asset";

            // Auto-select matching preset based on object/mesh name
            string lowerName = go.name.ToLowerInvariant();
            if (lowerName.Contains("tuft"))
                m_Preset = ToonFurBakePreset.PlushTuft;
            else if (lowerName.Contains("ear") || lowerName.Contains("pinna"))
                m_Preset = ToonFurBakePreset.EarPinna;
            else
                m_Preset = ToonFurBakePreset.TailSpine;

            m_Options = ToonFurMeshBakeOptions.CreatePreset(m_Preset);
            m_TargetShellCount = m_Preset == ToonFurBakePreset.TailSpine ? 32 :
                                 m_Preset == ToonFurBakePreset.EarPinna ? 20 : 28;
            m_StatusMessage = $"Auto-populated '{foundMesh.name}' from '{go.name}' (Preset: {m_Preset}).";
        }

        private void RunDryRun()
        {
            Mesh baked = ToonFurMeshBaker.Bake(m_SourceMesh, m_AlbedoMap, in m_Options, out m_LastReport);
            m_HasReport = true;
            m_StatusMessage = m_LastReport.Diagnostic;
            if (baked != null)
                DestroyImmediate(baked);
        }

        private void RunBakeAndSave(bool mountToSceneObject)
        {
            Mesh baked = ToonFurMeshBaker.Bake(m_SourceMesh, m_AlbedoMap, in m_Options, out m_LastReport);
            m_HasReport = true;
            if (!m_LastReport.Success || baked == null)
            {
                m_StatusMessage = m_LastReport.Diagnostic;
                return;
            }

            Mesh saved = ToonFurMeshBaker.SaveMeshAsset(baked, m_OutputAssetPath, out string saveDiag);
            if (saved == null)
            {
                DestroyImmediate(baked);
                m_StatusMessage = $"{m_LastReport.Diagnostic}\n{saveDiag}";
                return;
            }

            string msg = $"{m_LastReport.Diagnostic}\n{saveDiag}";
            if (mountToSceneObject && m_SourceObject != null)
            {
                ToonFurMeshBaker.ApplyToSceneObject(
                    m_SourceObject,
                    saved,
                    m_TargetFurMaterial,
                    in m_LastReport,
                    m_TargetShellCount,
                    m_SyncMaterialTiling,
                    out string mountDiag);
                msg += "\n" + mountDiag;
            }

            m_StatusMessage = msg;
            EditorGUIUtility.PingObject(saved);
        }
    }
}
