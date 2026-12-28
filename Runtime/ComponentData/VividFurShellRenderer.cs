using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    /// <summary>
    /// Drives stacked fur shells for a single mesh via GPU instancing (<see cref="CommandBuffer.DrawMeshInstanced"/> /
    /// <see cref="RasterCommandBuffer.DrawMeshInstanced"/>) inside VividRP RenderGraph passes
    /// (<c>VividPreDepth</c>, <c>VividGBuffer</c>, <c>MotionVectors</c>, <c>VividToonForward</c>, and VSM <c>ShadowCaster</c>)
    /// with a per-instance <c>_ShellHeight</c> array (<c>VividRP/Material/Toon/ToonFur</c> or <c>VividRP/Material/FurSlab</c>).
    /// Shells are sorted outside-in (h: 1 -> 0) by default so hardware Early-Z and PreDepth Early-Z
    /// reject occluded inner shells and minimize overdraw with zero GC allocations and zero
    /// <see cref="Graphics.RenderMeshInstanced"/> scene-queue overhead.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("VividRP/Vivid Fur Shell Renderer")]
    public sealed class VividFurShellRenderer : MonoBehaviour
    {
        public const int MinShellCount = 1;
        public const int MaxShellCount = 64;
        internal const int DefaultShellCount = 24;

        private const float k_MaxWindGustAmplitude = 1.45f; // sin(x) + 0.45 * sin(...) in VividFurSurface.hlsl

        private static readonly int s_ShellHeightId = Shader.PropertyToID("_ShellHeight");
        private static readonly int s_ShellStepId = Shader.PropertyToID("_ShellStep");
        private static readonly int s_FurPrevObjectToWorldId = Shader.PropertyToID("_VividFurPrevObjectToWorld");
        private static readonly int s_FurUsePrevObjectToWorldId = Shader.PropertyToID("_VividFurUsePrevObjectToWorld");
        private static readonly int s_FurObjectMovedId = Shader.PropertyToID("_VividFurObjectMoved");
        private static readonly int s_FurLengthId = Shader.PropertyToID("_FurLength");
        private static readonly int s_CombBendStrengthId = Shader.PropertyToID("_CombBendStrength");
        private static readonly int s_GravityWSId = Shader.PropertyToID("_GravityWS");
        private static readonly int s_GravityStrengthId = Shader.PropertyToID("_GravityStrength");
        private static readonly int s_WindStrengthId = Shader.PropertyToID("_WindStrength");

        private static readonly List<VividFurShellRenderer> s_ActiveRenderers = new();
        private static uint s_ShadowCasterTopologyVersion;
        internal static IReadOnlyList<VividFurShellRenderer> ActiveRenderers => s_ActiveRenderers;
        internal static uint ShadowCasterTopologyVersion => s_ShadowCasterTopologyVersion;

#if UNITY_EDITOR
        private static readonly int s_CullId = Shader.PropertyToID("_Cull");
        private static readonly int s_PickingShellHeightId = Shader.PropertyToID("_PickingShellHeight");
        private static readonly int s_UseUv7SmoothNormalId = Shader.PropertyToID("_UseUv7SmoothNormal");
        private static readonly int s_UseUv2CombFlowId = Shader.PropertyToID("_UseUv2CombFlow");
        private static readonly int s_VertexLengthMaskWeightId = Shader.PropertyToID("_VertexLengthMaskWeight");
        private static readonly int s_CombDirWSId = Shader.PropertyToID("_CombDirWS");

        internal static IReadOnlyList<VividFurShellRenderer> ActiveEditorRenderers => s_ActiveRenderers;
#endif

        internal enum FurPassSlot
        {
            PreDepth = 0,
            GBuffer = 1,
            MotionVectors = 2,
            ToonForward = 3,
            ShadowCaster = 4,
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct ShellInstanceData
        {
            public Matrix4x4 objectToWorld;
            public Matrix4x4 prevObjectToWorld;
        }

        internal struct PreparedCommandDraw
        {
            public Mesh Mesh;
            public int SubMeshIndex;
            public Material Material;
            public int PassIndex;
            public Matrix4x4[] Matrices;
            public int ShellCount;
            public MaterialPropertyBlock PropertyBlock;
            public Bounds WorldBounds;
        }

        [Header("Source Geometry & Material")]
        [Tooltip("Source mesh to extrude into fur shells. Leave empty to reuse the sibling MeshFilter.sharedMesh.")]
        [SerializeField] private Mesh m_Mesh;

        [Tooltip("Sub-mesh index within the source mesh.")]
        [Min(0)]
        [SerializeField] private int m_SubMeshIndex;

        [Tooltip("Instancing-enabled fur material (VividRP/Material/Toon/ToonFur or VividRP/Material/FurSlab).")]
        [SerializeField] private Material m_Material;

        [Tooltip("Automatically disable a sibling MeshRenderer on the same GameObject to prevent Z-fighting with shell h = 0.")]
        [SerializeField] private bool m_DisableSiblingMeshRenderer = true;

        [Header("Shell Stack")]
        [Tooltip("Number of stacked fur shells at near distance (e.g. 8, 16, 24, 32).")]
        [Range(MinShellCount, MaxShellCount)]
        [SerializeField] private int m_ShellCount = DefaultShellCount;

        [Tooltip("Shell height distribution curve. 1.0 = uniform spacing; < 1 clusters shells near tips; > 1 clusters near roots.")]
        [Range(0.5f, 2.0f)]
        [SerializeField] private float m_HeightDistributionPower = 1.0f;

        [Tooltip("Submit shells outside-in (h: 1 -> 0) so Early-Z + PreDepth rejects occluded inner shells.")]
        [SerializeField] private bool m_OutsideInOrder = true;

        [Header("Camera Distance LOD")]
        [Tooltip("Scale shell count down smoothly with camera distance.")]
        [SerializeField] private bool m_EnableDistanceLod = true;

        [Tooltip("Camera distance at or below which full Shell Count is rendered.")]
        [Min(0.0f)]
        [SerializeField] private float m_LodNearDistance = 4.0f;

        [Tooltip("Camera distance at or beyond which shell count drops to Min LOD Shell Count.")]
        [Min(0.01f)]
        [SerializeField] private float m_LodFarDistance = 25.0f;

        [Tooltip("Minimum shell count rendered at far camera distance (1 = base skin only).")]
        [Range(MinShellCount, 16)]
        [SerializeField] private int m_MinLodShellCount = 2;

        [Header("Shadows (VSM / CSM)")]
        [Tooltip("Shadow casting mode for fur shells.")]
        [SerializeField] private ShadowCastingMode m_ShadowCastingMode = ShadowCastingMode.On;

        [Tooltip("Cast shadows only from a sparse core subset of shells instead of the full visual stack.")]
        [SerializeField] private bool m_SparseShadowShells = true;

        [Tooltip("Number of core shells submitted to shadow passes when Sparse Shadow Shells is enabled.")]
        [Range(MinShellCount, 8)]
        [SerializeField] private int m_ShadowShellCount = 2;

        [Tooltip("Maximum shell height h in [0, 1] used for sparse shadow shells (0 = solid base skin only).")]
        [Range(0.0f, 1.0f)]
        [SerializeField] private float m_ShadowMaxHeight = 0.35f;

        [Tooltip("Whether the fur shells receive shadows.")]
        [SerializeField] private bool m_ReceiveShadows = true;

        [Header("Culling & Motion")]
        [Tooltip("Additional world-space bounds margin added on top of material _FurLength + gravity + wind extrusion.")]
        [Min(0.0f)]
        [SerializeField] private float m_ExtraBoundsPadding = 0.02f;

        [Tooltip("Motion vector generation mode for instanced fur shells.")]
        [SerializeField] private MotionVectorGenerationMode m_MotionVectorMode = MotionVectorGenerationMode.Object;

        [SerializeField] private uint m_RenderingLayerMask = 1u;

        // Pre-allocated, zero-GC runtime buffers
        private Matrix4x4[] m_InstanceMatrices;
        private ShellInstanceData[] m_TestInstanceData;
        private float[] m_VisualShellHeights;
        private float[] m_ShadowShellHeights;
        private MaterialPropertyBlock m_VisualPropertyBlock;
        private MaterialPropertyBlock m_ShadowPropertyBlock;

        // Cached sibling components, pass indices & material property capability flags
        private MeshFilter m_CachedMeshFilter;
        private MeshRenderer m_CachedSiblingRenderer;
        private Material m_CachedBoundsMaterial;
        private Material m_CachedPassMaterial;
        private Shader m_CachedPassShader;
        private int m_CachedPassCount = -1;
        private int m_PreDepthPassIndex = -1;
        private int m_GBufferPassIndex = -1;
        private int m_MotionVectorsPassIndex = -1;
        private int m_ToonForwardPassIndex = -1;
        private int m_ShadowCasterPassIndex = -1;
        private bool m_HasFurLengthProp;
        private bool m_HasCombBendStrengthProp;
        private bool m_HasGravityWSProp;
        private bool m_HasGravityStrengthProp;
        private bool m_HasWindStrengthProp;
        private EntityId m_WarnedNonInstancedMaterialId;

        // Dirty-tracking for MaterialPropertyBlock uploads
        private int m_UploadedVisualShellCount = -1;
        private float m_UploadedVisualHeightPower = -1.0f;
        private bool m_UploadedVisualOutsideIn;

        private int m_UploadedShadowShellCount = -1;
        private float m_UploadedShadowMaxHeight = -1.0f;
        private float m_UploadedShadowHeightPower = -1.0f;
        private bool m_UploadedShadowOutsideIn;

        // Per-frame transform history for accurate multi-camera Object motion vectors & VSM invalidation
        private Matrix4x4 m_CurrentLocalToWorld = Matrix4x4.identity;
        private Matrix4x4 m_PreviousLocalToWorld = Matrix4x4.identity;
        private int m_LastTransformFrameCount = -1;
        private bool m_HasTransformHistory;
        private bool m_MovedThisFrame;

        // Per-camera frame preparation cache shared across PreDepth -> GBuffer -> MotionVectors -> ToonForward
        private EntityId m_PreparedCameraEntityId;
        private int m_PreparedFrameCount = -1;
        private Mesh m_PreparedMesh;
        private int m_PreparedSubMeshIndex;
        private Material m_PreparedMaterial;
        private int m_PreparedVisualShellCount;
        private Bounds m_PreparedWorldBounds;
        private bool m_PreparedVisualValid;

        // Live diagnostics
        public int LastRenderedShellCount { get; private set; }
        public int LastShadowShellCount { get; private set; }
        public int LastDrawCallCount { get; private set; }
        public Bounds LastWorldBounds { get; private set; }

        public Mesh Mesh
        {
            get => m_Mesh;
            set
            {
                if (m_Mesh != value)
                {
                    m_Mesh = value;
                    unchecked { s_ShadowCasterTopologyVersion++; }
                }
            }
        }

        public int SubMeshIndex
        {
            get => m_SubMeshIndex;
            set
            {
                int clamped = Mathf.Max(0, value);
                if (m_SubMeshIndex != clamped)
                {
                    m_SubMeshIndex = clamped;
                    unchecked { s_ShadowCasterTopologyVersion++; }
                }
            }
        }

        public Material Material
        {
            get => m_Material;
            set
            {
                if (m_Material != value)
                {
                    m_Material = value;
                    m_CachedBoundsMaterial = null;
                    m_CachedPassMaterial = null;
                    m_CachedPassShader = null;
                    m_CachedPassCount = -1;
                    m_WarnedNonInstancedMaterialId = EntityId.None;
                    unchecked { s_ShadowCasterTopologyVersion++; }
                }
            }
        }

        public bool DisableSiblingMeshRenderer
        {
            get => m_DisableSiblingMeshRenderer;
            set
            {
                m_DisableSiblingMeshRenderer = value;
                SyncSiblingMeshRendererState();
            }
        }

        public int ShellCount
        {
            get => m_ShellCount;
            set
            {
                m_ShellCount = Mathf.Clamp(value, MinShellCount, MaxShellCount);
                m_MinLodShellCount = Mathf.Clamp(m_MinLodShellCount, MinShellCount, m_ShellCount);
                InvalidateShellHeightUploads();
            }
        }

        public float HeightDistributionPower
        {
            get => m_HeightDistributionPower;
            set
            {
                m_HeightDistributionPower = Mathf.Clamp(value, 0.5f, 2.0f);
                InvalidateShellHeightUploads();
            }
        }

        public bool OutsideInOrder
        {
            get => m_OutsideInOrder;
            set
            {
                if (m_OutsideInOrder != value)
                {
                    m_OutsideInOrder = value;
                    InvalidateShellHeightUploads();
                }
            }
        }

        public bool EnableDistanceLod
        {
            get => m_EnableDistanceLod;
            set => m_EnableDistanceLod = value;
        }

        public float LodNearDistance
        {
            get => m_LodNearDistance;
            set
            {
                m_LodNearDistance = Mathf.Max(0.0f, value);
                if (m_LodFarDistance < m_LodNearDistance + 0.01f)
                    m_LodFarDistance = m_LodNearDistance + 0.01f;
            }
        }

        public float LodFarDistance
        {
            get => m_LodFarDistance;
            set => m_LodFarDistance = Mathf.Max(m_LodNearDistance + 0.01f, value);
        }

        public int MinLodShellCount
        {
            get => m_MinLodShellCount;
            set => m_MinLodShellCount = Mathf.Clamp(value, MinShellCount, m_ShellCount);
        }

        public ShadowCastingMode ShadowCastingMode
        {
            get => m_ShadowCastingMode;
            set
            {
                if (m_ShadowCastingMode != value)
                {
                    m_ShadowCastingMode = value;
                    unchecked { s_ShadowCasterTopologyVersion++; }
                }
            }
        }

        public bool SparseShadowShells
        {
            get => m_SparseShadowShells;
            set
            {
                if (m_SparseShadowShells != value)
                {
                    m_SparseShadowShells = value;
                    unchecked { s_ShadowCasterTopologyVersion++; }
                }
            }
        }

        public int ShadowShellCount
        {
            get => m_ShadowShellCount;
            set
            {
                int clamped = Mathf.Clamp(value, MinShellCount, MaxShellCount);
                if (m_ShadowShellCount != clamped)
                {
                    m_ShadowShellCount = clamped;
                    InvalidateShellHeightUploads();
                    unchecked { s_ShadowCasterTopologyVersion++; }
                }
            }
        }

        public float ShadowMaxHeight
        {
            get => m_ShadowMaxHeight;
            set
            {
                float clamped = Mathf.Clamp01(value);
                if (!Mathf.Approximately(m_ShadowMaxHeight, clamped))
                {
                    m_ShadowMaxHeight = clamped;
                    InvalidateShellHeightUploads();
                    unchecked { s_ShadowCasterTopologyVersion++; }
                }
            }
        }

        public bool ReceiveShadows
        {
            get => m_ReceiveShadows;
            set => m_ReceiveShadows = value;
        }

        public float ExtraBoundsPadding
        {
            get => m_ExtraBoundsPadding;
            set => m_ExtraBoundsPadding = Mathf.Max(0.0f, value);
        }

        public MotionVectorGenerationMode MotionVectorMode
        {
            get => m_MotionVectorMode;
            set => m_MotionVectorMode = value;
        }

        public uint RenderingLayerMask
        {
            get => m_RenderingLayerMask;
            set => m_RenderingLayerMask = value;
        }

        private void Reset()
        {
            if (TryGetComponent(out MeshFilter meshFilter) && m_Mesh == null)
                m_Mesh = meshFilter.sharedMesh;

            if (TryGetComponent(out MeshRenderer meshRenderer))
            {
                if (m_Material == null)
                    m_Material = meshRenderer.sharedMaterial;

                if (m_DisableSiblingMeshRenderer)
                    meshRenderer.enabled = false;
            }
        }

        private void OnEnable()
        {
            EnsureRuntimeStorage();
            CacheSiblingComponents();
            SyncSiblingMeshRendererState();
            InvalidateShellHeightUploads();
            InvalidatePassCache();

            Matrix4x4 localToWorld = transform.localToWorldMatrix;
            m_CurrentLocalToWorld = localToWorld;
            m_PreviousLocalToWorld = localToWorld;
            m_LastTransformFrameCount = Time.frameCount;
            m_HasTransformHistory = true;
            m_MovedThisFrame = false;
            m_PreparedFrameCount = -1;
            m_PreparedVisualValid = false;
            m_WarnedNonInstancedMaterialId = EntityId.None;

            if (!s_ActiveRenderers.Contains(this))
                s_ActiveRenderers.Add(this);

            unchecked { s_ShadowCasterTopologyVersion++; }
        }

        private void OnDisable()
        {
            s_ActiveRenderers.Remove(this);
            unchecked { s_ShadowCasterTopologyVersion++; }

            LastRenderedShellCount = 0;
            LastShadowShellCount = 0;
            LastDrawCallCount = 0;
            m_HasTransformHistory = false;
            m_MovedThisFrame = false;
            m_PreparedFrameCount = -1;
            m_PreparedVisualValid = false;
        }

        private void OnValidate()
        {
            m_SubMeshIndex = Mathf.Max(0, m_SubMeshIndex);
            m_ShellCount = Mathf.Clamp(m_ShellCount, MinShellCount, MaxShellCount);
            m_HeightDistributionPower = Mathf.Clamp(m_HeightDistributionPower, 0.5f, 2.0f);
            m_LodNearDistance = Mathf.Max(0.0f, m_LodNearDistance);
            m_LodFarDistance = Mathf.Max(m_LodNearDistance + 0.01f, m_LodFarDistance);
            m_MinLodShellCount = Mathf.Clamp(m_MinLodShellCount, MinShellCount, m_ShellCount);
            m_ShadowShellCount = Mathf.Clamp(m_ShadowShellCount, MinShellCount, MaxShellCount);
            m_ShadowMaxHeight = Mathf.Clamp01(m_ShadowMaxHeight);
            m_ExtraBoundsPadding = Mathf.Max(0.0f, m_ExtraBoundsPadding);
            m_CachedBoundsMaterial = null;
            InvalidatePassCache();
            m_WarnedNonInstancedMaterialId = EntityId.None;
            InvalidateShellHeightUploads();
            unchecked { s_ShadowCasterTopologyVersion++; }

            if (isActiveAndEnabled)
                SyncSiblingMeshRendererState();
        }

        internal bool TryPrepareVisualPass(
            Camera camera,
            int frameCount,
            Plane[] frustumPlanes,
            FurPassSlot passSlot,
            out PreparedCommandDraw draw)
        {
            draw = default;

            if (!isActiveAndEnabled || !gameObject.activeInHierarchy || camera == null)
                return false;

            if (m_ShadowCastingMode == ShadowCastingMode.ShadowsOnly)
                return false;

            if (passSlot == FurPassSlot.MotionVectors && m_MotionVectorMode == MotionVectorGenerationMode.ForceNoMotion)
                return false;

            if ((camera.cullingMask & (1 << gameObject.layer)) == 0)
                return false;

#if UNITY_EDITOR
            if (camera.cameraType == CameraType.SceneView)
            {
                if (!UnityEditor.SceneManagement.StageUtility.IsGameObjectRenderedByCamera(gameObject, camera))
                    return false;

                if (UnityEditor.SceneVisibilityManager.instance.IsHidden(gameObject))
                    return false;
            }
#endif

            EntityId camId = camera.GetEntityId();
            bool cacheHit = m_PreparedFrameCount == frameCount
                && m_PreparedCameraEntityId == camId
                && m_PreparedVisualValid
                && m_PreparedMesh != null
                && m_PreparedMaterial != null;

            if (!cacheHit)
            {
                if (!PrepareVisualForCamera(camera, camId, frameCount))
                    return false;
            }

            int passIndex = ResolvePassIndex(m_PreparedMaterial, passSlot);
            if (passIndex < 0)
                return false;

            if (frustumPlanes != null && !GeometryUtility.TestPlanesAABB(frustumPlanes, m_PreparedWorldBounds))
                return false;

            draw = new PreparedCommandDraw
            {
                Mesh = m_PreparedMesh,
                SubMeshIndex = m_PreparedSubMeshIndex,
                Material = m_PreparedMaterial,
                PassIndex = passIndex,
                Matrices = m_InstanceMatrices,
                ShellCount = m_PreparedVisualShellCount,
                PropertyBlock = m_VisualPropertyBlock,
                WorldBounds = m_PreparedWorldBounds,
            };
            return true;
        }

        internal bool IsShadowCasterEligible(int cameraCullingMask, int frameCount, out bool movedThisFrame)
        {
            movedThisFrame = false;

            if (!isActiveAndEnabled || !gameObject.activeInHierarchy)
                return false;

            if (m_ShadowCastingMode == ShadowCastingMode.Off)
                return false;

            if ((cameraCullingMask & (1 << gameObject.layer)) == 0)
                return false;

            Mesh mesh = ResolveMesh();
            Material material = m_Material;
            if (mesh == null || material == null || mesh.subMeshCount <= 0)
                return false;

            if (!ValidateMaterialInstancing(material))
                return false;

            if (ResolvePassIndex(material, FurPassSlot.ShadowCaster) < 0)
                return false;

            UpdateTransformHistory(transform.localToWorldMatrix, frameCount);
            movedThisFrame = m_MovedThisFrame;
            return true;
        }

        internal bool TryPrepareShadowCaster(
            int cameraCullingMask,
            Vector3 lodCameraPosWS,
            bool hasLodCamera,
            int frameCount,
            out PreparedCommandDraw draw)
        {
            draw = default;

            if (!isActiveAndEnabled || !gameObject.activeInHierarchy)
                return false;

            if (m_ShadowCastingMode == ShadowCastingMode.Off)
                return false;

            if ((cameraCullingMask & (1 << gameObject.layer)) == 0)
                return false;

            Mesh mesh = ResolveMesh();
            Material material = m_Material;
            if (mesh == null || material == null)
                return false;

            int subMeshCount = mesh.subMeshCount;
            if (subMeshCount <= 0)
                return false;

            if (!ValidateMaterialInstancing(material))
                return false;

            int shadowPassIndex = ResolvePassIndex(material, FurPassSlot.ShadowCaster);
            if (shadowPassIndex < 0)
                return false;

            EnsureRuntimeStorage();

            Matrix4x4 localToWorld = transform.localToWorldMatrix;
            UpdateTransformHistory(localToWorld, frameCount);

            float maxExtrusion = EvaluateMaterialWorldExtrusion(material);
            Bounds worldBounds = ComputeExpandedWorldBounds(mesh.bounds, localToWorld, maxExtrusion);
            LastWorldBounds = worldBounds;

            int visualShellCount = hasLodCamera
                ? ComputeLodShellCount(
                    m_ShellCount,
                    m_EnableDistanceLod,
                    Vector3.Distance(lodCameraPosWS, worldBounds.center),
                    m_LodNearDistance,
                    m_LodFarDistance,
                    m_MinLodShellCount)
                : m_ShellCount;

            bool useSparseShadows = m_SparseShadowShells;
            int shadowShellCount = useSparseShadows
                ? Mathf.Min(Mathf.Clamp(m_ShadowShellCount, MinShellCount, MaxShellCount), visualShellCount)
                : visualShellCount;

            if (shadowShellCount <= 0)
                return false;

            PopulateInstanceMatrices(shadowShellCount, m_CurrentLocalToWorld);

            float shadowMaxHeight = useSparseShadows ? m_ShadowMaxHeight : 1.0f;
            EnsureShadowShellHeightsUploaded(shadowShellCount, shadowMaxHeight, m_HeightDistributionPower, m_OutsideInOrder);
            MaterialPropertyBlock shadowBlock = m_ShadowPropertyBlock;

            LastShadowShellCount = shadowShellCount;
            if (m_ShadowCastingMode == ShadowCastingMode.ShadowsOnly)
            {
                LastRenderedShellCount = 0;
                LastDrawCallCount = 1;
            }

            draw = new PreparedCommandDraw
            {
                Mesh = mesh,
                SubMeshIndex = m_SubMeshIndex < subMeshCount ? m_SubMeshIndex : 0,
                Material = material,
                PassIndex = shadowPassIndex,
                Matrices = m_InstanceMatrices,
                ShellCount = shadowShellCount,
                PropertyBlock = shadowBlock,
                WorldBounds = worldBounds,
            };
            return true;
        }

        private bool PrepareVisualForCamera(Camera camera, EntityId camId, int frameCount)
        {
            m_PreparedVisualValid = false;

            Mesh mesh = ResolveMesh();
            Material material = m_Material;
            if (mesh == null || material == null)
                return false;

            int subMeshCount = mesh.subMeshCount;
            if (subMeshCount <= 0)
                return false;

            if (!ValidateMaterialInstancing(material))
                return false;

            EnsureRuntimeStorage();

            Matrix4x4 localToWorld = transform.localToWorldMatrix;
            UpdateTransformHistory(localToWorld, frameCount);

            float maxExtrusion = EvaluateMaterialWorldExtrusion(material);
            Bounds worldBounds = ComputeExpandedWorldBounds(mesh.bounds, localToWorld, maxExtrusion);
            LastWorldBounds = worldBounds;

            float distanceToCamera = Vector3.Distance(camera.transform.position, worldBounds.center);
            int visualShellCount = ComputeLodShellCount(
                m_ShellCount,
                m_EnableDistanceLod,
                distanceToCamera,
                m_LodNearDistance,
                m_LodFarDistance,
                m_MinLodShellCount);

            if (visualShellCount <= 0)
                return false;

            PopulateInstanceMatrices(visualShellCount, m_CurrentLocalToWorld);
            EnsureVisualShellHeightsUploaded(visualShellCount, m_HeightDistributionPower, m_OutsideInOrder);

            // Upload previous transform into the shared MaterialPropertyBlock so CommandBuffer.DrawMeshInstanced
            // preserves exact Object Motion Vectors for moving/animating fur objects.
            Matrix4x4 prevMatrix = m_MotionVectorMode == MotionVectorGenerationMode.Object
                ? m_PreviousLocalToWorld
                : m_CurrentLocalToWorld;
            bool objectMoved = m_MotionVectorMode == MotionVectorGenerationMode.Object && m_MovedThisFrame;
            m_VisualPropertyBlock.SetMatrix(s_FurPrevObjectToWorldId, prevMatrix);
            m_VisualPropertyBlock.SetFloat(s_FurUsePrevObjectToWorldId, 1.0f);
            m_VisualPropertyBlock.SetFloat(s_FurObjectMovedId, objectMoved ? 1.0f : 0.0f);

            m_PreparedCameraEntityId = camId;
            m_PreparedFrameCount = frameCount;
            m_PreparedMesh = mesh;
            m_PreparedSubMeshIndex = m_SubMeshIndex < subMeshCount ? m_SubMeshIndex : 0;
            m_PreparedMaterial = material;
            m_PreparedVisualShellCount = visualShellCount;
            m_PreparedWorldBounds = worldBounds;
            m_PreparedVisualValid = true;

            bool castsShadow = m_ShadowCastingMode != ShadowCastingMode.Off;
            LastRenderedShellCount = visualShellCount;
            if (!castsShadow)
                LastShadowShellCount = 0;
            LastDrawCallCount = castsShadow ? 2 : 1;
            return true;
        }

        private bool ValidateMaterialInstancing(Material material)
        {
            if (material.enableInstancing)
                return true;

            EntityId matId = material.GetEntityId();
            if (m_WarnedNonInstancedMaterialId != matId)
            {
                m_WarnedNonInstancedMaterialId = matId;
                Debug.LogWarning(
                    $"[VividFurShellRenderer] Material '{material.name}' on '{name}' does not have GPU Instancing enabled. Enable Instancing on the material to render fur shells.",
                    this);
            }

            return false;
        }

        private int ResolvePassIndex(Material material, FurPassSlot slot)
        {
            if (material == null)
                return -1;

            Shader shader = material.shader;
            int passCount = material.passCount;
            if (!ReferenceEquals(m_CachedPassMaterial, material)
                || !ReferenceEquals(m_CachedPassShader, shader)
                || m_CachedPassCount != passCount)
            {
                m_CachedPassMaterial = material;
                m_CachedPassShader = shader;
                m_CachedPassCount = passCount;
                m_PreDepthPassIndex = material.FindPass("VividPreDepth");
                m_GBufferPassIndex = material.FindPass("VividGBuffer");
                m_MotionVectorsPassIndex = material.FindPass("MotionVectors");
                m_ToonForwardPassIndex = material.FindPass("VividToonForward");
                m_ShadowCasterPassIndex = material.FindPass("ShadowCaster");
            }

            return slot switch
            {
                FurPassSlot.PreDepth => m_PreDepthPassIndex,
                FurPassSlot.GBuffer => m_GBufferPassIndex,
                FurPassSlot.MotionVectors => m_MotionVectorsPassIndex,
                FurPassSlot.ToonForward => m_ToonForwardPassIndex,
                FurPassSlot.ShadowCaster => m_ShadowCasterPassIndex,
                _ => -1,
            };
        }

        private void InvalidatePassCache()
        {
            m_CachedPassMaterial = null;
            m_CachedPassShader = null;
            m_CachedPassCount = -1;
            m_PreDepthPassIndex = -1;
            m_GBufferPassIndex = -1;
            m_MotionVectorsPassIndex = -1;
            m_ToonForwardPassIndex = -1;
            m_ShadowCasterPassIndex = -1;
        }

        private void EnsureRuntimeStorage()
        {
            m_InstanceMatrices ??= new Matrix4x4[MaxShellCount];
            m_VisualShellHeights ??= new float[MaxShellCount];
            m_ShadowShellHeights ??= new float[MaxShellCount];
            m_VisualPropertyBlock ??= new MaterialPropertyBlock();
            m_ShadowPropertyBlock ??= new MaterialPropertyBlock();
        }

        private void CacheSiblingComponents()
        {
            TryGetComponent(out m_CachedMeshFilter);
            TryGetComponent(out m_CachedSiblingRenderer);
        }

        private void SyncSiblingMeshRendererState()
        {
            if (m_CachedSiblingRenderer == null)
                TryGetComponent(out m_CachedSiblingRenderer);

            if (m_DisableSiblingMeshRenderer && m_CachedSiblingRenderer != null && m_CachedSiblingRenderer.enabled)
                m_CachedSiblingRenderer.enabled = false;
        }

        private Mesh ResolveMesh()
        {
            if (m_Mesh != null)
                return m_Mesh;

            if (m_CachedMeshFilter == null)
                TryGetComponent(out m_CachedMeshFilter);

            return m_CachedMeshFilter != null ? m_CachedMeshFilter.sharedMesh : null;
        }

        private void InvalidateShellHeightUploads()
        {
            m_UploadedVisualShellCount = -1;
            m_UploadedShadowShellCount = -1;
            m_PreparedVisualValid = false;
        }

        private void UpdateTransformHistory(Matrix4x4 localToWorld, int frameCount)
        {
            if (!m_HasTransformHistory)
            {
                m_CurrentLocalToWorld = localToWorld;
                m_PreviousLocalToWorld = localToWorld;
                m_LastTransformFrameCount = frameCount;
                m_HasTransformHistory = true;
                m_MovedThisFrame = false;
                return;
            }

            if (frameCount != m_LastTransformFrameCount)
            {
                m_PreviousLocalToWorld = m_CurrentLocalToWorld;
                m_CurrentLocalToWorld = localToWorld;
                m_LastTransformFrameCount = frameCount;
                m_MovedThisFrame = m_CurrentLocalToWorld != m_PreviousLocalToWorld;
            }
            else if (localToWorld != m_CurrentLocalToWorld)
            {
                m_CurrentLocalToWorld = localToWorld;
                m_MovedThisFrame = true;
            }
        }

        private void PopulateInstanceMatrices(int instanceCount, Matrix4x4 currentLocalToWorld)
        {
            for (int i = 0; i < instanceCount; i++)
                m_InstanceMatrices[i] = currentLocalToWorld;
        }

        private void EnsureVisualShellHeightsUploaded(int shellCount, float heightPower, bool outsideInOrder)
        {
            if (m_UploadedVisualShellCount == shellCount
                && m_UploadedVisualHeightPower == heightPower
                && m_UploadedVisualOutsideIn == outsideInOrder)
            {
                return;
            }

            FillShellHeights(m_VisualShellHeights, shellCount, heightPower, outsideInOrder, 1.0f);
            m_VisualPropertyBlock.SetFloatArray(s_ShellHeightId, m_VisualShellHeights);
            m_VisualPropertyBlock.SetFloat(s_ShellStepId, shellCount > 1 ? 1.0f / (shellCount - 1) : 1.0f);
            m_UploadedVisualShellCount = shellCount;
            m_UploadedVisualHeightPower = heightPower;
            m_UploadedVisualOutsideIn = outsideInOrder;
        }

        private void EnsureShadowShellHeightsUploaded(int shellCount, float maxHeight, float heightPower, bool outsideInOrder)
        {
            if (m_UploadedShadowShellCount == shellCount
                && m_UploadedShadowMaxHeight == maxHeight
                && m_UploadedShadowHeightPower == heightPower
                && m_UploadedShadowOutsideIn == outsideInOrder)
            {
                return;
            }

            FillShellHeights(m_ShadowShellHeights, shellCount, heightPower, outsideInOrder, maxHeight);
            m_ShadowPropertyBlock.SetFloatArray(s_ShellHeightId, m_ShadowShellHeights);
            m_ShadowPropertyBlock.SetFloat(s_ShellStepId, shellCount > 1 ? maxHeight / (shellCount - 1) : maxHeight);
            m_UploadedShadowShellCount = shellCount;
            m_UploadedShadowMaxHeight = maxHeight;
            m_UploadedShadowHeightPower = heightPower;
            m_UploadedShadowOutsideIn = outsideInOrder;
        }

        private float EvaluateMaterialWorldExtrusion(Material material)
        {
            if (!ReferenceEquals(m_CachedBoundsMaterial, material))
            {
                m_CachedBoundsMaterial = material;
                m_HasFurLengthProp = material.HasProperty(s_FurLengthId);
                m_HasCombBendStrengthProp = material.HasProperty(s_CombBendStrengthId);
                m_HasGravityWSProp = material.HasProperty(s_GravityWSId);
                m_HasGravityStrengthProp = material.HasProperty(s_GravityStrengthId);
                m_HasWindStrengthProp = material.HasProperty(s_WindStrengthId);
            }

            float furLength = m_HasFurLengthProp ? material.GetFloat(s_FurLengthId) : 0.0f;
            float combBendStrength = m_HasCombBendStrengthProp ? material.GetFloat(s_CombBendStrengthId) : 0.0f;
            Vector3 gravityWS = m_HasGravityWSProp ? (Vector3)material.GetVector(s_GravityWSId) : Vector3.down;
            float gravityStrength = m_HasGravityStrengthProp ? material.GetFloat(s_GravityStrengthId) : 0.0f;
            float windStrength = m_HasWindStrengthProp ? material.GetFloat(s_WindStrengthId) : 0.0f;

            return ComputeMaxFurWorldExtrusion(furLength, gravityWS, gravityStrength, windStrength, m_ExtraBoundsPadding, combBendStrength);
        }

        /// <summary>
        /// Computes camera-distance-scaled shell count in [minLodShellCount, baseShellCount].
        /// </summary>
        internal static int ComputeLodShellCount(
            int baseShellCount,
            bool enableDistanceLod,
            float distanceToCamera,
            float nearDistance,
            float farDistance,
            int minLodShellCount)
        {
            int clampedBase = Mathf.Clamp(baseShellCount, MinShellCount, MaxShellCount);
            if (!enableDistanceLod)
                return clampedBase;

            int clampedMin = Mathf.Clamp(minLodShellCount, MinShellCount, clampedBase);
            if (clampedMin >= clampedBase)
                return clampedBase;

            float near = Mathf.Max(0.0f, nearDistance);
            float far = Mathf.Max(near + 0.001f, farDistance);
            if (distanceToCamera <= near)
                return clampedBase;
            if (distanceToCamera >= far)
                return clampedMin;

            float t = (distanceToCamera - near) / (far - near);
            int lodCount = Mathf.RoundToInt(Mathf.Lerp(clampedBase, clampedMin, t));
            return Mathf.Clamp(lodCount, clampedMin, clampedBase);
        }

        /// <summary>
        /// Fills <paramref name="destination"/>[0..shellCount-1] with shell heights in [0, maxHeight].
        /// When <paramref name="shellCount"/> == 1, writes 0 (solid base skin layer).
        /// When <paramref name="outsideInOrder"/> is true, writes h from maxHeight down to 0 so Early-Z
        /// rejects occluded inner shells first.
        /// </summary>
        internal static void FillShellHeights(
            float[] destination,
            int shellCount,
            float heightDistributionPower,
            bool outsideInOrder,
            float maxHeight = 1.0f)
        {
            int count = Mathf.Clamp(shellCount, MinShellCount, Mathf.Min(MaxShellCount, destination.Length));
            float clampedMax = Mathf.Clamp01(maxHeight);
            float power = Mathf.Clamp(heightDistributionPower, 0.5f, 2.0f);

            if (count == 1)
            {
                destination[0] = 0.0f;
                return;
            }

            float invDenom = 1.0f / (count - 1);
            for (int i = 0; i < count; i++)
            {
                float t = i * invDenom;
                float u = outsideInOrder ? (1.0f - t) : t;
                float h;
                if (u <= 0.0f)
                    h = 0.0f;
                else if (u >= 1.0f)
                    h = clampedMax;
                else
                    h = Mathf.Pow(u, power) * clampedMax;

                destination[i] = h;
            }
        }

        /// <summary>
        /// Upper bound on world-space vertex extrusion produced by <c>VividEvaluateFurVertexOffset</c>.
        /// </summary>
        internal static float ComputeMaxFurWorldExtrusion(
            float furLength,
            Vector3 gravityWS,
            float gravityStrength,
            float windStrength,
            float extraPadding,
            float combBendStrength = 0.0f)
        {
            float length = Mathf.Max(0.0f, furLength);
            float combOffset = Mathf.Max(0.0f, combBendStrength);
            float gravityMag = gravityWS.magnitude;
            float gravityOffset = Mathf.Max(0.0f, gravityStrength) * gravityMag;
            float windOffset = Mathf.Max(0.0f, windStrength) * k_MaxWindGustAmplitude;
            return length * (1.0f + combOffset + gravityOffset + windOffset) + Mathf.Max(0.0f, extraPadding);
        }

        /// <summary>
        /// Transforms <paramref name="localBounds"/> into world space and expands extents symmetrically by
        /// <paramref name="maxWorldExtrusion"/> so frustum and shadow culling never clip extruded fur tips.
        /// </summary>
        internal static Bounds ComputeExpandedWorldBounds(
            Bounds localBounds,
            Matrix4x4 localToWorld,
            float maxWorldExtrusion)
        {
            Vector3 centerWS = localToWorld.MultiplyPoint3x4(localBounds.center);
            Vector3 ext = localBounds.extents;
            float pad = Mathf.Max(0.0f, maxWorldExtrusion);

            float ex = Mathf.Abs(localToWorld.m00) * ext.x
                     + Mathf.Abs(localToWorld.m01) * ext.y
                     + Mathf.Abs(localToWorld.m02) * ext.z
                     + pad;
            float ey = Mathf.Abs(localToWorld.m10) * ext.x
                     + Mathf.Abs(localToWorld.m11) * ext.y
                     + Mathf.Abs(localToWorld.m12) * ext.z
                     + pad;
            float ez = Mathf.Abs(localToWorld.m20) * ext.x
                     + Mathf.Abs(localToWorld.m21) * ext.y
                     + Mathf.Abs(localToWorld.m22) * ext.z
                     + pad;

            return new Bounds(centerWS, new Vector3(ex * 2.0f, ey * 2.0f, ez * 2.0f));
        }

        /// <summary>
        /// Runs the complete steady-state per-camera preparation path (bounds, distance LOD, shell height upload,
        /// instance matrix buffer fill) without submitting a GPU draw call. Used by allocation regression tests.
        /// </summary>
        internal void PrepareFrameDataForTest(
            Vector3 cameraPositionWS,
            Matrix4x4 localToWorld,
            Bounds localBounds,
            float maxWorldExtrusion,
            int frameCount,
            out int visualShellCount,
            out int shadowShellCount,
            out Bounds worldBounds)
        {
            EnsureRuntimeStorage();
            UpdateTransformHistory(localToWorld, frameCount);

            worldBounds = ComputeExpandedWorldBounds(localBounds, localToWorld, maxWorldExtrusion);
            float distance = Vector3.Distance(cameraPositionWS, worldBounds.center);
            visualShellCount = ComputeLodShellCount(
                m_ShellCount,
                m_EnableDistanceLod,
                distance,
                m_LodNearDistance,
                m_LodFarDistance,
                m_MinLodShellCount);

            bool shouldCastShadows = m_ShadowCastingMode != ShadowCastingMode.Off;
            bool useSparseShadows = shouldCastShadows && m_SparseShadowShells;
            shadowShellCount = shouldCastShadows
                ? (useSparseShadows ? Mathf.Min(Mathf.Clamp(m_ShadowShellCount, MinShellCount, MaxShellCount), visualShellCount) : visualShellCount)
                : 0;

            PopulateInstanceMatrices(visualShellCount, m_CurrentLocalToWorld);
            EnsureVisualShellHeightsUploaded(visualShellCount, m_HeightDistributionPower, m_OutsideInOrder);
            m_VisualPropertyBlock.SetMatrix(s_FurPrevObjectToWorldId, m_PreviousLocalToWorld);
            m_VisualPropertyBlock.SetFloat(s_FurUsePrevObjectToWorldId, 1.0f);
            m_VisualPropertyBlock.SetFloat(s_FurObjectMovedId, m_MovedThisFrame ? 1.0f : 0.0f);
            if (useSparseShadows && shadowShellCount > 0)
                EnsureShadowShellHeightsUploaded(shadowShellCount, m_ShadowMaxHeight, m_HeightDistributionPower, m_OutsideInOrder);
        }

        internal ReadOnlySpan<float> GetVisualShellHeightsForTest(int count)
        {
            EnsureRuntimeStorage();
            return new ReadOnlySpan<float>(m_VisualShellHeights, 0, Mathf.Clamp(count, 0, MaxShellCount));
        }

        internal ReadOnlySpan<float> GetShadowShellHeightsForTest(int count)
        {
            EnsureRuntimeStorage();
            return new ReadOnlySpan<float>(m_ShadowShellHeights, 0, Mathf.Clamp(count, 0, MaxShellCount));
        }

        internal ShellInstanceData GetInstanceDataForTest(int index)
        {
            EnsureRuntimeStorage();
            m_TestInstanceData ??= new ShellInstanceData[MaxShellCount];
            m_TestInstanceData[index] = new ShellInstanceData
            {
                objectToWorld = m_InstanceMatrices[index],
                prevObjectToWorld = m_PreviousLocalToWorld,
            };
            return m_TestInstanceData[index];
        }

#if UNITY_EDITOR
        internal bool TryGetEditorPickingGeometry(
            out Mesh mesh,
            out int subMeshIndex,
            out Material sourceMaterial,
            out Bounds worldBounds,
            out Matrix4x4 localToWorld)
        {
            mesh = ResolveMesh();
            sourceMaterial = m_Material;
            subMeshIndex = 0;
            worldBounds = default;
            localToWorld = default;

            if (mesh == null)
                return false;

            int subMeshCount = mesh.subMeshCount;
            if (subMeshCount <= 0)
                return false;

            subMeshIndex = m_SubMeshIndex < subMeshCount ? m_SubMeshIndex : 0;
            localToWorld = transform.localToWorldMatrix;
            float maxExtrusion = sourceMaterial != null
                ? EvaluateMaterialWorldExtrusion(sourceMaterial)
                : m_ExtraBoundsPadding;
            worldBounds = ComputeExpandedWorldBounds(mesh.bounds, localToWorld, maxExtrusion);
            return true;
        }

        internal void CopyEditorPickingProperties(MaterialPropertyBlock mpb, Mesh mesh, Material sourceMaterial)
        {
            mpb.Clear();

            float cull = sourceMaterial != null && sourceMaterial.HasProperty(s_CullId)
                ? sourceMaterial.GetFloat(s_CullId)
                : (float)CullMode.Back;
            mpb.SetFloat(s_CullId, cull);

            if (sourceMaterial == null || m_ShellCount <= 1)
            {
                mpb.SetFloat(s_FurLengthId, 0.0f);
                mpb.SetFloat(s_PickingShellHeightId, 0.0f);
                return;
            }

            float furLength = sourceMaterial.HasProperty(s_FurLengthId)
                ? sourceMaterial.GetFloat(s_FurLengthId)
                : 0.0f;
            mpb.SetFloat(s_FurLengthId, furLength);
            mpb.SetFloat(s_PickingShellHeightId, 0.55f);

            bool hasUv7 = mesh != null && mesh.HasVertexAttribute(VertexAttribute.TexCoord7);
            float useUv7 = hasUv7 && sourceMaterial.HasProperty(s_UseUv7SmoothNormalId)
                ? sourceMaterial.GetFloat(s_UseUv7SmoothNormalId)
                : 0.0f;
            mpb.SetFloat(s_UseUv7SmoothNormalId, useUv7);

            bool hasUv2 = mesh != null && mesh.HasVertexAttribute(VertexAttribute.TexCoord2);
            float useUv2 = hasUv2 && sourceMaterial.HasProperty(s_UseUv2CombFlowId)
                ? sourceMaterial.GetFloat(s_UseUv2CombFlowId)
                : 0.0f;
            mpb.SetFloat(s_UseUv2CombFlowId, useUv2);

            bool hasColor = mesh != null && mesh.HasVertexAttribute(VertexAttribute.Color);
            float vertexMaskWeight = hasColor && sourceMaterial.HasProperty(s_VertexLengthMaskWeightId)
                ? sourceMaterial.GetFloat(s_VertexLengthMaskWeightId)
                : 0.0f;
            mpb.SetFloat(s_VertexLengthMaskWeightId, vertexMaskWeight);

            Vector4 combDir = sourceMaterial.HasProperty(s_CombDirWSId)
                ? sourceMaterial.GetVector(s_CombDirWSId)
                : new Vector4(0.0f, -1.0f, 0.0f, 0.0f);
            mpb.SetVector(s_CombDirWSId, combDir);

            float combBend = sourceMaterial.HasProperty(s_CombBendStrengthId)
                ? sourceMaterial.GetFloat(s_CombBendStrengthId)
                : 0.0f;
            mpb.SetFloat(s_CombBendStrengthId, combBend);

            Vector4 gravityWS = sourceMaterial.HasProperty(s_GravityWSId)
                ? sourceMaterial.GetVector(s_GravityWSId)
                : new Vector4(0.0f, -1.0f, 0.0f, 0.0f);
            mpb.SetVector(s_GravityWSId, gravityWS);

            float gravityStrength = sourceMaterial.HasProperty(s_GravityStrengthId)
                ? sourceMaterial.GetFloat(s_GravityStrengthId)
                : 0.0f;
            mpb.SetFloat(s_GravityStrengthId, gravityStrength);
        }

        private void OnDrawGizmosSelected()
        {
            Mesh mesh = ResolveMesh();
            if (mesh == null)
                return;

            float extrusion = m_Material != null
                ? EvaluateMaterialWorldExtrusion(m_Material)
                : m_ExtraBoundsPadding;
            Bounds bounds = ComputeExpandedWorldBounds(mesh.bounds, transform.localToWorldMatrix, extrusion);

            Color prevColor = Gizmos.color;
            Gizmos.color = new Color(0.95f, 0.72f, 0.30f, 0.45f);
            Gizmos.DrawWireCube(bounds.center, bounds.size);
            Gizmos.color = prevColor;
        }
#endif
    }
}
