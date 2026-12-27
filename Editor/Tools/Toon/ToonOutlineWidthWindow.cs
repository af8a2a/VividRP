using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Editor.Toon
{
    public sealed class ToonOutlineWidthWindow : EditorWindow
    {
        private Object m_Target;
        private Mesh m_Source, m_Copy;
        private Renderer m_Renderer;
        private Vector3 m_Direction = Vector3.right;
        private float m_Opposite = .35f, m_Dominant = 1.25f, m_Transition = .7f;
        private bool m_Multiply = true;
        private float m_Radius, m_Red = .8f, m_Strength = 1f;
        private ToonOutlineWidthBrush m_Brush;
        private Color[] m_Start, m_Colors;
        private Matrix4x4 m_LocalToWorld;
        private int m_Control;
        private bool m_StrokeDirty;
        private Vector2 m_Scroll;

        [MenuItem("Tools/VividRP/Toon Outline Width (Vertex R)")]
        public static void Open()
        {
            var window = GetWindow<ToonOutlineWidthWindow>("Toon Line Width");
            window.minSize = new Vector2(360, 370);
            if (!window.m_Copy)
                window.m_Target = Selection.activeObject;
        }

        private void OnEnable()
        {
            SceneView.duringSceneGui += DuringSceneGUI;
            Undo.undoRedoPerformed += StopPainting;
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= DuringSceneGUI;
            Undo.undoRedoPerformed -= StopPainting;
            StopPainting();
        }

        private static Mesh GetMesh(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer skin)
                return skin.sharedMesh;
            return renderer is MeshRenderer && renderer.TryGetComponent<MeshFilter>(out var filter)
                ? filter.sharedMesh : null;
        }

        private string ResolveTarget()
        {
            m_Renderer = m_Target is GameObject go ? go.GetComponent<Renderer>() : m_Target as Renderer;
            m_Source = m_Renderer ? GetMesh(m_Renderer) : m_Target as Mesh;
            if (m_Renderer)
            {
                if (EditorUtility.IsPersistent(m_Renderer))
                    return "Use a scene instance to assign a copy, or select a Mesh asset.";
                foreach (var material in m_Renderer.sharedMaterials)
                    if (material && material.shader && material.shader.name == "VividRP/Material/Toon/ToonFur")
                        return "ToonFur reserves vertex R for fur length.";
                if (m_Renderer is MeshRenderer mr && mr.additionalVertexStreams &&
                    mr.additionalVertexStreams.HasVertexAttribute(VertexAttribute.Color))
                    return "Additional vertex streams override this mesh's colors.";
            }
            return ToonOutlineWidthBaker.Validate(m_Source);
        }

        private void OnGUI()
        {
            using var scroll = new EditorGUILayout.ScrollViewScope(m_Scroll);
            m_Scroll = scroll.scrollPosition;
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                StopPainting();
                EditorGUILayout.HelpBox("Edit width masks outside Play Mode.", MessageType.Info);
                return;
            }

            if (!m_Copy)
            {
                m_Target = EditorGUILayout.ObjectField("Mesh / Scene Object", m_Target, typeof(Object), true);
                if (GUILayout.Button("Use Selection"))
                    m_Target = Selection.activeObject;
                string error = ResolveTarget();
                if (error != null)
                {
                    EditorGUILayout.HelpBox(error, MessageType.Info);
                    return;
                }
            }
            else
            {
                using (new EditorGUI.DisabledScope(true))
                    EditorGUILayout.ObjectField("Working Copy", m_Copy, typeof(Mesh), false);
                if (GUILayout.Button("Finish Editing Copy"))
                {
                    StopPainting();
                    m_Copy = null;
                    return;
                }
                if (!m_Source || (m_Target is not Mesh && (!m_Renderer || GetMesh(m_Renderer) != m_Copy)))
                {
                    StopPainting();
                    EditorGUILayout.HelpBox("The mesh assignment has changed. Finish and select a new target.", MessageType.Warning);
                    return;
                }
            }

            EditorGUILayout.HelpBox("R = 0 removes the outline. R = 1 uses Outline Width. For UV5 ink set Vertex R Width Influence on the material. Avoid fur assets.", MessageType.Info);
            EditorGUILayout.LabelField("Directional gradient", EditorStyles.boldLabel);
            m_Direction = EditorGUILayout.Vector3Field("Heavy side (mesh space)", m_Direction);
            if (GUILayout.Button("Reverse Direction"))
                m_Direction = -m_Direction;
            m_Multiply = EditorGUILayout.Toggle("Multiply Source R", m_Multiply);
            m_Opposite = EditorGUILayout.Slider("Opposite", m_Opposite, 0, m_Multiply ? 2 : 1);
            m_Dominant = EditorGUILayout.Slider("Heavy Side", m_Dominant, 0, m_Multiply ? 2 : 1);
            m_Transition = EditorGUILayout.Slider("Transition / Span", m_Transition, .01f, 1f);

            bool invalidAxis = !float.IsFinite(m_Direction.sqrMagnitude) || m_Direction.sqrMagnitude < 1e-8f;
            if (!m_Copy)
            {
                using (new EditorGUI.DisabledScope(invalidAxis))
                    if (GUILayout.Button(m_Renderer ? "Bake New Asset, Assign & Edit" : "Bake New Mesh Asset"))
                        CreateCopy(true);
                if (m_Renderer && GUILayout.Button("Copy & Paint Without Gradient"))
                {
                    CreateCopy(false);
                    if (m_Copy && HasTrianglesOnly())
                        StartPainting();
                }
                return;
            }
            using (new EditorGUI.DisabledScope(invalidAxis))
            {
                if (GUILayout.Button("Reapply from Source (Replaces Brush Edits)"))
                {
                    StopPainting();
                    Color[] colors = ToonOutlineWidthBaker.DirectionalColors(m_Source, m_Direction,
                        m_Opposite, m_Dominant, m_Multiply, m_Transition);
                    Undo.RegisterCompleteObjectUndo(m_Copy, "Apply Outline Gradient");
                    ToonOutlineWidthBaker.WriteColors(m_Copy, colors);
                    SaveCopy();
                }
            }
            if (!m_Renderer)
                return;
            if (!HasTrianglesOnly())
            {
                EditorGUILayout.HelpBox("The scene brush requires triangle meshes.", MessageType.Warning);
                return;
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Scene brush", EditorStyles.boldLabel);
            m_Red = EditorGUILayout.Slider("Target R", m_Red, 0f, 1f);
            m_Strength = EditorGUILayout.Slider("Strength", m_Strength, 0f, 1f);
            m_Radius = Mathf.Max(.00001f, EditorGUILayout.FloatField("World Radius", m_Radius));
            if (GUILayout.Button(m_Brush == null ? "Paint in Scene View" : "Stop Painting"))
            {
                if (m_Brush != null)
                    StopPainting();
                else
                    StartPainting();
            }
            if (m_Brush != null)
                EditorGUILayout.HelpBox("Drag on the mesh. Cyan = thin, orange = thick. Include vertices within the circle. Each stroke is saved to the copy and can be undone.", MessageType.Info);
        }

        private bool HasTrianglesOnly()
        {
            for (int i = 0; i < m_Copy.subMeshCount; ++i)
                if (m_Copy.GetTopology(i) != MeshTopology.Triangles)
                    return false;
            return true;
        }

        private void CreateCopy(bool gradient)
        {
            string path = EditorUtility.SaveFilePanelInProject("Save outline width mesh",
                m_Source.name + "_OutlineWidth", "asset", "Choose a new Mesh asset.");
            if (string.IsNullOrEmpty(path))
                return;
            path = AssetDatabase.GenerateUniqueAssetPath(path);
            var mesh = gradient
                ? ToonOutlineWidthBaker.BakeMesh(m_Source, m_Direction, m_Opposite, m_Dominant, m_Multiply, m_Transition)
                : Instantiate(m_Source);
            try
            {
                if (!mesh.HasVertexAttribute(VertexAttribute.Color))
                {
                    var white = new Color32[mesh.vertexCount];
                    System.Array.Fill(white, new Color32(255, 255, 255, 255));
                    mesh.colors32 = white;
                }
                AssetDatabase.CreateAsset(mesh, path);
                if (!EditorUtility.IsPersistent(mesh))
                    throw new System.InvalidOperationException($"Failed to create {path}.");
                m_Copy = mesh;
            }
            finally
            {
                if (!EditorUtility.IsPersistent(mesh))
                    DestroyImmediate(mesh);
            }
            if (m_Renderer)
            {
                Assign(m_Renderer, mesh);
                m_Radius = Mathf.Max(.0001f, m_Renderer.bounds.size.magnitude * .025f);
            }
            EditorGUIUtility.PingObject(mesh);
        }

        internal static void Assign(Renderer renderer, Mesh mesh)
        {
            var owner = renderer is SkinnedMeshRenderer ? (Component)renderer : renderer.GetComponent<MeshFilter>();
            Undo.RecordObject(owner, "Assign Outline Width Mesh");
            if (owner is SkinnedMeshRenderer skin)
                skin.sharedMesh = mesh;
            else
                ((MeshFilter)owner).sharedMesh = mesh;
            PrefabUtility.RecordPrefabInstancePropertyModifications(owner);
        }

        private void SaveCopy()
        {
            EditorUtility.SetDirty(m_Copy);
            AssetDatabase.SaveAssetIfDirty(m_Copy);
            SceneView.RepaintAll();
        }

        private void UpdatePose()
        {
            m_LocalToWorld = m_Renderer.transform.localToWorldMatrix;
            if (m_Renderer is SkinnedMeshRenderer skin)
            {
                var pose = new Mesh();
                try
                {
                    skin.BakeMesh(pose, false);
                    m_Brush.SetPose(pose.vertices, m_LocalToWorld);
                }
                finally { DestroyImmediate(pose); }
            }
            else
                m_Brush.SetPose(m_Copy.vertices, m_LocalToWorld);
        }

        private void StartPainting()
        {
            m_Brush = new ToonOutlineWidthBrush(m_Copy);
            m_Colors = m_Copy.colors;
            UpdatePose();
            SceneView.RepaintAll();
        }

        private void StopPainting()
        {
            if (m_Brush == null)
                return;
            EndStroke();
            m_Brush = null;
            m_Colors = null;
            Repaint();
        }

        private void EndStroke()
        {
            if (m_Control != 0 && GUIUtility.hotControl == m_Control)
                GUIUtility.hotControl = 0;
            m_Control = 0;
            m_Start = null;
            if (m_StrokeDirty && m_Copy)
                SaveCopy();
            m_StrokeDirty = false;
        }

        private void DuringSceneGUI(SceneView view)
        {
            if (m_Brush == null)
                return;
            if (!m_Copy || !m_Renderer || GetMesh(m_Renderer) != m_Copy || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                StopPainting();
                return;
            }

            var e = Event.current;
            int id = GUIUtility.GetControlID(FocusType.Passive);
            if (m_Control != 0 && e.rawType == EventType.MouseUp)
            {
                EndStroke();
                e.Use();
                return;
            }
            if (e.alt || (GUIUtility.hotControl != 0 && GUIUtility.hotControl != m_Control))
                return;
            if (e.type == EventType.Layout)
                HandleUtility.AddDefaultControl(id);
            if (e.type == EventType.MouseMove)
                view.Repaint();
            if (e.type != EventType.Repaint && e.type != EventType.MouseDown && e.type != EventType.MouseDrag)
                return;

            if (e.type == EventType.MouseDown || m_LocalToWorld != m_Renderer.transform.localToWorldMatrix)
                UpdatePose();
            int hit = m_Brush.Pick(HandleUtility.GUIPointToWorldRay(e.mousePosition), out var p, out var normal);
            if (hit < 0)
                return;
            if (e.type == EventType.Repaint)
            {
                using var scope = new Handles.DrawingScope(Color.white);
                Handles.DrawWireDisc(p, normal, m_Radius);
                foreach (int i in m_Brush.ConnectedVertices(hit, p, m_Radius))
                {
                    Vector3 v = m_Brush.Points[i];
                    Handles.color = Color.Lerp(Color.cyan, new Color(1, .4f, 0), m_Colors[i].r);
                    Handles.DotHandleCap(0, v, Quaternion.identity, .035f * HandleUtility.GetHandleSize(v), EventType.Repaint);
                }
                return;
            }
            if (e.button != 0)
                return;
            if (e.type == EventType.MouseDown && HandleUtility.nearestControl == id)
            {
                GUIUtility.hotControl = m_Control = id;
                m_Start = m_Copy.colors;
                m_Start.CopyTo(m_Colors, 0);
            }
            if (m_Control != id)
                return;
            if (m_Brush.Paint(hit, p, m_Radius, m_Red, m_Strength, m_Start, m_Colors) > 0)
            {
                if (!m_StrokeDirty)
                    Undo.RegisterCompleteObjectUndo(m_Copy, "Paint Outline Width");
                m_StrokeDirty = true;
                ToonOutlineWidthBaker.WriteColors(m_Copy, m_Colors);
                SceneView.RepaintAll();
            }
            e.Use();
        }
    }
}
