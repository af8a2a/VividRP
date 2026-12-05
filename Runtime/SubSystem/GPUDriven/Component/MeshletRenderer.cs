using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.GPUDriven.Meshlets;
using VividRP.Runtime.PrimitiveScene;

namespace VividRP.Runtime.GPUDriven
{
    [DisallowMultipleComponent]
    [ExecuteAlways]
    public class MeshletRenderer : MonoBehaviour
    {
        [Flags]
        private enum RendererTrackingDirtyFlags : byte
        {
            None = 0,
            RenderData = 1 << 0,
            Resources = 1 << 1,
            All = RenderData | Resources,
        }

        [SerializeField, Tooltip("Unified static mesh asset (Mesh + Meshlets + Mesh SDF + LocalCards). When assigned, overrides legacy m_SourceMesh / m_MeshletCollections / m_MeshSdf fields.")]
        private VividStaticMesh m_StaticMesh;

        [SerializeField, HideInInspector, Tooltip("Legacy migration-only: superseded by m_StaticMesh.SourceMesh.")]
        private Mesh m_SourceMesh;

        [SerializeField, Tooltip("Legacy migration-only: superseded by m_MaterialProxies[i].SourceMaterial.")]
        private Material[] m_SourceMaterials = Array.Empty<Material>();

        [SerializeField]
        private bool m_SourceRenderingEnabled = true;

        [SerializeField]
        private ShadowCastingMode m_ShadowCastingMode = ShadowCastingMode.On;

        [SerializeField]
        private bool m_ReceiveShadows = true;

        [SerializeField]
        private MotionVectorGenerationMode m_MotionVectorGenerationMode = MotionVectorGenerationMode.Object;

        [SerializeField]
        private uint m_RenderingLayerMask = 1u;

        [SerializeField]
        private bool m_SourceWasSkinned;

        [SerializeField, Tooltip("Legacy migration-only: superseded by m_StaticMesh.MeshletCollections.")]
        private VividMeshletCollectionAsset[] m_MeshletCollections = Array.Empty<VividMeshletCollectionAsset>();

        [SerializeField, Tooltip("Legacy migration-only: superseded by m_StaticMesh.MeshSdf.")]
        private VividMeshSdfAsset m_MeshSdf;

        [SerializeField, Tooltip("Optional baked sparse distance field for Global SDF composition.")]
        private VividSparseMeshDistanceField m_SparseDistanceField;

        [SerializeField, Tooltip("Scale already applied to the vertices of the imported distance field, in Unity axis order.")]
        private Vector3 m_SparseFieldBakeScale = Vector3.one;

        internal VividSparseMeshDistanceField SparseDistanceField => m_SourceWasSkinned ? null : m_SparseDistanceField;
        internal Vector3 SparseFieldBakeScale => m_SparseFieldBakeScale;

        [SerializeField]
        private GPUDrivenMaterialProxy[] m_MaterialProxies = Array.Empty<GPUDrivenMaterialProxy>();

        [SerializeField]
        private bool m_TakeOverSourceRenderer = true;

        [SerializeField, Min(0.0f), Tooltip("Extra world-space bounds padding (meters) for World Position Offset / vertex displacement materials. Combines via max with any @vivid-wpo-padding declared on assigned materials.")]
        private float m_WorldPositionOffsetPadding;

        [SerializeField, Min(0.0f), Tooltip("Distance from the main camera (meters) beyond which World Position Offset is smoothly disabled to unlock SW rasterization and normal-cone culling (0 = inherit material or global setting).")]
        private float m_WorldPositionOffsetDisableDistance;

        private RendererTrackingDirtyFlags m_TrackingDirtyFlags = RendererTrackingDirtyFlags.All;

        [NonSerialized]
        private VividPrimitiveHandle m_PrimitiveHandle = VividPrimitiveHandle.Invalid;

        [NonSerialized]
        private bool m_IsRegisteredInDatabase;

        [NonSerialized]
        private bool m_IsQueuedForDatabaseSync;

        [NonSerialized]
        private float m_CachedMaterialWorldPositionOffsetPadding;

        [NonSerialized]
        private Material[] m_ResolvedSourceMaterialsCache = Array.Empty<Material>();

