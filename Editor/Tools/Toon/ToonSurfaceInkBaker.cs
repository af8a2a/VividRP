using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Editor.Toon
{
    /// <summary>
    /// Non-destructive authoring for UV strips. One monotone UV0 path per index-connected
    /// island. Never weld UV seams or silently split vertices of a skinned mesh.
    /// </summary>
    [CreateAssetMenu(menuName = "VividRP/Toon/Surface Ink Baker", fileName = "SurfaceInk")]
    public sealed class ToonSurfaceInkBaker : ScriptableObject
    {
        public enum Axis { U, V }

        [Serializable]
        public sealed class Stroke
        {
            [Tooltip("Any vertex of this connected strip. Indices refer to the imported mesh.")]
            public int seedVertex;
            public Axis along = Axis.V;
            [Tooltip("Ordered UV0 coordinates from root to tip, strictly monotone along the chosen axis.")]
            public Vector2[] path;
            [Min(0)] public float width = 1;
            [Range(0, 1)] public float flow = 1;
        }

        public Mesh source;
        public Stroke[] strokes;
        public AnimationCurve pressure = AnimationCurve.Constant(0, 1, 1);
        public AnimationCurve flow = AnimationCurve.Constant(0, 1, 1);
        public AnimationCurve dryMask = AnimationCurve.Constant(0, 1, 1);

        [Header("Hair and bangs")]
        [Tooltip("Fit smooth strips in the rest pose. Requires an unused UV6 and Curved Strips on the material.")]
        public bool fitCurves;
        [Tooltip("Object-space normal of the plane in which the strips should be smooth.")]
        public Vector3 curvePlaneNormal = Vector3.forward;
        [Range(.025f, .15f)] public float smoothingRadius = .07f;
        [Tooltip("Finish slightly before the end of the available strip.")]
        [Range(0, .1f)] public float tipInset = .025f;

        [ContextMenu("Bake New UV5 Mesh and Ink Profile")]
        private void BakeAssets()
        {
            string path = AssetDatabase.GetAssetPath(this);
            if (!path.StartsWith("Assets/", StringComparison.Ordinal))
                throw new InvalidOperationException("Create the ink recipe under Assets first.");
            string prefix = path.Substring(0, path.Length - Path.GetExtension(path).Length);
            var mesh = BakeMesh();
            var profile = BakeProfile();
            AssetDatabase.CreateAsset(mesh, AssetDatabase.GenerateUniqueAssetPath(prefix + "_UV5.asset"));
            AssetDatabase.CreateAsset(profile, AssetDatabase.GenerateUniqueAssetPath(prefix + "_Profile.asset"));
            Selection.activeObject = mesh;
        }

        public Texture2D BakeProfile()
        {
            const int size = 256;
            var pixels = new Color[size];
            for (int i = 0; i < size; ++i)
            {
                float t = (i + 0.5f) / size;
                pixels[i] = new Color(pressure.Evaluate(t), flow.Evaluate(t), dryMask.Evaluate(t), 1);
            }
            var texture = new Texture2D(size, 1, TextureFormat.RGBA32, true, true)
            {
                name = name + "_Profile",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Trilinear
            };
            texture.SetPixels(pixels);
            texture.Apply(true);
            return texture;
        }

        public Mesh BakeMesh()
        {
            if (!source || !source.isReadable || !source.HasVertexAttribute(VertexAttribute.TexCoord0))
                throw new InvalidOperationException("Ink requires a readable source mesh with UV0.");
            if (source.HasVertexAttribute(VertexAttribute.TexCoord5))
                throw new InvalidOperationException($"{source.name} already uses UV5.");
            if (fitCurves && source.HasVertexAttribute(VertexAttribute.TexCoord6))
                throw new InvalidOperationException($"{source.name} already uses UV6. Use straight strips or a different mesh.");
            if (strokes == null || strokes.Length == 0)
                throw new InvalidOperationException("Add at least one ink stroke.");
            for (int i = 0; i < source.subMeshCount; ++i)
                if (source.GetTopology(i) != MeshTopology.Triangles)
                    throw new InvalidOperationException("Ink strips require triangles.");

            int[] parent = new int[source.vertexCount];
            for (int i = 0; i < parent.Length; ++i)
                parent[i] = i;
            int[] triangles = source.triangles;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                int root = Root(parent, triangles[i]);
                parent[Root(parent, triangles[i + 1])] = root;
                parent[Root(parent, triangles[i + 2])] = root;
            }

            var marked = new HashSet<int>();
            var ink = new Vector4[source.vertexCount];
            Vector2[] uv = source.uv;
            foreach (Stroke stroke in strokes)
            {
                if (stroke == null || (uint)stroke.seedVertex >= parent.Length ||
                    stroke.path == null || stroke.path.Length < 2 ||
                    !float.IsFinite(stroke.width) || stroke.width <= 0 ||
                    !float.IsFinite(stroke.flow) || stroke.flow < 0 || stroke.flow > 1)
                    throw new ArgumentException("Invalid ink seed, control points, width or flow.");
                int island = Root(parent, stroke.seedVertex);
                if (!marked.Add(island))
                    throw new ArgumentException($"Multiple strokes on the island of vertex {stroke.seedVertex}.");
                WriteStrip(stroke, parent, island, uv, ink);
            }

            // A valid stroke must intersect a triangle within its finite length.
            for (int i = 0; i < triangles.Length && marked.Count > 0; i += 3)
            {
                int root = Root(parent, triangles[i]);
                if (!marked.Contains(root))
                    continue;
                var a = ink[triangles[i]];
                var b = ink[triangles[i + 1]];
                var c = ink[triangles[i + 2]];
                // Both intersections may be outside [0,1] for a short stroke within one face.
                float lo = float.PositiveInfinity, hi = float.NegativeInfinity;
                Extend(a, b, ref lo, ref hi);
                Extend(b, c, ref lo, ref hi);
                Extend(c, a, ref lo, ref hi);
                if (lo < hi && lo < 1 && hi > 0)
                    marked.Remove(root);
            }
            if (marked.Count != 0)
                throw new ArgumentException("An ink path misses its strip. Check UV0 and the seed vertices.");

            Vector3[] curves = null;
            if (fitCurves)
            {
                for (int i = 0; i < parent.Length; ++i)
                    parent[i] = Root(parent, i);
                curves = new Vector3[ink.Length];
                Vector3[] positions = source.vertices;
                foreach (Stroke stroke in strokes)
                    ToonInkCurveFit.Fit(positions, triangles, parent, stroke.seedVertex, curvePlaneNormal,
                        smoothingRadius, tipInset, ink, curves);
            }

            Mesh copy = Instantiate(source);
            copy.name = source.name + "_InkUV5";
            copy.SetUVs(5, ink);
            if (curves != null)
                copy.SetUVs(6, curves);
            return copy;
        }

        private static int Root(int[] parent, int i)
        {
            while (parent[i] != i)
            {
                parent[i] = parent[parent[i]];
                i = parent[i];
            }
            return i;
        }

        private static void Extend(Vector4 a, Vector4 b, ref float lo, ref float hi)
        {
            if (a.y == b.y || a.y * b.y > 0)
                return;
            float s = Mathf.LerpUnclamped(a.x, b.x, a.y / (a.y - b.y));
            lo = Mathf.Min(lo, s);
            hi = Mathf.Max(hi, s);
        }

        private static void WriteStrip(Stroke stroke, int[] parent, int island, Vector2[] uv, Vector4[] ink)
        {
            Vector2[] path = stroke.path;
            int u = (int)stroke.along;
            int v = 1 - u;
            float sign = Mathf.Sign(path[^1][u] - path[0][u]);
            var arc = new float[path.Length];
            for (int j = 1; j < path.Length; ++j)
            {
                arc[j] = arc[j - 1] + Vector2.Distance(path[j], path[j - 1]);
                if (!float.IsFinite(arc[j]) || sign * (path[j][u] - path[j - 1][u]) <= 1e-7f)
                    throw new ArgumentException($"Ink path at vertex {stroke.seedVertex} must be monotone.");
            }

            for (int i = 0; i < ink.Length; ++i)
            {
                if (Root(parent, i) != island)
                    continue;
                int j = 1;
                while (j < path.Length - 1 && sign * (uv[i][u] - path[j][u]) > 0)
                    ++j;
                Vector2 a = path[j - 1], b = path[j];
                // Keep s outside [0,1] beyond either end so even a tip inside a triangle tapers.
                float t = (uv[i][u] - a[u]) / (b[u] - a[u]);
                float s = Mathf.LerpUnclamped(arc[j - 1], arc[j], t) / arc[^1];
                float d = uv[i][v] - Mathf.LerpUnclamped(a[v], b[v], t);
                ink[i] = new Vector4(s, d, stroke.width, stroke.flow);
            }
        }
    }
}
