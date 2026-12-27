using System.Collections.Generic;
using UnityEngine;

namespace VividRP.Editor.Toon
{
    // Editor-only picking and connectivity. No scene colliders, layers or physics settings are changed.
    internal sealed class ToonOutlineWidthBrush
    {
        private readonly int[] m_Triangles;
        private readonly List<int>[] m_Links;
        private readonly List<int> m_Connected = new();
        private readonly HashSet<int> m_Visited = new();
        private readonly Vector3[] m_Points;

        public Vector3[] Points => m_Points;

        public ToonOutlineWidthBrush(Mesh mesh)
        {
            m_Triangles = mesh.triangles;
            m_Points = mesh.vertices;
            m_Links = new List<int>[m_Points.Length];
            // Allow a dab to cross exact UV/normal splits in the rest mesh, even in a skinned pose.
            var welded = new Dictionary<Vector3, int>();
            for (int i = 0; i < m_Points.Length; ++i)
            {
                m_Links[i] = new List<int>();
                if (welded.TryGetValue(m_Points[i], out int first))
                    Link(i, first);
                else
                    welded.Add(m_Points[i], i);
            }
            for (int i = 0; i < m_Triangles.Length; i += 3)
            {
                int a = m_Triangles[i], b = m_Triangles[i + 1], c = m_Triangles[i + 2];
                Link(a, b);
                Link(b, c);
                Link(c, a);
            }
        }

        private void Link(int a, int b)
        {
            m_Links[a].Add(b);
            m_Links[b].Add(a);
        }

        public void SetPose(Vector3[] vertices, Matrix4x4 localToWorld)
        {
            for (int i = 0; i < m_Points.Length; ++i)
                m_Points[i] = localToWorld.MultiplyPoint3x4(vertices[i]);
        }

        public int Pick(Ray ray, out Vector3 point, out Vector3 normal)
        {
            float nearest = float.PositiveInfinity;
            int hit = -1;
            normal = point = Vector3.zero;
            for (int i = 0; i < m_Triangles.Length; i += 3)
            {
                Vector3 a = m_Points[m_Triangles[i]];
                Vector3 ab = m_Points[m_Triangles[i + 1]] - a, ac = m_Points[m_Triangles[i + 2]] - a;
                Vector3 p = Vector3.Cross(ray.direction, ac);
                float det = Vector3.Dot(ab, p);
                if (det == 0f)
                    continue;
                Vector3 delta = ray.origin - a;
                float u = Vector3.Dot(delta, p) / det;
                if (u < 0f || u > 1f)
                    continue;
                Vector3 q = Vector3.Cross(delta, ab);
                float v = Vector3.Dot(ray.direction, q) / det;
                float t = Vector3.Dot(ac, q) / det;
                if (v < 0f || u + v > 1f || t <= 0f || t >= nearest)
                    continue;
                nearest = t;
                hit = i;
                Vector3 face = Vector3.Cross(ab, ac);
                normal = face / face.magnitude;
                point = ray.GetPoint(t);
            }
            return hit;
        }

        public List<int> ConnectedVertices(int hit, Vector3 point, float radius)
        {
            // Only flood from the hit triangle through vertices inside the brush. A second
            // lock of hair just behind the first must keep its own line weight.
            m_Visited.Clear();
            m_Connected.Clear();
            for (int j = 0; j < 3; ++j)
                Add(m_Triangles[hit + j]);
            for (int j = 0; j < m_Connected.Count; ++j)
                foreach (int next in m_Links[m_Connected[j]])
                    Add(next);
            return m_Connected;

            void Add(int i)
            {
                if (m_Visited.Add(i) && (m_Points[i] - point).sqrMagnitude < radius * radius)
                    m_Connected.Add(i);
            }
        }

        public int Paint(int hit, Vector3 point, float radius, float red, float strength,
            Color[] start, Color[] result)
        {
            int changed = 0;
            foreach (int i in ConnectedVertices(hit, point, radius))
            {
                // Take the strongest dab per drag, independent of mouse event frequency.
                float distance = Vector3.Distance(m_Points[i], point);
                float weight = strength * Mathf.SmoothStep(1f, 0f, distance / radius);
                float value = Mathf.Lerp(start[i].r, red, weight);
                if (Mathf.Abs(value - red) < Mathf.Abs(result[i].r - red))
                {
                    result[i].r = Mathf.Clamp01(value);
                    ++changed;
                }
            }
            return changed;
        }
    }
}