        // Runtime-owned payload, like MeshRenderer's RSUV. It can contain a
        // PerObjectBuffer address, so never serialize or copy it from a source renderer.
        [NonSerialized]
        private uint m_ShaderUserValue;

        public Renderer sourceRenderer => null;

        public VividStaticMesh staticMesh => m_StaticMesh;

        public Mesh sourceMesh => m_StaticMesh != null ? m_StaticMesh.SourceMesh : m_SourceMesh;

        public IReadOnlyList<Material> sourceMaterials
        {
            get
            {
                if (HasNonEmptyLegacySourceMaterials())
                {
                    return m_SourceMaterials;
                }

                if (m_MaterialProxies == null || m_MaterialProxies.Length == 0)
                {
                    return m_SourceMaterials ?? Array.Empty<Material>();
                }

                int count = m_MaterialProxies.Length;
                if (m_ResolvedSourceMaterialsCache == null || m_ResolvedSourceMaterialsCache.Length != count)
                {
                    m_ResolvedSourceMaterialsCache = new Material[count];
                }

                for (int i = 0; i < count; i++)
                {
                    GPUDrivenMaterialProxy proxy = m_MaterialProxies[i];
                    m_ResolvedSourceMaterialsCache[i] = proxy != null ? proxy.SourceMaterial : null;
                }

                return m_ResolvedSourceMaterialsCache;
            }
        }

        public bool sourceRenderingEnabled => m_SourceRenderingEnabled;

        public ShadowCastingMode shadowCastingMode => m_ShadowCastingMode;

        public bool receiveShadows => m_ReceiveShadows;

        public MotionVectorGenerationMode motionVectorGenerationMode => m_MotionVectorGenerationMode;

        public uint renderingLayerMask => m_RenderingLayerMask;

        /// <summary>Returns this renderer's runtime 32-bit shader user value (RSUV).</summary>
        public uint GetShaderUserValue() => m_ShaderUserValue;

        /// <summary>
        /// Sets an opaque RSUV shared by all submeshes. Like other renderer state,
        /// changes reach the GPU through the next renderer database synchronization.
        /// Call from the Unity main thread. This does not allocate a PerObjectBuffer record.
        /// </summary>
        public void SetShaderUserValue(uint value)
        {
            if (m_ShaderUserValue == value)
                return;

            m_ShaderUserValue = value;
            MarkRenderDataDirty();
        }

        public bool sourceWasSkinned => m_SourceWasSkinned;

        public IReadOnlyList<VividMeshletCollectionAsset> meshletCollections =>
            m_StaticMesh != null ? m_StaticMesh.MeshletCollections : m_MeshletCollections;

        public VividMeshSdfAsset meshSdf
        {
            get
            {
                if (m_SourceWasSkinned)
                    return null;
                if (m_StaticMesh != null)
                    return m_StaticMesh.MeshSdf;
                return m_MeshSdf != null && m_MeshSdf.SourceMesh == m_SourceMesh && m_MeshSdf.DistanceField != null
                    ? m_MeshSdf
                    : null;
            }
        }

        public IReadOnlyList<GPUDrivenMaterialProxy> materialProxies => m_MaterialProxies;

        public bool takeOverSourceRenderer => m_TakeOverSourceRenderer;

        public float worldPositionOffsetPadding => float.IsFinite(m_WorldPositionOffsetPadding)
            ? Mathf.Max(0.0f, m_WorldPositionOffsetPadding)
            : 0.0f;

        public float worldPositionOffsetDisableDistance => float.IsFinite(m_WorldPositionOffsetDisableDistance)
            ? Mathf.Max(0.0f, m_WorldPositionOffsetDisableDistance)
            : 0.0f;

        public bool SetWorldPositionOffsetPadding(float padding)
        {
            float sanitized = float.IsFinite(padding) ? Mathf.Max(0.0f, padding) : 0.0f;
            if (Mathf.Approximately(m_WorldPositionOffsetPadding, sanitized))
                return false;

            m_WorldPositionOffsetPadding = sanitized;
            MarkRenderDataDirty();
            return true;
        }

