using System;
using Unity.Collections;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.Bindless;
using VividRP.Runtime.SubSystem.Decal;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// GPU-Driven Clustered Decal Grid builder (Phase 1).
    /// Shares LightGridPass's 32x32x64 cluster coordinate &amp; g_logBaseBuffer depth-slice contract,
    /// while running an independent GPU culling, deterministic DrawOrder LDS sort, clustered index
    /// build, and 8x8 active opaque tile compaction pass. Supports D3D12 Async Compute overlap with
    /// GBufferPass and VisibilityBufferGBufferResolvePass.
    /// </summary>
    [FrameResourceSlot(FrameResourceSlots.ClusteredLightGridName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.ClusteredDecalGridName, AccessFlags.Write)]
    public sealed class ClusteredDecalGridPass : ComputePass, IAsyncComputeSupportedPass
    {
        public const int ClusterTileSize = LightGridPass.ClusterTileSize;
        public const int ClusterSliceCount = LightGridPass.HighClusterSliceCount;
        public const int ResolveTileSize = 8;
        private const int CullThreadGroupSize = 64;
        private const int DefaultMaxVisibleDecals = 4096;
        private const int DefaultAvgDecalsPerCluster = 8;

        private static readonly int DecalInstancesId = Shader.PropertyToID("_DecalInstances");
        private static readonly int DecalLifetimesId = Shader.PropertyToID("_DecalLifetimes");
        private static readonly int DecalMaterialsId = Shader.PropertyToID("_DecalMaterials");
        private static readonly int DepthTextureId = Shader.PropertyToID("_DepthTexture");
        private static readonly int HZBTextureId = Shader.PropertyToID("_HZBTexture");
        private static readonly int LogBaseBufferId = Shader.PropertyToID("g_logBaseBuffer");
        private static readonly int VisibleDecalCounterId = Shader.PropertyToID("_VisibleDecalCounter");
        private static readonly int VisibleDecalBoundsId = Shader.PropertyToID("_VisibleDecalBounds");
        private static readonly int VisibleDecalCounterSRVId = Shader.PropertyToID("_VisibleDecalCounterSRV");
        private static readonly int VisibleDecalBoundsSRVId = Shader.PropertyToID("_VisibleDecalBoundsSRV");
        private static readonly int DecalClusterListCursorId = Shader.PropertyToID("_DecalClusterListCursor");
        private static readonly int DecalClusterOffsetId = Shader.PropertyToID("_DecalClusterOffset");
        private static readonly int DecalClusterIndexListId = Shader.PropertyToID("_DecalClusterIndexList");
        private static readonly int DecalActiveTileListId = Shader.PropertyToID("_DecalActiveTileList");
        private static readonly int DecalActiveTileIndirectArgsId = Shader.PropertyToID("_DecalActiveTileIndirectArgs");

        private static readonly int DecalWorldToViewId = Shader.PropertyToID("_DecalWorldToView");
        private static readonly int DecalViewProjId = Shader.PropertyToID("_DecalViewProj");
        private static readonly int DecalInvProjId = Shader.PropertyToID("_DecalInvProj");
        private static readonly int DecalFrustumPlanesId = Shader.PropertyToID("_DecalFrustumPlanes");
        private static readonly int DecalCameraPosWSId = Shader.PropertyToID("_DecalCameraPosWS");
        private static readonly int DecalScreenSizeId = Shader.PropertyToID("_DecalScreenSize");
        private static readonly int DecalDepthClipParamsId = Shader.PropertyToID("_DecalDepthClipParams");
        private static readonly int LightGridZParamsId = Shader.PropertyToID("_LightGridZParams");
        private static readonly int DecalCullParamsId = Shader.PropertyToID("_DecalCullParams");
        private static readonly int DecalGridDimsId = Shader.PropertyToID("_DecalGridDims");
        private static readonly int DecalPoolCountsId = Shader.PropertyToID("_DecalPoolCounts");
        private static readonly int DecalActiveTileDimsId = Shader.PropertyToID("_DecalActiveTileDims");

        private static readonly float[] s_DummyLogBaseData = { LightGridPass.ClusterLogBase };

        [RenderGraphResource(Name = "Depth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DepthTexture;

        [SerializeField, Range(256, 16384)]
        private int m_MaxVisibleDecals = DefaultMaxVisibleDecals;

        [SerializeField, Range(0.0f, 16.0f)]
        private float m_MinScreenPixelDiameter = 1.0f;

        private ComputeShader m_ComputeShader;
        private int m_ClearArgsKernel = -1;
        private int m_CullDecalsKernel = -1;
        private int m_BuildClusterGridKernel = -1;

        private GraphicsBuffer m_VisibleDecalCounterBuffer;
        private GraphicsBuffer m_VisibleDecalBoundsBuffer;
        private GraphicsBuffer m_ClusterListCursorBuffer;
        private GraphicsBuffer m_ClusterOffsetBuffer;
        private GraphicsBuffer m_ClusterIndexListBuffer;
        private GraphicsBuffer m_ActiveTileListBuffer;
        private GraphicsBuffer m_ActiveTileIndirectArgsBuffer;
        private GraphicsBuffer m_DummyLogBaseBuffer;

        private BufferHandle m_DecalInstancesHandle;
        private BufferHandle m_DecalLifetimesHandle;
        private BufferHandle m_DecalMaterialsHandle;
        private BufferHandle m_LogBaseHandle;
        private BufferHandle m_VisibleDecalCounterHandle;
        private BufferHandle m_VisibleDecalBoundsHandle;
        private BufferHandle m_ClusterListCursorHandle;
        private BufferHandle m_ClusterOffsetHandle;
        private BufferHandle m_ClusterIndexListHandle;
        private BufferHandle m_ActiveTileListHandle;
        private BufferHandle m_ActiveTileIndirectArgsHandle;

        private readonly Vector4[] m_FrustumPlanesVec4 = new Vector4[6];
        private readonly int[] m_GridDimsInt4 = new int[4];
        private readonly int[] m_PoolCountsInt4 = new int[4];
        private readonly int[] m_ActiveTileDimsInt4 = new int[4];
        private NativeArray<float4> m_FrustumPlanesNative;

        private int m_Width = 1;
        private int m_Height = 1;
        private int m_TileCountX = 1;
        private int m_TileCountY = 1;
        private int m_SliceCount = ClusterSliceCount;
        private int m_ResolveTileCountX = 1;
        private int m_ResolveTileCountY = 1;
        private int m_ActiveScanSlotCount;
        private int m_ClusterIndexCapacity = 1;
        private float m_NearClip = 0.1f;
        private float m_FarClip = 1000.0f;
        private float m_ClusterBase = LightGridPass.ClusterLogBase;
        private Vector4 m_ClusterZParams;
        private int m_ClusterLog2SliceCount = LightGridPass.ClusterLog2SliceCount;
        private int m_IsOrthographic;
        private bool m_IsLogBaseBufferEnabled;
        private bool m_HasDepthTexture;
        private bool m_ShouldExecute;
        private float m_CurrentTime;
        private Matrix4x4 m_WorldToViewMatrix = Matrix4x4.identity;
        private Matrix4x4 m_ViewProjMatrix = Matrix4x4.identity;
        private Matrix4x4 m_InvProjMatrix = Matrix4x4.identity;
        private Vector4 m_CameraPosWS;

        public ClusteredDecalGridPass()
        {
            profilingSampler = new ProfilingSampler(nameof(ClusteredDecalGridPass));
            m_DepthTexture = RenderGraphTexture.CreateInput("Depth", GraphicsFormat.None, DepthBits.Depth32);
        }

        public override void Create()
        {
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            m_ComputeShader = resources?.GPUDecalClusterGridCompute;
            if (m_ComputeShader == null)
                return;

            m_ClearArgsKernel = TryFindKernel(m_ComputeShader, "ClearDecalGridArgs");
            m_CullDecalsKernel = TryFindKernel(m_ComputeShader, "CullDecalsGPU");
            m_BuildClusterGridKernel = TryFindKernel(m_ComputeShader, "BuildDecalClusterGrid");
        }

        public override void Prepare(ContextContainer frameData)
        {
            m_ShouldExecute = false;
            var decalFrameData = frameData.GetOrCreate<VividClusteredDecalData>();
            decalFrameData.Reset();

            if (!HasValidComputeKernels())
                return;

            var cameraData = frameData.GetOrCreate<VividCameraData>();
            Camera camera = cameraData.camera;
            if (camera == null)
                return;

            VividDecalScene scene = DecalSystem.Scene;
            if (scene == null)
                return;

            // Default to zero-DLL Texture2DArray pool (VirtualTexture mode).
            // Only activate native Bindless ResourceDescriptorHeap when explicitly configured in Bindless backend mode.
            VividRenderPipelineAsset pipelineAsset = VividRenderPipelineAsset.GetActiveAsset();
            BindlessTextureContainer bindless = VividGPUDrivenSystem.HasInstance
                ? VividGPUDrivenSystem.instance.BindlessTextureContainer
                : null;
            bool useBindless = pipelineAsset != null
                && pipelineAsset.GPUDrivenTextureBackend == GPUDrivenTextureBackendMode.Bindless
                && bindless != null
                && bindless.IsAvailable;
            scene.SyncToGpu(bindless, useBindless);

            m_ActiveScanSlotCount = scene.ActiveScanSlotCount;
            if (m_ActiveScanSlotCount <= 0
                || scene.InstanceBuffer == null
                || scene.LifetimeBuffer == null
                || scene.MaterialBuffer == null)
            {
                return;
            }

            m_Width = cameraData.actualWidth > 0 ? cameraData.actualWidth : cameraData.pixelWidth;
            m_Height = cameraData.actualHeight > 0 ? cameraData.actualHeight : cameraData.pixelHeight;
            if (m_Width <= 0) m_Width = Mathf.Max(1, Screen.width);
            if (m_Height <= 0) m_Height = Mathf.Max(1, Screen.height);

            m_DepthTexture.Resize(m_Width, m_Height);
            m_HasDepthTexture = m_DepthTexture != null;

            // Reuse exact LightGridPass cluster geometry & g_logBaseBuffer when available.
            VividClusteredLightingData lightingData = frameData.Contains<VividClusteredLightingData>()
                ? frameData.Get<VividClusteredLightingData>()
                : null;

            m_SliceCount = lightingData != null && lightingData.clusterSliceCount > 0
                ? Mathf.Min(lightingData.clusterSliceCount, ClusterSliceCount)
                : LightGridPass.DefaultClusterSliceCount;
            m_ClusterLog2SliceCount = lightingData != null && lightingData.clusterLog2SliceCount > 0
                ? lightingData.clusterLog2SliceCount
                : LightGridPass.ClusterLog2SliceCount;
            m_TileCountX = lightingData != null && lightingData.clusterTileCountX > 0
                ? lightingData.clusterTileCountX
                : Mathf.Max(1, (m_Width + ClusterTileSize - 1) / ClusterTileSize);
            m_TileCountY = lightingData != null && lightingData.clusterTileCountY > 0
                ? lightingData.clusterTileCountY
                : Mathf.Max(1, (m_Height + ClusterTileSize - 1) / ClusterTileSize);
            m_ResolveTileCountX = Mathf.Max(1, (m_Width + ResolveTileSize - 1) / ResolveTileSize);
            m_ResolveTileCountY = Mathf.Max(1, (m_Height + ResolveTileSize - 1) / ResolveTileSize);

            m_NearClip = lightingData != null && lightingData.clusterNearClip > 0.0f
                ? lightingData.clusterNearClip
                : Mathf.Max(camera.nearClipPlane, 0.01f);
            m_FarClip = lightingData != null && lightingData.clusterFarClip > m_NearClip
                ? lightingData.clusterFarClip
                : Mathf.Max(camera.farClipPlane, m_NearClip + 0.01f);
            m_ClusterBase = lightingData != null && lightingData.clusterBase > 1.0f
                ? lightingData.clusterBase
                : LightGridPass.ClusterLogBase;
            m_IsOrthographic = camera.orthographic ? 1 : 0;
            m_CurrentTime = Time.time;

            m_ClusterZParams = lightingData != null && lightingData.clusterZParams.x > 0.0f
                ? lightingData.clusterZParams
                : LightGridPass.ComputeZParams(m_NearClip, m_FarClip, m_SliceCount);
            m_IsLogBaseBufferEnabled = false;

            UpdateCameraMatricesAndFrustum(cameraData, camera);
            EnsureGpuBuffersAllocated();

            GraphicsBuffer activeLogBase = m_DummyLogBaseBuffer;

            // Register all GraphicsBuffers on this RenderGraph pass so D3D12 Async Compute barriers are automatic.
            m_DecalInstancesHandle = PassRecorder.ImportBufferForPass(this, scene.InstanceBuffer, AccessFlags.Read);
            m_DecalLifetimesHandle = PassRecorder.ImportBufferForPass(this, scene.LifetimeBuffer, AccessFlags.Read);
            m_DecalMaterialsHandle = PassRecorder.ImportBufferForPass(this, scene.MaterialBuffer, AccessFlags.Read);
            m_LogBaseHandle = PassRecorder.ImportBufferForPass(this, activeLogBase, AccessFlags.Read);

            m_VisibleDecalCounterHandle = PassRecorder.ImportBufferForPass(this, m_VisibleDecalCounterBuffer, AccessFlags.ReadWrite);
            m_VisibleDecalBoundsHandle = PassRecorder.ImportBufferForPass(this, m_VisibleDecalBoundsBuffer, AccessFlags.ReadWrite);
            m_ClusterListCursorHandle = PassRecorder.ImportBufferForPass(this, m_ClusterListCursorBuffer, AccessFlags.ReadWrite);
            m_ClusterOffsetHandle = PassRecorder.ImportBufferForPass(this, m_ClusterOffsetBuffer, AccessFlags.ReadWrite);
            m_ClusterIndexListHandle = PassRecorder.ImportBufferForPass(this, m_ClusterIndexListBuffer, AccessFlags.ReadWrite);
            m_ActiveTileListHandle = PassRecorder.ImportBufferForPass(this, m_ActiveTileListBuffer, AccessFlags.ReadWrite);
            m_ActiveTileIndirectArgsHandle = PassRecorder.ImportBufferForPass(this, m_ActiveTileIndirectArgsBuffer, AccessFlags.ReadWrite);

            decalFrameData.decalInstances = scene.InstanceBuffer;
            decalFrameData.decalLifetimes = scene.LifetimeBuffer;
            decalFrameData.decalMaterials = scene.MaterialBuffer;
            decalFrameData.visibleDecalCounter = m_VisibleDecalCounterBuffer;
            decalFrameData.decalClusterOffset = m_ClusterOffsetBuffer;
            decalFrameData.decalClusterIndexList = m_ClusterIndexListBuffer;
            decalFrameData.decalActiveTileList = m_ActiveTileListBuffer;
            decalFrameData.decalActiveTileIndirectArgs = m_ActiveTileIndirectArgsBuffer;
            decalFrameData.logBaseBuffer = activeLogBase;
            decalFrameData.decalColorTextureArray = useBindless ? null : scene.ColorTextureArray;
            decalFrameData.decalLinearTextureArray = useBindless ? null : scene.LinearTextureArray;
            decalFrameData.decalClusterOffsetHandle = m_ClusterOffsetHandle;
            decalFrameData.decalClusterIndexListHandle = m_ClusterIndexListHandle;
            decalFrameData.decalActiveTileListHandle = m_ActiveTileListHandle;
            decalFrameData.decalActiveTileIndirectArgsHandle = m_ActiveTileIndirectArgsHandle;
            decalFrameData.activePoolSlotCount = m_ActiveScanSlotCount;
            decalFrameData.clusterTileSize = lightingData != null && lightingData.clusterTileSize > 0
                ? lightingData.clusterTileSize
                : ClusterTileSize;
            decalFrameData.clusterSliceCount = m_SliceCount;
            decalFrameData.clusterTileCountX = m_TileCountX;
            decalFrameData.clusterTileCountY = m_TileCountY;
            decalFrameData.resolveTileCountX = m_ResolveTileCountX;
            decalFrameData.resolveTileCountY = m_ResolveTileCountY;
            decalFrameData.clusterNearClip = m_NearClip;
            decalFrameData.clusterFarClip = m_FarClip;
            decalFrameData.clusterIsOrthographic = m_IsOrthographic;
            decalFrameData.clusterBase = m_ClusterBase;
            decalFrameData.clusterLog2SliceCount = m_ClusterLog2SliceCount;
            decalFrameData.currentTime = m_CurrentTime;
            decalFrameData.isLogBaseBufferEnabled = m_IsLogBaseBufferEnabled;
            decalFrameData.useBindlessTextures = useBindless;
            decalFrameData.isEnabled = true;

            m_ShouldExecute = true;
        }

        public override void Record(ComputePassContext context)
        {
            if (!m_ShouldExecute || !HasValidComputeKernels())
                return;

            var cmd = context.cmd;
            using (new ProfilingScope(cmd, profilingSampler))
            {
                // 1. Reset atomic counters and indirect dispatch args
                cmd.SetComputeBufferParam(m_ComputeShader, m_ClearArgsKernel, VisibleDecalCounterId, m_VisibleDecalCounterHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_ClearArgsKernel, DecalClusterListCursorId, m_ClusterListCursorHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_ClearArgsKernel, DecalActiveTileIndirectArgsId, m_ActiveTileIndirectArgsHandle);
                cmd.DispatchCompute(m_ComputeShader, m_ClearArgsKernel, 1, 1, 1);

                // Shared camera & grid uniforms
                BindSharedUniforms(cmd);

                TextureHandle blackFallback = context.renderGraphContext.defaultResources.blackTexture;

                // 2. GPU-Driven Frustum + Lifetime + Distance/ScreenSize Culling
                cmd.SetComputeBufferParam(m_ComputeShader, m_CullDecalsKernel, DecalInstancesId, m_DecalInstancesHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_CullDecalsKernel, DecalLifetimesId, m_DecalLifetimesHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_CullDecalsKernel, DecalMaterialsId, m_DecalMaterialsHandle);
                cmd.SetComputeTextureParam(m_ComputeShader, m_CullDecalsKernel, HZBTextureId, blackFallback);
                cmd.SetComputeBufferParam(m_ComputeShader, m_CullDecalsKernel, VisibleDecalCounterId, m_VisibleDecalCounterHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_CullDecalsKernel, VisibleDecalBoundsId, m_VisibleDecalBoundsHandle);

                int cullGroups = Mathf.Max(1, (m_ActiveScanSlotCount + CullThreadGroupSize - 1) / CullThreadGroupSize);
                cmd.DispatchCompute(m_ComputeShader, m_CullDecalsKernel, cullGroups, 1, 1);

                // 3. Per-32x32-Tile Coarse Filter + In-LDS Bitonic Sort (DrawOrder) + 64-Slice Grid + 8x8 ActiveTile Compaction
                cmd.SetComputeBufferParam(m_ComputeShader, m_BuildClusterGridKernel, VisibleDecalCounterSRVId, m_VisibleDecalCounterHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_BuildClusterGridKernel, VisibleDecalBoundsSRVId, m_VisibleDecalBoundsHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_BuildClusterGridKernel, LogBaseBufferId, m_LogBaseHandle);
                TextureHandle depthHandle = m_HasDepthTexture && m_DepthTexture.innerHandle.IsValid()
                    ? m_DepthTexture.innerHandle
                    : blackFallback;
                cmd.SetComputeTextureParam(m_ComputeShader, m_BuildClusterGridKernel, DepthTextureId, depthHandle);

                cmd.SetComputeBufferParam(m_ComputeShader, m_BuildClusterGridKernel, DecalClusterListCursorId, m_ClusterListCursorHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_BuildClusterGridKernel, DecalClusterOffsetId, m_ClusterOffsetHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_BuildClusterGridKernel, DecalClusterIndexListId, m_ClusterIndexListHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_BuildClusterGridKernel, DecalActiveTileListId, m_ActiveTileListHandle);
                cmd.SetComputeBufferParam(m_ComputeShader, m_BuildClusterGridKernel, DecalActiveTileIndirectArgsId, m_ActiveTileIndirectArgsHandle);

                cmd.DispatchCompute(m_ComputeShader, m_BuildClusterGridKernel, m_TileCountX, m_TileCountY, 1);
            }
        }

        public override void Dispose()
        {
            DisposeBuffer(ref m_VisibleDecalCounterBuffer);
            DisposeBuffer(ref m_VisibleDecalBoundsBuffer);
            DisposeBuffer(ref m_ClusterListCursorBuffer);
            DisposeBuffer(ref m_ClusterOffsetBuffer);
            DisposeBuffer(ref m_ClusterIndexListBuffer);
            DisposeBuffer(ref m_ActiveTileListBuffer);
            DisposeBuffer(ref m_ActiveTileIndirectArgsBuffer);
            DisposeBuffer(ref m_DummyLogBaseBuffer);

            if (m_FrustumPlanesNative.IsCreated)
            {
                m_FrustumPlanesNative.Dispose();
                m_FrustumPlanesNative = default;
            }

            m_ComputeShader = null;
            m_ClearArgsKernel = -1;
            m_CullDecalsKernel = -1;
            m_BuildClusterGridKernel = -1;
            m_ShouldExecute = false;
        }

        private void BindSharedUniforms(ComputeCommandBuffer cmd)
        {
            cmd.SetComputeMatrixParam(m_ComputeShader, DecalWorldToViewId, m_WorldToViewMatrix);
            cmd.SetComputeMatrixParam(m_ComputeShader, DecalViewProjId, m_ViewProjMatrix);
            cmd.SetComputeMatrixParam(m_ComputeShader, DecalInvProjId, m_InvProjMatrix);
            cmd.SetComputeVectorArrayParam(m_ComputeShader, DecalFrustumPlanesId, m_FrustumPlanesVec4);
            cmd.SetComputeVectorParam(m_ComputeShader, DecalCameraPosWSId, m_CameraPosWS);
            cmd.SetComputeVectorParam(
                m_ComputeShader,
                DecalScreenSizeId,
                new Vector4(m_Width, m_Height, 1.0f / Mathf.Max(m_Width, 1), 1.0f / Mathf.Max(m_Height, 1)));
            cmd.SetComputeVectorParam(
                m_ComputeShader,
                DecalDepthClipParamsId,
                new Vector4(m_NearClip, m_FarClip, m_ClusterBase, m_CurrentTime));
            cmd.SetComputeVectorParam(m_ComputeShader, LightGridZParamsId, m_ClusterZParams);
            cmd.SetComputeVectorParam(
                m_ComputeShader,
                DecalCullParamsId,
                new Vector4(Mathf.Max(0.0f, m_MinScreenPixelDiameter), 0.0f, 0.0f, 0.0f));
            m_GridDimsInt4[0] = m_TileCountX;
            m_GridDimsInt4[1] = m_TileCountY;
            m_GridDimsInt4[2] = m_SliceCount;
            m_GridDimsInt4[3] = m_IsOrthographic;
            cmd.SetComputeIntParams(m_ComputeShader, DecalGridDimsId, m_GridDimsInt4);

            m_PoolCountsInt4[0] = m_ActiveScanSlotCount;
            m_PoolCountsInt4[1] = m_MaxVisibleDecals;
            m_PoolCountsInt4[2] = m_ClusterIndexCapacity;
            m_PoolCountsInt4[3] = m_IsLogBaseBufferEnabled ? 1 : 0;
            cmd.SetComputeIntParams(m_ComputeShader, DecalPoolCountsId, m_PoolCountsInt4);

            m_ActiveTileDimsInt4[0] = m_ResolveTileCountX;
            m_ActiveTileDimsInt4[1] = m_ResolveTileCountY;
            m_ActiveTileDimsInt4[2] = m_HasDepthTexture ? 1 : 0;
            m_ActiveTileDimsInt4[3] = 0; // Behind-occluder min-HZB hook reserved for OccluderDepthPyramid integration
            cmd.SetComputeIntParams(m_ComputeShader, DecalActiveTileDimsId, m_ActiveTileDimsInt4);
        }

        private void UpdateCameraMatricesAndFrustum(VividCameraData cameraData, Camera camera)
        {
            m_WorldToViewMatrix = cameraData.GetViewMatrix();
            Matrix4x4 gpuProj = cameraData.GetGPUProjectionMatrix(renderIntoTexture: true);
            m_ViewProjMatrix = gpuProj * m_WorldToViewMatrix;
            m_InvProjMatrix = gpuProj.inverse;

            Vector3 camPos = camera.transform.position;
            m_CameraPosWS = new Vector4(camPos.x, camPos.y, camPos.z, 1.0f);

            if (!m_FrustumPlanesNative.IsCreated)
                m_FrustumPlanesNative = new NativeArray<float4>(6, Allocator.Persistent);

            float4x4 cpuViewProj = (float4x4)(camera.projectionMatrix * m_WorldToViewMatrix);
            CullingUtility.ExtractFrustumPlanes(cpuViewProj, m_FrustumPlanesNative);
            for (int i = 0; i < 6; ++i)
            {
                float4 p = m_FrustumPlanesNative[i];
                m_FrustumPlanesVec4[i] = new Vector4(p.x, p.y, p.z, p.w);
            }
        }

        private void EnsureGpuBuffersAllocated()
        {
            int maxVis = Mathf.Clamp(m_MaxVisibleDecals, 256, VividDecalScene.MaxSupportedTotalDecals);
            int totalClusters = Mathf.Max(1, m_TileCountX * m_TileCountY * m_SliceCount);
            m_ClusterIndexCapacity = Mathf.Max(1024, totalClusters * DefaultAvgDecalsPerCluster);
            int maxActiveTiles = Mathf.Max(1, m_ResolveTileCountX * m_ResolveTileCountY);

            EnsureStructuredBuffer(ref m_VisibleDecalCounterBuffer, 1, sizeof(uint));
            EnsureStructuredBuffer(ref m_VisibleDecalBoundsBuffer, maxVis, VividVisibleDecalCullBounds.Stride);
            EnsureStructuredBuffer(ref m_ClusterListCursorBuffer, 1, sizeof(uint));
            EnsureStructuredBuffer(ref m_ClusterOffsetBuffer, totalClusters, sizeof(uint));
            EnsureStructuredBuffer(ref m_ClusterIndexListBuffer, m_ClusterIndexCapacity, sizeof(uint));
            EnsureStructuredBuffer(ref m_ActiveTileListBuffer, maxActiveTiles, sizeof(uint));

            if (m_ActiveTileIndirectArgsBuffer == null || m_ActiveTileIndirectArgsBuffer.count < 3)
            {
                m_ActiveTileIndirectArgsBuffer?.Dispose();
                m_ActiveTileIndirectArgsBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.IndirectArguments,
                    3,
                    sizeof(uint));
            }

            if (m_DummyLogBaseBuffer == null)
            {
                m_DummyLogBaseBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(float));
                m_DummyLogBaseBuffer.SetData(s_DummyLogBaseData);
            }
        }

        private bool HasValidComputeKernels()
        {
            return m_ComputeShader != null
                && m_ClearArgsKernel >= 0
                && m_CullDecalsKernel >= 0
                && m_BuildClusterGridKernel >= 0;
        }

        private static int TryFindKernel(ComputeShader shader, string name)
        {
            return shader != null && shader.HasKernel(name) ? shader.FindKernel(name) : -1;
        }

        private static void EnsureStructuredBuffer(ref GraphicsBuffer buffer, int count, int stride)
        {
            count = Mathf.Max(1, count);
            if (buffer != null && buffer.count >= count && buffer.stride == stride)
                return;

            buffer?.Dispose();
            buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, count, stride);
        }

        private static void DisposeBuffer(ref GraphicsBuffer buffer)
        {
            if (buffer == null)
                return;

            buffer.Dispose();
            buffer = null;
        }
    }
}
