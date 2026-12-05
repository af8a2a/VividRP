using UnityEngine;

namespace VividRP.Runtime.GPUDriven.Meshlets
{
    public enum VividMeshSdfSignMode
    {
        Auto,
        Solid,
        ThinShell,
    }

    public sealed class VividMeshSdfAsset : ScriptableObject
    {
        [SerializeField] private Mesh m_SourceMesh;
        [SerializeField] private Texture3D m_DistanceField;
        [SerializeField] private Bounds m_GeometryBounds;
        [SerializeField] private Vector3 m_SampleOrigin;
        [SerializeField] private float m_VoxelSize;
        [SerializeField] private VividMeshSdfSignMode m_SignMode;
        [SerializeField] private float m_ShellThickness;

        [SerializeField, Tooltip("Use the mostly two-sided Mesh Cards depth bias for this distance field.")] private bool m_MostlyTwoSided;

        public bool MostlyTwoSided => m_MostlyTwoSided;
        public Mesh SourceMesh => m_SourceMesh;
        public Texture3D DistanceField => m_DistanceField;
        public Bounds GeometryBounds => m_GeometryBounds;
        /// <summary>Mesh-local center of texel (0, 0, 0).</summary>
        public Vector3 SampleOrigin => m_SampleOrigin;
        public float VoxelSize => m_VoxelSize;
        public VividMeshSdfSignMode SignMode => m_SignMode;
        public float ShellThickness => m_ShellThickness;

        private static uint s_GlobalRevision = 1u;

        internal static uint GlobalRevision => s_GlobalRevision;

        private static void IncrementGlobalRevision()
        {
            unchecked
            {
                s_GlobalRevision++;
                if (s_GlobalRevision == 0u)
                    s_GlobalRevision = 1u;
            }
        }

        internal void Initialize(
            Mesh sourceMesh,
            Texture3D distanceField,
            Bounds geometryBounds,
            Vector3 sampleOrigin,
            float voxelSize,
            VividMeshSdfSignMode signMode,
            float shellThickness,
            bool mostlyTwoSided = false)
        {
            m_SourceMesh = sourceMesh;
            m_DistanceField = distanceField;
            m_GeometryBounds = geometryBounds;
            m_SampleOrigin = sampleOrigin;
            m_VoxelSize = voxelSize;
            m_SignMode = signMode;
            m_ShellThickness = shellThickness;
            m_MostlyTwoSided = mostlyTwoSided;
            IncrementGlobalRevision();
        }

#if UNITY_EDITOR
        private void OnValidate() => IncrementGlobalRevision();
#endif

        private void OnDestroy() => IncrementGlobalRevision();
    }
}