        public bool SetWorldPositionOffsetDisableDistance(float distance)
        {
            float sanitized = float.IsFinite(distance) ? Mathf.Max(0.0f, distance) : 0.0f;
            if (Mathf.Approximately(m_WorldPositionOffsetDisableDistance, sanitized))
                return false;

            m_WorldPositionOffsetDisableDistance = sanitized;
            MarkRenderDataDirty();
            return true;
        }

        internal float ComputeEffectiveWorldPositionOffsetPadding(bool refreshMaterials = true)
        {
            if (refreshMaterials)
            {
                float materialPadding = 0.0f;
                int materialSlotCount = Mathf.Max(
                    m_SourceMaterials?.Length ?? 0,
                    m_MaterialProxies?.Length ?? 0);
                for (int i = 0; i < materialSlotCount; i++)
                {
                    Material mat = GetSourceMaterial(i);
                    if (mat == null)
                        continue;
                    float matPad = VividSlabProgramDescriptor.ResolveMaterialWorldPositionOffsetPadding(mat);
                    if (matPad > materialPadding)
                        materialPadding = matPad;
                }
                m_CachedMaterialWorldPositionOffsetPadding = materialPadding;
            }

            float componentPadding = worldPositionOffsetPadding;
            return m_CachedMaterialWorldPositionOffsetPadding > componentPadding
                ? m_CachedMaterialWorldPositionOffsetPadding
                : componentPadding;
        }

        public int subMeshCount
        {
            get
            {
                Mesh mesh = sourceMesh;
                return mesh != null ? Mathf.Max(1, mesh.subMeshCount) : 0;
            }
        }

        public Bounds localBounds
        {
            get
            {
                Mesh mesh = sourceMesh;
                return mesh != null
                    ? VividMeshletVertexPacking.ExpandBoundsForQuantization(mesh.bounds)
                    : default;
            }
        }

        public bool SetStaticMesh(VividStaticMesh staticMesh, bool clearLegacyReferences = false)
        {
            bool changed = m_StaticMesh != staticMesh;
            m_StaticMesh = staticMesh;
            if (staticMesh != null)
            {
                if (clearLegacyReferences)
                {
                    if (m_SourceMesh != null) { m_SourceMesh = null; changed = true; }
                    if (m_MeshletCollections is { Length: > 0 }) { m_MeshletCollections = Array.Empty<VividMeshletCollectionAsset>(); changed = true; }
                    if (m_MeshSdf != null) { m_MeshSdf = null; changed = true; }
                }
                else if (staticMesh.SourceMesh != null && m_SourceMesh != staticMesh.SourceMesh)
                {
                    m_SourceMesh = staticMesh.SourceMesh;
                    changed = true;
                }
            }

            bool materialsChanged = EnsureSourceMaterialArraySize();
            bool proxiesChanged = EnsureMaterialProxyArraySize();
            if (changed || materialsChanged || proxiesChanged)
                MarkResourcesDirty();
            return changed || materialsChanged || proxiesChanged;
        }

        public bool RefreshSource()
        {
            bool materialsChanged = EnsureSourceMaterialArraySize();
            bool collectionsChanged = EnsureMeshletCollectionArraySize();
            bool proxiesChanged = EnsureMaterialProxyArraySize();
            return materialsChanged || collectionsChanged || proxiesChanged;
        }

        public bool CaptureSourceFromGameObject()
        {
            if (!TryGetAttachedRenderer(out Renderer renderer))
            {
                return false;
            }

            return CaptureSourceFromRenderer(renderer);
        }

        public bool CaptureSourceFromRenderer(Renderer renderer)
        {
            if (renderer == null || !TryExtractMesh(renderer, out Mesh mesh))
            {
                return false;
            }

            bool meshChanged = m_SourceMesh != mesh;
            m_SourceMesh = mesh;
            if (meshChanged)
            {
                MarkResourcesDirty();
            }

            bool materialsChanged = SetSourceMaterials(renderer.sharedMaterials);
            bool stateChanged = CaptureRendererState(renderer);
            bool collectionsChanged = EnsureMeshletCollectionArraySize();
            bool proxiesChanged = EnsureMaterialProxyArraySize();
            return meshChanged || materialsChanged || stateChanged || collectionsChanged || proxiesChanged;
        }

