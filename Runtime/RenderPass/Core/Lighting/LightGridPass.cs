using System;
using Unity.Collections;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.Lighting;

namespace VividRP.Runtime
{
    /// <summary>
    /// UE-inspired SM6 Tile-Wave Clustered LightGrid Pass backed by GPU-resident VividLightScene.
    /// - Consumes persistent World-Space _VividLocalLightCullData (64B) + per-camera 4-bucketed
    ///   VisibleLocalLightSlots [SP|SA|UP|UA] (4B/light) produced by Burst culling in beginCameraRendering.
    /// - Performs all World->View transforms, ScreenTileAABB, adaptive 64x64 Coarse Tile binning (>64 lights),
    ///   and single-pass Tile-Wave LDS compaction (1 atomic per 32x32 tile) entirely on GPU.
    /// - Uses UE analytical Log-Z (ZParams) with zero depth-buffer/HZB dependency (Async Compute compatible).
    /// - Builds a standalone lightweight ReflectionProbeCluster sharing the same ZParams.
    /// - Preserves legacy RenderGraphResource port declarations for .vrdg asset compatibility at zero upload cost.
    /// </summary>
    [FrameResourceSlot(FrameResourceSlots.ClusteredLightGridName, AccessFlags.Write)]
    public class LightGridPass : ComputePass, IAsyncComputeSupportedPass
    {
        internal const int ClusterTileSize = 32;
        internal const int ClusterBigTileSize = 64;
        internal const int DefaultClusterSliceCount = 32;
        internal const int HighClusterSliceCount = 64;
        internal const int ClusterSliceCount = DefaultClusterSliceCount;
        internal const int ClusterLog2SliceCount = 5;
        internal const float ClusterLogBase = 1.02f;
        // Empirically balanced Log-Z exponent (tuned on 1024-light 1080p stress scene):
        // - 32x32x32 @ E=4.5 minimizes LightGrid + DeferredLighting + VSMShadowPass with zero extra cluster memory.
        // - 32x32x64 @ E=4.5 (m_Use64DepthSlices = true) minimizes pure LightGrid + DeferredLighting (-5.5%, -13.3% lights/px)
        //   when VSM local-light grid budget permits 2x cluster cells.
        internal const float ClusterDistributionExponent = 4.5f;
        internal const int ClusterMaxLightsPerCluster = 255;
        internal const int CoarseTileBinningThreshold = 64;
        internal const int MaxLightsPerCoarseTile = 1024;
        private const int AvgLightsPerClusterCapacity = 32;
        private const int MaxCulledLightDataCapacity = 8 * 1024 * 1024;
        private const int AvgProbesPerClusterCapacity = 4;
        private const int MaxCulledProbeDataCapacity = 1 * 1024 * 1024;
        private const int ViewLightCullProxyStride = 64; // Exact sizeof(VividViewLightCullProxy) in VividLightGrid.compute (FP16 axes)
        private const int ViewProbeCullProxyStride = 48; // Exact sizeof(VividViewProbeCullProxy) in VividReflectionProbeCluster.compute (FP16 axes)
        private const int ThreadGroupSize64 = 64;

        private static readonly int LocalLightCullDataId = Shader.PropertyToID("_VividLocalLightCullData");
        private static readonly int VisibleLocalLightSlotsId = Shader.PropertyToID("_VisibleLocalLightSlots");
        private static readonly int ViewLightCullProxiesRWId = Shader.PropertyToID("_ViewLightCullProxiesRW");
        private static readonly int ViewLightTileBoundsRWId = Shader.PropertyToID("_ViewLightTileBoundsRW");
        private static readonly int ViewLightCullProxiesId = Shader.PropertyToID("_ViewLightCullProxies");
        private static readonly int ViewLightTileBoundsId = Shader.PropertyToID("_ViewLightTileBounds");
        private static readonly int CoarseTileLightCountsRWId = Shader.PropertyToID("_CoarseTileLightCountsRW");
        private static readonly int CoarseTileLightIndicesRWId = Shader.PropertyToID("_CoarseTileLightIndicesRW");
        private static readonly int CoarseTileLightCountsId = Shader.PropertyToID("_CoarseTileLightCounts");
        private static readonly int CoarseTileLightIndicesId = Shader.PropertyToID("_CoarseTileLightIndices");
        private static readonly int CulledLightListCounterRWId = Shader.PropertyToID("_CulledLightListCounterRW");
        private static readonly int NumCulledLightsGridRWId = Shader.PropertyToID("_NumCulledLightsGridRW");
        private static readonly int CulledLightDataGridRWId = Shader.PropertyToID("_CulledLightDataGridRW");

        private static readonly int LightGridWorldToViewId = Shader.PropertyToID("_LightGridWorldToView");
        private static readonly int LightGridProjectionId = Shader.PropertyToID("_LightGridProjection");
        private static readonly int LightGridInvProjectionId = Shader.PropertyToID("_LightGridInvProjection");
        private static readonly int LightGridZParamsId = Shader.PropertyToID("_LightGridZParams");
        private static readonly int LightGridScreenSizeId = Shader.PropertyToID("_LightGridScreenSize");
        private static readonly int LightGridClipParamsId = Shader.PropertyToID("_LightGridClipParams");
        private static readonly int LightGridDimsId = Shader.PropertyToID("_LightGridDims");
        private static readonly int LightGridCoarseDimsId = Shader.PropertyToID("_LightGridCoarseDims");

        private static readonly int ReflectionProbesId = Shader.PropertyToID("_ReflectionProbes");
        private static readonly int ViewProbeCullProxiesRWId = Shader.PropertyToID("_ViewProbeCullProxiesRW");
        private static readonly int ViewProbeTileBoundsRWId = Shader.PropertyToID("_ViewProbeTileBoundsRW");
        private static readonly int ViewProbeCullProxiesId = Shader.PropertyToID("_ViewProbeCullProxies");
        private static readonly int ViewProbeTileBoundsId = Shader.PropertyToID("_ViewProbeTileBounds");
        private static readonly int CulledProbeListCounterRWId = Shader.PropertyToID("_CulledProbeListCounterRW");
        private static readonly int NumCulledProbesGridRWId = Shader.PropertyToID("_NumCulledProbesGridRW");
        private static readonly int CulledProbeDataGridRWId = Shader.PropertyToID("_CulledProbeDataGridRW");
        private static readonly int ProbeGridWorldToViewId = Shader.PropertyToID("_ProbeGridWorldToView");
        private static readonly int ProbeGridProjectionId = Shader.PropertyToID("_ProbeGridProjection");
        private static readonly int ProbeGridInvProjectionId = Shader.PropertyToID("_ProbeGridInvProjection");
        private static readonly int ProbeGridZParamsId = Shader.PropertyToID("_ProbeGridZParams");
        private static readonly int ProbeGridScreenSizeId = Shader.PropertyToID("_ProbeGridScreenSize");
        private static readonly int ProbeGridClipParamsId = Shader.PropertyToID("_ProbeGridClipParams");
        private static readonly int ProbeGridDimsId = Shader.PropertyToID("_ProbeGridDims");
        private static readonly int ProbeGridMaxDataEntriesId = Shader.PropertyToID("_ProbeGridMaxDataEntries");

