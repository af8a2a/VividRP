using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Camera-centered nested concentric Ocean Geometry Clipmap (single draw call, 0 B GC per frame):
    ///   - Ring 0: dense center grid (<see cref="baseCellSize"/> meters/quad) around the viewer for crisp foreground swells
    ///   - Rings 1..K-1: nested hollow concentric rings doubling cell size each level with watertight 3-triangle inner
    ///     stitching (zero T-junctions, zero cracks under large 3D Choppy Gerstner / FFT displacement)
    ///   - Outer Horizon Skirt: extends the outermost ring cleanly out to <see cref="horizonRadiusMeters"/> (e.g. 6-10 km)
    /// Snaps horizontally to integer grid increments per camera in both Play Mode and Edit Mode Scene View.
    /// </summary>
    [ExecuteAlways]
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    [AddComponentMenu("VividRP/Water/Ocean Clipmap Surface")]
    public sealed class VividOceanClipmapSurface : MonoBehaviour
    {
        [Header("Nested Clipmap Geometry")]
        [Tooltip("Sea level world-space Y height (meters).")]
        public float seaLevelY = 0.0f;

        [Range(16, 96)]
        [Tooltip("Quads per side of each concentric ring (must be divisible by 4; auto-snapped).")]
        public int ringResolution = 48;

        [Range(0.15f, 2.5f)]
        [Tooltip("Cell size (meters) of the innermost Ring 0 around the camera.")]
        public float baseCellSize = 0.50f;

        [Range(2, 9)]
        [Tooltip("Number of nested concentric LOD rings (each ring doubles coverage).")]
        public int ringCount = 7;

        [Range(500.0f, 20000.0f)]
        [Tooltip("Outer horizon skirt half-extent in meters (extends ocean seamlessly to atmospheric horizon).")]
        public float horizonRadiusMeters = 6000.0f;

        [Header("Camera Tracking")]
        [Tooltip("Follow active rendering camera horizontally using integer grid snapping (works in Play & Edit Mode).")]
        public bool followActiveCamera = true;

        [Tooltip("Grid snap step multiplier (in multiples of baseCellSize) to minimize sub-grid vertex swimming.")]
        [Range(1, 16)]
        public int snapStepMultiplier = 4;

        private MeshFilter m_MeshFilter;
        private MeshRenderer m_MeshRenderer;
        private Mesh m_ClipmapMesh;
        private Action<ScriptableRenderContext, Camera> m_BeginCameraDelegate;

        private int m_BuiltRingRes;
        private float m_BuiltCellSize;
        private int m_BuiltRingCount;
        private float m_BuiltHorizon;

        public Mesh ClipmapMesh => m_ClipmapMesh;
        public int VertexCount => m_ClipmapMesh != null ? m_ClipmapMesh.vertexCount : 0;
        public int TriangleCount => m_ClipmapMesh != null ? (int)(m_ClipmapMesh.GetIndexCount(0) / 3u) : 0;

        private void OnEnable()
        {
            m_MeshFilter = GetComponent<MeshFilter>();
            m_MeshRenderer = GetComponent<MeshRenderer>();
            if (m_MeshRenderer != null)
                m_MeshRenderer.shadowCastingMode = ShadowCastingMode.Off;

            RebuildMeshIfNeeded(force: true);

            if (m_BeginCameraDelegate == null)
                m_BeginCameraDelegate = OnBeginCameraRendering;

            RenderPipelineManager.beginCameraRendering -= m_BeginCameraDelegate;
            RenderPipelineManager.beginCameraRendering += m_BeginCameraDelegate;
        }

        private void OnDisable()
        {
            if (m_BeginCameraDelegate != null)
                RenderPipelineManager.beginCameraRendering -= m_BeginCameraDelegate;
        }

        private void OnDestroy()
        {
            if (m_ClipmapMesh != null)
            {
                CoreUtils.Destroy(m_ClipmapMesh);
                m_ClipmapMesh = null;
            }
        }

        private void OnValidate()
        {
            ringResolution = Mathf.Clamp((ringResolution / 4) * 4, 16, 96);
            baseCellSize = Mathf.Clamp(baseCellSize, 0.15f, 2.5f);
            ringCount = Mathf.Clamp(ringCount, 2, 9);
            horizonRadiusMeters = Mathf.Clamp(horizonRadiusMeters, 500.0f, 20000.0f);
            if (isActiveAndEnabled)
                RebuildMeshIfNeeded(force: false);
        }

        private void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (!followActiveCamera || !isActiveAndEnabled || camera == null || camera.cameraType == CameraType.Preview)
                return;

            SnapToCamera(camera.transform.position);
        }

        /// <summary>
        /// Snaps the clipmap center horizontally to an integer grid multiple near <paramref name="worldPos"/> (0 B GC).
        /// </summary>
        public void SnapToCamera(Vector3 worldPos)
        {
            float snapStep = Mathf.Max(baseCellSize * Mathf.Max(snapStepMultiplier, 1), 0.25f);
            float sx = Mathf.Floor(worldPos.x / snapStep + 0.5f) * snapStep;
            float sz = Mathf.Floor(worldPos.z / snapStep + 0.5f) * snapStep;

            Vector3 curr = transform.position;
            if (Mathf.Abs(curr.x - sx) > 1e-4f || Mathf.Abs(curr.y - seaLevelY) > 1e-4f || Mathf.Abs(curr.z - sz) > 1e-4f)
                transform.position = new Vector3(sx, seaLevelY, sz);
        }

        public void RebuildMeshIfNeeded(bool force = false)
        {
            int n = Mathf.Clamp((ringResolution / 4) * 4, 16, 96);
            float s0 = Mathf.Clamp(baseCellSize, 0.15f, 2.5f);
            int rings = Mathf.Clamp(ringCount, 2, 9);
            float horizon = Mathf.Max(horizonRadiusMeters, n * 0.5f * s0 * (1 << (rings - 1)) + 100.0f);

            if (!force && m_ClipmapMesh != null
                && m_BuiltRingRes == n
                && Mathf.Approximately(m_BuiltCellSize, s0)
                && m_BuiltRingCount == rings
                && Mathf.Approximately(m_BuiltHorizon, horizon))
            {
                return;
            }

            if (m_ClipmapMesh == null)
            {
                m_ClipmapMesh = new Mesh
                {
                    name = "VividOceanClipmap_Procedural",
                    hideFlags = HideFlags.DontSave
                };
            }
            else
            {
                m_ClipmapMesh.Clear();
            }

            var verts = new List<Vector3>(32768);
            var tris = new List<int>(163840);

            int halfN = n / 2;
            int quarterN = n / 4;

            // Ring 0: solid N x N center grid
            BuildCenterPatch(verts, tris, n, s0);

            // Rings 1..K-1: hollow concentric rings with watertight inner T-junction stitching
            for (int r = 1; r < rings; r++)
            {
                float cell = s0 * (1 << r);
                BuildHollowStitchedRing(verts, tris, n, halfN, quarterN, cell);
            }

            // Outer Horizon Skirt connecting outermost ring perimeter smoothly out to horizonRadiusMeters
            float outerExtent = halfN * s0 * (1 << (rings - 1));
            BuildHorizonSkirt(verts, tris, n, halfN, outerExtent, horizon);

            var normals = new Vector3[verts.Count];
            for (int i = 0; i < normals.Length; i++)
                normals[i] = Vector3.up;

            m_ClipmapMesh.indexFormat = verts.Count > 65000 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            m_ClipmapMesh.SetVertices(verts);
            m_ClipmapMesh.SetNormals(normals);
            m_ClipmapMesh.SetTriangles(tris, 0, calculateBounds: false);
            // Generous vertical bounds for large ocean swells so frustum culling never clips the ocean
            m_ClipmapMesh.bounds = new Bounds(Vector3.zero, new Vector3(horizon * 2.1f, 40.0f, horizon * 2.1f));
            m_ClipmapMesh.UploadMeshData(markNoLongerReadable: false);

            if (m_MeshFilter == null)
                m_MeshFilter = GetComponent<MeshFilter>();
            if (m_MeshFilter != null)
                m_MeshFilter.sharedMesh = m_ClipmapMesh;

            m_BuiltRingRes = n;
            m_BuiltCellSize = s0;
            m_BuiltRingCount = rings;
            m_BuiltHorizon = horizon;
        }

        private static void BuildCenterPatch(List<Vector3> verts, List<int> tris, int n, float cellSize)
        {
            int stride = n + 1;
            int baseVert = verts.Count;
            float halfExtent = n * 0.5f * cellSize;

            for (int z = 0; z <= n; z++)
            {
                float wz = -halfExtent + z * cellSize;
                for (int x = 0; x <= n; x++)
                {
                    float wx = -halfExtent + x * cellSize;
                    verts.Add(new Vector3(wx, 0.0f, wz));
                }
            }

            for (int z = 0; z < n; z++)
            {
                for (int x = 0; x < n; x++)
                {
                    int i0 = baseVert + z * stride + x;
                    int i1 = i0 + 1;
                    int i2 = i0 + stride;
                    int i3 = i2 + 1;
                    tris.Add(i0); tris.Add(i2); tris.Add(i1);
                    tris.Add(i1); tris.Add(i2); tris.Add(i3);
                }
            }
        }

        private static void BuildHollowStitchedRing(
            List<Vector3> verts,
            List<int> tris,
            int n,
            int halfN,
            int quarterN,
            float cellSize)
        {
            int stride = n + 1;
            int baseVert = verts.Count;
            float halfExtent = halfN * cellSize;

            // Coarse grid vertices for the full (n+1) x (n+1) ring layout
            for (int z = 0; z <= n; z++)
            {
                float wz = -halfExtent + z * cellSize;
                for (int x = 0; x <= n; x++)
                {
                    float wx = -halfExtent + x * cellSize;
                    verts.Add(new Vector3(wx, 0.0f, wz));
                }
            }

            int holeMin = quarterN;
            int holeMax = n - quarterN;

            // Add midpoint vertices along all 4 inner hole edges so adjacent fine-ring vertices match 1:1 (zero T-junctions)
            int midBottomStart = verts.Count; // z = holeMin, x = holeMin..holeMax-1
            for (int x = holeMin; x < holeMax; x++)
                verts.Add(new Vector3(-halfExtent + (x + 0.5f) * cellSize, 0.0f, -halfExtent + holeMin * cellSize));

            int midTopStart = verts.Count; // z = holeMax, x = holeMin..holeMax-1
            for (int x = holeMin; x < holeMax; x++)
                verts.Add(new Vector3(-halfExtent + (x + 0.5f) * cellSize, 0.0f, -halfExtent + holeMax * cellSize));

            int midLeftStart = verts.Count; // x = holeMin, z = holeMin..holeMax-1
            for (int z = holeMin; z < holeMax; z++)
                verts.Add(new Vector3(-halfExtent + holeMin * cellSize, 0.0f, -halfExtent + (z + 0.5f) * cellSize));

            int midRightStart = verts.Count; // x = holeMax, z = holeMin..holeMax-1
            for (int z = holeMin; z < holeMax; z++)
                verts.Add(new Vector3(-halfExtent + holeMax * cellSize, 0.0f, -halfExtent + (z + 0.5f) * cellSize));

            for (int z = 0; z < n; z++)
            {
                for (int x = 0; x < n; x++)
                {
                    // Skip inner cutout already covered by finer ring
                    if (x >= holeMin && x < holeMax && z >= holeMin && z < holeMax)
                        continue;

                    int v00 = baseVert + z * stride + x;         // bottom-left
                    int v10 = v00 + 1;                           // bottom-right
                    int v01 = v00 + stride;                      // top-left
                    int v11 = v01 + 1;                           // top-right

                    bool touchesBottomInner = (z == holeMin - 1) && (x >= holeMin && x < holeMax);
                    bool touchesTopInner    = (z == holeMax)     && (x >= holeMin && x < holeMax);
                    bool touchesLeftInner   = (x == holeMin - 1) && (z >= holeMin && z < holeMax);
                    bool touchesRightInner  = (x == holeMax)     && (z >= holeMin && z < holeMax);

                    if (touchesBottomInner)
                    {
                        // Top edge (v01 -> v11) meets inner fine ring midpoint m
                        int m = midBottomStart + (x - holeMin);
                        tris.Add(v00); tris.Add(v01); tris.Add(m);
                        tris.Add(v00); tris.Add(m);   tris.Add(v10);
                        tris.Add(v10); tris.Add(m);   tris.Add(v11);
                    }
                    else if (touchesTopInner)
                    {
                        // Bottom edge (v00 -> v10) meets inner fine ring midpoint m
                        int m = midTopStart + (x - holeMin);
                        tris.Add(v00); tris.Add(v01); tris.Add(m);
                        tris.Add(m);   tris.Add(v01); tris.Add(v11);
                        tris.Add(m);   tris.Add(v11); tris.Add(v10);
                    }
                    else if (touchesLeftInner)
                    {
                        // Right edge (v10 -> v11) meets inner fine ring midpoint m
                        int m = midLeftStart + (z - holeMin);
                        tris.Add(v00); tris.Add(v01); tris.Add(m);
                        tris.Add(v00); tris.Add(m);   tris.Add(v10);
                        tris.Add(v01); tris.Add(v11); tris.Add(m);
                    }
                    else if (touchesRightInner)
                    {
                        // Left edge (v00 -> v01) meets inner fine ring midpoint m
                        int m = midRightStart + (z - holeMin);
                        tris.Add(v00); tris.Add(m);   tris.Add(v10);
                        tris.Add(m);   tris.Add(v11); tris.Add(v10);
                        tris.Add(m);   tris.Add(v01); tris.Add(v11);
                    }
                    else
                    {
                        tris.Add(v00); tris.Add(v01); tris.Add(v10);
                        tris.Add(v10); tris.Add(v01); tris.Add(v11);
                    }
                }
            }
        }

        private static void BuildHorizonSkirt(
            List<Vector3> verts,
            List<int> tris,
            int n,
            int halfN,
            float innerExtent,
            float outerExtent)
        {
            if (outerExtent <= innerExtent + 1.0f)
                return;

            // Stitch perimeter matching the exact n segments per edge of the outermost ring
            int count = n * 4;
            int innerStart = verts.Count;
            float step = (innerExtent * 2.0f) / n;

            // Perimeter walk counter-clockwise (bottom -> right -> top -> left)
            for (int i = 0; i < n; i++) verts.Add(new Vector3(-innerExtent + i * step, 0.0f, -innerExtent));
            for (int i = 0; i < n; i++) verts.Add(new Vector3( innerExtent, 0.0f, -innerExtent + i * step));
            for (int i = 0; i < n; i++) verts.Add(new Vector3( innerExtent - i * step, 0.0f,  innerExtent));
            for (int i = 0; i < n; i++) verts.Add(new Vector3(-innerExtent, 0.0f,  innerExtent - i * step));

            int outerStart = verts.Count;
            float scale = outerExtent / Mathf.Max(innerExtent, 1.0f);
            for (int i = 0; i < count; i++)
            {
                Vector3 p = verts[innerStart + i];
                verts.Add(new Vector3(p.x * scale, 0.0f, p.z * scale));
            }

            for (int i = 0; i < count; i++)
            {
                int next = (i + 1) % count;
                int in0 = innerStart + i;
                int in1 = innerStart + next;
                int out0 = outerStart + i;
                int out1 = outerStart + next;
                tris.Add(in0);  tris.Add(in1);  tris.Add(out0);
                tris.Add(out0); tris.Add(in1);  tris.Add(out1);
            }
        }
    }
}