        public bool SetMeshletCollections(VividMeshletCollectionAsset[] meshletCollections)
        {
            int expectedCount = subMeshCount;
            if (expectedCount <= 0)
            {
                bool cleared = m_MeshletCollections is { Length: > 0 };
                m_MeshletCollections = Array.Empty<VividMeshletCollectionAsset>();
                return cleared;
            }

            var sanitizedCollections = new VividMeshletCollectionAsset[expectedCount];
            if (meshletCollections != null)
            {
                Array.Copy(meshletCollections, sanitizedCollections, Mathf.Min(expectedCount, meshletCollections.Length));
            }

            if (AreCollectionsEqual(m_MeshletCollections, sanitizedCollections))
            {
                return false;
            }

            m_MeshletCollections = sanitizedCollections;
            MarkResourcesDirty();
            return true;
        }

        public bool SetSourceMaterials(Material[] sourceMaterials)
        {
            int expectedCount = subMeshCount;
            if (expectedCount <= 0)
            {
                bool cleared = m_SourceMaterials is { Length: > 0 };
                m_SourceMaterials = Array.Empty<Material>();
                return cleared;
            }

            var sanitizedMaterials = new Material[expectedCount];
            if (sourceMaterials != null)
            {
                Array.Copy(sourceMaterials, sanitizedMaterials, Mathf.Min(expectedCount, sourceMaterials.Length));
            }

            if (AreMaterialsEqual(m_SourceMaterials, sanitizedMaterials))
            {
                return false;
            }

            m_SourceMaterials = sanitizedMaterials;
            MarkResourcesDirty();
            return true;
        }

        public bool SetMaterialProxies(GPUDrivenMaterialProxy[] materialProxies)
        {
            int expectedCount = subMeshCount;
            if (expectedCount <= 0)
            {
                bool cleared = m_MaterialProxies is { Length: > 0 };
                m_MaterialProxies = Array.Empty<GPUDrivenMaterialProxy>();
                return cleared;
            }

            var sanitizedProxies = new GPUDrivenMaterialProxy[expectedCount];
            if (materialProxies != null)
            {
                Array.Copy(materialProxies, sanitizedProxies, Mathf.Min(expectedCount, materialProxies.Length));
            }

            if (AreMaterialProxiesEqual(m_MaterialProxies, sanitizedProxies))
            {
                return false;
            }

            m_MaterialProxies = sanitizedProxies;
            MarkResourcesDirty();
            return true;
        }

        public bool SetTakeOverSourceRenderer(bool takeOverSourceRenderer)
        {
            if (m_TakeOverSourceRenderer == takeOverSourceRenderer)
            {
                return false;
            }

            m_TakeOverSourceRenderer = takeOverSourceRenderer;
            return true;
        }

        public VividMeshletCollectionAsset GetMeshletCollection(int subMeshIndex)
        {
            if (m_StaticMesh != null)
            {
                return m_StaticMesh.GetMeshletCollection(subMeshIndex);
            }

            if (subMeshIndex < 0 || m_MeshletCollections == null || subMeshIndex >= m_MeshletCollections.Length)
            {
                return null;
            }

            return m_MeshletCollections[subMeshIndex];
        }

        public Material GetSourceMaterial(int subMeshIndex)
        {
            if (subMeshIndex < 0)
            {
                return null;
            }

            if (m_SourceMaterials != null
                && subMeshIndex < m_SourceMaterials.Length
                && m_SourceMaterials[subMeshIndex] != null)
            {
                return m_SourceMaterials[subMeshIndex];
            }

            if (m_MaterialProxies != null && subMeshIndex < m_MaterialProxies.Length)
            {
                GPUDrivenMaterialProxy proxy = m_MaterialProxies[subMeshIndex];
                if (proxy != null)
                {
                    return proxy.SourceMaterial;
                }
            }

            return null;
        }

        public bool HasLegacyReferences =>
            (m_StaticMesh != null && (m_SourceMesh != null || m_MeshSdf != null || m_MeshletCollections is { Length: > 0 }))
            || (HasCompleteProxySourceMaterials() && m_SourceMaterials is { Length: > 0 });

