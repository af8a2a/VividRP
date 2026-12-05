using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// Phase S2/S3 Strand-Space Per-Vertex Shading Pass (IJGC SIGGRAPH 2025):
    /// Shades only visible strand vertices (marked by StrandHairVisibilityPass) using
    /// VividRP's Karis Marschner + Yan Medulla + Zinke Dual Scattering BCSDF
    /// (VividHairFurBSDF.hlsl), VividRP's Clustered LightGrid (Punctual, Area,
    /// Reflection Probes), world-space CSM shadow atlas, Sky IBL cubemap, and baked
    /// Biased L1 SH self-shadowing.
    /// Standard RenderGraph node decoupled from DeferredLightingPass; supports Async Compute.
    /// </summary>
    public sealed class StrandHairShadingPass : ComputePass, IAsyncComputeSupportedPass
    {
        private const string ShadeKernelName = "KShadeHairVertices";
        private const string ShadeCompactKernelName = "KShadeCompactHairVertices";
        public const float DefaultSelfShadowExtinction = 0.72f;

        private static readonly int RestVerticesId = Shader.PropertyToID("_HairRestVertices");
        private static readonly int VisibilitySHId = Shader.PropertyToID("_HairVisibilitySH");
        private static readonly int WorldPosRadiusId = Shader.PropertyToID("_HairWorldPosRadius");
        private static readonly int PostTransformClipId = Shader.PropertyToID("_HairPostTransformClip");
        private static readonly int VisibleVertexMaskId = Shader.PropertyToID("_HairVisibleVertexMask");
        private static readonly int VisibleVertexListId = Shader.PropertyToID("_HairVisibleVertexList");
        private static readonly int IndirectShadeArgsId = Shader.PropertyToID("_HairIndirectShadeArgs");
        private static readonly int VertexShadingId = Shader.PropertyToID("_HairVertexShading");

        private static readonly int DirectionalLightsId = Shader.PropertyToID("_DirectionalLights");
        private static readonly int LocalLightShadingDataId = Shader.PropertyToID("_VividLocalLightShadingData");
        private static readonly int LocalLightTotalCapacityId = Shader.PropertyToID("_VividLocalLightTotalCapacity");
        private static readonly int VisibleLocalLightSlotsId = Shader.PropertyToID("_VisibleLocalLightSlots");
        private static readonly int VisibleLocalLightCountId = Shader.PropertyToID("_VisibleLocalLightCount");
        private static readonly int ReflectionProbesId = Shader.PropertyToID("_ReflectionProbes");
        private static readonly int NumCulledLightsGridId = Shader.PropertyToID("_NumCulledLightsGrid");
        private static readonly int CulledLightDataGridId = Shader.PropertyToID("_CulledLightDataGrid");
        private static readonly int NumCulledProbesGridId = Shader.PropertyToID("_NumCulledProbesGrid");
        private static readonly int CulledProbeDataGridId = Shader.PropertyToID("_CulledProbeDataGrid");
        private static readonly int LightGridZParamsId = Shader.PropertyToID("_LightGridZParams");
        private static readonly int DirectionalLightCountId = Shader.PropertyToID("_DirectionalLightCount");
        private static readonly int MainDirectionalLightIndexId = Shader.PropertyToID("_MainDirectionalLightIndex");
        private static readonly int PunctualLightCountId = Shader.PropertyToID("_HairPunctualLightCount");
        private static readonly int AreaLightCountId = Shader.PropertyToID("_HairAreaLightCount");
        private static readonly int ReflectionProbeCountId = Shader.PropertyToID("_ReflectionProbeCount");
        private static readonly int ClusteredPunctualLightGridEnabledId = Shader.PropertyToID("_ClusteredPunctualLightGridEnabled");
        private static readonly int ClusteredAreaLightGridEnabledId = Shader.PropertyToID("_ClusteredAreaLightGridEnabled");
        private static readonly int ClusteredReflectionProbeGridEnabledId = Shader.PropertyToID("_ClusteredReflectionProbeGridEnabled");
        private static readonly int ClusterScaleId = Shader.PropertyToID("g_fClustScale");
        private static readonly int ClusterBaseId = Shader.PropertyToID("g_fClustBase");
        private static readonly int NearPlaneId = Shader.PropertyToID("g_fNearPlane");
        private static readonly int FarPlaneId = Shader.PropertyToID("g_fFarPlane");
        private static readonly int Log2NumClustersId = Shader.PropertyToID("g_iLog2NumClusters");
        private static readonly int IsLogBaseBufferEnabledId = Shader.PropertyToID("g_isLogBaseBufferEnabled");
        private static readonly int NumTileClusteredXId = Shader.PropertyToID("_NumTileClusteredX");
        private static readonly int NumTileClusteredYId = Shader.PropertyToID("_NumTileClusteredY");
        private static readonly int ClusterTileSizeId = Shader.PropertyToID("_ClusterTileSize");
        private static readonly int ClusterSliceCountId = Shader.PropertyToID("_ClusterSliceCount");
        private static readonly int ClusterTileCountXId = Shader.PropertyToID("_ClusterTileCountX");
        private static readonly int ClusterTileCountYId = Shader.PropertyToID("_ClusterTileCountY");
        private static readonly int ClusterNearClipId = Shader.PropertyToID("_ClusterNearClip");
        private static readonly int ClusterFarClipId = Shader.PropertyToID("_ClusterFarClip");
        private static readonly int ClusterIsOrthographicId = Shader.PropertyToID("_ClusterIsOrthographic");
        private static readonly int CameraPosWSId = Shader.PropertyToID("_HairCameraPosWS");
        private static readonly int ScreenSizeId = Shader.PropertyToID("_HairScreenSize");
        private static readonly int ViewMatrixId = Shader.PropertyToID("_HairViewMatrix");

        private static readonly int CSMShadowAtlasId = Shader.PropertyToID("_CSMShadowAtlas");
        private static readonly int CSMViewProjMatricesId = Shader.PropertyToID("_CSMViewProjMatrices");
        private static readonly int CSMCascadeSpheresId = Shader.PropertyToID("_CSMCascadeSpheres");
        private static readonly int CSMCascadeCountId = Shader.PropertyToID("_CSMCascadeCount");
        private static readonly int CSMMaxShadowDistanceId = Shader.PropertyToID("_CSMMaxShadowDistance");
        private static readonly int CSMCascadeResolutionId = Shader.PropertyToID("_CSMCascadeResolution");
        private static readonly int CSMNormalBiasId = Shader.PropertyToID("_CSMNormalBias");

        private static readonly int SkyTextureId = Shader.PropertyToID("_SkyTexture");
        private static readonly int SkyTextureTintId = Shader.PropertyToID("_SkyTextureTint");
        private static readonly int SkyTextureParamsId = Shader.PropertyToID("_SkyTextureParams");
        private static readonly int FallbackAmbientColorId = Shader.PropertyToID("_HairFallbackAmbientColor");

        private static readonly int LocalToWorldId = Shader.PropertyToID("_HairLocalToWorld");
        private static readonly int WorldToLocalId = Shader.PropertyToID("_HairWorldToLocal");
        private static readonly int VertexCountId = Shader.PropertyToID("_HairVertexCount");
        private static readonly int HasBakedSHId = Shader.PropertyToID("_HairHasBakedSH");
        private static readonly int BoundsCenterWSId = Shader.PropertyToID("_HairBoundsCenterWS");

        private static readonly int AbsorptionModeId = Shader.PropertyToID("_HairAbsorptionMode");
        private static readonly int BaseColorId = Shader.PropertyToID("_HairBaseColor");
        private static readonly int MelaninParamsId = Shader.PropertyToID("_HairMelaninParams");
        private static readonly int RoughnessParamsId = Shader.PropertyToID("_HairRoughnessParams");
        private static readonly int MedullaParamsId = Shader.PropertyToID("_HairMedullaParams");

        [RenderGraphResource(Name = "HairVisAtlas", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_VisAtlasBuffer;

        [RenderGraphResource(Name = "HairShadingSync", Access = AccessFlags.Write)]
        private RenderGraphBuffer m_ShadingSyncBuffer;

        [RenderGraphResource(Name = "DirectionalLights", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_DirectionalLightBuffer;

        [RenderGraphResource(Name = "PunctualLights", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_PunctualLightBuffer;

        [RenderGraphResource(Name = "AreaLights", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_AreaLightBuffer;

        [RenderGraphResource(Name = "ReflectionProbes", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_ReflectionProbeBuffer;

        [RenderGraphResource(Name = "LayeredOffset", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LayeredOffsetBuffer;

        [RenderGraphResource(Name = "LayeredLightList", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LayeredLightListBuffer;

        [RenderGraphResource(Name = "LogBaseBuffer", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LogBaseBuffer;

        [RenderGraphResource(Name = "CSMShadowAtlas", Access = AccessFlags.Read)]
        private RenderGraphTexture m_CSMShadowAtlas;

        [RenderGraphResource(Name = "SkyIBLCubemap", Access = AccessFlags.Read)]
        private RenderGraphTexture m_SkyIBLCubemap;

        private readonly RenderGraphBuffer m_LocalDirectionalLightBuffer;
        private readonly RenderGraphBuffer m_LocalPunctualLightBuffer;
        private readonly RenderGraphBuffer m_LocalAreaLightBuffer;
        private readonly RenderGraphBuffer m_LocalReflectionProbeBuffer;
        private readonly RenderGraphBuffer m_LocalLayeredOffsetBuffer;
        private readonly RenderGraphBuffer m_LocalLayeredLightListBuffer;
        private readonly RenderGraphBuffer m_LocalLogBaseBuffer;
        private readonly RenderGraphTexture m_LocalCSMShadowAtlas;

        private ComputeShader m_Compute;
        private int m_ShadeKernel = -1;
        private int m_ShadeCompactKernel = -1;

        private StrandHairFrameData m_FrameData;
        private StrandHairGpuPool m_GpuPool;
        private GraphicsBuffer m_PreExposureBuffer;

        private Vector3 m_CameraPosWS;
        private Matrix4x4 m_ViewMatrix = Matrix4x4.identity;
        private Vector2 m_ScreenSize = new Vector2(1.0f, 1.0f);
        private int m_DirectionalLightCount;
        private int m_MainDirectionalLightIndex = -1;
        private int m_PunctualLightCount;
        private int m_AreaLightCount;
        private int m_ReflectionProbeCount;
        private bool m_SupportsClusteredPunctualLights;
        private bool m_SupportsClusteredAreaLights;
        private bool m_SupportsClusteredReflectionProbes;
        private Vector4 m_ClusterZParams;
        private int m_LocalLightTotalCapacity;
        private int m_VisibleLocalLightCount;
        private GraphicsBuffer m_LocalLightShadingBuffer;
        private GraphicsBuffer m_VisibleLocalLightSlotsBuffer;
        private GraphicsBuffer m_NumCulledProbesGridBuffer;
        private GraphicsBuffer m_CulledProbeDataGridBuffer;
        private GraphicsBuffer m_FallbackLocalLightShadingBuffer;
        private GraphicsBuffer m_FallbackUintBuffer;
        private int m_ClusterTileSize = LightGridPass.ClusterTileSize;
        private int m_ClusterSliceCount = LightGridPass.ClusterSliceCount;
        private int m_ClusterTileCountX = 1;
        private int m_ClusterTileCountY = 1;
        private float m_ClusterNearClip = 0.1f;
        private float m_ClusterFarClip = 1000.0f;
        private int m_ClusterIsOrthographic;
        private float m_ClusterScale;
        private float m_ClusterBase = LightGridPass.ClusterLogBase;
        private int m_ClusterLog2SliceCount = LightGridPass.ClusterLog2SliceCount;
        private Color m_SkyTextureTint = Color.white;
        private Vector4 m_SkyTextureParams;
        private Vector3 m_FallbackAmbientColor = new Vector3(0.06f, 0.065f, 0.075f);

        private readonly Matrix4x4[] m_CSMViewProjMatrices = new Matrix4x4[VividShadowData.MaxCascadeCount];
        private readonly Vector4[] m_CSMCascadeSpheres = new Vector4[VividShadowData.MaxCascadeCount];
        private int m_CSMCascadeCount;
        private float m_CSMMaxShadowDistance;
        private int m_CSMCascadeResolution;
        private float m_CSMNormalBias;
        private VividShadowData m_ShadowData;
        private bool m_VSMWorldSamplePrepared;
        private TextureHandle m_VSMWorldPoolHandle;

        public static float GlobalSelfShadowExtinction { get; set; } = DefaultSelfShadowExtinction;
        public static bool EnableClusteredLightGrid { get; set; } = true;

        public StrandHairShadingPass()
        {
            profilingSampler = new ProfilingSampler(nameof(StrandHairShadingPass));

            m_VisAtlasBuffer = RenderGraphBuffer.CreateStructured("HairVisAtlas", 1, sizeof(uint));
            m_ShadingSyncBuffer = RenderGraphBuffer.CreateStructured("HairShadingSync", 1, sizeof(uint));

            m_LocalDirectionalLightBuffer = RenderGraphBuffer.CreateStructured("DirectionalLights", 1, VividLightData.DirectionalLightData.Stride);
            m_LocalPunctualLightBuffer = RenderGraphBuffer.CreateStructured("PunctualLights", 1, VividLightData.PunctualLightData.Stride);
            m_LocalAreaLightBuffer = RenderGraphBuffer.CreateStructured("AreaLights", 1, VividLightData.AreaLightData.Stride);
            m_LocalReflectionProbeBuffer = RenderGraphBuffer.CreateStructured("ReflectionProbes", 1, VividLightData.ReflectionProbeData.Stride);
            m_LocalLayeredOffsetBuffer = RenderGraphBuffer.CreateStructured("LayeredOffset", 1, sizeof(uint) * 2);
            m_LocalLayeredLightListBuffer = RenderGraphBuffer.CreateStructured("LayeredLightList", 1, sizeof(uint));
            m_LocalLogBaseBuffer = RenderGraphBuffer.CreateStructured("LogBaseBuffer", 1, sizeof(float));

            m_DirectionalLightBuffer = m_LocalDirectionalLightBuffer;
            m_PunctualLightBuffer = m_LocalPunctualLightBuffer;
            m_AreaLightBuffer = m_LocalAreaLightBuffer;
            m_ReflectionProbeBuffer = m_LocalReflectionProbeBuffer;
            m_LayeredOffsetBuffer = m_LocalLayeredOffsetBuffer;
            m_LayeredLightListBuffer = m_LocalLayeredLightListBuffer;
            m_LogBaseBuffer = m_LocalLogBaseBuffer;

            m_LocalCSMShadowAtlas = CreateFallbackShadowAtlasTexture("CSMShadowAtlas");
            m_CSMShadowAtlas = m_LocalCSMShadowAtlas;
            m_SkyIBLCubemap = CreateSkyIBLCubemapTexture("SkyIBLCubemap");
        }

        private static RenderGraphTexture CreateFallbackShadowAtlasTexture(string name)
        {
            return new RenderGraphTexture
            {
                desc = new RenderGraphTextureDesc
                {
                    Width = 1,
                    Height = 1,
                    Slices = 1,
                    Dimension = TextureDimension.Tex2DArray,
                    ColorFormat = GraphicsFormat.None,
                    DepthBufferBits = DepthBits.Depth16,
                    FilterMode = FilterMode.Point,
                    WrapMode = TextureWrapMode.Clamp,
                    IsShadowMap = true,
                    Name = name,
                }
            };
        }

        private static RenderGraphTexture CreateSkyIBLCubemapTexture(string name)
        {
            return new RenderGraphTexture
            {
                desc = new RenderGraphTextureDesc
                {
                    Width = 1,
                    Height = 1,
                    Dimension = TextureDimension.Cube,
                    ColorFormat = GraphicsFormat.R8G8B8A8_UNorm,
                    DepthBufferBits = DepthBits.None,
                    FilterMode = FilterMode.Trilinear,
                    WrapMode = TextureWrapMode.Clamp,
                    UseMipMap = true,
                    AutoGenerateMips = false,
                    Name = name,
                }
            };
        }

        public override void Create()
        {
            EnsureShaderLoaded();
        }

        private bool EnsureShaderLoaded()
        {
            if (m_Compute != null && m_ShadeKernel >= 0 && m_ShadeCompactKernel >= 0)
                return true;

            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            m_Compute = resources?.StrandHairShadingCompute;
            if (m_Compute == null)
                return false;

            m_ShadeKernel = m_Compute.FindKernel(ShadeKernelName);
            m_ShadeCompactKernel = m_Compute.FindKernel(ShadeCompactKernelName);
            return m_ShadeKernel >= 0 && m_ShadeCompactKernel >= 0;
        }

        public override bool IsActive(ContextContainer frameData)
        {
            return frameData != null
                && frameData.Contains<StrandHairFrameData>()
                && frameData.Get<StrandHairFrameData>().HasVisibleHair
                && EnsureShaderLoaded();
        }

        public override void Prepare(ContextContainer frameData)
        {
            m_FrameData = frameData != null && frameData.Contains<StrandHairFrameData>()
                ? frameData.Get<StrandHairFrameData>()
                : null;
            m_GpuPool = m_FrameData?.GpuPool ?? StrandHairGpuPool.Shared;

            if (m_FrameData == null || !m_FrameData.HasVisibleHair || !EnsureShaderLoaded())
                return;

            var cameraData = frameData.Get<VividCameraData>();
            if (cameraData == null || cameraData.camera == null)
                return;

            m_CameraPosWS = cameraData.camera.transform.position;
            m_ViewMatrix = cameraData.GetViewMatrix();
            int screenWidth = m_FrameData.ScreenWidth > 0
                ? m_FrameData.ScreenWidth
                : (cameraData.actualWidth > 0 ? cameraData.actualWidth : Mathf.Max(cameraData.pixelWidth, 1));
            int screenHeight = m_FrameData.ScreenHeight > 0
                ? m_FrameData.ScreenHeight
                : (cameraData.actualHeight > 0 ? cameraData.actualHeight : Mathf.Max(cameraData.pixelHeight, 1));
            m_ScreenSize = new Vector2(screenWidth, screenHeight);
            m_PreExposureBuffer = VividAutoExposureSystem.ResolvePreExposureBuffer(
                frameData.Get<VividExposureData>());

            PrepareClusteredLightingParameters(frameData, cameraData.camera, screenWidth, screenHeight);
            PrepareSkyTextureState(frameData.GetOrCreate<VividSkyData>());
            PrepareCsmShadowParameters(frameData);

            // Subtle neutral studio ambient fallback when no active sky cubemap is present
            Color envAmb = RenderSettings.ambientLight.linear * RenderSettings.ambientIntensity;
            float ambLum = 0.2126f * envAmb.r + 0.7152f * envAmb.g + 0.0722f * envAmb.b;
            m_FallbackAmbientColor = ambLum > 1e-4f
                ? new Vector3(envAmb.r, envAmb.g, envAmb.b) * 0.25f
                : new Vector3(0.055f, 0.060f, 0.068f);

            if (!PassRecorder.IsPassTextureImportActive)
                return;

            GraphicsBuffer syncBuf = m_GpuPool.EnsureShadingSyncBuffer();
            if (syncBuf != null && syncBuf.IsValid())
                PassRecorder.BindImportedBuffer(m_ShadingSyncBuffer, PassRecorder.ImportBufferHandle(syncBuf));

            int allocCount = m_FrameData.Allocations.Count;
            for (int slotIdx = 0; slotIdx < allocCount; slotIdx++)
            {
                StrandHairModelAtlasAllocation alloc = m_FrameData.Allocations[slotIdx];
                if (!alloc.IsVisible || alloc.TileCount <= 0)
                    continue;

                HairGroomRenderEntry entry = m_FrameData.ActiveEntries[alloc.EntryIndex];
                HairGroomGpuResource gpuRes = entry.Asset?.GetOrCreateGpuResource();
                if (gpuRes == null || !gpuRes.IsValid)
                    continue;

                StrandHairModelScratchSlot slot = m_GpuPool.GetOrCreateSlot(
                    slotIdx,
                    gpuRes.VertexCount,
                    gpuRes.SegmentCount);
                if (slot.PostTransformClipBuffer != null && slot.PostTransformClipBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, slot.PostTransformClipBuffer, AccessFlags.Read);
                if (slot.WorldPosRadiusBuffer != null && slot.WorldPosRadiusBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, slot.WorldPosRadiusBuffer, AccessFlags.Read);
                if (slot.VisibleVertexMaskBuffer != null && slot.VisibleVertexMaskBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, slot.VisibleVertexMaskBuffer, AccessFlags.Read);
                if (slot.VisibleVertexListBuffer != null && slot.VisibleVertexListBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, slot.VisibleVertexListBuffer, AccessFlags.Read);
                if (slot.IndirectShadeArgsBuffer != null && slot.IndirectShadeArgsBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, slot.IndirectShadeArgsBuffer, AccessFlags.Read);
                if (slot.VertexShadingBuffer != null && slot.VertexShadingBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, slot.VertexShadingBuffer, AccessFlags.Write);
            }
        }

        private void PrepareClusteredLightingParameters(
            ContextContainer frameData,
            Camera camera,
            int screenWidth,
            int screenHeight)
        {
            var clustered = frameData.Contains<VividClusteredLightingData>()
                ? frameData.Get<VividClusteredLightingData>()
                : null;

            m_DirectionalLightCount = 0;
            m_MainDirectionalLightIndex = -1;
            m_PunctualLightCount = 0;
            m_AreaLightCount = 0;
            m_ReflectionProbeCount = 0;
            m_SupportsClusteredPunctualLights = false;
            m_SupportsClusteredAreaLights = false;
            m_SupportsClusteredReflectionProbes = false;
            m_ClusterTileSize = LightGridPass.ClusterTileSize;
            m_ClusterSliceCount = LightGridPass.ClusterSliceCount;
            m_ClusterTileCountX = Mathf.Max(1, Mathf.CeilToInt(screenWidth / (float)m_ClusterTileSize));
            m_ClusterTileCountY = Mathf.Max(1, Mathf.CeilToInt(screenHeight / (float)m_ClusterTileSize));
            m_ClusterNearClip = Mathf.Max(camera != null ? camera.nearClipPlane : 0.1f, 0.0001f);
            m_ClusterFarClip = Mathf.Max(camera != null ? camera.farClipPlane : 1000.0f, m_ClusterNearClip + 0.01f);
            m_ClusterIsOrthographic = camera != null && camera.orthographic ? 1 : 0;
            m_ClusterScale = 0.0f;
            m_ClusterBase = LightGridPass.ClusterLogBase;
            m_ClusterLog2SliceCount = LightGridPass.ClusterLog2SliceCount;
            m_ClusterZParams = LightGridPass.ComputeZParams(m_ClusterNearClip, m_ClusterFarClip, m_ClusterSliceCount);
            m_LocalLightTotalCapacity = 0;
            m_VisibleLocalLightCount = 0;
            m_LocalLightShadingBuffer = null;
            m_VisibleLocalLightSlotsBuffer = null;
            m_NumCulledProbesGridBuffer = null;
            m_CulledProbeDataGridBuffer = null;

            if (clustered == null)
                return;

            m_ClusterTileSize = clustered.clusterTileSize > 0 ? clustered.clusterTileSize : LightGridPass.ClusterTileSize;
            m_ClusterSliceCount = clustered.clusterSliceCount > 0 ? clustered.clusterSliceCount : LightGridPass.ClusterSliceCount;
            m_ClusterTileCountX = clustered.clusterTileCountX > 0
                ? clustered.clusterTileCountX
                : Mathf.Max(1, Mathf.CeilToInt(screenWidth / (float)m_ClusterTileSize));
            m_ClusterTileCountY = clustered.clusterTileCountY > 0
                ? clustered.clusterTileCountY
                : Mathf.Max(1, Mathf.CeilToInt(screenHeight / (float)m_ClusterTileSize));
            m_ClusterNearClip = clustered.clusterNearClip > 0.0f ? clustered.clusterNearClip : m_ClusterNearClip;
            m_ClusterFarClip = clustered.clusterFarClip > m_ClusterNearClip
                ? clustered.clusterFarClip
                : Mathf.Max(m_ClusterNearClip + 0.01f, m_ClusterFarClip);
            m_ClusterIsOrthographic = clustered.clusterIsOrthographic;
            m_ClusterScale = clustered.clusterScale;
            m_ClusterBase = clustered.clusterBase > 1.0f ? clustered.clusterBase : LightGridPass.ClusterLogBase;
            m_ClusterLog2SliceCount = clustered.clusterLog2SliceCount > 0
                ? clustered.clusterLog2SliceCount
                : LightGridPass.ClusterLog2SliceCount;
            m_ClusterZParams = clustered.clusterZParams.z > 0.0f
                ? clustered.clusterZParams
                : LightGridPass.ComputeZParams(m_ClusterNearClip, m_ClusterFarClip, m_ClusterSliceCount);
            m_LocalLightTotalCapacity = Mathf.Max(0, clustered.localLightTotalCapacity);
            m_VisibleLocalLightCount = Mathf.Max(0, clustered.visibleLocalLightCount);
            m_LocalLightShadingBuffer = clustered.localLightShadingData;
            m_VisibleLocalLightSlotsBuffer = clustered.visibleLocalLightSlots;
            m_NumCulledProbesGridBuffer = clustered.numCulledProbesGrid;
            m_CulledProbeDataGridBuffer = clustered.culledProbeDataGrid;

            if (PassRecorder.IsPassTextureImportActive)
            {
                if (m_LocalLightShadingBuffer != null && m_LocalLightShadingBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, m_LocalLightShadingBuffer, AccessFlags.Read);
                if (m_VisibleLocalLightSlotsBuffer != null && m_VisibleLocalLightSlotsBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, m_VisibleLocalLightSlotsBuffer, AccessFlags.Read);
                if (m_NumCulledProbesGridBuffer != null && m_NumCulledProbesGridBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, m_NumCulledProbesGridBuffer, AccessFlags.Read);
                if (m_CulledProbeDataGridBuffer != null && m_CulledProbeDataGridBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, m_CulledProbeDataGridBuffer, AccessFlags.Read);
            }

            bool hasBoundDir = !ReferenceEquals(m_DirectionalLightBuffer, m_LocalDirectionalLightBuffer);
            bool hasShadingPool = m_LocalLightShadingBuffer != null && m_LocalLightShadingBuffer.IsValid();
            bool hasBoundProbes = !ReferenceEquals(m_ReflectionProbeBuffer, m_LocalReflectionProbeBuffer);
            bool hasBoundClusterLists = !ReferenceEquals(m_LayeredOffsetBuffer, m_LocalLayeredOffsetBuffer)
                && !ReferenceEquals(m_LayeredLightListBuffer, m_LocalLayeredLightListBuffer);
            bool hasBoundProbeGrid = m_NumCulledProbesGridBuffer != null && m_NumCulledProbesGridBuffer.IsValid()
                && m_CulledProbeDataGridBuffer != null && m_CulledProbeDataGridBuffer.IsValid();

            if (hasBoundDir)
            {
                m_DirectionalLightCount = Mathf.Max(0, clustered.directionalLightCount);
                m_MainDirectionalLightIndex = clustered.mainDirectionalLightIndex;
            }

            if (hasShadingPool)
            {
                m_PunctualLightCount = Mathf.Max(0, clustered.punctualLightCount);
                m_AreaLightCount = Mathf.Max(0, clustered.areaLightCount);
            }
            if (hasBoundProbes)
                m_ReflectionProbeCount = Mathf.Max(0, clustered.reflectionProbeCount);

            bool supportsFiniteGrid = clustered.supportsClusteredPunctualLights && hasBoundClusterLists && hasShadingPool;
            m_SupportsClusteredPunctualLights = supportsFiniteGrid && m_PunctualLightCount > 0;
            m_SupportsClusteredAreaLights = supportsFiniteGrid && m_AreaLightCount > 0;
            m_SupportsClusteredReflectionProbes = clustered.supportsClusteredPunctualLights
                && hasBoundProbeGrid
                && m_ReflectionProbeCount > 0;
        }

        private void PrepareSkyTextureState(VividSkyData skyData)
        {
            bool hasActiveSky = skyData != null && skyData.activeSkyType != SkyType.None;
            int skyMaxMip = hasActiveSky ? SkyManager.GetSpecularCubemapMaxMip(skyData) : 0;

            SkyManager.ImportSpecularCubemap(m_SkyIBLCubemap, skyData);

            m_SkyTextureTint = hasActiveSky ? skyData.tint : Color.white;
            float skyIntensityMultiplier = hasActiveSky ? skyData.exposure : 1.0f;
            float skyRotation = hasActiveSky ? skyData.rotation : 0.0f;
            m_SkyTextureParams = DeferredLightingPass.BuildSkyTextureParams(
                skyMaxMip,
                skyIntensityMultiplier,
                skyRotation,
                hasActiveSky);
        }

        private void PrepareCsmShadowParameters(ContextContainer frameData)
        {
            m_CSMCascadeCount = 0;
            m_CSMMaxShadowDistance = 0.0f;
            m_CSMCascadeResolution = 0;
            m_CSMNormalBias = 0.0f;
            m_ShadowData = null;
            m_VSMWorldSamplePrepared = false;

            if (!frameData.Contains<VividShadowData>())
                return;

            var shadowData = frameData.Get<VividShadowData>();
            m_ShadowData = shadowData;
            m_VSMWorldSamplePrepared = VividRP.Runtime.VirtualShadowMap.VirtualShadowMapWorldSampleBinding.PrepareForPass(this, shadowData, out m_VSMWorldPoolHandle);

            if (shadowData != null && shadowData.isCSMActive)
            {
                m_CSMMaxShadowDistance = Mathf.Max(shadowData.maxShadowDistance, 0.0f);
                m_CSMNormalBias = Mathf.Max(shadowData.normalBias, 0.0f);
            }

            bool hasBoundCsmAtlas = !ReferenceEquals(m_CSMShadowAtlas, m_LocalCSMShadowAtlas);
            if (!hasBoundCsmAtlas || shadowData == null || shadowData.cascadeCount <= 0 || shadowData.cascadeResolution <= 0)
                return;

            m_CSMCascadeCount = Mathf.Min(shadowData.cascadeCount, VividShadowData.MaxCascadeCount);
            m_CSMCascadeResolution = shadowData.cascadeResolution;
            for (int i = 0; i < VividShadowData.MaxCascadeCount; i++)
            {
                m_CSMViewProjMatrices[i] = shadowData.viewProjMatrices[i];
                m_CSMCascadeSpheres[i] = shadowData.cascadeSpheres[i];
            }
        }

        public override void Record(ComputePassContext context)
        {
            if (m_FrameData == null
                || !m_FrameData.HasVisibleHair
                || !m_FrameData.VisibilityRecordedThisFrame
                || m_GpuPool == null
                || !EnsureShaderLoaded())
            {
                return;
            }

            ComputeCommandBuffer cmd = context.cmd;
            bool useCompact = StrandHairGpuPool.EnablePhaseS3Optimizations && StrandHairGpuPool.EnableCompactShading;
            int activeKernel = useCompact ? m_ShadeCompactKernel : m_ShadeKernel;

            using (new ProfilingScope(cmd, profilingSampler))
            {
                if (m_PreExposureBuffer != null)
                {
                    cmd.SetComputeBufferParam(
                        m_Compute,
                        activeKernel,
                        VividAutoExposureSystem.PreExposureBufferId,
                        m_PreExposureBuffer);
                }

                EnsureFallbackBuffers();
                bool hasDir = m_DirectionalLightBuffer != null && m_DirectionalLightBuffer.innerHandle.IsValid() && m_DirectionalLightCount > 0;
                bool hasShadingPool = m_LocalLightShadingBuffer != null && m_LocalLightShadingBuffer.IsValid();
                bool hasPunc = hasShadingPool && m_PunctualLightCount > 0;
                bool hasArea = hasShadingPool && m_AreaLightCount > 0;
                bool hasProbes = m_ReflectionProbeBuffer != null && m_ReflectionProbeBuffer.innerHandle.IsValid() && m_ReflectionProbeCount > 0;
                bool hasClusterGridBuffers = m_LayeredLightListBuffer != null && m_LayeredLightListBuffer.innerHandle.IsValid()
                    && m_LayeredOffsetBuffer != null && m_LayeredOffsetBuffer.innerHandle.IsValid();
                bool hasProbeGridBuffers = m_NumCulledProbesGridBuffer != null && m_NumCulledProbesGridBuffer.IsValid()
                    && m_CulledProbeDataGridBuffer != null && m_CulledProbeDataGridBuffer.IsValid();
                bool allowClustered = EnableClusteredLightGrid && hasClusterGridBuffers;

                bool useClusteredPunctual = allowClustered && hasPunc && m_SupportsClusteredPunctualLights;
                bool useClusteredArea = allowClustered && hasArea && m_SupportsClusteredAreaLights;
                bool useClusteredProbes = EnableClusteredLightGrid && hasProbeGridBuffers && hasProbes && m_SupportsClusteredReflectionProbes;

                cmd.SetComputeBufferParam(m_Compute, activeKernel, DirectionalLightsId, m_DirectionalLightBuffer.innerHandle);
                cmd.SetComputeBufferParam(
                    m_Compute,
                    activeKernel,
                    LocalLightShadingDataId,
                    hasShadingPool ? m_LocalLightShadingBuffer : m_FallbackLocalLightShadingBuffer);
                cmd.SetComputeBufferParam(
                    m_Compute,
                    activeKernel,
                    VisibleLocalLightSlotsId,
                    m_VisibleLocalLightSlotsBuffer != null && m_VisibleLocalLightSlotsBuffer.IsValid()
                        ? m_VisibleLocalLightSlotsBuffer
                        : m_FallbackUintBuffer);
                cmd.SetComputeBufferParam(m_Compute, activeKernel, ReflectionProbesId, m_ReflectionProbeBuffer.innerHandle);
                cmd.SetComputeBufferParam(m_Compute, activeKernel, CulledLightDataGridId, m_LayeredLightListBuffer.innerHandle);
                cmd.SetComputeBufferParam(m_Compute, activeKernel, NumCulledLightsGridId, m_LayeredOffsetBuffer.innerHandle);
                cmd.SetComputeBufferParam(
                    m_Compute,
                    activeKernel,
                    NumCulledProbesGridId,
                    hasProbeGridBuffers ? m_NumCulledProbesGridBuffer : m_FallbackUintBuffer);
                cmd.SetComputeBufferParam(
                    m_Compute,
                    activeKernel,
                    CulledProbeDataGridId,
                    hasProbeGridBuffers ? m_CulledProbeDataGridBuffer : m_FallbackUintBuffer);

                cmd.SetComputeIntParam(m_Compute, DirectionalLightCountId, hasDir ? m_DirectionalLightCount : 0);
                cmd.SetComputeIntParam(m_Compute, MainDirectionalLightIndexId, hasDir ? m_MainDirectionalLightIndex : -1);
                cmd.SetComputeIntParam(m_Compute, LocalLightTotalCapacityId, hasShadingPool ? m_LocalLightTotalCapacity : 0);
                cmd.SetComputeIntParam(m_Compute, VisibleLocalLightCountId,
                    hasShadingPool && m_VisibleLocalLightSlotsBuffer != null && m_VisibleLocalLightSlotsBuffer.IsValid()
                        ? m_VisibleLocalLightCount : 0);
                cmd.SetComputeIntParam(m_Compute, PunctualLightCountId, hasPunc ? m_PunctualLightCount : 0);
                cmd.SetComputeIntParam(m_Compute, AreaLightCountId, hasArea ? m_AreaLightCount : 0);
                cmd.SetComputeIntParam(m_Compute, ReflectionProbeCountId, hasProbes ? m_ReflectionProbeCount : 0);

                cmd.SetComputeIntParam(m_Compute, ClusteredPunctualLightGridEnabledId, useClusteredPunctual ? 1 : 0);
                cmd.SetComputeIntParam(m_Compute, ClusteredAreaLightGridEnabledId, useClusteredArea ? 1 : 0);
                cmd.SetComputeIntParam(m_Compute, ClusteredReflectionProbeGridEnabledId, useClusteredProbes ? 1 : 0);
                cmd.SetComputeIntParam(m_Compute, ClusterTileSizeId, m_ClusterTileSize);
                cmd.SetComputeIntParam(m_Compute, ClusterSliceCountId, m_ClusterSliceCount);
                cmd.SetComputeIntParam(m_Compute, ClusterTileCountXId, m_ClusterTileCountX);
                cmd.SetComputeIntParam(m_Compute, ClusterTileCountYId, m_ClusterTileCountY);
                cmd.SetComputeIntParam(m_Compute, ClusterIsOrthographicId, m_ClusterIsOrthographic);
                cmd.SetComputeFloatParam(m_Compute, ClusterNearClipId, m_ClusterNearClip);
                cmd.SetComputeFloatParam(m_Compute, ClusterFarClipId, m_ClusterFarClip);
                cmd.SetComputeFloatParam(m_Compute, ClusterScaleId, m_ClusterScale);
                cmd.SetComputeFloatParam(m_Compute, ClusterBaseId, m_ClusterBase);
                cmd.SetComputeFloatParam(m_Compute, NearPlaneId, m_ClusterNearClip);
                cmd.SetComputeFloatParam(m_Compute, FarPlaneId, m_ClusterFarClip);
                cmd.SetComputeIntParam(m_Compute, Log2NumClustersId, m_ClusterLog2SliceCount);
                cmd.SetComputeIntParam(m_Compute, IsLogBaseBufferEnabledId, 0);
                cmd.SetComputeIntParam(m_Compute, NumTileClusteredXId, m_ClusterTileCountX);
                cmd.SetComputeIntParam(m_Compute, NumTileClusteredYId, m_ClusterTileCountY);
                cmd.SetComputeVectorParam(m_Compute, LightGridZParamsId, m_ClusterZParams);

                cmd.SetComputeVectorParam(m_Compute, CameraPosWSId, m_CameraPosWS);
                cmd.SetComputeVectorParam(m_Compute, ScreenSizeId, m_ScreenSize);
                cmd.SetComputeMatrixParam(m_Compute, ViewMatrixId, m_ViewMatrix);

                // World-space directional shadow (VSM primary; CSM fallback only if VSM did not render)
                VividRP.Runtime.VirtualShadowMap.VirtualShadowMapWorldSampleBinding.Bind(
                    cmd, m_Compute, activeKernel, m_ShadowData, m_VSMWorldSamplePrepared, m_VSMWorldPoolHandle);
                bool vsmActive = m_VSMWorldSamplePrepared && m_ShadowData != null && m_ShadowData.virtualShadowMapRendered;
                bool hasBoundCsm = !vsmActive
                    && !ReferenceEquals(m_CSMShadowAtlas, m_LocalCSMShadowAtlas)
                    && m_CSMShadowAtlas != null
                    && m_CSMShadowAtlas.innerHandle.IsValid()
                    && m_CSMCascadeCount > 0
                    && m_CSMCascadeResolution > 0;
                if (m_CSMShadowAtlas != null && m_CSMShadowAtlas.innerHandle.IsValid())
                    cmd.SetComputeTextureParam(m_Compute, activeKernel, CSMShadowAtlasId, m_CSMShadowAtlas.innerHandle);

                cmd.SetComputeIntParam(m_Compute, CSMCascadeCountId, hasBoundCsm ? m_CSMCascadeCount : 0);
                cmd.SetComputeFloatParam(m_Compute, CSMMaxShadowDistanceId, (hasBoundCsm || vsmActive) ? m_CSMMaxShadowDistance : 0.0f);
                cmd.SetComputeIntParam(m_Compute, CSMCascadeResolutionId, hasBoundCsm ? m_CSMCascadeResolution : 0);
                cmd.SetComputeFloatParam(m_Compute, CSMNormalBiasId, (hasBoundCsm || vsmActive) ? m_CSMNormalBias : 0.0f);
                if (hasBoundCsm)
                {
                    cmd.SetComputeMatrixArrayParam(m_Compute, CSMViewProjMatricesId, m_CSMViewProjMatrices);
                    cmd.SetComputeVectorArrayParam(m_Compute, CSMCascadeSpheresId, m_CSMCascadeSpheres);
                }

                // Sky IBL cubemap
                bool hasSky = m_SkyIBLCubemap != null && m_SkyIBLCubemap.innerHandle.IsValid() && m_SkyTextureParams.w > 0.5f;
                if (m_SkyIBLCubemap != null && m_SkyIBLCubemap.innerHandle.IsValid())
                    cmd.SetComputeTextureParam(m_Compute, activeKernel, SkyTextureId, m_SkyIBLCubemap.innerHandle);

                cmd.SetComputeVectorParam(m_Compute, SkyTextureTintId, m_SkyTextureTint);
                cmd.SetComputeVectorParam(
                    m_Compute,
                    SkyTextureParamsId,
                    hasSky ? m_SkyTextureParams : Vector4.zero);
                cmd.SetComputeVectorParam(m_Compute, FallbackAmbientColorId, m_FallbackAmbientColor);

                // Shade visible vertices for each active hair model
                float selfShadowExtinction = Mathf.Max(GlobalSelfShadowExtinction, 0.05f);
                int allocCount = m_FrameData.Allocations.Count;
                for (int slotIdx = 0; slotIdx < allocCount; slotIdx++)
                {
                    StrandHairModelAtlasAllocation alloc = m_FrameData.Allocations[slotIdx];
                    if (!alloc.IsVisible || alloc.TileCount <= 0)
                        continue;

                    HairGroomRenderEntry entry = m_FrameData.ActiveEntries[alloc.EntryIndex];
                    HairGroomGpuResource gpuRes = entry.Asset?.GetOrCreateGpuResource();
                    if (gpuRes == null || !gpuRes.IsValid)
                        continue;

                    StrandHairModelScratchSlot slot = m_GpuPool.GetOrCreateSlot(
                        slotIdx,
                        gpuRes.VertexCount,
                        gpuRes.SegmentCount);

                    Color linearBase = entry.Shading.BaseColor.linear;
                    float ior = Mathf.Clamp(entry.Shading.Ior, 1.2f, 2.0f);
                    float f0 = ((ior - 1.0f) / (ior + 1.0f));
                    f0 *= f0;
                    float specular = Mathf.Clamp01(f0 / 0.093f);

                    cmd.SetComputeMatrixParam(m_Compute, LocalToWorldId, entry.LocalToWorld);
                    cmd.SetComputeMatrixParam(m_Compute, WorldToLocalId, entry.LocalToWorld.inverse);
                    cmd.SetComputeIntParam(m_Compute, VertexCountId, gpuRes.VertexCount);
                    cmd.SetComputeIntParam(m_Compute, HasBakedSHId, gpuRes.HasBakedVisibilitySH ? 1 : 0);
                    cmd.SetComputeVectorParam(m_Compute, BoundsCenterWSId, entry.WorldBounds.center);

                    cmd.SetComputeIntParam(m_Compute, AbsorptionModeId, (int)entry.Shading.AbsorptionMode);
                    cmd.SetComputeVectorParam(
                        m_Compute,
                        BaseColorId,
                        new Vector4(linearBase.r, linearBase.g, linearBase.b, entry.Shading.Melanin));
                    cmd.SetComputeVectorParam(
                        m_Compute,
                        MelaninParamsId,
                        new Vector4(
                            entry.Shading.Melanin,
                            entry.Shading.MelaninRedness,
                            ior,
                            entry.Shading.DualScatterGain));
                    cmd.SetComputeVectorParam(
                        m_Compute,
                        RoughnessParamsId,
                        new Vector4(
                            entry.Shading.LongitudinalRoughness,
                            entry.Shading.AzimuthalRoughness,
                            entry.Shading.CuticleAngleDegrees * Mathf.Deg2Rad,
                            specular));
                    cmd.SetComputeVectorParam(
                        m_Compute,
                        MedullaParamsId,
                        new Vector4(
                            entry.Shading.MedullaWeight,
                            entry.Shading.MedullaRoughness,
                            selfShadowExtinction,
                            0.0f));

                    cmd.SetComputeBufferParam(m_Compute, activeKernel, RestVerticesId, gpuRes.RestVertexBuffer);
                    cmd.SetComputeBufferParam(m_Compute, activeKernel, VisibilitySHId, gpuRes.VisibilitySHBuffer);
                    cmd.SetComputeBufferParam(m_Compute, activeKernel, WorldPosRadiusId, slot.WorldPosRadiusBuffer);
                    cmd.SetComputeBufferParam(m_Compute, activeKernel, PostTransformClipId, slot.PostTransformClipBuffer);
                    cmd.SetComputeBufferParam(m_Compute, activeKernel, VertexShadingId, slot.VertexShadingBuffer);

                    if (useCompact)
                    {
                        cmd.SetComputeBufferParam(m_Compute, activeKernel, VisibleVertexListId, slot.VisibleVertexListBuffer);
                        cmd.SetComputeBufferParam(m_Compute, activeKernel, IndirectShadeArgsId, slot.IndirectShadeArgsBuffer);
                        cmd.DispatchCompute(m_Compute, activeKernel, slot.IndirectShadeArgsBuffer, 0u);
                    }
                    else
                    {
                        cmd.SetComputeBufferParam(m_Compute, activeKernel, VisibleVertexMaskId, slot.VisibleVertexMaskBuffer);
                        cmd.DispatchCompute(m_Compute, activeKernel, (gpuRes.VertexCount + 63) / 64, 1, 1);
                    }
                }
            }
        }

        private void EnsureFallbackBuffers()
        {
            if (m_FallbackLocalLightShadingBuffer == null || !m_FallbackLocalLightShadingBuffer.IsValid())
            {
                m_FallbackLocalLightShadingBuffer?.Dispose();
                m_FallbackLocalLightShadingBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    1,
                    VividRP.Runtime.Lighting.VividLocalLightShadingGpuData.Stride);
            }
            if (m_FallbackUintBuffer == null || !m_FallbackUintBuffer.IsValid())
            {
                m_FallbackUintBuffer?.Dispose();
                m_FallbackUintBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint));
            }
        }

        public override void Dispose()
        {
            m_Compute = null;
            m_ShadeKernel = -1;
            m_ShadeCompactKernel = -1;
            m_FrameData = null;
            m_GpuPool = null;
            m_PreExposureBuffer = null;
            m_LocalLightShadingBuffer = null;
            m_VisibleLocalLightSlotsBuffer = null;
            m_NumCulledProbesGridBuffer = null;
            m_CulledProbeDataGridBuffer = null;
            m_FallbackLocalLightShadingBuffer?.Dispose();
            m_FallbackLocalLightShadingBuffer = null;
            m_FallbackUintBuffer?.Dispose();
            m_FallbackUintBuffer = null;
        }
    }
}
