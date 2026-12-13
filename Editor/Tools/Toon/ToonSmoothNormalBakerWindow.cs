using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace VividRP.Editor.Toon
{
    /// <summary>
    /// Utility window for baking tangent-space smoothed outline normals into UV7 (TEXCOORD7)
    /// and inspecting character mesh channel readiness (UV4 MotionVector safety, UV7, VertexColor).
    /// </summary>
    public sealed class ToonSmoothNormalBakerWindow : EditorWindow
    {
        private Mesh m_SourceMesh;
        private GameObject m_SourcePrefabOrObject;
        private float m_WeldEpsilon = 1e-4f;
        private bool m_AreaAngleWeighted = true;
        private string m_StatusMessage = "Select a Mesh or Character GameObject to inspect or bake UV7 smooth normals.";

        [MenuItem("Tools/VividRP/Toon Smooth Normal Baker (UV7)")]
        public static void OpenWindow()
        {
            var window = GetWindow<ToonSmoothNormalBakerWindow>("Toon UV7 Baker");
            window.minSize = new Vector2(420.0f, 290.0f);
            window.Show();
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("VividRP Toon Outline Smooth Normal Baker (UV7)", EditorStyles.boldLabel);
            EditorGUILayout.HelpBox(
                "Bakes seam-welded tangent-space smooth normals into UV7 (TEXCOORD7) for SkinnedMesh-safe inverted-hull outlines. " +
                "UV4 (TEXCOORD4) is strictly preserved for VividRP SkinnedMeshRenderer motion vectors.",
                MessageType.Info);

            EditorGUILayout.Space(4.0f);
            m_SourceMesh = (Mesh)EditorGUILayout.ObjectField("Single Mesh", m_SourceMesh, typeof(Mesh), false);
            m_SourcePrefabOrObject = (GameObject)EditorGUILayout.ObjectField(
                "Character GameObject / Prefab",
                m_SourcePrefabOrObject,
                typeof(GameObject),
                true);

            EditorGUILayout.Space(4.0f);
            m_WeldEpsilon = EditorGUILayout.FloatField("Position Weld Epsilon", m_WeldEpsilon);
            m_AreaAngleWeighted = EditorGUILayout.Toggle("Angle-Weighted Face Normals", m_AreaAngleWeighted);

            EditorGUILayout.Space(6.0f);
            using (new EditorGUI.DisabledScope(m_SourceMesh == null))
            {
                if (GUILayout.Button("Bake Single Mesh to Cloned .asset (UV7)"))
                    BakeSingleMeshAsset(m_SourceMesh);
            }

            using (new EditorGUI.DisabledScope(m_SourcePrefabOrObject == null))
            {
                if (GUILayout.Button("Inspect & Bake All Child Meshes to Cloned .asset Files"))
                    BakeHierarchyMeshes(m_SourcePrefabOrObject);
            }

            if (m_SourceMesh != null)
            {
                EditorGUILayout.Space(6.0f);
                DrawMeshDiagnostics(m_SourceMesh);
            }

            if (!string.IsNullOrEmpty(m_StatusMessage))
            {
                EditorGUILayout.Space(6.0f);
                EditorGUILayout.HelpBox(m_StatusMessage, MessageType.None);
            }
        }

        private void DrawMeshDiagnostics(Mesh mesh)
        {
            var uv4 = new List<Vector4>();
            var uv7 = new List<Vector3>();
            mesh.GetUVs(ToonSmoothNormalBaker.ReservedMotionVectorUvChannel, uv4);
            mesh.GetUVs(ToonSmoothNormalBaker.TargetUvChannel, uv7);

            bool hasColors = mesh.colors32 != null && mesh.colors32.Length == mesh.vertexCount;
            bool hasTangents = mesh.tangents != null && mesh.tangents.Length == mesh.vertexCount;

            EditorGUILayout.LabelField("Mesh Channel Inspection", EditorStyles.boldLabel);
            EditorGUILayout.LabelField($"Vertices: {mesh.vertexCount} | Submeshes: {mesh.subMeshCount}");
            EditorGUILayout.LabelField($"Tangents: {(hasTangents ? "Present" : "Missing (will auto-compute)")}");
            EditorGUILayout.LabelField($"VertexColor (R:Width G:ZOffset B:AO A:Tip): {(hasColors ? "Present" : "Default White")}");
            EditorGUILayout.LabelField($"UV4 (Reserved MV): {(uv4.Count > 0 ? $"Has {uv4.Count} entries (preserved)" : "Empty (safe)")}");
            EditorGUILayout.LabelField($"UV7 (Smooth Normal TS): {(uv7.Count == mesh.vertexCount ? "Baked" : "Not baked")}");
        }

        private void BakeSingleMeshAsset(Mesh sourceMesh)
        {
            var options = BuildOptions();
            Mesh baked = ToonSmoothNormalBaker.CreateBakedMeshCopy(sourceMesh, in options, out string diagnostic);
            if (baked == null)
            {
                m_StatusMessage = $"Bake failed: {diagnostic}";
                return;
            }

            string outPath = SaveBakedMeshAsset(sourceMesh, baked);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            m_StatusMessage = $"{diagnostic}\nSaved: {outPath}";
            Selection.activeObject = baked;
        }

        private void BakeHierarchyMeshes(GameObject root)
        {
            var uniqueMeshes = new HashSet<Mesh>();
            foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: true))
            {
                if (smr.sharedMesh != null)
                    uniqueMeshes.Add(smr.sharedMesh);
            }

            foreach (var mf in root.GetComponentsInChildren<MeshFilter>(includeInactive: true))
            {
                if (mf.sharedMesh != null)
                    uniqueMeshes.Add(mf.sharedMesh);
            }

            if (uniqueMeshes.Count == 0)
            {
                m_StatusMessage = $"No MeshFilter or SkinnedMeshRenderer meshes found under '{root.name}'.";
                return;
            }

            var options = BuildOptions();
            int succeeded = 0;
            foreach (var mesh in uniqueMeshes)
            {
                Mesh baked = ToonSmoothNormalBaker.CreateBakedMeshCopy(mesh, in options, out string diagnostic);
                if (baked == null)
                {
                    Debug.LogError($"[VividRP ToonSmoothNormalBaker] {diagnostic}", mesh);
                    continue;
                }

                string outPath = SaveBakedMeshAsset(mesh, baked);
                Debug.Log($"[VividRP ToonSmoothNormalBaker] {diagnostic} -> {outPath}", baked);
                succeeded++;
            }

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            m_StatusMessage = $"Baked {succeeded} / {uniqueMeshes.Count} unique meshes from '{root.name}' into UV7 .asset copies.";
        }

        private ToonSmoothNormalBakeOptions BuildOptions()
        {
            return new ToonSmoothNormalBakeOptions
            {
                PositionWeldEpsilon = Mathf.Max(m_WeldEpsilon, 1e-6f),
                AreaAngleWeighted = m_AreaAngleWeighted,
                ValidateUv4Untouched = true,
            };
        }

        private static string SaveBakedMeshAsset(Mesh sourceMesh, Mesh bakedMesh)
        {
            string sourcePath = AssetDatabase.GetAssetPath(sourceMesh);
            string directory = !string.IsNullOrEmpty(sourcePath) ? Path.GetDirectoryName(sourcePath) : "Assets";
            if (string.IsNullOrEmpty(directory))
                directory = "Assets";

            string outPath = AssetDatabase.GenerateUniqueAssetPath(
                Path.Combine(directory, $"{bakedMesh.name}.asset").Replace('\\', '/'));
            AssetDatabase.CreateAsset(bakedMesh, outPath);
            return outPath;
        }
    }
}