        public bool ClearLegacyReferences()
        {
            bool changed = false;
            if (m_StaticMesh != null)
            {
                if (m_SourceMesh != null)
                {
                    m_SourceMesh = null;
                    changed = true;
                }

                if (m_MeshletCollections is { Length: > 0 })
                {
                    m_MeshletCollections = Array.Empty<VividMeshletCollectionAsset>();
                    changed = true;
                }

                if (m_MeshSdf != null)
                {
                    m_MeshSdf = null;
                    changed = true;
                }
            }

            if (HasCompleteProxySourceMaterials() && m_SourceMaterials is { Length: > 0 })
            {
                m_SourceMaterials = Array.Empty<Material>();
                changed = true;
            }

            if (changed)
            {
                MarkResourcesDirty();
            }

            return changed;
        }

        private bool HasNonEmptyLegacySourceMaterials()
        {
            if (m_SourceMaterials == null || m_SourceMaterials.Length == 0)
                return false;
            for (int i = 0; i < m_SourceMaterials.Length; i++)
            {
                if (m_SourceMaterials[i] != null)
                    return true;
            }
            return false;
        }

        private bool HasCompleteProxySourceMaterials()
        {
            int expected = subMeshCount;
            if (expected <= 0 || m_MaterialProxies == null || m_MaterialProxies.Length < expected)
                return false;
            for (int i = 0; i < expected; i++)
            {
                if (m_MaterialProxies[i] == null || m_MaterialProxies[i].SourceMaterial == null)
                    return false;
            }
            return true;
        }

        public GPUDrivenMaterialProxy GetMaterialProxy(int subMeshIndex)
        {
            if (subMeshIndex < 0 || m_MaterialProxies == null || subMeshIndex >= m_MaterialProxies.Length)
            {
                return null;
            }

            return m_MaterialProxies[subMeshIndex];
        }

        public bool TryValidate(out string validationMessage)
        {
            if (!TryValidateRuntimeBindings(out validationMessage))
            {
                return false;
            }

            if (m_TakeOverSourceRenderer)
            {
                Mesh mesh = sourceMesh;
                int expectedCount = Mathf.Max(1, mesh.subMeshCount);
                int actualCount = m_MaterialProxies?.Length ?? 0;
                if (actualCount != expectedCount)
                {
                    validationMessage =
                        $"Expected {expectedCount} GPUDriven material proxies for '{mesh.name}', but found {actualCount}.";
                    return false;
                }

                for (int subMeshIndex = 0; subMeshIndex < m_MaterialProxies.Length; subMeshIndex++)
                {
                    if (m_MaterialProxies[subMeshIndex] != null)
                    {
                        continue;
                    }

                    validationMessage =
                        $"Missing GPUDriven material proxy for submesh {subMeshIndex} on '{mesh.name}'.";
                    return false;
                }
            }

            validationMessage = string.Empty;
            return true;
        }

        internal bool TryValidateRuntimeBindings(out string validationMessage)
        {
            if (!TryValidateGeometryBindings(out validationMessage))
            {
                return false;
            }

            if (m_MaterialProxies != null)
            {
                for (int subMeshIndex = 0; subMeshIndex < m_MaterialProxies.Length; subMeshIndex++)
                {
                    GPUDrivenMaterialProxy materialProxy = m_MaterialProxies[subMeshIndex];
                    if (materialProxy == null)
                        continue;

                    if (!GPUDrivenMaterialCompiler.TryValidateMaterialProxy(
                            materialProxy,
                            out string proxyValidationMessage))
                    {
                        validationMessage =
                            $"GPUDriven material proxy '{materialProxy.name}' for submesh {subMeshIndex} is invalid: {proxyValidationMessage}";
                        return false;
                    }
                }
            }

            validationMessage = string.Empty;
            return true;
        }

