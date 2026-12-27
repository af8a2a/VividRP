using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Samples.ToonLookDev
{
    /// <summary>
    /// A single rigid, star-shaped jaw patch. The paired edge data is baked once by the
    /// LookDev builder. The ordinary VividToonOutline renderer list draws its ribbon.
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(MeshRenderer), typeof(MeshFilter))]
    public sealed class ToonJawContourProbe : MonoBehaviour
    {
        public const int SampleCount = 128;
        private static readonly int s_ObjectToView = Shader.PropertyToID("_JawObjectToView");
        private static readonly int s_ViewToObject = Shader.PropertyToID("_JawViewToObject");
        private static readonly int s_Smoothing = Shader.PropertyToID("_JawSmoothing");
        private static readonly int s_Probe = Shader.PropertyToID("_JawProbe");
        private static readonly int s_Ortho = Shader.PropertyToID("_JawOrtho");
        private static readonly int s_EdgeCount = Shader.PropertyToID("_JawEdgeCount");
        private static readonly int s_Edges = Shader.PropertyToID("_JawEdges");
        private static readonly int s_Curve = Shader.PropertyToID("_JawCurve");

        [SerializeField] private ComputeShader m_Compute;
        [SerializeField, HideInInspector] private Vector4[] m_EdgeVertices;
        [SerializeField] private Vector3 m_Center;
        [SerializeField, Range(15, 80)] private float m_HalfAngle = 61;
        [Tooltip("Smooth the projected contour and anchor pressure to ordered rays during silhouette edge changes.")]
        [SerializeField, Range(0, 1)] private float m_Stability;

        public float Stability
        {
            get => m_Stability;
            set => m_Stability = Mathf.Clamp01(value);
        }

        private GraphicsBuffer m_Edges;
        private GraphicsBuffer m_Curve;
        private MeshRenderer m_Renderer;
        private CommandBuffer m_Commands;
        private int m_Kernel;

        public void Configure(ComputeShader compute, Vector4[] edgeVertices, Vector3 center)
        {
            if (!compute || edgeVertices == null || edgeVertices.Length == 0 || edgeVertices.Length % 4 != 0)
                throw new ArgumentException("Expected a compute shader and groups of four edge vertices.");
            if (isActiveAndEnabled)
                OnDisable();
            m_Compute = compute;
            m_EdgeVertices = edgeVertices;
            m_Center = center;
            if (isActiveAndEnabled)
                OnEnable();
        }

        private void OnEnable()
        {
#if UNITY_EDITOR
            // Scene collection can deserialize ExecuteAlways components with a Null graphics device.
            // Preserve the serialized renderer and shader references for the actual Player.
            if (UnityEditor.BuildPipeline.isBuildingPlayer || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null)
                return;
#endif
            m_Renderer = GetComponent<MeshRenderer>();
            m_Renderer.enabled = false;
            if (!m_Compute || m_EdgeVertices == null || m_EdgeVertices.Length == 0 || !SystemInfo.supportsComputeShaders)
                return;

            m_Kernel = m_Compute.FindKernel("TraceJaw");
            m_Compute.GetKernelThreadGroupSizes(m_Kernel, out uint x, out uint y, out uint z);
            if (x != SampleCount || y != 1 || z != 1)
                throw new InvalidOperationException("Jaw curve kernel and ribbon sample counts differ.");
            m_Edges = new GraphicsBuffer(GraphicsBuffer.Target.Structured, m_EdgeVertices.Length, 4 * sizeof(float));
            m_Edges.SetData(m_EdgeVertices);
            // First half: object position + arc coordinate. Second half includes the selected edge and its t.
            m_Curve = new GraphicsBuffer(GraphicsBuffer.Target.Structured, SampleCount * 2, 4 * sizeof(float));
            m_Commands = new CommandBuffer { name = "Toon LookDev / Trace Jaw" };
            var properties = new MaterialPropertyBlock();
            properties.SetBuffer(s_Curve, m_Curve);
            properties.SetBuffer(s_Edges, m_Edges);
            m_Renderer.SetPropertyBlock(properties);
            m_Renderer.enabled = true;
            RenderPipelineManager.beginCameraRendering += Trace;
#if UNITY_EDITOR
            UnityEditor.Undo.undoRedoPerformed += UploadEdgeWidths;
#endif
        }

        private void Trace(ScriptableRenderContext context, Camera camera)
        {
            if (!m_Renderer.enabled || (camera.cullingMask & (1 << gameObject.layer)) == 0)
                return;
            var cmd = m_Commands;
            cmd.Clear();
            Matrix4x4 objectToView = camera.worldToCameraMatrix * transform.localToWorldMatrix;
            cmd.SetComputeMatrixParam(m_Compute, s_ObjectToView, objectToView);
            // Bound the correction to half a pixel at 1440p, proportionally scaled at
            // other resolutions. The same projection factor works for orthographic views.
            float inverseLimit = m_Stability > 0 ? camera.projectionMatrix.m11 * 1440f : 0f;
            cmd.SetComputeVectorParam(m_Compute, s_Smoothing,
                new Vector4(m_Stability, inverseLimit * inverseLimit, 0, 0));
            if (m_Stability > 0)
                cmd.SetComputeMatrixParam(m_Compute, s_ViewToObject, objectToView.inverse);
            cmd.SetComputeVectorParam(m_Compute, s_Probe, new Vector4(m_Center.x, m_Center.y, m_Center.z, m_HalfAngle * Mathf.Deg2Rad));
            cmd.SetComputeIntParam(m_Compute, s_Ortho, camera.orthographic ? 1 : 0);
            cmd.SetComputeIntParam(m_Compute, s_EdgeCount, m_EdgeVertices.Length / 4);
            cmd.SetComputeBufferParam(m_Compute, m_Kernel, s_Edges, m_Edges);
            cmd.SetComputeBufferParam(m_Compute, m_Kernel, s_Curve, m_Curve);
            cmd.DispatchCompute(m_Compute, m_Kernel, 1, 1, 1);
            context.ExecuteCommandBuffer(cmd);
        }

#if UNITY_EDITOR
        public void RefreshVertexWidths(Vector4[] edgeVertices)
        {
            if (m_EdgeVertices == null || edgeVertices == null || edgeVertices.Length != m_EdgeVertices.Length)
                throw new ArgumentException("Expected the same baked Kuro jaw edges.");
            for (int i = 0; i < edgeVertices.Length; ++i)
            {
                if ((Vector3)edgeVertices[i] != (Vector3)m_EdgeVertices[i])
                    throw new ArgumentException("Kuro jaw geometry changed. Rebuild the contour before refreshing widths.");
            }
            m_EdgeVertices = edgeVertices;
            UploadEdgeWidths();
        }

        private void UploadEdgeWidths() => m_Edges?.SetData(m_EdgeVertices);

        // Explicit synchronous check after a diagnostic Camera.Render(), outside the render path.
        public void ReadSamples(Vector4[] result) => m_Curve.GetData(result);
#endif

        private void OnDisable()
        {
#if UNITY_EDITOR
            UnityEditor.Undo.undoRedoPerformed -= UploadEdgeWidths;
#endif
            RenderPipelineManager.beginCameraRendering -= Trace;
            if (m_Renderer)
            {
                m_Renderer.enabled = false;
                m_Renderer.SetPropertyBlock(null);
                m_Renderer = null;
            }
            m_Commands?.Release();
            m_Commands = null;
            m_Edges?.Dispose();
            m_Edges = null;
            m_Curve?.Dispose();
            m_Curve = null;
        }
    }
}
