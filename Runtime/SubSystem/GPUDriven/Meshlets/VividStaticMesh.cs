using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace VividRP.Runtime.GPUDriven.Meshlets
{
    /// <summary>
    /// Unified GPU-Driven and Lumen static mesh asset (isomorphic to UE5 UStaticMesh).
    /// Aggregates source Mesh reference, per-submesh Meshlet/ClusterLOD sub-assets,
    /// baked Mesh SDF sub-asset, and pre-clustered Lumen inner LocalCards metadata.
    /// </summary>
    public sealed class VividStaticMesh : ScriptableObject
    {
        [Serializable]
        public struct BakedLocalCard
        {
            public Bounds Bounds;
            public int Face;
            public float WeightedCoverage;
        }

        [NoAutoStaticsCleanup]
        private static uint s_GlobalRevision = 1u;

        [SerializeField] private Mesh m_SourceMesh;
        [SerializeField] private VividMeshletCollectionAsset[] m_MeshletCollections = Array.Empty<VividMeshletCollectionAsset>();
        [SerializeField] private VividMeshSdfAsset m_MeshSdf;
        [SerializeField] private BakedLocalCard[] m_LocalCards = Array.Empty<BakedLocalCard>();
        [SerializeField, HideInInspector] private uint m_ContentVersion = 1u;

        internal static uint GlobalRevision => s_GlobalRevision;

        public Mesh SourceMesh => m_SourceMesh;

        public IReadOnlyList<VividMeshletCollectionAsset> MeshletCollections => m_MeshletCollections;

        public VividMeshSdfAsset MeshSdf => m_MeshSdf != null
            && m_MeshSdf.SourceMesh == m_SourceMesh
            && m_MeshSdf.DistanceField != null
            ? m_MeshSdf
            : null;

        public IReadOnlyList<BakedLocalCard> LocalCards => m_LocalCards;

        public int SubMeshCount => m_SourceMesh != null ? Mathf.Max(1, m_SourceMesh.subMeshCount) : 0;

        public uint ContentVersion => m_ContentVersion;

        public VividMeshletCollectionAsset GetMeshletCollection(int subMeshIndex)
        {
            if (subMeshIndex < 0 || m_MeshletCollections == null || subMeshIndex >= m_MeshletCollections.Length)
                return null;
            return m_MeshletCollections[subMeshIndex];
        }

        internal void Initialize(
            Mesh sourceMesh,
            VividMeshletCollectionAsset[] meshletCollections,
            VividMeshSdfAsset meshSdf,
            BakedLocalCard[] localCards)
        {
            m_SourceMesh = sourceMesh;
            m_MeshletCollections = meshletCollections ?? Array.Empty<VividMeshletCollectionAsset>();
            m_MeshSdf = meshSdf;
            m_LocalCards = localCards ?? Array.Empty<BakedLocalCard>();
            m_ContentVersion = IncrementRevision(m_ContentVersion);
            s_GlobalRevision = IncrementRevision(s_GlobalRevision);
        }

        private static uint IncrementRevision(uint revision)
        {
            unchecked
            {
                revision++;
                return revision == 0u ? 1u : revision;
            }
        }

#if UNITY_EDITOR
        private void OnValidate() => s_GlobalRevision = IncrementRevision(s_GlobalRevision);
#endif

        private void OnDestroy() => s_GlobalRevision = IncrementRevision(s_GlobalRevision);
    }
}