        internal bool HasValidGeometryBindings()
        {
            Mesh mesh = sourceMesh;
            if (mesh == null)
            {
                return false;
            }

            int expectedCount = Mathf.Max(1, mesh.subMeshCount);
            IReadOnlyList<VividMeshletCollectionAsset> collections = meshletCollections;
            int actualCount = collections?.Count ?? 0;
            if (actualCount != expectedCount)
            {
                return false;
            }

            for (int subMeshIndex = 0; subMeshIndex < actualCount; subMeshIndex++)
            {
                VividMeshletCollectionAsset meshletCollection = GetMeshletCollection(subMeshIndex);
                if (meshletCollection == null || meshletCollection.SourceSubmeshIndex != subMeshIndex)
                {
                    return false;
                }
            }

            return true;
        }

        internal bool TryValidateGeometryBindings(out string validationMessage)
        {
            Mesh mesh = sourceMesh;
            if (mesh == null)
            {
                validationMessage =
                    "Source Mesh is not assigned or captured. Assign a VividStaticMesh or capture source data from an attached Renderer before enabling GPUDriven rendering.";
                return false;
            }

            int expectedCount = Mathf.Max(1, mesh.subMeshCount);
            IReadOnlyList<VividMeshletCollectionAsset> collections = meshletCollections;
            int actualCount = collections?.Count ?? 0;
            if (actualCount != expectedCount)
            {
                validationMessage = $"Expected {expectedCount} meshlet assets for '{mesh.name}', but found {actualCount}.";
                return false;
            }

            for (int subMeshIndex = 0; subMeshIndex < actualCount; subMeshIndex++)
            {
                VividMeshletCollectionAsset meshletCollection = GetMeshletCollection(subMeshIndex);
                if (meshletCollection == null)
                {
                    validationMessage = $"Missing meshlet asset for submesh {subMeshIndex} on '{mesh.name}'.";
                    return false;
                }

                if (meshletCollection.SourceSubmeshIndex != subMeshIndex)
                {
                    validationMessage =
                        $"Meshlet asset '{meshletCollection.name}' targets submesh {meshletCollection.SourceSubmeshIndex}, expected {subMeshIndex}.";
                    return false;
                }
            }

            validationMessage = string.Empty;
            return true;
        }

        internal static bool TryExtractMesh(Renderer renderer, out Mesh mesh)
        {
            switch (renderer)
            {
                case SkinnedMeshRenderer skinnedMeshRenderer:
                    mesh = skinnedMeshRenderer.sharedMesh;
                    return mesh != null;
                case MeshRenderer meshRenderer when meshRenderer.TryGetComponent(out MeshFilter meshFilter):
                    mesh = meshFilter.sharedMesh;
                    return mesh != null;
                default:
                    mesh = null;
                    return false;
            }
        }

        private void Reset()
        {
            RefreshSource();
        }

        private void OnEnable()
        {
            RefreshSource();
            MarkAllDirty();
            SyncDatabaseRegistration();
        }

        private void OnDisable()
        {
            VividMeshletRendererDatabase.instance.UnregisterRenderer(this);
        }

        private void OnDestroy()
        {
            VividMeshletRendererDatabase.instance.UnregisterRenderer(this);
        }
#if UNITY_EDITOR
        private void OnValidate()
        {
            RefreshSource();
            MarkAllDirty();
            SyncDatabaseRegistration();
        }
#endif
        private bool EnsureSourceMaterialArraySize()
        {
            int expectedCount = subMeshCount;
            if (expectedCount <= 0)
            {
                bool cleared = m_SourceMaterials is { Length: > 0 };
                m_SourceMaterials = Array.Empty<Material>();
                if (cleared)
                {
                    MarkResourcesDirty();
                }
                return cleared;
            }

            // When all submeshes are backed by MaterialProxies with resolved SourceMaterials
            // and legacy m_SourceMaterials has already been slimmed to empty, keep it empty.
            if ((m_SourceMaterials == null || m_SourceMaterials.Length == 0) && HasCompleteProxySourceMaterials())
            {
                return false;
            }

            if (m_SourceMaterials != null && m_SourceMaterials.Length == expectedCount)
            {
                return false;
            }

            var resizedMaterials = new Material[expectedCount];
            if (m_SourceMaterials != null)
            {
                Array.Copy(m_SourceMaterials, resizedMaterials, Mathf.Min(expectedCount, m_SourceMaterials.Length));
            }

            m_SourceMaterials = resizedMaterials;
            MarkResourcesDirty();
            return true;
        }

