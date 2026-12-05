using Unity.Mathematics;
using UnityEditor;
using UnityEditor.AssetImporters;
using UnityEngine;
using VividRP.Runtime.GPUDriven.Meshlets;

namespace VividRP.Editor.GPUDriven.Meshlets
{
    [CustomEditor(typeof(VividStaticMeshImporter))]
    internal sealed class VividStaticMeshImporterEditor : ScriptedImporterEditor
    {
        private enum SliceAxis { X, Y, Z }

        private SliceAxis m_Axis = SliceAxis.Z;
        private int m_Slice = -1;
        private Texture3D m_PreviewSource;
        private Texture2D m_Preview;
        private bool m_ShowLocalCards;

        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            ApplyRevertGUI();

            if (assetTarget is not VividStaticMesh staticMesh)
                return;

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Baked Asset Summary", EditorStyles.boldLabel);
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.ObjectField("Source Mesh", staticMesh.SourceMesh, typeof(Mesh), false);
            }

            // 1. Meshlet / ClusterLOD summary
            var collections = staticMesh.MeshletCollections;
            int totalMeshlets = 0;
            int totalLeafMeshlets = 0;
            int maxLodLevels = 0;
            for (int i = 0; i < collections.Count; i++)
            {
                var c = collections[i];
                if (c == null) continue;
                totalMeshlets += c.Meshlets?.Length ?? 0;
                totalLeafMeshlets += c.LeafMeshletCount;
                if (c.MeshLODLevelCount > maxLodLevels) maxLodLevels = c.MeshLODLevelCount;
            }
            EditorGUILayout.LabelField("SubMesh Meshlets", $"{collections.Count} submesh(es) · {totalMeshlets} meshlets ({totalLeafMeshlets} leaves, {maxLodLevels} LOD levels)");

            // 2. Lumen Mesh Cards (LocalCards) summary
            var localCards = staticMesh.LocalCards;
            EditorGUILayout.LabelField("Lumen Mesh Cards", $"6 base AABB + {localCards.Count} inner LocalCard(s)");
            if (localCards.Count > 0)
            {
                m_ShowLocalCards = EditorGUILayout.Foldout(m_ShowLocalCards, "Inner LocalCards", true);
                if (m_ShowLocalCards)
                {
                    EditorGUI.indentLevel++;
                    for (int i = 0; i < localCards.Count; i++)
                    {
                        var card = localCards[i];
                        EditorGUILayout.LabelField(
                            $"Card {i}",
                            $"Face={FaceLabel(card.Face)} Size=({card.Bounds.size.x:F2}, {card.Bounds.size.y:F2}, {card.Bounds.size.z:F2}) Cov={card.WeightedCoverage:F1}");
                    }
                    EditorGUI.indentLevel--;
                }
            }

            // 3. Mesh Distance Field summary + interactive slice preview
            VividMeshSdfAsset sdf = staticMesh.MeshSdf;
            if (sdf == null || sdf.DistanceField == null)
                return;

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Distance Field Preview", EditorStyles.boldLabel);
            Texture3D field = sdf.DistanceField;
            EditorGUILayout.LabelField("Baked Grid", $"{field.width} × {field.height} × {field.depth}");
            EditorGUILayout.LabelField("Voxel Size", $"{sdf.VoxelSize:G6} local units");
            EditorGUILayout.LabelField("Sign Mode", $"{sdf.SignMode} (Mostly Two-Sided: {(sdf.MostlyTwoSided ? "Yes" : "No")})");
            if (sdf.SignMode == VividMeshSdfSignMode.ThinShell)
                EditorGUILayout.LabelField("Shell Thickness", $"{sdf.ShellThickness:G6} local units");

            var axis = (SliceAxis)EditorGUILayout.EnumPopup("Slice Axis", m_Axis);
            var dimensions = new int3(field.width, field.height, field.depth);
            int maxSlice = dimensions[(int)axis] - 1;
            int startSlice = axis == m_Axis && m_Slice >= 0 ? Mathf.Min(m_Slice, maxSlice) : maxSlice / 2;
            int slice = EditorGUILayout.IntSlider("Slice", startSlice, 0, maxSlice);
            if (m_PreviewSource != field || m_Axis != axis || m_Slice != slice)
                UpdatePreview(sdf, dimensions, axis, slice);

            EditorGUILayout.LabelField("Orange inside · Blue outside · White at the surface", EditorStyles.miniLabel);
            Rect rect = GUILayoutUtility.GetRect(1f, 240f, GUILayout.ExpandWidth(true));
            EditorGUI.DrawPreviewTexture(rect, m_Preview, null, ScaleMode.ScaleToFit);
        }

        public override void OnDisable()
        {
            DestroyImmediate(m_Preview);
            base.OnDisable();
        }

        private static string FaceLabel(int face) => face switch
        {
            0 => "-X",
            1 => "+X",
            2 => "-Y",
            3 => "+Y",
            4 => "-Z",
            5 => "+Z",
            _ => face.ToString(),
        };

        private void UpdatePreview(VividMeshSdfAsset asset, int3 dimensions, SliceAxis axis, int slice)
        {
            int uAxis = axis == SliceAxis.X ? 1 : 0;
            int vAxis = axis == SliceAxis.Z ? 1 : 2;
            int width = dimensions[uAxis];
            int height = dimensions[vAxis];
            if (m_Preview == null || m_Preview.width != width || m_Preview.height != height)
            {
                DestroyImmediate(m_Preview);
                m_Preview = new Texture2D(width, height, TextureFormat.RGBA32, false)
                {
                    hideFlags = HideFlags.HideAndDontSave,
                    filterMode = FilterMode.Point,
                };
            }

            var distances = asset.DistanceField.GetPixelData<half>(0);
            var pixels = m_Preview.GetPixelData<Color32>(0);
            var inside = new Color(0.84f, 0.27f, 0.08f);
            var outside = new Color(0.06f, 0.22f, 0.54f);
            var coord = new int3();
            coord[(int)axis] = slice;
            for (int y = 0; y < height; y++)
            {
                coord[vAxis] = y;
                for (int x = 0; x < width; x++)
                {
                    coord[uAxis] = x;
                    int index = coord.x + dimensions.x * (coord.y + dimensions.y * coord.z);
                    float distance = distances[index];
                    float t = Mathf.Clamp01(math.abs(distance) / (4f * asset.VoxelSize));
                    pixels[x + y * width] = Color.Lerp(Color.white, distance < 0f ? inside : outside, t);
                }
            }
            m_Preview.Apply(false);
            m_PreviewSource = asset.DistanceField;
            m_Axis = axis;
            m_Slice = slice;
        }
    }
}
