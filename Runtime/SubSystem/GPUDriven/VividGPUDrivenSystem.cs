using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime;
using VividRP.Runtime.GPUDriven.Bindless;
using VividRP.Runtime.GPUDriven.VirtualTexture;
using VividRP.Runtime.PrimitiveScene;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime.GPUDriven
{
    public sealed class VividGPUDrivenSystem : VividSubsystem<VividGPUDrivenSystem>, IDisposable
    {
        internal const string VirtualTextureBackendKeyword = "VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE";

        private readonly struct BackendConfiguration
        {
            internal BackendConfiguration(
                IGPUDrivenTextureBackend activeBackend,
                BindlessGPUDrivenTextureBackend legacyBindlessBackend,
                GPUDrivenTextureBackendMode mode,
                bool terrainRuntimeVirtualTextureRequested = false)
            {
                ActiveBackend = activeBackend;
                LegacyBindlessBackend = legacyBindlessBackend;
                Mode = mode;
                TerrainRuntimeVirtualTextureRequested = terrainRuntimeVirtualTextureRequested;
            }

            internal IGPUDrivenTextureBackend ActiveBackend { get; }

            internal BindlessGPUDrivenTextureBackend LegacyBindlessBackend { get; }

            internal GPUDrivenTextureBackendMode Mode { get; }

            internal bool TerrainRuntimeVirtualTextureRequested { get; }

        }

        private static int s_PreparedFrameIndex = -1;

        private readonly VividGPUDrivenBufferSet m_BufferSet;
        private readonly VividGPUDrivenCullingDispatcher m_CullingDispatcher;
        private readonly VividGPUDrivenSceneDataBuilder m_SceneDataBuilder;
        private readonly VividGeometryStreamingManager m_GeometryStreamingManager;
        private readonly VividPrimitiveSceneAdapter m_PrimitiveSceneAdapter;
        private readonly VividPrimitiveSceneBufferSet m_PrimitiveSceneBufferSet;
        private readonly VividPrimitiveDrawSetSystem m_PrimitiveDrawSetSystem;
        private readonly VividPrimitiveDrawSetSystem m_ShadowPrimitiveDrawSetSystem;
        private readonly VividPrimitiveDrawSetSystem m_StaticShadowPrimitiveDrawSetSystem;
        private readonly VividPrimitiveDrawSetSystem m_DynamicShadowPrimitiveDrawSetSystem;
        private readonly IGPUDrivenTextureBackend m_TextureBackend;
        private readonly BindlessGPUDrivenTextureBackend m_LegacyBindlessBackend;
        private readonly GPUDrivenTextureBackendMode m_TextureBackendMode;
        private readonly bool m_TerrainRuntimeVirtualTextureRequested;
        private VividGPUDrivenCullingDispatcher m_ShadowCullingDispatcher;
        private VividTessellationBuffers m_TessellationBuffers;
        private VividPrimitiveDrawSet m_CurrentMainViewDrawSet;
        private EntityId m_ScheduledMainViewRenderingCameraId = EntityId.None;
        private EntityId m_ScheduledMainViewCullingCameraId = EntityId.None;
        private VividPrimitiveDrawSet m_ScheduledMainViewDrawSet;
        private int m_ScheduledMainViewFrameIndex = -1;
        private uint m_ScheduledMainViewSceneRevision;
        private uint m_ShadowCacheRevision = 1u;
        private GraphicsBuffer m_ShadowVirtualTexturePageTable;
        private ulong m_ShadowVirtualTextureSamplingRevision;
        private float m_ShadowVirtualTextureMipBias;
        private readonly List<Rect> m_ShadowVirtualTextureChanges = new(VTSamplingChangeJournal.Capacity);
        private readonly List<bool> m_ShadowVirtualTextureMaterials = new(64);
        private int m_ShadowCullingContextCount;
        private ComputeShader m_CachedSwRasterCompute;
        private ComputeShader m_CachedSwRaster64Compute;
        private bool m_CachedSupportsMaskedSwRaster;
        private bool m_IsDisposed;

#if UNITY_INCLUDE_TESTS
        internal bool ForceLegacyInstanceDataForTests { get; set; }
#endif

        internal bool UsePrimitiveSceneDirect =>
            !PassRecorder.UsesExperimentalMeshShaderRasterization
#if UNITY_INCLUDE_TESTS
            && !ForceLegacyInstanceDataForTests
#endif
            ;

        public VividGPUDrivenSystem()
            : this(CreateDefaultBackendConfiguration(), new VividGPUDrivenSceneDataBuilder())
        {
        }

        internal VividGPUDrivenSystem(IBindlessTextureDescriptorAllocator allocator)
            : this(CreateBindlessBackendConfiguration(allocator), new VividGPUDrivenSceneDataBuilder())
        {
        }

        internal VividGPUDrivenSystem(IGPUDrivenTextureBackend textureBackend)
            : this(
                textureBackend,
                new VividGPUDrivenSceneDataBuilder(),
                textureBackend as BindlessGPUDrivenTextureBackend,
                textureBackend is IGPUDrivenVirtualTextureBackend
                    ? GPUDrivenTextureBackendMode.VirtualTexture
                    : GPUDrivenTextureBackendMode.Bindless,
                textureBackend is VirtualTextureGPUDrivenTextureBackend virtualTextureBackend
                    && virtualTextureBackend.TerrainRuntimeVirtualTextureRequested)
        {
        }

        private VividGPUDrivenSystem(
            BackendConfiguration configuration,
            VividGPUDrivenSceneDataBuilder sceneDataBuilder)
            : this(
                configuration.ActiveBackend,
                sceneDataBuilder,
                configuration.LegacyBindlessBackend,
                configuration.Mode,
                configuration.TerrainRuntimeVirtualTextureRequested)
        {
        }

        private VividGPUDrivenSystem(
            IGPUDrivenTextureBackend textureBackend,
            VividGPUDrivenSceneDataBuilder sceneDataBuilder,
            BindlessGPUDrivenTextureBackend legacyBindlessBackend,
            GPUDrivenTextureBackendMode textureBackendMode,
            bool terrainRuntimeVirtualTextureRequested
        )
        {
            m_TextureBackend = textureBackend ?? throw new ArgumentNullException(nameof(textureBackend));
            m_LegacyBindlessBackend = legacyBindlessBackend;
            m_TextureBackendMode = textureBackendMode;
            m_TerrainRuntimeVirtualTextureRequested = terrainRuntimeVirtualTextureRequested;
            BindlessTextureContainer = legacyBindlessBackend?.TextureContainer;
            m_BufferSet = new VividGPUDrivenBufferSet();
            m_CullingDispatcher = new VividGPUDrivenCullingDispatcher();
            m_SceneDataBuilder = sceneDataBuilder ?? throw new ArgumentNullException(nameof(sceneDataBuilder));
            m_GeometryStreamingManager = new VividGeometryStreamingManager();
            SceneData = new VividGPUDrivenSceneData();
            PrimitiveScene = new VividPrimitiveScene();
            m_PrimitiveSceneAdapter = new VividPrimitiveSceneAdapter();
            m_PrimitiveSceneBufferSet = new VividPrimitiveSceneBufferSet();
            m_PrimitiveDrawSetSystem = new VividPrimitiveDrawSetSystem();
            m_ShadowPrimitiveDrawSetSystem = new VividPrimitiveDrawSetSystem();
            m_StaticShadowPrimitiveDrawSetSystem = new VividPrimitiveDrawSetSystem();
            m_DynamicShadowPrimitiveDrawSetSystem = new VividPrimitiveDrawSetSystem();
            ForcedMeshLODNodeDepth = VividGPUDrivenCullingContextUtility.DefaultForcedMeshLODNodeDepth;
            MeshLODErrorThreshold = VividGPUDrivenCullingContextUtility.DefaultMeshLODErrorThreshold;
            EnableSoftwareRasterization = VividGPUDrivenDefaults.EnableSoftwareRasterization;
            SoftwareRasterMaxClusterPixels = VividGPUDrivenDefaults.SoftwareRasterMaxClusterPixels;
            EnableGeometryStreaming = VividGPUDrivenDefaults.EnableGeometryStreaming;
            GeometryStreamingBudgetMB = VividGPUDrivenDefaults.GeometryStreamingBudgetMB;
            GeometryStreamingEvictionFrames = VividGPUDrivenDefaults.GeometryStreamingEvictionFrames;
            GlobalWpoDisableDistance = VividGPUDrivenDefaults.DefaultWpoDisableDistance;
            EnableNaniteTessellation = VividGPUDrivenDefaults.EnableNaniteTessellation;
            TessellationPixelsPerEdge = VividGPUDrivenDefaults.TessellationPixelsPerEdge;
            MaxPatchSplitLevels = VividGPUDrivenDefaults.MaxPatchSplitLevels;
        }

        private static BackendConfiguration CreateDefaultBackendConfiguration()
        {
            VividRenderPipelineAsset asset = VividRenderPipelineAsset.GetActiveAsset();
            GPUDrivenTextureBackendMode mode = ResolveConfiguredTextureBackendMode(asset);
            if (mode == GPUDrivenTextureBackendMode.Bindless)
                return CreateBindlessBackendConfiguration(null);

            GPUDrivenVirtualTextureDescriptorProfile descriptorProfile =
                ResolveConfiguredVirtualTextureDescriptorProfile(asset);
            bool enableTerrainRVT = asset?.EnableTerrainRuntimeVirtualTexture == true;
            var legacyBindlessBackend = new BindlessGPUDrivenTextureBackend();
            var virtualTextureBackend = new VirtualTextureGPUDrivenTextureBackend(
                descriptorProfile,
                enableTerrainRVT);
            return new BackendConfiguration(
                virtualTextureBackend,
                legacyBindlessBackend,
                GPUDrivenTextureBackendMode.VirtualTexture,
                enableTerrainRVT);
        }

        internal static GPUDrivenTextureBackendMode ResolveConfiguredTextureBackendMode(
            VividRenderPipelineAsset asset)
        {
            return asset?.GPUDrivenTextureBackend
                   ?? GPUDrivenTextureBackendMode.VirtualTexture;
        }

        internal static GPUDrivenVirtualTextureDescriptorProfile
            ResolveConfiguredVirtualTextureDescriptorProfile(VividRenderPipelineAsset asset)
        {
            GPUDrivenVirtualTexturePhysicalPoolQuality quality =
                asset?.GPUDrivenVirtualTexturePhysicalPoolQuality
                ?? GPUDrivenVirtualTexturePhysicalPoolQuality.Medium;
            return VirtualTextureGPUDrivenTextureBackend.ResolveDescriptorProfile(quality);
        }

        internal static bool RequiresTextureBackendRecreation(
            GPUDrivenTextureBackendMode currentMode,
            VividRenderPipelineAsset asset)
        {
            GPUDrivenTextureBackendMode configuredMode = ResolveConfiguredTextureBackendMode(asset);
            return currentMode != configuredMode;
        }

        internal static bool RequiresTextureBackendRecreation(
            GPUDrivenTextureBackendMode currentMode,
            bool terrainRuntimeVirtualTextureRequested,
            VividRenderPipelineAsset asset)
        {
            return RequiresTextureBackendRecreation(currentMode, asset)
                   || (currentMode == GPUDrivenTextureBackendMode.VirtualTexture
                       && terrainRuntimeVirtualTextureRequested
                       != (asset?.EnableTerrainRuntimeVirtualTexture == true));
        }

        private static BackendConfiguration CreateBindlessBackendConfiguration(
            IBindlessTextureDescriptorAllocator allocator)
        {
            var bindlessBackend = allocator != null
                ? new BindlessGPUDrivenTextureBackend(allocator)
                : new BindlessGPUDrivenTextureBackend();
            return new BackendConfiguration(
                bindlessBackend,
                bindlessBackend,
                GPUDrivenTextureBackendMode.Bindless);
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#else
        [RuntimeInitializeOnLoadMethod]
#endif
        private static void AutoInitialize()
        {
            Initialize();
        }

        protected override void OnInitialize()
        {
            FrameContextSystem.SubsystemDispose -= OnSubsystemDispose;
            FrameContextSystem.SubsystemDispose += OnSubsystemDispose;
        }

        protected override void OnDeinitialize()
        {
            FrameContextSystem.SubsystemDispose -= OnSubsystemDispose;
            Shutdown();
        }

        public new static void Deinitialize()
        {
            VividSubsystem<VividGPUDrivenSystem>.Deinitialize();

#if UNITY_EDITOR
            // In editor we keep the FrameContext callbacks alive so the next preview render rebuilds
            // a fresh singleton lazily; the heavy GPU resources owned by the previous instance were
            // already released by Shutdown() inside OnDeinitialize.
            EnsurePreRenderSubscribed();
            FrameContextSystem.SubsystemDispose -= OnSubsystemDispose;
            FrameContextSystem.SubsystemDispose += OnSubsystemDispose;
#endif
        }

        private static void OnSubsystemDispose()
        {
            Deinitialize();
        }

        public static VividGPUDrivenSystem instance
        {
            get
            {
                Initialize();
                return Instance;
            }
        }

        public static new bool HasInstance => RawInstance != null && !RawInstance.m_IsDisposed;

        public BindlessTextureContainer BindlessTextureContainer { get; }

        public VividGPUDrivenSceneData SceneData { get; }

        internal VividPrimitiveScene PrimitiveScene { get; }

        internal VividPrimitiveSceneBufferSet PrimitiveSceneBufferSet => m_PrimitiveSceneBufferSet;

        internal VividPrimitiveDrawSet CurrentMainViewDrawSet => m_CurrentMainViewDrawSet;

        internal bool RequiresDualSlabSidecarForMainView()
        {
            if (!SceneData.HasDualSlabSidecarMaterial())
                return false;

            VividPrimitiveDrawSet drawSet = m_CurrentMainViewDrawSet;
            // Stereo and fallback culling do not publish a CPU draw set. Keep
            // those paths conservative so a Dual Slab pixel never loses data.
            if (drawSet?.IsBuilt != true)
                return true;

            // The CPU draw set is a guard-banded superset of the GPU-visible
            // meshlets, so it is safe to use as the frame-level allocation gate.
            if (drawSet.UsesDrawSectionIndices)
            {
                var entries = drawSet.Entries;
                for (var drawIndex = 0; drawIndex < entries.Length; drawIndex++)
                {
                    if (PrimitiveScene.TryResolveLegacyMaterialIndexForDrawSection(
                            entries[drawIndex].DrawSectionIndex,
                            out uint materialIndex)
                        && SceneData.RequiresDualSlabSidecar(materialIndex))
                    {
                        return true;
                    }
                }
                return false;
            }

            var visibleInstanceIndices = drawSet.LegacyInstanceIndices;
            for (var drawIndex = 0;
                 drawIndex < visibleInstanceIndices.Length;
                 drawIndex++)
            {
                uint instanceIndex = visibleInstanceIndices[drawIndex];
                if (instanceIndex >= (uint) SceneData.Instances.Count)
                    continue;

                uint materialIndex =
                    SceneData.Instances[(int) instanceIndex].MaterialIndex;
                if (SceneData.RequiresDualSlabSidecar(materialIndex))
                    return true;
            }

            return false;
        }

        internal bool RequiresSubstrateBufferForMainView()
        {
            if (!SceneData.HasSubstrateMaterial())
                return false;

            VividPrimitiveDrawSet drawSet = m_CurrentMainViewDrawSet;
            if (drawSet?.IsBuilt != true)
                return true;

            if (drawSet.UsesDrawSectionIndices)
            {
                var entries = drawSet.Entries;
                for (var drawIndex = 0; drawIndex < entries.Length; drawIndex++)
                {
                    if (PrimitiveScene.TryResolveLegacyMaterialIndexForDrawSection(
                            entries[drawIndex].DrawSectionIndex,
                            out uint materialIndex)
                        && SceneData.RequiresSubstrateBuffer(materialIndex))
                    {
                        return true;
                    }
                }
                return false;
            }

            var visibleInstanceIndices = drawSet.LegacyInstanceIndices;
            for (var drawIndex = 0;
                 drawIndex < visibleInstanceIndices.Length;
                 drawIndex++)
            {
                uint instanceIndex = visibleInstanceIndices[drawIndex];
                if (instanceIndex >= (uint) SceneData.Instances.Count)
                    continue;

                uint materialIndex =
                    SceneData.Instances[(int) instanceIndex].MaterialIndex;
                if (SceneData.RequiresSubstrateBuffer(materialIndex))
                    return true;
            }

            return false;
        }

        public bool IsAvailable => m_TextureBackend.IsAvailable;

        public string UnavailableReason => m_TextureBackend.UnavailableReason;

        public GPUDrivenTextureBackendMode TextureBackendMode => m_TextureBackendMode;

        public bool UsesVirtualTexture => m_TextureBackend is IGPUDrivenVirtualTextureBackend;

        internal uint TextureBindingRevision => m_TextureBackend.BindingRevision;

        internal uint ShadowCacheRevision => m_ShadowCacheRevision;

        internal void UpdateVirtualTextureShadowInvalidations(VividVirtualTextureFrameData frameData)
        {
            if (m_TextureBackend is not IGPUDrivenVirtualTextureBackend backend)
                return;

            VirtualTextureSpaceBinding binding = default;
            frameData?.TryGetBindingForAllocation(backend.VirtualTextureAllocationId, out binding);
            GraphicsBuffer pageTable = binding.IsValid ? binding.PageTableBuffer : null;
            ulong samplingRevision = binding.IsValid ? binding.SamplingRevision : 0ul;
            float mipBias = binding.IsValid
                ? VirtualTextureSystem.ResolveAdaptiveMipBias(binding.SpaceId, frameData.AdaptiveMipBias)
                : 0.0f;
            if (ReferenceEquals(m_ShadowVirtualTexturePageTable, pageTable)
                && m_ShadowVirtualTextureSamplingRevision == samplingRevision
                && m_ShadowVirtualTextureMipBias.Equals(mipBias))
            {
                return;
            }

            bool canLocalize = ReferenceEquals(m_ShadowVirtualTexturePageTable, pageTable)
                && m_ShadowVirtualTextureMipBias.Equals(mipBias)
                && VirtualTextureSystem.TryCollectSamplingChanges(
                    binding, m_ShadowVirtualTextureSamplingRevision, m_ShadowVirtualTextureChanges);
            if (canLocalize)
            {
                m_ShadowVirtualTextureMaterials.Clear();
                for (int i = 0; i < SceneData.MaterialCount; i++)
                    m_ShadowVirtualTextureMaterials.Add(
                        SceneData.ShadowMaterialIntersectsVTChanges(i, m_ShadowVirtualTextureChanges));
                PrimitiveScene.InvalidateAlphaTestShadowCasters(m_ShadowVirtualTextureMaterials);
            }
            else
            {
                // Resource replacement, bias changes, or expired/unknown history.
                PrimitiveScene.InvalidateAlphaTestShadowCasters();
            }
            m_ShadowVirtualTexturePageTable = pageTable;
            m_ShadowVirtualTextureSamplingRevision = samplingRevision;
            m_ShadowVirtualTextureMipBias = mipBias;
        }

        internal bool IsMainViewRendererBatchActive(VividRendererListID batchKey)
        {
            return UsePrimitiveSceneDirect
                ? PrimitiveScene.IsMainViewRendererBatchActive(batchKey)
                : SceneData.IsMainViewRendererBatchActive(batchKey);
        }

        internal bool IsShadowRendererBatchActive(VividRendererListID batchKey)
        {
            return UsePrimitiveSceneDirect
                ? PrimitiveScene.IsShadowRendererBatchActive(batchKey)
                : SceneData.IsShadowRendererBatchActive(batchKey);
        }

        internal VividGPUDrivenBufferSet BufferSet => m_BufferSet;

        internal VividGPUDrivenCullingBuffers CullingBufferSet => m_CullingDispatcher.BufferSet;

        internal VividGeometryStreamingManager GeometryStreamingManager => m_GeometryStreamingManager;

        public int ForcedMeshLODNodeDepth { get; set; }

        /// <summary>Maximum projected error in pixels; shadow clipmap mode uses texels.</summary>
        public float MeshLODErrorThreshold { get; set; }

        public bool EnableSoftwareRasterization { get; set; }

        public float SoftwareRasterMaxClusterPixels { get; set; }

        public bool EnableGeometryStreaming { get; set; }

        public float GeometryStreamingBudgetMB { get; set; }

        public int GeometryStreamingEvictionFrames { get; set; }

        public float GlobalWpoDisableDistance { get; set; }

        public bool EnableNaniteTessellation { get; set; }

        public float TessellationPixelsPerEdge { get; set; }

        public int MaxPatchSplitLevels { get; set; }

        internal VividTessellationBuffers GetOrCreateTessellationBuffers()
        {
            m_TessellationBuffers ??= new VividTessellationBuffers();
            return m_TessellationBuffers;
        }

        private Vector3 m_LastWpoReferenceCameraPosWS;
        private Vector3 m_PrevWpoReferenceCameraPosWS;
        private bool m_HasWpoReferenceCameraPosWS;
        private bool m_HasPrevWpoReferenceCameraPosWS;
        private int m_LastWpoReferenceCameraFrameIndex = -1;
        private EntityId m_LastWpoReferenceCameraId = EntityId.None;

        public GraphicsBuffer VisibleMeshletRenderRequestsBuffer => m_CullingDispatcher.BufferSet.VisibleMeshletRenderRequestsBuffer;

        public GraphicsBuffer VisibleMeshletIndirectDrawArgsBuffer => m_CullingDispatcher.BufferSet.VisibleMeshletIndirectDrawArgsBuffer;

        public GraphicsBuffer GetShadowVisibleMeshletRenderRequestsBuffer(int cascadeIndex)
        {
            if (m_ShadowCullingDispatcher == null
                || cascadeIndex < 0
                || cascadeIndex >= m_ShadowCullingContextCount)
            {
                return null;
            }

            return m_ShadowCullingDispatcher.BufferSet.VisibleMeshletRenderRequestsBuffer;
        }

        public GraphicsBuffer GetShadowVisibleMeshletIndirectDrawArgsBuffer(int cascadeIndex)
        {
            if (m_ShadowCullingDispatcher == null
                || cascadeIndex < 0
                || cascadeIndex >= m_ShadowCullingContextCount)
            {
                return null;
            }

            return m_ShadowCullingDispatcher.BufferSet.VisibleMeshletIndirectDrawArgsBuffer;
        }

        public static bool TryGetCurrentVisibleMeshletBuffers(
            out GraphicsBuffer visibleMeshletRenderRequestsBuffer,
            out GraphicsBuffer visibleMeshletIndirectDrawArgsBuffer)
        {
            VividGPUDrivenSystem currentInstance = RawInstance;
            if (currentInstance == null || currentInstance.m_IsDisposed || !currentInstance.IsAvailable)
            {
                visibleMeshletRenderRequestsBuffer = null;
                visibleMeshletIndirectDrawArgsBuffer = null;
                return false;
            }

            visibleMeshletRenderRequestsBuffer = currentInstance.VisibleMeshletRenderRequestsBuffer;
            visibleMeshletIndirectDrawArgsBuffer = currentInstance.VisibleMeshletIndirectDrawArgsBuffer;
            return visibleMeshletRenderRequestsBuffer != null && visibleMeshletIndirectDrawArgsBuffer != null;
        }

        internal static bool TryGetPrimitiveShadowCasterBounds(Camera camera, out Bounds worldBounds)
        {
            worldBounds = default;
            VividGPUDrivenSystem currentInstance = RawInstance;
            return camera != null
                && currentInstance != null
                && !currentInstance.m_IsDisposed
                && currentInstance.IsAvailable
                && currentInstance.PrimitiveScene.TryGetWorldBounds(
                    VividInstancePassMask.Shadows,
                    unchecked((uint) camera.cullingMask),
                    out worldBounds);
        }

        internal static bool TryGetVirtualTextureAllocationId(out int allocationId)
        {
            VividGPUDrivenSystem currentInstance = RawInstance;
            if (currentInstance?.m_TextureBackend is IGPUDrivenVirtualTextureBackend virtualTextureBackend
                && currentInstance.IsAvailable)
            {
                allocationId = virtualTextureBackend.VirtualTextureAllocationId;
                return allocationId > 0;
            }

            allocationId = 0;
            return false;
        }

        internal void ConfigureTextureBackendKeyword(Material material)
        {
            if (material != null)
                CoreUtils.SetKeyword(material, VirtualTextureBackendKeyword, UsesVirtualTexture);
        }

        internal static LocalKeyword ResolveTextureBackendKeyword(ComputeShader computeShader)
        {
            return computeShader != null
                ? computeShader.keywordSpace.FindKeyword(VirtualTextureBackendKeyword)
                : default;
        }

        internal void ConfigureTextureBackendKeyword(ComputeShader computeShader)
        {
            if (computeShader != null)
                CoreUtils.SetKeyword(computeShader, VirtualTextureBackendKeyword, UsesVirtualTexture);
        }

        internal void ConfigureTextureBackendKeyword(
            ComputeShader computeShader,
            in LocalKeyword cachedKeyword)
        {
            if (computeShader == null)
                return;

            LocalKeyword keyword = cachedKeyword;
            if (!keyword.isValid)
                keyword = ResolveTextureBackendKeyword(computeShader);
            if (!keyword.isValid)
                return;

            bool expected = UsesVirtualTexture;
            if (computeShader.IsKeywordEnabled(keyword) != expected)
                computeShader.SetKeyword(keyword, expected);
        }

        internal bool ConfigureTextureBackendKeyword(
            ComputeShader computeShader,
            ref LocalKeyword cachedKeyword,
            ref LocalKeywordSpace cachedKeywordSpace)
        {
            if (computeShader == null)
                return false;

            bool refreshed = false;
            LocalKeywordSpace currentSpace = computeShader.keywordSpace;
            if (cachedKeywordSpace != currentSpace)
            {
                cachedKeyword = currentSpace.FindKeyword(VirtualTextureBackendKeyword);
                cachedKeywordSpace = currentSpace;
                refreshed = true;
            }
            else if (cachedKeyword != default && !cachedKeyword.isValid)
            {
                cachedKeyword = currentSpace.FindKeyword(VirtualTextureBackendKeyword);
                refreshed = true;
            }

            if (cachedKeyword == default || !cachedKeyword.isValid)
                return refreshed;

            bool expected = UsesVirtualTexture;
            if (computeShader.IsKeywordEnabled(cachedKeyword) != expected)
                computeShader.SetKeyword(cachedKeyword, expected);

            return refreshed;
        }

        internal static bool ScheduleCullForCamera(Camera camera, int frameIndex)
        {
            // A token belongs to exactly one beginCameraRendering invocation. Clear it
            // even when this camera is intentionally unsupported so a same-frame render
            // request cannot reuse an older DrawSet.
            RawInstance?.ClearScheduledMainViewDrawSet();
            if (camera == null
                || camera.cameraType == CameraType.Preview
                || camera.stereoEnabled)
            {
                return false;
            }

            try
            {
                VividRenderPipelineAsset asset = VividRenderPipelineAsset.GetActiveAsset();
                if (asset == null || !asset.EnableGPUDriven)
                    return false;

                VividGPUDrivenSystem gpuDrivenSystem = instance;
                if (RequiresTextureBackendRecreation(
                        gpuDrivenSystem.TextureBackendMode,
                        gpuDrivenSystem.m_TerrainRuntimeVirtualTextureRequested,
                        asset))
                {
                    Shutdown();
                    gpuDrivenSystem = instance;
                }

                if (!gpuDrivenSystem.IsAvailable)
                    return false;

                Camera cullingCamera = ResolveCullingCameraForDebug(camera);
                if (cullingCamera == null || cullingCamera.stereoEnabled)
                    return false;

                int resolvedFrameIndex = ResolveFrameIndex(frameIndex);
                gpuDrivenSystem.UpdateWpoDisableReferenceCamera(camera, resolvedFrameIndex);
                PrepareFrameIfNeeded(
                    gpuDrivenSystem,
                    resolvedFrameIndex,
                    reportStats: false,
                    deferPrimitiveSceneUpload: true);
                if (!gpuDrivenSystem.IsAvailable)
                    return false;

                VividPrimitiveDrawSet drawSet = gpuDrivenSystem.m_PrimitiveDrawSetSystem.Schedule(
                    cullingCamera,
                    gpuDrivenSystem.PrimitiveScene.ActiveCullRecords,
                    gpuDrivenSystem.PrimitiveScene.DrawSetSources,
                    gpuDrivenSystem.PrimitiveScene.SceneRevision,
                    resolvedFrameIndex,
                    useDrawSectionIndices: gpuDrivenSystem.UsePrimitiveSceneDirect);
                gpuDrivenSystem.m_ScheduledMainViewRenderingCameraId = camera.GetEntityId();
                gpuDrivenSystem.m_ScheduledMainViewCullingCameraId = cullingCamera.GetEntityId();
                gpuDrivenSystem.m_ScheduledMainViewDrawSet = drawSet;
                gpuDrivenSystem.m_ScheduledMainViewFrameIndex = resolvedFrameIndex;
                gpuDrivenSystem.m_ScheduledMainViewSceneRevision =
                    gpuDrivenSystem.PrimitiveScene.SceneRevision;
                return true;
            }
            catch (Exception exception)
            {
                RawInstance?.ClearScheduledMainViewDrawSet();
                Debug.LogException(exception);
                return false;
            }
        }

        public void PrepareFrame(bool reportStats = true) =>
            PrepareFrame(Time.frameCount, reportStats, deferPrimitiveSceneUpload: false);

        private void PrepareFrame(int frameIndex, bool reportStats, bool deferPrimitiveSceneUpload)
        {
            ThrowIfDisposed();
            // Scheduled culling jobs read PrimitiveScene NativeArrays directly. They
            // must be retired before the adapter can resize or rewrite those arrays.
            m_PrimitiveDrawSetSystem.CompleteAndInvalidateAllBuilds();
            m_ShadowPrimitiveDrawSetSystem.CompleteAndInvalidateAllBuilds();
            m_StaticShadowPrimitiveDrawSetSystem.CompleteAndInvalidateAllBuilds();
            m_DynamicShadowPrimitiveDrawSetSystem.CompleteAndInvalidateAllBuilds();
            ClearScheduledMainViewDrawSet();
            m_CurrentMainViewDrawSet = null;

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameMarker.Auto())
            {
                VividMeshletRendererDatabase.instance.SyncDirtyRenderers();

                using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameResetStatsMarker.Auto())
                {
                    m_TextureBackend.ResetPerFrameStats();
                    if (m_LegacyBindlessBackend != null && !ReferenceEquals(m_LegacyBindlessBackend, m_TextureBackend))
                        m_LegacyBindlessBackend.ResetPerFrameStats();
                }

                using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameTextureBackendMarker.Auto())
                {
                    m_TextureBackend.PrepareFrame();
                    if (m_LegacyBindlessBackend != null && !ReferenceEquals(m_LegacyBindlessBackend, m_TextureBackend))
                        m_LegacyBindlessBackend.PrepareFrame();
                }

                if (EnableGeometryStreaming)
                {
                    long budgetBytes = (long)(Mathf.Max(1.0f, GeometryStreamingBudgetMB) * (1024.0f * 1024.0f));
                    m_GeometryStreamingManager.PollCompletedReadbackAndUpdate(
                        frameIndex,
                        budgetBytes,
                        Mathf.Max(1, GeometryStreamingEvictionFrames));
                }
                else
                {
                    m_GeometryStreamingManager.PromoteAllToFullResidency();
                }

                bool usePrimitiveSceneDirect = UsePrimitiveSceneDirect;
                bool staticDataChanged;
                bool materialDataChanged;
                bool instanceDataChanged;
                using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameBuildSceneDataMarker.Auto())
                {
                    staticDataChanged = m_SceneDataBuilder.Build(
                        SceneData,
                        VividMeshletRendererDatabase.instance,
                        m_TextureBackend,
                        out materialDataChanged,
                        out instanceDataChanged,
                        skipInstanceOnlyRebuild: usePrimitiveSceneDirect,
                        geometryStreamingManager: m_GeometryStreamingManager,
                        enableGeometryStreaming: EnableGeometryStreaming,
                        frameIndex: frameIndex
                    );
                }

                m_PrimitiveSceneAdapter.Synchronize(
                    PrimitiveScene,
                    VividMeshletRendererDatabase.instance,
                    SceneData,
                    staticDataChanged,
                    materialDataChanged,
                    frameIndex,
                    legacyInstanceDataRebuilt: staticDataChanged || materialDataChanged || instanceDataChanged);
                if (staticDataChanged
                    || materialDataChanged
                    || instanceDataChanged
                    || PrimitiveScene.GetStats().ChangedPrimitiveCount > 0)
                {
                    m_ShadowCacheRevision = m_ShadowCacheRevision == uint.MaxValue
                        ? 1u
                        : m_ShadowCacheRevision + 1u;
                }
                m_SceneDataBuilder.InvalidateChangedShadowCasters(
                    PrimitiveScene,
                    VividMeshletRendererDatabase.instance,
                    m_PrimitiveSceneAdapter);
                if (!deferPrimitiveSceneUpload)
                    m_PrimitiveSceneBufferSet.Upload(PrimitiveScene);

                using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenPrepareFrameUploadBuffersMarker.Auto())
                {
                    m_BufferSet.Upload(
                        SceneData,
                        uploadInstanceData: !usePrimitiveSceneDirect && instanceDataChanged,
                        uploadMaterialData: materialDataChanged,
                        uploadStaticData: staticDataChanged,
                        skipInstanceBufferUpload: usePrimitiveSceneDirect
                    );
                }

                if (reportStats)
                {
                    ReportStats(null);
                }
            }
        }

        public void Cull(
            Camera camera,
            CommandBuffer cmd,
            ComputeShader gpuInstanceCullingCompute,
            ComputeShader meshletListBuildCompute,
            ComputeShader gpuMeshletCullingCompute = null,
            ComputeShader fixupVisibleMeshletIndirectDrawArgsCompute = null,
            VividInstancePassMask passMask = VividInstancePassMask.Main,
            string cameraName = null
        )
        {
            CullInternal(
                camera,
                cmd,
                gpuInstanceCullingCompute,
                meshletListBuildCompute,
                gpuMeshletCullingCompute,
                fixupVisibleMeshletIndirectDrawArgsCompute,
                passMask,
                default,
                cameraName,
                null);
        }

        internal void CullMainView(
            Camera camera,
            CommandBuffer cmd,
            ComputeShader gpuInstanceCullingCompute,
            ComputeShader meshletListBuildCompute,
            ComputeShader gpuMeshletCullingCompute,
            ComputeShader fixupVisibleMeshletIndirectDrawArgsCompute,
            in VividGPUDrivenOcclusionCullingParameters occlusionParameters,
            string cameraName = null,
            int frameIndex = -1,
            VividPrimitiveDrawSet scheduledDrawSet = null,
            bool allowPrimitiveDrawSet = true,
            in VividGPUDrivenSoftwareRasterParameters softwareRasterParameters = default)
        {
            m_CurrentMainViewDrawSet = BuildMainViewDrawSet(
                camera,
                frameIndex,
                scheduledDrawSet,
                allowPrimitiveDrawSet);
            CullInternal(
                camera,
                cmd,
                gpuInstanceCullingCompute,
                meshletListBuildCompute,
                gpuMeshletCullingCompute,
                fixupVisibleMeshletIndirectDrawArgsCompute,
                VividInstancePassMask.Main,
                occlusionParameters,
                cameraName,
                m_CurrentMainViewDrawSet,
                softwareRasterParameters);
        }

        private VividPrimitiveDrawSet BuildMainViewDrawSet(
            Camera camera,
            int frameIndex,
            VividPrimitiveDrawSet scheduledDrawSet,
            bool allowPrimitiveDrawSet)
        {
            ThrowIfDisposed();
            if (!allowPrimitiveDrawSet || camera == null || camera.stereoEnabled)
                return null;

            bool useDrawSectionIndices = UsePrimitiveSceneDirect;
            int resolvedFrameIndex = ResolveFrameIndex(frameIndex);
            if (scheduledDrawSet != null
                && scheduledDrawSet.UsesDrawSectionIndices == useDrawSectionIndices
                && scheduledDrawSet.cameraEntityID.Equals(camera.GetEntityId())
                && scheduledDrawSet.MatchesPendingBuild(
                    PrimitiveScene.SceneRevision,
                    resolvedFrameIndex))
            {
                scheduledDrawSet.CompleteScheduledBuild();
                return scheduledDrawSet;
            }

            return m_PrimitiveDrawSetSystem.Build(
                camera,
                PrimitiveScene.ActiveCullRecords,
                PrimitiveScene.DrawSetSources,
                PrimitiveScene.SceneRevision,
                resolvedFrameIndex,
                useDrawSectionIndices);
        }

        private VividPrimitiveDrawSet ScheduleShadowDrawSet(
            Camera camera,
            VividShadowData shadowData,
            int frameIndex,
            VividPrimitiveDrawSetSystem drawSetSystem,
            VividPrimitiveFlags requiredPrimitiveFlags,
            VividPrimitiveFlags excludedPrimitiveFlags)
        {
            if (!PassRecorder.HasCascadedShadowCasterPass
                || camera == null
                || shadowData == null
                || !shadowData.isCSMActive
                || shadowData.cascadeCount <= 0)
            {
                return null;
            }

            int cascadeCount = Mathf.Min(
                shadowData.cascadeCount,
                VividShadowData.MaxCascadeCount);
            bool clipmapActive = shadowData.clipmaps.Count > 0;
            if (clipmapActive)
                cascadeCount = shadowData.clipmaps.BuildCandidateUnion(shadowData);
            return drawSetSystem.Schedule(
                camera,
                clipmapActive ? shadowData.clipmaps.CandidateViews : shadowData.viewMatrices,
                clipmapActive ? shadowData.clipmaps.CandidateProjections : shadowData.projMatrices,
                cascadeCount,
                VividInstancePassMask.Shadows,
                cullAgainstNearPlane: false,
                PrimitiveScene.ActiveCullRecords,
                PrimitiveScene.DrawSetSources,
                PrimitiveScene.SceneRevision,
                ResolveFrameIndex(frameIndex),
                requiredPrimitiveFlags,
                excludedPrimitiveFlags,
                useDrawSectionIndices: UsePrimitiveSceneDirect);
        }

        internal VividPrimitiveDrawSet CompleteShadowDrawSet(
            VividPrimitiveDrawSet scheduledDrawSet,
            Camera camera,
            int frameIndex)
        {
            if (scheduledDrawSet == null
                || camera == null
                || !scheduledDrawSet.cameraEntityID.Equals(camera.GetEntityId())
                || !scheduledDrawSet.MatchesPendingBuild(
                    PrimitiveScene.SceneRevision,
                    ResolveFrameIndex(frameIndex)))
            {
                return null;
            }

            try
            {
                return scheduledDrawSet.CompleteScheduledBuild()
                    ? scheduledDrawSet
                    : null;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                scheduledDrawSet.CompleteAndInvalidate();
                return null;
            }
        }

        private bool TryConsumeScheduledMainViewDrawSet(
            Camera renderingCamera,
            Camera cullingCamera,
            int frameIndex,
            out VividPrimitiveDrawSet drawSet)
        {
            drawSet = m_ScheduledMainViewDrawSet;
            int resolvedFrameIndex = ResolveFrameIndex(frameIndex);
            bool matches = drawSet != null
                           && drawSet.UsesDrawSectionIndices == UsePrimitiveSceneDirect
                           && !renderingCamera.stereoEnabled
                           && !cullingCamera.stereoEnabled
                           && m_ScheduledMainViewRenderingCameraId.Equals(renderingCamera.GetEntityId())
                           && m_ScheduledMainViewCullingCameraId.Equals(cullingCamera.GetEntityId())
                           && m_ScheduledMainViewFrameIndex == resolvedFrameIndex
                           && m_ScheduledMainViewSceneRevision == PrimitiveScene.SceneRevision
                           && drawSet.MatchesPendingBuild(
                               m_ScheduledMainViewSceneRevision,
                               m_ScheduledMainViewFrameIndex);
            ClearScheduledMainViewDrawSet();
            if (matches)
                return true;

            drawSet = null;
            return false;
        }

        private void ClearScheduledMainViewDrawSet()
        {
            m_ScheduledMainViewRenderingCameraId = EntityId.None;
            m_ScheduledMainViewCullingCameraId = EntityId.None;
            m_ScheduledMainViewDrawSet = null;
            m_ScheduledMainViewFrameIndex = -1;
            m_ScheduledMainViewSceneRevision = 0u;
        }

        private void CullInternal(
            Camera camera,
            CommandBuffer cmd,
            ComputeShader gpuInstanceCullingCompute,
            ComputeShader meshletListBuildCompute,
            ComputeShader gpuMeshletCullingCompute,
            ComputeShader fixupVisibleMeshletIndirectDrawArgsCompute,
            VividInstancePassMask passMask,
            in VividGPUDrivenOcclusionCullingParameters occlusionParameters,
            string cameraName,
            VividPrimitiveDrawSet drawSet,
            in VividGPUDrivenSoftwareRasterParameters softwareRasterParameters = default)
        {
            ThrowIfDisposed();

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCullMarker.Auto())
            {
                if (passMask == VividInstancePassMask.Main && camera != null)
                {
                    UpdateWpoDisableReferenceCamera(camera, Time.frameCount);
                }
                BindWpoDisableGlobals(cmd);
                m_PrimitiveSceneBufferSet.UploadIfNeeded(PrimitiveScene, cmd);
                m_CullingDispatcher.Dispatch(
                    cmd,
                    camera,
                    SceneData,
                    m_BufferSet,
                    gpuInstanceCullingCompute,
                    meshletListBuildCompute,
                    gpuMeshletCullingCompute,
                    fixupVisibleMeshletIndirectDrawArgsCompute,
                    passMask,
                    ForcedMeshLODNodeDepth,
                    MeshLODErrorThreshold,
                    occlusionParameters,
                    drawSet?.DispatchInstanceIndexBuffer,
                    drawSet?.DrawCount ?? -1,
                    PrimitiveScene,
                    m_PrimitiveSceneBufferSet,
                    UsePrimitiveSceneDirect,
                    softwareRasterParameters,
                    EnableGeometryStreaming && passMask == VividInstancePassMask.Main
                        ? m_GeometryStreamingManager
                        : null
                );
            }

            ReportStats(camera, cameraName);
        }

        internal bool DispatchOcclusionRetest(
            CommandBuffer cmd,
            ComputeShader gpuMeshletCullingCompute,
            RTHandle currentOccluderDepthPyramid,
            Matrix4x4 currentViewProjectionMatrix,
            int width,
            int height,
            int textureWidth,
            int textureHeight,
            int mipCount,
            in VividGPUDrivenSoftwareRasterParameters softwareRasterParameters = default)
        {
            ThrowIfDisposed();
            m_PrimitiveSceneBufferSet.UploadIfNeeded(PrimitiveScene, cmd);
            return m_CullingDispatcher.DispatchOcclusionRetest(
                cmd,
                m_BufferSet,
                gpuMeshletCullingCompute,
                currentOccluderDepthPyramid,
                currentViewProjectionMatrix,
                width,
                height,
                textureWidth,
                textureHeight,
                mipCount,
                PrimitiveScene,
                m_PrimitiveSceneBufferSet,
                UsePrimitiveSceneDirect,
                softwareRasterParameters);
        }

        internal void BindPrimitiveSceneToCompute(CommandBuffer cmd, ComputeShader compute, int kernel)
        {
            ThrowIfDisposed();
            m_PrimitiveSceneBufferSet.UploadIfNeeded(PrimitiveScene, cmd);
            m_PrimitiveSceneBufferSet.BindToCompute(cmd, compute, kernel, PrimitiveScene, UsePrimitiveSceneDirect);
        }

        public void CullShadowCascades(
            CommandBuffer cmd,
            VividGPUCullingContext[] cullingContexts,
            int cullingContextCount,
            in VividGPULODSelectionContext lodSelectionContext,
            ComputeShader gpuInstanceCullingCompute,
            ComputeShader meshletListBuildCompute,
            ComputeShader gpuMeshletCullingCompute,
            ComputeShader fixupVisibleMeshletIndirectDrawArgsCompute
        )
        {
            CullShadowCascades(
                cmd,
                cullingContexts,
                cullingContextCount,
                lodSelectionContext,
                gpuInstanceCullingCompute,
                meshletListBuildCompute,
                gpuMeshletCullingCompute,
                fixupVisibleMeshletIndirectDrawArgsCompute,
                null);
        }

        internal void CullShadowCascades(
            CommandBuffer cmd,
            VividGPUCullingContext[] cullingContexts,
            int cullingContextCount,
            in VividGPULODSelectionContext lodSelectionContext,
            ComputeShader gpuInstanceCullingCompute,
            ComputeShader meshletListBuildCompute,
            ComputeShader gpuMeshletCullingCompute,
            ComputeShader fixupVisibleMeshletIndirectDrawArgsCompute,
            VividPrimitiveDrawSet drawSet,
            VirtualShadowMapCullingParameters vsmCulling = default
        )
        {
            ThrowIfDisposed();

            if (cullingContexts == null)
            {
                throw new ArgumentNullException(nameof(cullingContexts));
            }

            if (cullingContextCount <= 0 || cullingContextCount > cullingContexts.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(cullingContextCount));
            }

            m_ShadowCullingDispatcher ??= new VividGPUDrivenCullingDispatcher(supportsOcclusion: false);
            m_PrimitiveSceneBufferSet.UploadIfNeeded(PrimitiveScene, cmd);
            m_ShadowCullingDispatcher.DispatchBatch(
                cmd,
                cullingContexts,
                cullingContextCount,
                lodSelectionContext,
                SceneData,
                m_BufferSet,
                gpuInstanceCullingCompute,
                meshletListBuildCompute,
                gpuMeshletCullingCompute,
                fixupVisibleMeshletIndirectDrawArgsCompute,
                ForcedMeshLODNodeDepth,
                MeshLODErrorThreshold,
                default,
                drawSet?.DispatchInstanceIndexBuffer,
                drawSet?.DrawCount ?? -1,
                vsmCulling,
                PrimitiveScene,
                m_PrimitiveSceneBufferSet,
                UsePrimitiveSceneDirect
            );
            m_ShadowCullingContextCount = cullingContextCount;
        }

        public void BindGlobals(CommandBuffer cmd)
        {
            ThrowIfDisposed();
            m_BufferSet.BindGlobals(cmd);
            m_PrimitiveSceneBufferSet.UploadIfNeeded(PrimitiveScene, cmd);
            bool directEnabled = UsePrimitiveSceneDirect;
            m_PrimitiveSceneBufferSet.BindGlobals(cmd, PrimitiveScene, directEnabled);
            if (directEnabled)
                cmd.SetGlobalInteger(VividGPUDrivenShaderIDs._InstanceDataCount, PrimitiveScene.DrawSectionTable.Count);
            m_CullingDispatcher.BindGlobals(cmd);
            BindWpoDisableGlobals(cmd);
            if (m_TextureBackend is IGPUDrivenTerrainRuntimeVirtualTextureBackend terrainRVTBackend)
                terrainRVTBackend.BindTerrainRuntimeVirtualTextureGlobals(cmd);
        }

        private void UpdateWpoDisableReferenceCamera(Camera camera, int frameIndex)
        {
            if (camera != null && camera.cameraType != CameraType.Preview)
            {
                Vector3 currentPos = camera.transform.position;
                EntityId camId = camera.GetEntityId();
                if (!m_HasWpoReferenceCameraPosWS || m_LastWpoReferenceCameraId != camId)
                {
                    m_PrevWpoReferenceCameraPosWS = currentPos;
                    m_HasPrevWpoReferenceCameraPosWS = true;
                    m_LastWpoReferenceCameraId = camId;
                    m_LastWpoReferenceCameraFrameIndex = frameIndex;
                }
                else if (frameIndex != m_LastWpoReferenceCameraFrameIndex)
                {
                    m_PrevWpoReferenceCameraPosWS = m_LastWpoReferenceCameraPosWS;
                    m_HasPrevWpoReferenceCameraPosWS = true;
                    m_LastWpoReferenceCameraFrameIndex = frameIndex;
                }

                m_LastWpoReferenceCameraPosWS = currentPos;
                m_HasWpoReferenceCameraPosWS = true;
            }

            PrimitiveScene.SetWpoDisableReference(
                m_HasWpoReferenceCameraPosWS,
                m_LastWpoReferenceCameraPosWS,
                GlobalWpoDisableDistance);
        }

        private void BindWpoDisableGlobals(CommandBuffer cmd)
        {
            if (cmd == null)
                return;

            Vector4 camPos = m_HasWpoReferenceCameraPosWS
                ? new Vector4(
                    m_LastWpoReferenceCameraPosWS.x,
                    m_LastWpoReferenceCameraPosWS.y,
                    m_LastWpoReferenceCameraPosWS.z,
                    1.0f)
                : Vector4.zero;
            Vector3 prevPosSource = m_HasPrevWpoReferenceCameraPosWS
                ? m_PrevWpoReferenceCameraPosWS
                : m_LastWpoReferenceCameraPosWS;
            Vector4 prevCamPos = m_HasWpoReferenceCameraPosWS
                ? new Vector4(
                    prevPosSource.x,
                    prevPosSource.y,
                    prevPosSource.z,
                    1.0f)
                : Vector4.zero;
            cmd.SetGlobalVector(VividGPUDrivenShaderIDs._VividWpoDisableCameraPos, camPos);
            cmd.SetGlobalVector(VividGPUDrivenShaderIDs._VividPrevWpoDisableCameraPos, prevCamPos);
            float globalDisable = float.IsFinite(GlobalWpoDisableDistance)
                ? Mathf.Max(0.0f, GlobalWpoDisableDistance)
                : 0.0f;
            cmd.SetGlobalFloat(VividGPUDrivenShaderIDs._VividGlobalWpoDisableDistance, globalDisable);
        }

        internal void UploadPrimitiveSceneBuffers(CommandBuffer cmd)
        {
            ThrowIfDisposed();
            m_PrimitiveSceneBufferSet.UploadIfNeeded(PrimitiveScene, cmd);
        }

        public static void Shutdown()
        {
            RawInstance?.Dispose();
            ClearInstance();
            s_PreparedFrameIndex = -1;
            VividGPUDrivenStatsRegistry.Clear();
        }

        public void Dispose()
        {
            if (m_IsDisposed)
            {
                return;
            }

            SceneData.Clear();
            m_CurrentMainViewDrawSet = null;
            ClearScheduledMainViewDrawSet();
            m_PrimitiveDrawSetSystem.Dispose();
            m_ShadowPrimitiveDrawSetSystem.Dispose();
            m_StaticShadowPrimitiveDrawSetSystem.Dispose();
            m_DynamicShadowPrimitiveDrawSetSystem.Dispose();
            VividMeshletRendererDatabase.instance.InvalidatePrimitiveHandles();
            PrimitiveScene.Dispose();
            m_BufferSet.Dispose();
            m_PrimitiveSceneBufferSet.Dispose();
            m_GeometryStreamingManager.Dispose();
            m_CullingDispatcher.Dispose();
            m_ShadowCullingDispatcher?.Dispose();
            m_ShadowCullingDispatcher = null;
            m_TessellationBuffers?.Dispose();
            m_TessellationBuffers = null;
            m_ShadowCullingContextCount = 0;
            m_TextureBackend.Dispose();
            if (m_LegacyBindlessBackend != null && !ReferenceEquals(m_LegacyBindlessBackend, m_TextureBackend))
                m_LegacyBindlessBackend.Dispose();
            m_IsDisposed = true;
            VividGPUDrivenOcclusionHistorySystem.Clear();
            VividGPUDrivenStatsRegistry.Clear();
        }

        protected override void OnUpdate(ContextContainer frameData, CommandBuffer cmd)
        {
            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenMarker.Auto())
            {
                UpdateCore(frameData, cmd);
            }
        }

        private static void UpdateCore(ContextContainer frameData, CommandBuffer cmd)
        {
            if (!IsInitialized)
                Initialize();

            if (frameData == null || cmd == null)
                return;

            VividRenderPipelineAsset asset;
            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenResolveAssetMarker.Auto())
            {
                asset = VividRenderPipelineAsset.GetActiveAsset();
            }

            if (asset == null || !asset.EnableGPUDriven)
            {
                PassRecorder.SetGPUDrivenFrameData(null, null);
                Shutdown();
                return;
            }

            VividCameraData cameraData;
            Camera camera;
            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCameraDataMarker.Auto())
            {
                cameraData = frameData.GetOrCreate<VividCameraData>();
                camera = cameraData.camera;
            }

            if (camera == null)
            {
                PassRecorder.SetGPUDrivenFrameData(null, null);
                return;
            }

            VividGPUDrivenSystem gpuDrivenSystem = instance;
            if (RequiresTextureBackendRecreation(
                    gpuDrivenSystem.TextureBackendMode,
                    gpuDrivenSystem.m_TerrainRuntimeVirtualTextureRequested,
                    asset))
            {
                Shutdown();
                gpuDrivenSystem = instance;
            }
            if (!gpuDrivenSystem.IsAvailable)
            {
                gpuDrivenSystem.ReportStats(camera, cameraData.cameraName);
                PassRecorder.SetGPUDrivenFrameData(null, null);
                return;
            }

            Camera cullingCamera = ResolveCullingCameraForDebug(camera);
            bool hasScheduledDrawSet = gpuDrivenSystem.TryConsumeScheduledMainViewDrawSet(
                camera,
                cullingCamera,
                cameraData.frameIndex,
                out VividPrimitiveDrawSet scheduledDrawSet);
            if (!hasScheduledDrawSet)
            {
                gpuDrivenSystem.UpdateWpoDisableReferenceCamera(camera, ResolveFrameIndex(cameraData.frameIndex));
                PrepareFrameIfNeeded(
                    gpuDrivenSystem,
                    cameraData.frameIndex,
                    reportStats: false,
                    deferPrimitiveSceneUpload: true);
            }
            if (!gpuDrivenSystem.IsAvailable)
            {
                gpuDrivenSystem.ReportStats(camera, cameraData.cameraName);
                PassRecorder.SetGPUDrivenFrameData(null, null);
                return;
            }

            gpuDrivenSystem.UploadPrimitiveSceneBuffers(cmd);

            VividShadowData shadowData = frameData.GetOrCreate<VividShadowData>();
            VividPrimitiveDrawSet scheduledShadowDrawSet =
                gpuDrivenSystem.ScheduleShadowDrawSet(
                    camera,
                    shadowData,
                    cameraData.frameIndex,
                    gpuDrivenSystem.m_ShadowPrimitiveDrawSetSystem,
                    VividPrimitiveFlags.None,
                    VividPrimitiveFlags.None);
            VividPrimitiveDrawSet scheduledStaticShadowDrawSet =
                gpuDrivenSystem.ScheduleShadowDrawSet(
                    camera,
                    shadowData,
                    cameraData.frameIndex,
                    gpuDrivenSystem.m_StaticShadowPrimitiveDrawSetSystem,
                    VividPrimitiveScene.ShadowCacheStaticFlag,
                    VividPrimitiveFlags.None);
            VividPrimitiveDrawSet scheduledDynamicShadowDrawSet =
                gpuDrivenSystem.ScheduleShadowDrawSet(
                    camera,
                    shadowData,
                    cameraData.frameIndex,
                    gpuDrivenSystem.m_DynamicShadowPrimitiveDrawSetSystem,
                    VividPrimitiveFlags.None,
                    VividPrimitiveScene.ShadowCacheStaticFlag);

            if (gpuDrivenSystem.m_TextureBackend is IGPUDrivenTerrainRuntimeVirtualTextureBackend terrainRVTBackend)
            {
                terrainRVTBackend.UpdateTerrainRuntimeVirtualTextures(
                    camera,
                    cameraData.frameIndex);
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenApplySettingsMarker.Auto())
            {
                ApplyResolvedSettings(gpuDrivenSystem);
            }

            VividGPUDrivenOcclusionHistorySystem.PurgeDestroyedCameras();

            VividRPCoreResources resources;
            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenResolveResourcesMarker.Auto())
            {
                resources = PipelineResourceManager.Get<VividRPCoreResources>();
            }
            bool occlusionObservationMode = !ReferenceEquals(cullingCamera, camera);
            bool occlusionFeatureSupported = asset.EnableGPUDrivenOcclusionCulling
                && !camera.stereoEnabled
                && !cullingCamera.stereoEnabled
                && resources?.GPUMeshletCullingCompute != null
                && resources.OccluderDepthPyramidCompute != null;
            var temporalData = frameData.GetOrCreate<VividTemporalData>();
            int occlusionWidth = cameraData.actualWidth > 0
                ? cameraData.actualWidth
                : Mathf.Max(1, cameraData.pixelWidth > 0 ? cameraData.pixelWidth : Screen.width);
            int occlusionHeight = cameraData.actualHeight > 0
                ? cameraData.actualHeight
                : Mathf.Max(1, cameraData.pixelHeight > 0 ? cameraData.pixelHeight : Screen.height);
            bool hasOcclusionHistory;
            bool occlusionCullingEnabled;
            VividGPUDrivenOcclusionCullingParameters occlusionParameters = default;
            VividGPUDrivenOcclusionCullingParameters observationRetestParameters = default;
            if (occlusionObservationMode)
            {
                hasOcclusionHistory = occlusionFeatureSupported
                    && VividGPUDrivenOcclusionHistorySystem.TryGetObservationParameters(
                        cullingCamera,
                        out occlusionParameters,
                        out observationRetestParameters);
                occlusionCullingEnabled = hasOcclusionHistory;
                if (!hasOcclusionHistory)
                    occlusionParameters = default;
            }
            else
            {
                occlusionCullingEnabled = occlusionFeatureSupported;
                hasOcclusionHistory = VividGPUDrivenOcclusionHistorySystem.TryGetPreviousParameters(
                    camera,
                    occlusionCullingEnabled,
                    temporalData.resetPostProcessingHistory,
                    occlusionWidth,
                    occlusionHeight,
                    out occlusionParameters);
                if (occlusionCullingEnabled && !hasOcclusionHistory)
                    VividGPUDrivenOcclusionHistorySystem.InvalidateSnapshots(camera);
            }

            bool softwareRasterEnabled = gpuDrivenSystem.EnableSoftwareRasterization
                && gpuDrivenSystem.SoftwareRasterMaxClusterPixels > 0.0f
                && resources?.GPUSoftwareRasterizerCompute != null
                && SystemInfo.usesReversedZBuffer
                && !camera.orthographic
                && !cullingCamera.orthographic
                && !camera.stereoEnabled
                && !cullingCamera.stereoEnabled
                && !PassRecorder.UsesExperimentalMeshShaderRasterization
                && !occlusionObservationMode;
            bool maskedSoftwareRasterEnabled = softwareRasterEnabled
                && gpuDrivenSystem.SupportsMaskedSoftwareRasterization(
                    resources.GPUSoftwareRasterizerCompute,
                    resources.GPUSoftwareRasterizer64Compute);
            var softwareRasterParameters = softwareRasterEnabled
                ? new VividGPUDrivenSoftwareRasterParameters(
                    true,
                    gpuDrivenSystem.SoftwareRasterMaxClusterPixels,
                    cameraData.mainViewConstants.viewProjMatrix,
                    occlusionWidth,
                    occlusionHeight,
                    cameraData.mainViewConstants.projectionFlipSign,
                    maskedSoftwareRasterEnabled)
                : default;

            gpuDrivenSystem.CullMainView(
                cullingCamera,
                cmd,
                resources.GPUInstanceCullingCompute,
                resources.MeshletListBuildCompute,
                resources.GPUMeshletCullingCompute,
                resources.FixupVisibleMeshletIndirectDrawArgsCompute,
                occlusionParameters,
                cameraName: cameraData.cameraName,
                frameIndex: cameraData.frameIndex,
                scheduledDrawSet: scheduledDrawSet,
                allowPrimitiveDrawSet: !camera.stereoEnabled && !cullingCamera.stereoEnabled,
                softwareRasterParameters: softwareRasterParameters);
            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenBindGlobalsMarker.Auto())
            {
                gpuDrivenSystem.BindGlobals(cmd);
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenSetFrameDataMarker.Auto())
            {
                PassRecorder.SetGPUDrivenFrameData(
                    gpuDrivenSystem.VisibleMeshletRenderRequestsBuffer,
                    gpuDrivenSystem.VisibleMeshletIndirectDrawArgsBuffer,
                    gpuDrivenSystem.CurrentMainViewDrawSet,
                    scheduledShadowDrawSet,
                    scheduledStaticShadowDrawSet,
                    scheduledDynamicShadowDrawSet,
                    requiresDualSlabSidecar:
                        gpuDrivenSystem.RequiresDualSlabSidecarForMainView(),
                    requiresSubstrateBuffer:
                        gpuDrivenSystem.RequiresSubstrateBufferForMainView());
                PassRecorder.SetGPUDrivenOcclusionFrameData(
                    occlusionCullingEnabled,
                    hasOcclusionHistory,
                    gpuDrivenSystem.CullingBufferSet,
                    occlusionObservationMode,
                    observationRetestParameters);
                PassRecorder.SetGPUDrivenSoftwareRasterFrameData(
                    softwareRasterParameters.Enabled,
                    softwareRasterParameters.MaxClusterPixels,
                    gpuDrivenSystem.CullingBufferSet);
                bool naniteTessellationEnabled = gpuDrivenSystem.EnableNaniteTessellation
                    && resources?.NanitePatchSplitCompute != null
                    && resources.GPUSoftwareRasterizerCompute != null
                    && SystemInfo.usesReversedZBuffer
                    && !camera.stereoEnabled
                    && !cullingCamera.stereoEnabled
                    && !occlusionObservationMode;
                PassRecorder.SetGPUDrivenTessellationFrameData(
                    naniteTessellationEnabled,
                    gpuDrivenSystem.TessellationPixelsPerEdge,
                    gpuDrivenSystem.MaxPatchSplitLevels);
            }
        }

        private static void PrepareFrameIfNeeded(
            VividGPUDrivenSystem gpuDrivenSystem,
            int frameIndex,
            bool reportStats = true,
            bool deferPrimitiveSceneUpload = false)
        {
            int resolvedFrameIndex = ResolveFrameIndex(frameIndex);
            if (!ShouldPrepareFrame(s_PreparedFrameIndex, resolvedFrameIndex, Application.isPlaying))
                return;

            gpuDrivenSystem.PrepareFrame(resolvedFrameIndex, reportStats, deferPrimitiveSceneUpload);
            s_PreparedFrameIndex = resolvedFrameIndex;
        }

        private static int ResolveFrameIndex(int frameIndex)
        {
            return frameIndex >= 0 ? frameIndex : Time.frameCount;
        }

        internal static bool ShouldPrepareFrame(int preparedFrameIndex, int frameIndex, bool isPlaying)
        {
#if UNITY_EDITOR
            if (!isPlaying)
                return true;
#endif
            return preparedFrameIndex != frameIndex;
        }

        private static void ApplyResolvedSettings(VividGPUDrivenSystem gpuDrivenSystem)
        {
            if (gpuDrivenSystem == null)
                return;

            GPUDrivenSettingsVolume.GPUDrivenSettingsData settings =
                GPUDrivenSettingsVolume.ResolveSettings(VividVolumeManagerUtility.GetGPUDrivenSettingsVolume());
            gpuDrivenSystem.ForcedMeshLODNodeDepth = settings.forcedMeshLODNodeDepth;
            gpuDrivenSystem.MeshLODErrorThreshold = settings.meshLODPixelError;
            gpuDrivenSystem.EnableSoftwareRasterization = settings.enableSoftwareRasterization;
            gpuDrivenSystem.SoftwareRasterMaxClusterPixels = settings.softwareRasterMaxClusterPixels;
            gpuDrivenSystem.EnableGeometryStreaming = settings.enableGeometryStreaming;
            gpuDrivenSystem.GeometryStreamingBudgetMB = settings.geometryStreamingBudgetMB;
            gpuDrivenSystem.GeometryStreamingEvictionFrames = settings.geometryStreamingEvictionFrames;
            gpuDrivenSystem.GlobalWpoDisableDistance = settings.defaultWpoDisableDistance;
            gpuDrivenSystem.PrimitiveScene.SetWpoDisableReference(
                gpuDrivenSystem.m_HasWpoReferenceCameraPosWS,
                gpuDrivenSystem.m_LastWpoReferenceCameraPosWS,
                gpuDrivenSystem.GlobalWpoDisableDistance);
            gpuDrivenSystem.EnableNaniteTessellation = settings.enableNaniteTessellation;
            gpuDrivenSystem.TessellationPixelsPerEdge = settings.tessellationPixelsPerEdge;
            gpuDrivenSystem.MaxPatchSplitLevels = settings.maxPatchSplitLevels;
        }

        internal static Camera ResolveCullingCameraForDebug(Camera renderingCamera)
        {
            if (!VividRenderingDebugDisplaySettings.Data.forceMeshletCullingFromMainCamera)
            {
                return renderingCamera;
            }

            Camera mainCamera = Camera.main;
            if (mainCamera != null)
            {
                return mainCamera;
            }

            Camera fallbackCamera = UnityEngine.Object.FindFirstObjectByType<Camera>(FindObjectsInactive.Exclude);
            return fallbackCamera != null ? fallbackCamera : renderingCamera;
        }

        private bool SupportsMaskedSoftwareRasterization(
            ComputeShader swRasterCompute,
            ComputeShader swRaster64Compute)
        {
            if (swRasterCompute == null)
            {
                return false;
            }

            if (!ReferenceEquals(m_CachedSwRasterCompute, swRasterCompute)
                || !ReferenceEquals(m_CachedSwRaster64Compute, swRaster64Compute))
            {
                m_CachedSwRasterCompute = swRasterCompute;
                m_CachedSwRaster64Compute = swRaster64Compute;
                bool supports64 = swRaster64Compute != null
                    && swRasterCompute.HasKernel("CSPrepareSwRaster64")
                    && swRaster64Compute.HasKernel("CSSoftwareRasterOpaque64")
                    && swRaster64Compute.HasKernel("CSSoftwareRasterMasked64")
                    && swRaster64Compute.IsSupported(swRaster64Compute.FindKernel("CSSoftwareRasterOpaque64"))
                    && swRaster64Compute.IsSupported(swRaster64Compute.FindKernel("CSSoftwareRasterMasked64"));
                bool supports32 = swRasterCompute.HasKernel("CSSoftwareRasterMaskedDepth")
                    && swRasterCompute.HasKernel("CSSoftwareRasterMaskedVis");
                m_CachedSupportsMaskedSwRaster = supports64 || supports32;
            }

            return m_CachedSupportsMaskedSwRaster;
        }

        private void ThrowIfDisposed()
        {
            if (m_IsDisposed)
            {
                throw new ObjectDisposedException(nameof(VividGPUDrivenSystem));
            }
        }

        private void ReportStats(Camera camera, string cameraName = null)
        {
            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenReportStatsMarker.Auto())
            {
                bool textureBackendAvailable = m_TextureBackend.IsAvailable;
                string statusMessage = textureBackendAvailable
                    ? string.Empty
                    : m_TextureBackend.UnavailableReason;
                GPUDrivenTextureBackendStats backendStats = m_TextureBackend.GetStats();

                VividGPUDrivenStatsRegistry.Report(
                    new VividGPUDrivenStats(
                        true,
                        statusMessage,
                        camera != null,
                        camera != null ? cameraName : null,
                        camera != null ? camera.cameraType : default,
                        Time.frameCount,
                        Time.realtimeSinceStartupAsDouble,
                        m_TextureBackend.DisplayName,
                        textureBackendAvailable,
                        VividMeshletRendererDatabase.instance.rendererCount,
                        SceneData.InstanceCount,
                        SceneData.MaterialCount,
                        SceneData.SurfaceBindingCount,
                        SceneData.MeshLODNodeCount,
                        SceneData.MeshletCount,
                        SceneData.VertexCount,
                        SceneData.IndexCount,
                        m_CullingDispatcher.BufferSet.MaxMeshletListBuildJobCount,
                        m_CullingDispatcher.BufferSet.MaxVisibleMeshletRenderRequestCount,
                        backendStats.PoolCount,
                        backendStats.ResourceCapacity,
                        backendStats.AllocatedResourceCount,
                        backendStats.CreateResourceCallCountThisFrame,
                        backendStats.RegisteredResourceCount,
                        ForcedMeshLODNodeDepth,
                        MeshLODErrorThreshold,
                        PrimitiveScene.GetStats(),
                        m_CurrentMainViewDrawSet?.GetStats() ?? default));
            }
        }
    }
}