        private bool EnsureMeshletCollectionArraySize()
        {
            if (m_StaticMesh != null)
            {
                return false;
            }

            int expectedCount = subMeshCount;
            if (expectedCount <= 0)
            {
                bool cleared = m_MeshletCollections is { Length: > 0 };
                m_MeshletCollections = Array.Empty<VividMeshletCollectionAsset>();
                if (cleared)
                {
                    MarkResourcesDirty();
                }
                return cleared;
            }

            if (m_MeshletCollections != null && m_MeshletCollections.Length == expectedCount)
            {
                return false;
            }

            var resizedCollections = new VividMeshletCollectionAsset[expectedCount];
            if (m_MeshletCollections != null)
            {
                Array.Copy(m_MeshletCollections, resizedCollections, Mathf.Min(expectedCount, m_MeshletCollections.Length));
            }

            m_MeshletCollections = resizedCollections;
            MarkResourcesDirty();
            return true;
        }

        private bool EnsureMaterialProxyArraySize()
        {
            int expectedCount = subMeshCount;
            if (expectedCount <= 0)
            {
                bool cleared = m_MaterialProxies is { Length: > 0 };
                m_MaterialProxies = Array.Empty<GPUDrivenMaterialProxy>();
                if (cleared)
                {
                    MarkResourcesDirty();
                }
                return cleared;
            }

            if (m_MaterialProxies != null && m_MaterialProxies.Length == expectedCount)
            {
                return false;
            }

            var resizedMaterialProxies = new GPUDrivenMaterialProxy[expectedCount];
            if (m_MaterialProxies != null)
            {
                Array.Copy(m_MaterialProxies, resizedMaterialProxies, Mathf.Min(expectedCount, m_MaterialProxies.Length));
            }

            m_MaterialProxies = resizedMaterialProxies;
            MarkResourcesDirty();
            return true;
        }

        private bool TryGetAttachedRenderer(out Renderer renderer)
        {
            if (TryGetComponent(out SkinnedMeshRenderer skinnedMeshRenderer) && TryExtractMesh(skinnedMeshRenderer, out _))
            {
                renderer = skinnedMeshRenderer;
                return true;
            }

            if (TryGetComponent(out MeshRenderer meshRenderer) && TryExtractMesh(meshRenderer, out _))
            {
                renderer = meshRenderer;
                return true;
            }

            renderer = null;
            return false;
        }

        private static bool AreCollectionsEqual(
            VividMeshletCollectionAsset[] lhs,
            VividMeshletCollectionAsset[] rhs
        )
        {
            if (ReferenceEquals(lhs, rhs))
            {
                return true;
            }

            if (lhs == null || rhs == null || lhs.Length != rhs.Length)
            {
                return false;
            }

            for (int index = 0; index < lhs.Length; index++)
            {
                if (lhs[index] != rhs[index])
                {
                    return false;
                }
            }

            return true;
        }

        private static bool AreMaterialsEqual(
            Material[] lhs,
            Material[] rhs
        )
        {
            if (ReferenceEquals(lhs, rhs))
            {
                return true;
            }

            if (lhs == null || rhs == null || lhs.Length != rhs.Length)
            {
                return false;
            }

            for (int index = 0; index < lhs.Length; index++)
            {
                if (lhs[index] != rhs[index])
                {
                    return false;
                }
            }

            return true;
        }

        private static bool AreMaterialProxiesEqual(
            GPUDrivenMaterialProxy[] lhs,
            GPUDrivenMaterialProxy[] rhs
        )
        {
            if (ReferenceEquals(lhs, rhs))
            {
                return true;
            }

            if (lhs == null || rhs == null || lhs.Length != rhs.Length)
            {
                return false;
            }

            for (int index = 0; index < lhs.Length; index++)
            {
                if (lhs[index] != rhs[index])
                {
                    return false;
                }
            }

            return true;
        }