        private static readonly ProfilerMarker s_PrepareFrameDataMarker = new("VividRP.RenderPass.LightGrid.Prepare.FrameData");
        private static readonly ProfilerMarker s_PrepareUploadMarker = new("VividRP.RenderPass.LightGrid.Prepare.Upload");
        private static readonly ProfilerMarker s_PrepareContextMarker = new("VividRP.RenderPass.LightGrid.Prepare.Context");

        [SerializeField]
        private bool m_Use64DepthSlices;

        [SerializeField]
        private int m_ClusterTileSize = ClusterTileSize;

        [SerializeField]
        private float m_ClusterDistributionExponent = ClusterDistributionExponent;

        // Legacy & active RenderGraph resource ports preserved so all .vrdg assets remain 100% compatible.
        [RenderGraphResource(Name = "Depth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DepthTexture;

        [RenderGraphResource(Name = "HZB", Access = AccessFlags.Read)]
        private RenderGraphTexture m_HzbDepthTexture;

        [RenderGraphResource(Name = "DirectionalLights", Access = AccessFlags.Write)]
        private RenderGraphBuffer m_DirectionalLightBuffer;

        [RenderGraphResource(Name = "PunctualLights", Access = AccessFlags.Write)]
        private RenderGraphBuffer m_PunctualLightBuffer;

        [RenderGraphResource(Name = "AreaLights", Access = AccessFlags.Write)]
        private RenderGraphBuffer m_AreaLightBuffer;

        [RenderGraphResource(Name = "ReflectionProbes", Access = AccessFlags.Write)]
        private RenderGraphBuffer m_ReflectionProbeBuffer;

        [RenderGraphResource(Name = "DecalData", Access = AccessFlags.Write)]
        private RenderGraphBuffer m_DecalDataBuffer;

        [RenderGraphResource(Name = "FiniteLightBounds", Access = AccessFlags.Write)]
        private RenderGraphBuffer m_FiniteLightBoundBuffer;

        [RenderGraphResource(Name = "LightVolumeData", Access = AccessFlags.Write)]
        private RenderGraphBuffer m_LightVolumeDataBuffer;

        [RenderGraphResource(Name = "ScreenSpaceBounds", Access = AccessFlags.Write)]
        [TransientResource]
        private RenderGraphBuffer m_ScreenSpaceBoundsBuffer;

        [RenderGraphResource(Name = "BigTileLightList", Access = AccessFlags.Write)]
        private RenderGraphBuffer m_BigTileLightListBuffer;

        [RenderGraphResource(Name = "BigTileVolumetricLightList", Access = AccessFlags.Write)]
        private RenderGraphBuffer m_BigTileVolumetricLightListBuffer;

        [RenderGraphResource(
            Name = "LayeredOffset",
            Access = AccessFlags.Write,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphBuffer m_LayeredOffsetBuffer;

        [RenderGraphResource(
            Name = "LayeredLightList",
            Access = AccessFlags.Write,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphBuffer m_LayeredLightListBuffer;

        [RenderGraphResource(Name = "LayeredLightListCounter", Access = AccessFlags.Write)]
        [TransientResource]
        private RenderGraphBuffer m_LayeredLightListCounterBuffer;

        [RenderGraphResource(
            Name = "LogBaseBuffer",
            Access = AccessFlags.Write,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphBuffer m_LogBaseBuffer;

        private ComputeShader m_LightGridCompute;
        private ComputeShader m_ProbeClusterCompute;
        private int m_ClearArgsKernel = -1;
        private int m_ViewTransformKernel = -1;
        private int m_CoarseTileKernel = -1;
        private int m_Inject32Kernel = -1;
        private int m_Inject64Kernel = -1;
        private int m_PrepareProbeProxiesKernel = -1;
        private int m_ProbeCluster32Kernel = -1;
        private int m_ProbeCluster64Kernel = -1;

        // GPU transient / standalone buffers (grow-only, zero steady-state allocations)
        private GraphicsBuffer m_ViewLightCullProxiesBuffer;
        private GraphicsBuffer m_ViewLightTileBoundsBuffer;
        private GraphicsBuffer m_CoarseTileCountsBuffer;
        private GraphicsBuffer m_CoarseTileIndicesBuffer;
        private GraphicsBuffer m_ViewProbeCullProxiesBuffer;
        private GraphicsBuffer m_ViewProbeTileBoundsBuffer;
        private GraphicsBuffer m_ProbeListCounterBuffer;
        private GraphicsBuffer m_NumCulledProbesGridBuffer;
        private GraphicsBuffer m_CulledProbeDataGridBuffer;

        // Active frame resident references from VividLightSystem
        private GraphicsBuffer m_ActiveLocalLightCullBuffer;
        private GraphicsBuffer m_ActiveLocalLightShadingBuffer;
        private GraphicsBuffer m_ActiveVisibleLocalSlotsBuffer;
        private int m_LocalLightTotalCapacity;
        private int m_LocalLightDynamicBaseSlot;

        private NativeArray<VividLightData.DirectionalLightData> m_DirectionalUploadData;
        private NativeArray<VividLightData.ReflectionProbeData> m_ReflectionProbeUploadData;
        private readonly int[] m_LightGridDimsInt4 = new int[4];
        private readonly int[] m_LightGridCoarseDimsInt4 = new int[4];
        private readonly int[] m_ProbeGridDimsInt4 = new int[4];

        private Matrix4x4 m_WorldToViewMatrix;
        private Matrix4x4 m_NonJitteredProjectionMatrix;
        private Matrix4x4 m_InvNonJitteredProjectionMatrix;
        private Vector4 m_ClusterZParams;

        private int m_DirectionalLightCount;
        private int m_VisibleLocalLightCount;
        private int m_ShadowedPunctualCount;
        private int m_ShadowedAreaCount;
        private int m_UnshadowedPunctualCount;
        private int m_UnshadowedAreaCount;
        private int m_PunctualLightCount;
        private int m_AreaLightCount;
        private int m_ReflectionProbeCount;
        private int m_MainDirectionalLightIndex = -1;

        private int m_LightingWidth = 1;
        private int m_LightingHeight = 1;
        private int m_ActiveTileSize = ClusterTileSize;
        private int m_ActiveSliceCount = DefaultClusterSliceCount;
        private int m_ActiveLog2SliceCount = ClusterLog2SliceCount;
        private int m_ClusterTileCountX = 1;
        private int m_ClusterTileCountY = 1;
        private int m_ClusterCount = 1;
        private int m_CoarseTileCountX = 1;
        private int m_CoarseTileCountY = 1;
        private int m_CulledLightDataCapacity = 1;
        private int m_CulledProbeDataCapacity = 1;
        private float m_ClusterNearClip = 0.1f;
        private float m_ClusterFarClip = 1000.0f;
        private int m_ClusterIsOrthographic;
        private bool m_SupportsResidentLightGrid;
        private bool m_SupportsProbeCluster;

        public LightGridPass()
        {
            profilingSampler = new ProfilingSampler(nameof(LightGridPass));
            m_DepthTexture = RenderGraphTexture.CreateInput("Depth", GraphicsFormat.None, DepthBits.Depth32);
            m_HzbDepthTexture = RenderGraphTexture.CreateInput("HZB", GraphicsFormat.R32_SFloat);
            m_DirectionalLightBuffer = RenderGraphBuffer.CreateStructured("DirectionalLights", 1, VividLightData.DirectionalLightData.Stride);
            m_PunctualLightBuffer = RenderGraphBuffer.CreateStructured("PunctualLights", 1, VividLightData.PunctualLightData.Stride);
            m_AreaLightBuffer = RenderGraphBuffer.CreateStructured("AreaLights", 1, VividLightData.AreaLightData.Stride);
            m_ReflectionProbeBuffer = RenderGraphBuffer.CreateStructured("ReflectionProbes", 1, VividLightData.ReflectionProbeData.Stride);
            m_DecalDataBuffer = RenderGraphBuffer.CreateStructured("DecalData", 1, VividLightData.DecalClusterData.Stride);
            m_FiniteLightBoundBuffer = RenderGraphBuffer.CreateStructured("FiniteLightBounds", 1, VividLightData.SFiniteLightBound.Stride);
            m_LightVolumeDataBuffer = RenderGraphBuffer.CreateStructured("LightVolumeData", 1, VividLightData.LightVolumeData.Stride);
            m_ScreenSpaceBoundsBuffer = RenderGraphBuffer.CreateStructured("ScreenSpaceBounds", 1, sizeof(float) * 4);
            m_BigTileLightListBuffer = RenderGraphBuffer.CreateStructured("BigTileLightList", 1, sizeof(uint));
            m_BigTileVolumetricLightListBuffer = RenderGraphBuffer.CreateStructured("BigTileVolumetricLightList", 1, sizeof(uint));
            m_LayeredOffsetBuffer = RenderGraphBuffer.CreateStructured("LayeredOffset", 1, sizeof(uint) * 2);
            m_LayeredLightListBuffer = RenderGraphBuffer.CreateStructured("LayeredLightList", 1, sizeof(uint));
            m_LayeredLightListCounterBuffer = RenderGraphBuffer.CreateStructured("LayeredLightListCounter", 1, sizeof(uint));
            m_LogBaseBuffer = RenderGraphBuffer.CreateStructured("LogBaseBuffer", 1, sizeof(float));
        }

        internal static Vector4 ComputeZParams(
            float nearClip,
            float farClip,
            int sliceCount,
            float distributionExponent = ClusterDistributionExponent)
        {
            float n = Mathf.Max(nearClip, 0.01f);
            float f = Mathf.Max(farClip, n + 0.01f);
            float s = Mathf.Max(sliceCount, 1);
            float exp = Mathf.Clamp(distributionExponent > 0.0f ? distributionExponent : ClusterDistributionExponent, 1.0f, 16.0f);
            float expRange = Mathf.Pow(2.0f, exp) - 1.0f;
            float x = expRange / (f - n);
            float y = 1.0f - n * x;
            float z = s / exp;
            float invZ = exp / s;
            return new Vector4(x, y, z, invZ);
        }

        private static int SanitizeTileSize(int tileSize)
        {
            if (tileSize <= 0)
                return ClusterTileSize;
            if (tileSize <= 16)
                return 16;
            if (tileSize <= 32)
                return 32;
            return 64;
        }

        public override void Create()
        {
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            m_LightGridCompute = resources?.VividLightGridCompute;
            m_ProbeClusterCompute = resources?.VividReflectionProbeClusterCompute;

            m_ClearArgsKernel = -1;
            m_ViewTransformKernel = -1;
            m_CoarseTileKernel = -1;
            m_Inject32Kernel = -1;
            m_Inject64Kernel = -1;
            m_PrepareProbeProxiesKernel = -1;
            m_ProbeCluster32Kernel = -1;
            m_ProbeCluster64Kernel = -1;

            if (m_LightGridCompute != null)
            {
                try
                {
                    m_ClearArgsKernel = m_LightGridCompute.FindKernel("ClearLightGridArgs");
                    m_ViewTransformKernel = m_LightGridCompute.FindKernel("LightGridViewTransformAndBounds");
                    m_CoarseTileKernel = m_LightGridCompute.FindKernel("LightGridCoarseTileBinning");
                    m_Inject32Kernel = m_LightGridCompute.FindKernel("LightGridTileWaveInject32");
                    m_Inject64Kernel = m_LightGridCompute.FindKernel("LightGridTileWaveInject64");
                }
                catch (ArgumentException)
                {
                    Debug.LogWarning("[VividRP] Failed to resolve one or more VividLightGrid compute kernels.");
                    m_LightGridCompute = null;
                }
            }

            if (m_ProbeClusterCompute != null)
            {
                try
                {
                    m_PrepareProbeProxiesKernel = m_ProbeClusterCompute.FindKernel("PrepareProbeViewProxies");
                    m_ProbeCluster32Kernel = m_ProbeClusterCompute.FindKernel("BuildProbeCluster32");
                    m_ProbeCluster64Kernel = m_ProbeClusterCompute.FindKernel("BuildProbeCluster64");
                }
                catch (ArgumentException)
                {
                    Debug.LogWarning("[VividRP] Failed to resolve one or more VividReflectionProbeCluster compute kernels.");
                    m_ProbeClusterCompute = null;
                }
            }
        }

        public override void Prepare(ContextContainer frameData)
        {
            VividCameraData cameraData;
            VividLightData legacyLightData;
            Camera camera;

            using (s_PrepareFrameDataMarker.Auto())
            {
                cameraData = frameData.GetOrCreate<VividCameraData>();
                legacyLightData = frameData.GetOrCreate<VividLightData>();
                camera = cameraData.camera;

                m_LightingWidth = cameraData.actualWidth > 0 ? cameraData.actualWidth : cameraData.pixelWidth;
                m_LightingHeight = cameraData.actualHeight > 0 ? cameraData.actualHeight : cameraData.pixelHeight;
                if (m_LightingWidth <= 0) m_LightingWidth = Mathf.Max(1, Screen.width);
                if (m_LightingHeight <= 0) m_LightingHeight = Mathf.Max(1, Screen.height);

                m_ActiveTileSize = SanitizeTileSize(m_ClusterTileSize);

                int requestedSlices = m_Use64DepthSlices ? HighClusterSliceCount : DefaultClusterSliceCount;
                m_ActiveSliceCount = requestedSlices > DefaultClusterSliceCount ? HighClusterSliceCount : Mathf.Clamp(requestedSlices, 1, DefaultClusterSliceCount);
                m_ActiveLog2SliceCount = m_ActiveSliceCount > DefaultClusterSliceCount ? 6 : 5;

                m_ClusterTileCountX = Mathf.Max(1, Mathf.CeilToInt(m_LightingWidth / (float)m_ActiveTileSize));
                m_ClusterTileCountY = Mathf.Max(1, Mathf.CeilToInt(m_LightingHeight / (float)m_ActiveTileSize));
                m_ClusterCount = Mathf.Max(1, m_ClusterTileCountX * m_ClusterTileCountY * m_ActiveSliceCount);
                int coarseShift = m_ActiveTileSize <= 16 ? 2 : (m_ActiveTileSize <= 32 ? 1 : 0);
                int coarseSpan = 1 << coarseShift;
                m_CoarseTileCountX = Mathf.Max(1, (m_ClusterTileCountX + coarseSpan - 1) >> coarseShift);
                m_CoarseTileCountY = Mathf.Max(1, (m_ClusterTileCountY + coarseSpan - 1) >> coarseShift);
                m_CulledLightDataCapacity = Mathf.Clamp(m_ClusterCount * AvgLightsPerClusterCapacity, 256, MaxCulledLightDataCapacity);
                m_CulledProbeDataCapacity = Mathf.Clamp(m_ClusterCount * AvgProbesPerClusterCapacity, 64, MaxCulledProbeDataCapacity);

                m_ClusterNearClip = Mathf.Max(camera != null ? camera.nearClipPlane : 0.1f, 0.01f);
                m_ClusterFarClip = Mathf.Max(camera != null ? camera.farClipPlane : 1000.0f, m_ClusterNearClip + 0.01f);
                m_ClusterIsOrthographic = camera != null && camera.orthographic ? 1 : 0;
                float activeExponent = m_ClusterDistributionExponent > 0.0f ? m_ClusterDistributionExponent : ClusterDistributionExponent;
                m_ClusterZParams = ComputeZParams(m_ClusterNearClip, m_ClusterFarClip, m_ActiveSliceCount, activeExponent);

                // Use Unity's standard Y-up non-jittered projection matrix (not GPU Y-flipped) to match
                // ComputeWorldSpacePosition / DeferredLit pixelCoord convention across all graphics APIs.
                m_WorldToViewMatrix = camera != null ? camera.worldToCameraMatrix : Matrix4x4.identity;
                if (camera != null)
                {
                    m_NonJitteredProjectionMatrix = cameraData.nonJitteredProjectionMatrix != Matrix4x4.zero
                        ? cameraData.nonJitteredProjectionMatrix
                        : camera.nonJitteredProjectionMatrix;
                }
                else
                {
                    float aspect = m_LightingWidth / (float)Mathf.Max(1, m_LightingHeight);
                    m_NonJitteredProjectionMatrix = Matrix4x4.Perspective(60.0f, aspect, m_ClusterNearClip, m_ClusterFarClip);
                }
                m_InvNonJitteredProjectionMatrix = m_NonJitteredProjectionMatrix.inverse;

                m_DepthTexture.Resize(m_LightingWidth, m_LightingHeight);
            }

            VividLightCameraCullState cullState = null;
            using (s_PrepareUploadMarker.Auto())
            {
                bool hasCullState = VividLightSystem.CompleteCullForCamera(
                    camera,
                    cameraData.frameIndex,
                    out cullState,
                    uploadGpuIndexBuffers: true);

                VividLightScene scene = VividLightSystem.Scene;
                VividLightSceneBufferSet bufferSet = VividLightSystem.BufferSet;

                if (hasCullState && scene != null && bufferSet != null
                    && bufferSet.LocalLightCullBuffer != null && bufferSet.LocalLightCullBuffer.IsValid()
                    && bufferSet.LocalLightShadingBuffer != null && bufferSet.LocalLightShadingBuffer.IsValid())
                {
                    VividLightCameraCullSummary summary = cullState.Summary;
                    m_ActiveLocalLightCullBuffer = bufferSet.LocalLightCullBuffer;
                    m_ActiveLocalLightShadingBuffer = bufferSet.LocalLightShadingBuffer;
                    m_ActiveVisibleLocalSlotsBuffer = cullState.VisibleLocalLightSlotsBuffer;
                    m_LocalLightTotalCapacity = scene.TotalCapacity;
                    m_LocalLightDynamicBaseSlot = scene.DynamicBaseSlot;

                    m_VisibleLocalLightCount = summary.VisibleLocalLightCount;
                    m_ShadowedPunctualCount = summary.ShadowedPunctualCount;
                    m_ShadowedAreaCount = summary.ShadowedAreaCount;
                    m_UnshadowedPunctualCount = summary.UnshadowedPunctualCount;
                    m_UnshadowedAreaCount = summary.UnshadowedAreaCount;
                    m_PunctualLightCount = summary.PunctualTotalCount;
                    m_AreaLightCount = summary.AreaTotalCount;

                    m_DirectionalLightCount = cullState.VisibleDirectionalLightCount;
                    m_MainDirectionalLightIndex = cullState.MainDirectionalLightIndex;
                }
                else
                {
                    m_ActiveLocalLightCullBuffer = null;
                    m_ActiveLocalLightShadingBuffer = null;
                    m_ActiveVisibleLocalSlotsBuffer = null;
                    m_LocalLightTotalCapacity = 0;
                    m_LocalLightDynamicBaseSlot = 0;
                    m_VisibleLocalLightCount = 0;
                    m_ShadowedPunctualCount = 0;
                    m_ShadowedAreaCount = 0;
                    m_UnshadowedPunctualCount = 0;
                    m_UnshadowedAreaCount = 0;
                    m_PunctualLightCount = 0;
                    m_AreaLightCount = 0;
                    m_DirectionalLightCount = legacyLightData.directionalLightCount;
                    m_MainDirectionalLightIndex = legacyLightData.mainDirectionalLightIndex;
                }

                m_ReflectionProbeCount = legacyLightData.reflectionProbeCount;

                // Size active RenderGraph buffers (legacy compatibility ports remain 1-element placeholders with 0 upload cost)
                ResizeStructuredBuffer(m_DirectionalLightBuffer, Mathf.Max(m_DirectionalLightCount, 1), VividLightData.DirectionalLightData.Stride);
                ResizeStructuredBuffer(m_ReflectionProbeBuffer, Mathf.Max(m_ReflectionProbeCount, 1), VividLightData.ReflectionProbeData.Stride);
                ResizeStructuredBuffer(m_LayeredOffsetBuffer, m_ClusterCount, sizeof(uint) * 2);
                ResizeStructuredBuffer(m_LayeredLightListBuffer, m_CulledLightDataCapacity, sizeof(uint));
                ResizeStructuredBuffer(m_LayeredLightListCounterBuffer, 1, sizeof(uint));

                EnsureImportedBuffers();
                EnsureInternalGpuBuffers();

                // Upload ONLY tiny per-camera directional lights (1-4 * 64B) & reflection probes (0-16).
                // ZERO punctual/area/bounds/volume/decal buffer uploads!
                UploadPerCameraDirectionalLights(cullState, legacyLightData, camera);
                UploadReflectionProbes(legacyLightData);
            }

            using (s_PrepareContextMarker.Auto())
            {
                m_SupportsResidentLightGrid = HasValidLightGridKernels()
                    && m_ActiveLocalLightCullBuffer != null
                    && m_ActiveLocalLightShadingBuffer != null
                    && m_ActiveVisibleLocalSlotsBuffer != null;
                m_SupportsProbeCluster = HasValidProbeClusterKernels()
                    && m_ReflectionProbeCount > 0
                    && m_ReflectionProbeBuffer?.ImportedGraphicsBuffer != null;

                UpdateClusteredLightingFrameData(frameData);
            }
        }

        public override void Record(ComputePassContext context)
        {
            using (new ProfilingScope(context.cmd, profilingSampler))
            {
                if (m_SupportsResidentLightGrid && m_VisibleLocalLightCount > 0)
                {
                    RecordResidentLightGrid(context.cmd);
                }

                if (m_SupportsProbeCluster && m_ReflectionProbeCount > 0)
                {
                    RecordReflectionProbeCluster(context.cmd);
                }
            }
        }

        public override void Dispose()
        {
            ReleaseImportedBuffers();
            DisposeBuffer(ref m_ViewLightCullProxiesBuffer);
            DisposeBuffer(ref m_ViewLightTileBoundsBuffer);
            DisposeBuffer(ref m_CoarseTileCountsBuffer);
            DisposeBuffer(ref m_CoarseTileIndicesBuffer);
            DisposeBuffer(ref m_ViewProbeCullProxiesBuffer);
            DisposeBuffer(ref m_ViewProbeTileBoundsBuffer);
            DisposeBuffer(ref m_ProbeListCounterBuffer);
            DisposeBuffer(ref m_NumCulledProbesGridBuffer);
            DisposeBuffer(ref m_CulledProbeDataGridBuffer);
            DisposeNative(ref m_DirectionalUploadData);
            DisposeNative(ref m_ReflectionProbeUploadData);

            m_ActiveLocalLightCullBuffer = null;
            m_ActiveLocalLightShadingBuffer = null;
            m_ActiveVisibleLocalSlotsBuffer = null;
            m_LightGridCompute = null;
            m_ProbeClusterCompute = null;
        }

        private void RecordResidentLightGrid(ComputeCommandBuffer cmd)
        {
            bool useCoarse = m_VisibleLocalLightCount > CoarseTileBinningThreshold;
            int totalCoarseTiles = m_CoarseTileCountX * m_CoarseTileCountY;

            m_LightGridDimsInt4[0] = m_ClusterTileCountX;
            m_LightGridDimsInt4[1] = m_ClusterTileCountY;
            m_LightGridDimsInt4[2] = m_ActiveSliceCount;
            m_LightGridDimsInt4[3] = m_VisibleLocalLightCount;

            m_LightGridCoarseDimsInt4[0] = m_CoarseTileCountX;
            m_LightGridCoarseDimsInt4[1] = m_CoarseTileCountY;
            m_LightGridCoarseDimsInt4[2] = useCoarse ? 1 : 0;
            m_LightGridCoarseDimsInt4[3] = m_CulledLightDataCapacity;

            cmd.SetComputeMatrixParam(m_LightGridCompute, LightGridWorldToViewId, m_WorldToViewMatrix);
            cmd.SetComputeMatrixParam(m_LightGridCompute, LightGridProjectionId, m_NonJitteredProjectionMatrix);
            cmd.SetComputeMatrixParam(m_LightGridCompute, LightGridInvProjectionId, m_InvNonJitteredProjectionMatrix);
            cmd.SetComputeVectorParam(m_LightGridCompute, LightGridZParamsId, m_ClusterZParams);
            cmd.SetComputeVectorParam(
                m_LightGridCompute,
                LightGridScreenSizeId,
                new Vector4(m_LightingWidth, m_LightingHeight, 1.0f / Mathf.Max(1, m_LightingWidth), 1.0f / Mathf.Max(1, m_LightingHeight)));
            cmd.SetComputeVectorParam(
                m_LightGridCompute,
                LightGridClipParamsId,
                new Vector4(m_ClusterNearClip, m_ClusterFarClip, m_ActiveTileSize, m_ClusterIsOrthographic));
            cmd.SetComputeIntParams(m_LightGridCompute, LightGridDimsId, m_LightGridDimsInt4);
            cmd.SetComputeIntParams(m_LightGridCompute, LightGridCoarseDimsId, m_LightGridCoarseDimsInt4);

            // 1. Clear atomic counter (+ coarse tile counts when adaptive binning active)
            cmd.SetComputeBufferParam(m_LightGridCompute, m_ClearArgsKernel, CulledLightListCounterRWId, m_LayeredLightListCounterBuffer.innerHandle);
            cmd.SetComputeBufferParam(m_LightGridCompute, m_ClearArgsKernel, CoarseTileLightCountsRWId, m_CoarseTileCountsBuffer);
            int clearGroups = useCoarse ? CoreUtils.DivRoundUp(totalCoarseTiles, ThreadGroupSize64) : 1;
            cmd.DispatchCompute(m_LightGridCompute, m_ClearArgsKernel, Mathf.Max(1, clearGroups), 1, 1);

            // 2. GPU World->View Transform & Tight ScreenTileAABB / Z-Slice bounds
            cmd.SetComputeBufferParam(m_LightGridCompute, m_ViewTransformKernel, LocalLightCullDataId, m_ActiveLocalLightCullBuffer);
            cmd.SetComputeBufferParam(m_LightGridCompute, m_ViewTransformKernel, VisibleLocalLightSlotsId, m_ActiveVisibleLocalSlotsBuffer);
            cmd.SetComputeBufferParam(m_LightGridCompute, m_ViewTransformKernel, ViewLightCullProxiesRWId, m_ViewLightCullProxiesBuffer);
            cmd.SetComputeBufferParam(m_LightGridCompute, m_ViewTransformKernel, ViewLightTileBoundsRWId, m_ViewLightTileBoundsBuffer);
            int viewTransformGroups = CoreUtils.DivRoundUp(m_VisibleLocalLightCount, ThreadGroupSize64);
            cmd.DispatchCompute(m_LightGridCompute, m_ViewTransformKernel, Mathf.Max(1, viewTransformGroups), 1, 1);

            // 3. Adaptive 64x64 Coarse Tile Order-Preserving Binning (only when >64 visible lights)
            if (useCoarse)
            {
                cmd.SetComputeBufferParam(m_LightGridCompute, m_CoarseTileKernel, ViewLightTileBoundsId, m_ViewLightTileBoundsBuffer);
                cmd.SetComputeBufferParam(m_LightGridCompute, m_CoarseTileKernel, CoarseTileLightCountsRWId, m_CoarseTileCountsBuffer);
                cmd.SetComputeBufferParam(m_LightGridCompute, m_CoarseTileKernel, CoarseTileLightIndicesRWId, m_CoarseTileIndicesBuffer);
                cmd.DispatchCompute(m_LightGridCompute, m_CoarseTileKernel, m_CoarseTileCountX, m_CoarseTileCountY, 1);
            }

            // 4. SM6 Tile-Wave Single-Pass LDS Compaction (1 ThreadGroup = 1 32x32 Tile x 32/64 Z-Slices)
            int injectKernel = m_ActiveSliceCount > DefaultClusterSliceCount ? m_Inject64Kernel : m_Inject32Kernel;
            cmd.SetComputeBufferParam(m_LightGridCompute, injectKernel, ViewLightCullProxiesId, m_ViewLightCullProxiesBuffer);
            cmd.SetComputeBufferParam(m_LightGridCompute, injectKernel, ViewLightTileBoundsId, m_ViewLightTileBoundsBuffer);
            cmd.SetComputeBufferParam(m_LightGridCompute, injectKernel, CoarseTileLightCountsId, m_CoarseTileCountsBuffer);
            cmd.SetComputeBufferParam(m_LightGridCompute, injectKernel, CoarseTileLightIndicesId, m_CoarseTileIndicesBuffer);
            cmd.SetComputeBufferParam(m_LightGridCompute, injectKernel, CulledLightListCounterRWId, m_LayeredLightListCounterBuffer.innerHandle);
            cmd.SetComputeBufferParam(m_LightGridCompute, injectKernel, NumCulledLightsGridRWId, m_LayeredOffsetBuffer.innerHandle);
            cmd.SetComputeBufferParam(m_LightGridCompute, injectKernel, CulledLightDataGridRWId, m_LayeredLightListBuffer.innerHandle);
            cmd.DispatchCompute(m_LightGridCompute, injectKernel, m_ClusterTileCountX, m_ClusterTileCountY, 1);
        }

        private void RecordReflectionProbeCluster(ComputeCommandBuffer cmd)
        {
            m_ProbeGridDimsInt4[0] = m_ClusterTileCountX;
            m_ProbeGridDimsInt4[1] = m_ClusterTileCountY;
            m_ProbeGridDimsInt4[2] = m_ActiveSliceCount;
            m_ProbeGridDimsInt4[3] = m_ReflectionProbeCount;

            cmd.SetComputeMatrixParam(m_ProbeClusterCompute, ProbeGridWorldToViewId, m_WorldToViewMatrix);
            cmd.SetComputeMatrixParam(m_ProbeClusterCompute, ProbeGridProjectionId, m_NonJitteredProjectionMatrix);
            cmd.SetComputeMatrixParam(m_ProbeClusterCompute, ProbeGridInvProjectionId, m_InvNonJitteredProjectionMatrix);
            cmd.SetComputeVectorParam(m_ProbeClusterCompute, ProbeGridZParamsId, m_ClusterZParams);
            cmd.SetComputeVectorParam(
                m_ProbeClusterCompute,
                ProbeGridScreenSizeId,
                new Vector4(m_LightingWidth, m_LightingHeight, 1.0f / Mathf.Max(1, m_LightingWidth), 1.0f / Mathf.Max(1, m_LightingHeight)));
            cmd.SetComputeVectorParam(
                m_ProbeClusterCompute,
                ProbeGridClipParamsId,
                new Vector4(m_ClusterNearClip, m_ClusterFarClip, m_ActiveTileSize, m_ClusterIsOrthographic));
            cmd.SetComputeIntParams(m_ProbeClusterCompute, ProbeGridDimsId, m_ProbeGridDimsInt4);
            cmd.SetComputeIntParam(m_ProbeClusterCompute, ProbeGridMaxDataEntriesId, m_CulledProbeDataCapacity);

            // 1. Clear atomic counter + build 48B view-space FP16-axis probe proxies & 2D tile/Z bounds once per probe
            cmd.SetComputeBufferParam(m_ProbeClusterCompute, m_PrepareProbeProxiesKernel, ReflectionProbesId, m_ReflectionProbeBuffer.innerHandle);
            cmd.SetComputeBufferParam(m_ProbeClusterCompute, m_PrepareProbeProxiesKernel, CulledProbeListCounterRWId, m_ProbeListCounterBuffer);
            cmd.SetComputeBufferParam(m_ProbeClusterCompute, m_PrepareProbeProxiesKernel, ViewProbeCullProxiesRWId, m_ViewProbeCullProxiesBuffer);
            cmd.SetComputeBufferParam(m_ProbeClusterCompute, m_PrepareProbeProxiesKernel, ViewProbeTileBoundsRWId, m_ViewProbeTileBoundsBuffer);
            int prepareProbeGroups = CoreUtils.DivRoundUp(Mathf.Max(1, m_ReflectionProbeCount), ThreadGroupSize64);
            cmd.DispatchCompute(m_ProbeClusterCompute, m_PrepareProbeProxiesKernel, prepareProbeGroups, 1, 1);

            // 2. SM6 Tile-Wave probe cluster injection reading compact 48B proxies + 16B tile bounds
            int probeKernel = m_ActiveSliceCount > DefaultClusterSliceCount ? m_ProbeCluster64Kernel : m_ProbeCluster32Kernel;
            cmd.SetComputeBufferParam(m_ProbeClusterCompute, probeKernel, ViewProbeCullProxiesId, m_ViewProbeCullProxiesBuffer);
            cmd.SetComputeBufferParam(m_ProbeClusterCompute, probeKernel, ViewProbeTileBoundsId, m_ViewProbeTileBoundsBuffer);
            cmd.SetComputeBufferParam(m_ProbeClusterCompute, probeKernel, CulledProbeListCounterRWId, m_ProbeListCounterBuffer);
            cmd.SetComputeBufferParam(m_ProbeClusterCompute, probeKernel, NumCulledProbesGridRWId, m_NumCulledProbesGridBuffer);
            cmd.SetComputeBufferParam(m_ProbeClusterCompute, probeKernel, CulledProbeDataGridRWId, m_CulledProbeDataGridBuffer);
            cmd.DispatchCompute(m_ProbeClusterCompute, probeKernel, m_ClusterTileCountX, m_ClusterTileCountY, 1);
        }

        private void UploadPerCameraDirectionalLights(
            VividLightCameraCullState cullState,
            VividLightData legacyLightData,
            Camera camera)
        {
            if (m_DirectionalLightCount <= 0)
            {
                EnsureNativeCapacity(ref m_DirectionalUploadData, 1);
                m_DirectionalUploadData[0] = default;
                m_DirectionalLightBuffer.SetData(m_DirectionalUploadData, 0, 0, 1);
                return;
            }

            EnsureNativeCapacity(ref m_DirectionalUploadData, m_DirectionalLightCount);
            VividSkyAtmosphere atmosphere = camera != null ? VividEnvironmentSceneRegistry.ResolveSkyAtmosphere(camera) : null;
            bool hasAtmo = atmosphere != null && atmosphere.applyTransmittanceToDirectionalLight;
            VividAtmosphereSetup atmoSetup = hasAtmo ? atmosphere.BuildSetup() : default;

            if (cullState != null && cullState.VisibleDirectionalLightCount == m_DirectionalLightCount)
            {
                NativeArray<VividDirectionalLightRecord> src = cullState.VisibleDirectionalLights;
                for (int i = 0; i < m_DirectionalLightCount; i++)
                {
                    VividDirectionalLightGpuData gpu = src[i].gpuData;
                    float3 color = gpu.color;
                    if (hasAtmo && (gpu.flags & (uint)VividDirectionalLightFlags.InteractsWithSky) != 0u)
                    {
                        Vector3 dirWS = new Vector3(gpu.directionWS.x, gpu.directionWS.y, gpu.directionWS.z);
                        if (dirWS.sqrMagnitude > 1e-8f)
                            dirWS.Normalize();
                        else
                            dirWS = Vector3.up;
                        Color trans = atmoSetup.GetTransmittanceAtGroundLevel(dirWS);
                        color = new float3(color.x * trans.r, color.y * trans.g, color.z * trans.b);
                    }

                    m_DirectionalUploadData[i] = new VividLightData.DirectionalLightData
                    {
                        directionWS = new Vector3(gpu.directionWS.x, gpu.directionWS.y, gpu.directionWS.z),
                        shadowStrength = gpu.shadowStrength,
                        color = new Vector3(color.x, color.y, color.z),
                        renderingLayerMask = gpu.renderingLayerMask,
                        volumetricDimmer = gpu.volumetricDimmer,
                        volumetricShadowDimmer = gpu.volumetricShadowDimmer,
                        volumetricFadeDistance = gpu.volumetricFadeDistance,
                        affectVolumetric = gpu.affectVolumetric,
                        angularDiameter = gpu.angularDiameter,
                        padding = Vector3.zero,
                    };
                }
            }
            else if (legacyLightData != null && legacyLightData.directionalLights != null)
            {
                int copyCount = Mathf.Min(m_DirectionalLightCount, legacyLightData.directionalLights.Length);
                NativeArray<VividLightData.DirectionalLightData>.Copy(legacyLightData.directionalLights, m_DirectionalUploadData, copyCount);
            }

            m_DirectionalLightBuffer.SetData(m_DirectionalUploadData, 0, 0, m_DirectionalLightCount);
        }

        private void UploadReflectionProbes(VividLightData legacyLightData)
        {
            if (m_ReflectionProbeCount > 0 && legacyLightData?.reflectionProbes != null)
            {
                int count = Mathf.Min(m_ReflectionProbeCount, legacyLightData.reflectionProbes.Length);
                EnsureNativeCapacity(ref m_ReflectionProbeUploadData, count);
                NativeArray<VividLightData.ReflectionProbeData>.Copy(legacyLightData.reflectionProbes, m_ReflectionProbeUploadData, count);
                m_ReflectionProbeBuffer.SetData(m_ReflectionProbeUploadData, 0, 0, count);
                return;
            }

            EnsureNativeCapacity(ref m_ReflectionProbeUploadData, 1);
            m_ReflectionProbeUploadData[0] = default;
            m_ReflectionProbeBuffer.SetData(m_ReflectionProbeUploadData, 0, 0, 1);
        }

        private void UpdateClusteredLightingFrameData(ContextContainer frameData)
        {
            var data = frameData.GetOrCreate<VividClusteredLightingData>();
            data.directionalLights = m_DirectionalLightBuffer;
            data.punctualLights = m_PunctualLightBuffer;
            data.areaLights = m_AreaLightBuffer;
            data.reflectionProbes = m_ReflectionProbeBuffer;
            data.decalData = m_DecalDataBuffer;
            data.bigTileLightList = m_BigTileLightListBuffer;
            data.bigTileVolumetricLightList = m_BigTileVolumetricLightListBuffer;
            data.layeredOffset = m_LayeredOffsetBuffer;
            data.layeredLightList = m_LayeredLightListBuffer;
            data.logBaseBuffer = m_LogBaseBuffer;

            data.localLightCullData = m_ActiveLocalLightCullBuffer;
            data.localLightShadingData = m_ActiveLocalLightShadingBuffer;
            data.visibleLocalLightSlots = m_ActiveVisibleLocalSlotsBuffer;
            data.numCulledProbesGrid = m_NumCulledProbesGridBuffer;
            data.culledProbeDataGrid = m_CulledProbeDataGridBuffer;

            data.clusterZParams = m_ClusterZParams;
            data.localLightTotalCapacity = m_LocalLightTotalCapacity;
            data.localLightDynamicBaseSlot = m_LocalLightDynamicBaseSlot;
            data.visibleLocalLightCount = m_VisibleLocalLightCount;
            data.shadowedPunctualCount = m_ShadowedPunctualCount;
            data.shadowedAreaCount = m_ShadowedAreaCount;
            data.unshadowedPunctualCount = m_UnshadowedPunctualCount;
            data.unshadowedAreaCount = m_UnshadowedAreaCount;
            data.usesResidentLightGrid = m_SupportsResidentLightGrid;

            data.directionalLightCount = m_DirectionalLightCount;
            data.punctualLightCount = m_PunctualLightCount;
            data.areaLightCount = m_AreaLightCount;
            data.reflectionProbeCount = m_ReflectionProbeCount;
            data.decalCount = 0;
            data.mainDirectionalLightIndex = m_MainDirectionalLightIndex;
            data.clusterTileSize = m_ActiveTileSize;
            data.clusterSliceCount = m_ActiveSliceCount;
            data.clusterTileCountX = m_ClusterTileCountX;
            data.clusterTileCountY = m_ClusterTileCountY;
            data.bigTileCountX = m_CoarseTileCountX;
            data.bigTileCountY = m_CoarseTileCountY;
            data.clusterNearClip = m_ClusterNearClip;
            data.clusterFarClip = m_ClusterFarClip;
            data.clusterIsOrthographic = m_ClusterIsOrthographic;
            data.clusterScale = 0.0f;
            data.clusterBase = ClusterLogBase;
            data.clusterLog2SliceCount = m_ActiveLog2SliceCount;
            data.supportsClusteredPunctualLights = m_SupportsResidentLightGrid;
            data.isLogBaseBufferEnabled = false;
        }

        private void EnsureInternalGpuBuffers()
        {
            int visibleCap = Mathf.NextPowerOfTwo(Mathf.Max(64, m_VisibleLocalLightCount));
            EnsureStructuredBuffer(ref m_ViewLightCullProxiesBuffer, visibleCap, ViewLightCullProxyStride, "VividLightGrid_ViewProxies");
            EnsureStructuredBuffer(ref m_ViewLightTileBoundsBuffer, visibleCap, sizeof(uint) * 4, "VividLightGrid_ViewTileBounds");

            int coarseTileCount = Mathf.Max(1, m_CoarseTileCountX * m_CoarseTileCountY);
            EnsureStructuredBuffer(ref m_CoarseTileCountsBuffer, coarseTileCount, sizeof(uint), "VividLightGrid_CoarseCounts");
            int coarseIndicesCap = m_VisibleLocalLightCount > CoarseTileBinningThreshold
                ? coarseTileCount * MaxLightsPerCoarseTile
                : 1;
            EnsureStructuredBuffer(ref m_CoarseTileIndicesBuffer, coarseIndicesCap, sizeof(uint), "VividLightGrid_CoarseIndices");

            int probeCap = Mathf.NextPowerOfTwo(Mathf.Max(16, m_ReflectionProbeCount));
            EnsureStructuredBuffer(ref m_ViewProbeCullProxiesBuffer, probeCap, ViewProbeCullProxyStride, "VividProbeCluster_ViewProxies");
            EnsureStructuredBuffer(ref m_ViewProbeTileBoundsBuffer, probeCap, sizeof(uint) * 4, "VividProbeCluster_ViewTileBounds");
            EnsureStructuredBuffer(ref m_ProbeListCounterBuffer, 1, sizeof(uint), "VividProbeCluster_Counter");
            EnsureStructuredBuffer(ref m_NumCulledProbesGridBuffer, m_ClusterCount, sizeof(uint), "VividProbeCluster_NumCulled");
            EnsureStructuredBuffer(ref m_CulledProbeDataGridBuffer, m_CulledProbeDataCapacity, sizeof(uint), "VividProbeCluster_Data");
        }

        private void EnsureImportedBuffers()
        {
            m_DirectionalLightBuffer?.EnsureImportedBuffer();
            m_PunctualLightBuffer?.EnsureImportedBuffer();
            m_AreaLightBuffer?.EnsureImportedBuffer();
            m_ReflectionProbeBuffer?.EnsureImportedBuffer();
            m_DecalDataBuffer?.EnsureImportedBuffer();
            m_FiniteLightBoundBuffer?.EnsureImportedBuffer();
            m_LightVolumeDataBuffer?.EnsureImportedBuffer();
            m_BigTileLightListBuffer?.EnsureImportedBuffer();
            m_BigTileVolumetricLightListBuffer?.EnsureImportedBuffer();
            m_LayeredOffsetBuffer?.EnsureImportedBuffer();
            m_LayeredLightListBuffer?.EnsureImportedBuffer();
            m_LogBaseBuffer?.EnsureImportedBuffer();
        }

        private void ReleaseImportedBuffers()
        {
            m_DirectionalLightBuffer?.ClearImportedBuffer();
            m_PunctualLightBuffer?.ClearImportedBuffer();
            m_AreaLightBuffer?.ClearImportedBuffer();
            m_ReflectionProbeBuffer?.ClearImportedBuffer();
            m_DecalDataBuffer?.ClearImportedBuffer();
            m_FiniteLightBoundBuffer?.ClearImportedBuffer();
            m_LightVolumeDataBuffer?.ClearImportedBuffer();
            m_BigTileLightListBuffer?.ClearImportedBuffer();
            m_BigTileVolumetricLightListBuffer?.ClearImportedBuffer();
            m_LayeredOffsetBuffer?.ClearImportedBuffer();
            m_LayeredLightListBuffer?.ClearImportedBuffer();
            m_LogBaseBuffer?.ClearImportedBuffer();
        }

        private bool HasValidLightGridKernels()
        {
            return m_LightGridCompute != null
                && m_ClearArgsKernel >= 0
                && m_ViewTransformKernel >= 0
                && m_CoarseTileKernel >= 0
                && (m_ActiveSliceCount > DefaultClusterSliceCount ? m_Inject64Kernel >= 0 : m_Inject32Kernel >= 0);
        }

        private bool HasValidProbeClusterKernels()
        {
            return m_ProbeClusterCompute != null
                && m_PrepareProbeProxiesKernel >= 0
                && (m_ActiveSliceCount > DefaultClusterSliceCount ? m_ProbeCluster64Kernel >= 0 : m_ProbeCluster32Kernel >= 0);
        }

        private static void ResizeStructuredBuffer(RenderGraphBuffer buffer, int count, int stride)
        {
            if (buffer?.desc == null)
                return;

            buffer.desc.Count = Mathf.Max(1, count);
            buffer.desc.Stride = stride;
            buffer.desc.Target = GraphicsBuffer.Target.Structured;
        }

        private static void EnsureStructuredBuffer(ref GraphicsBuffer buffer, int requiredCount, int stride, string name)
        {
            requiredCount = Mathf.Max(1, requiredCount);
            if (buffer != null && buffer.IsValid() && buffer.count >= requiredCount && buffer.stride == stride)
                return;

            buffer?.Dispose();
            buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, requiredCount, stride)
            {
                name = name,
            };
        }

        private static void EnsureNativeCapacity<T>(ref NativeArray<T> array, int requiredCount) where T : struct
        {
            requiredCount = Mathf.Max(1, requiredCount);
            if (array.IsCreated && array.Length >= requiredCount)
                return;

            if (array.IsCreated)
                array.Dispose();
            array = new NativeArray<T>(Mathf.NextPowerOfTwo(requiredCount), Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
        }

        private static void DisposeBuffer(ref GraphicsBuffer buffer)
        {
            buffer?.Dispose();
            buffer = null;
        }

        private static void DisposeNative<T>(ref NativeArray<T> array) where T : struct
        {
            if (!array.IsCreated)
                return;

            array.Dispose();
            array = default;
        }
    }
}