        private bool CaptureRendererState(Renderer renderer)
        {
            bool sourceRenderingEnabled = renderer.enabled;
            ShadowCastingMode shadowCastingMode = renderer.shadowCastingMode;
            bool receiveShadows = renderer.receiveShadows;
            MotionVectorGenerationMode motionVectorGenerationMode = renderer.motionVectorGenerationMode;
            uint renderingLayerMask = (uint) renderer.renderingLayerMask;
            bool sourceWasSkinned = renderer is SkinnedMeshRenderer;

            bool changed = m_SourceRenderingEnabled != sourceRenderingEnabled
                || m_ShadowCastingMode != shadowCastingMode
                || m_ReceiveShadows != receiveShadows
                || m_MotionVectorGenerationMode != motionVectorGenerationMode
                || m_RenderingLayerMask != renderingLayerMask
                || m_SourceWasSkinned != sourceWasSkinned;

            m_SourceRenderingEnabled = sourceRenderingEnabled;
            m_ShadowCastingMode = shadowCastingMode;
            m_ReceiveShadows = receiveShadows;
            m_MotionVectorGenerationMode = motionVectorGenerationMode;
            m_RenderingLayerMask = renderingLayerMask;
            m_SourceWasSkinned = sourceWasSkinned;
            if (changed)
            {
                MarkRenderDataDirty();
            }
            return changed;
        }

        private void SyncDatabaseRegistration()
        {
            if (isActiveAndEnabled)
            {
                VividMeshletRendererDatabase.instance.UpdateRendererData(this);
                return;
            }

            VividMeshletRendererDatabase.instance.UnregisterRenderer(this);
        }

        internal bool HasPendingDirtyFlags => m_TrackingDirtyFlags != RendererTrackingDirtyFlags.None;

        internal bool HasPendingResourceDirty => (m_TrackingDirtyFlags & RendererTrackingDirtyFlags.Resources) != 0;

        internal bool HasPendingRenderDataDirty => (m_TrackingDirtyFlags & RendererTrackingDirtyFlags.RenderData) != 0;

        internal bool IsQueuedForDatabaseSync => m_IsQueuedForDatabaseSync;

        internal void NotifyQueuedForDatabaseSync()
        {
            m_IsQueuedForDatabaseSync = true;
        }

        internal void NotifyDequeuedFromDatabaseSync()
        {
            m_IsQueuedForDatabaseSync = false;
        }

        internal void NotifyUnregisteredFromDatabase()
        {
            m_IsRegisteredInDatabase = false;
        }

        internal void NotifyRendererDataSynchronized(bool resourcesUpdated, bool registeredInSingleton = true)
        {
            if (registeredInSingleton)
            {
                m_IsRegisteredInDatabase = true;
            }

            m_TrackingDirtyFlags &= resourcesUpdated
                ? RendererTrackingDirtyFlags.None
                : ~RendererTrackingDirtyFlags.RenderData;
        }

        internal VividPrimitiveHandle primitiveHandle => m_PrimitiveHandle;

        internal void NotifyPrimitiveHandleAssigned(VividPrimitiveHandle handle)
        {
            m_PrimitiveHandle = handle;
        }

        internal void InvalidatePrimitiveHandle()
        {
            m_PrimitiveHandle = VividPrimitiveHandle.Invalid;
        }

        private void MarkRenderDataDirty()
        {
            m_TrackingDirtyFlags |= RendererTrackingDirtyFlags.RenderData;
            EnqueueForDatabaseSyncIfRegistered();
        }

        internal void MarkResourcesDirty()
        {
            m_TrackingDirtyFlags |= RendererTrackingDirtyFlags.All;
            EnqueueForDatabaseSyncIfRegistered();
        }

        private void MarkAllDirty()
        {
            m_TrackingDirtyFlags = RendererTrackingDirtyFlags.All;
            EnqueueForDatabaseSyncIfRegistered();
        }

        private void EnqueueForDatabaseSyncIfRegistered()
        {
            if (m_IsRegisteredInDatabase && !m_IsQueuedForDatabaseSync)
            {
                VividMeshletRendererDatabase.instance.EnqueueDirtyRenderer(this);
            }
        }

        internal static bool TryExtractMesh(MeshFilter meshFilter, out Mesh mesh)
        {
            mesh = meshFilter != null ? meshFilter.sharedMesh : null;
            return mesh != null;
        }
    }
}
