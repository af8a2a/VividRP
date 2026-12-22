using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime.RenderPass.Core
{
    [FrameResourceSlot(FrameResourceSlots.SubstrateClosureBufferName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.LumenBentNormalName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.LumenRoughSpecularName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.LumenSpecularReflectionName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.LumenDiffuseHistoryName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.LumenDiffuseCoverageName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.VirtualShadowMapLocalMaskName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.DebugViewOutputName, AccessFlags.Write, Optional = true)]
    public class DeferredLightingPass : ComputePass, IStablePassResourceLayout, IRenderGraphRecordingPass
    {
        private const int ClearThreadGroupSizeX = 8;
        private const int ClearThreadGroupSizeY = 8;
        private const int DeferredVariantCount = 4;
        private const int IndirectArgsElementCount = 4;
        private const string ClearDeferredLitKernelName = "ClearDeferredLit";
        private static readonly string[] DeferredLitVariantKernelNames =
        {
            "DeferredLit_Variant0",
            "DeferredLit_Variant1",
            "DeferredLit_Variant2",
            "DeferredLit_Variant3"
        };
        private static readonly string[] SdfScreenSourceKernelNames =
        {
            "DeferredLitSdfSourceVariant0",
            "DeferredLitSdfSourceVariant1",
            "DeferredLitSdfSourceVariant2",
            "DeferredLitSdfSourceVariant3"
        };

        private static readonly int GBuffer0Id = Shader.PropertyToID("_GBuffer0");
        private static readonly int GBuffer1Id = Shader.PropertyToID("_GBuffer1");
        private static readonly int GBuffer2Id = Shader.PropertyToID("_GBuffer2");
        private static readonly int GBuffer3Id = Shader.PropertyToID("_GBuffer3");
        private static readonly int DiffuseIrradianceId = Shader.PropertyToID("_DiffuseIrradiance");
        private static readonly int RealtimeDiffuseGIId = Shader.PropertyToID("_RealtimeDiffuseGI");
        private static readonly int RealtimeDiffuseGICoverageId = Shader.PropertyToID("_RealtimeDiffuseGICoverage");
        private static readonly int RealtimeDiffuseGIEnabledId = Shader.PropertyToID("_RealtimeDiffuseGIEnabled");
        private static readonly int BentNormalId = Shader.PropertyToID("_RealtimeBentNormal");
        private static readonly int PackedBentNormalId = Shader.PropertyToID("_RealtimePackedBentNormal");
        private static readonly int BentNormalEnabledId = Shader.PropertyToID("_RealtimeBentNormalEnabled");
        private static readonly int RealtimeRoughSpecularId = Shader.PropertyToID("_RealtimeRoughSpecular");
        private static readonly int RealtimeRoughSpecularEnabledId = Shader.PropertyToID("_RealtimeRoughSpecularEnabled");
        private static readonly int RealtimeLumenReflectionsId = Shader.PropertyToID("_RealtimeLumenReflections");
        private static readonly int RealtimeLumenReflectionsEnabledId = Shader.PropertyToID("_RealtimeLumenReflectionsEnabled");
        private static readonly int LumenReflectionMaxRoughnessId = Shader.PropertyToID("_LumenReflectionMaxRoughnessToTrace");
        private static readonly int LumenReflectionMaxRoughnessFoliageId = Shader.PropertyToID("_LumenReflectionMaxRoughnessToTraceForFoliage");
        private static readonly int LumenReflectionInvRoughnessFadeId = Shader.PropertyToID("_LumenReflectionInvRoughnessFadeLength");
        private static readonly int LumenReflectionSmoothBiasId = Shader.PropertyToID("_LumenReflectionSmoothBias");
        private static readonly int RealtimeDiffuseGIOnlyId = Shader.PropertyToID("_RealtimeDiffuseGIOnly");
        private static readonly int RealtimeOpenPbrDiffuseId = Shader.PropertyToID("_RealtimeOpenPbrDiffuse");
        private static readonly int RealtimeDiffuseSkyHandledId = Shader.PropertyToID("_RealtimeDiffuseSkyHandled");
        private static readonly int SdfScreenSourceRadianceId = Shader.PropertyToID("_SdfScreenSourceRadiance");
        private static readonly int SdfScreenSourceGeometryId = Shader.PropertyToID("_SdfScreenSourceGeometry");
        private static readonly int LayerAux0Id = Shader.PropertyToID("_LayerAux0");
        private static readonly int LayerAux1Id = Shader.PropertyToID("_LayerAux1");
        private static readonly int SubstrateClosureBufferId = Shader.PropertyToID("_SubstrateClosureBuffer");
        private static readonly int SubstrateClosureBufferEnabledId = Shader.PropertyToID("_SubstrateClosureBufferEnabled");
        private static readonly int DepthTextureId = Shader.PropertyToID("_DepthTexture");
        private static readonly int DirectionalShadowTextureId = Shader.PropertyToID("_DirectionalShadowTexture");
        private static readonly int GTAOTextureId = Shader.PropertyToID("_GTAOTexture");
        private static readonly int ScreenSpaceReflectionTextureId = Shader.PropertyToID("_ScreenSpaceReflectionTexture");
        private static readonly int ScreenSpaceReflectionEnabledId = Shader.PropertyToID("_ScreenSpaceReflectionEnabled");
        private static readonly int LightingTextureId = Shader.PropertyToID("_LightingTexture");
        private static readonly int LightingDebugTextureId = Shader.PropertyToID("_LightingDebugTexture");
        private static readonly int SubsurfaceDiffuseId = Shader.PropertyToID("_SubsurfaceDiffuse");
        private static readonly int SubsurfaceSplitEnabledId = Shader.PropertyToID("_SubsurfaceSplitEnabled");
        private static readonly int MaterialTileFeatureFlagsId = Shader.PropertyToID("_MaterialTileFeatureFlags");
        private static readonly int MaterialFeatureTileListId = Shader.PropertyToID("_MaterialFeatureTileList");
        private static readonly int MaterialTileCountXId = Shader.PropertyToID("_MaterialTileCountX");
        private static readonly int MaterialFeatureTileListOffsetId = Shader.PropertyToID("_MaterialFeatureTileListOffset");
        private static readonly int SkyTextureId = Shader.PropertyToID("_SkyTexture");
        private static readonly int SkyTextureTintId = Shader.PropertyToID("_SkyTextureTint");
        private static readonly int SkyTextureParamsId = Shader.PropertyToID("_SkyTextureParams");
        private static readonly int PixelCoordToViewDirWSId = Shader.PropertyToID("_PixelCoordToViewDirWS");
        private static readonly int DirectionalLightsId = Shader.PropertyToID("_DirectionalLights");
        private static readonly int DirectionalLightCountId = Shader.PropertyToID("_DirectionalLightCount");
        private static readonly int MainDirectionalLightIndexId = Shader.PropertyToID("_MainDirectionalLightIndex");
        private static readonly int LocalLightShadingDataId = Shader.PropertyToID("_VividLocalLightShadingData");
        private static readonly int LocalLightTotalCapacityId = Shader.PropertyToID("_VividLocalLightTotalCapacity");
        private static readonly int ReflectionProbesId = Shader.PropertyToID("_ReflectionProbes");
        private static readonly int ReflectionProbeCountId = Shader.PropertyToID("_ReflectionProbeCount");
        private static readonly int ClusteredPunctualLightGridEnabledId = Shader.PropertyToID("_ClusteredPunctualLightGridEnabled");
        private static readonly int ClusteredAreaLightGridEnabledId = Shader.PropertyToID("_ClusteredAreaLightGridEnabled");
        private static readonly int ClusteredReflectionProbeGridEnabledId = Shader.PropertyToID("_ClusteredReflectionProbeGridEnabled");
        private static readonly int NumCulledLightsGridId = Shader.PropertyToID("_NumCulledLightsGrid");
        private static readonly int CulledLightDataGridId = Shader.PropertyToID("_CulledLightDataGrid");
        private static readonly int NumCulledProbesGridId = Shader.PropertyToID("_NumCulledProbesGrid");
        private static readonly int CulledProbeDataGridId = Shader.PropertyToID("_CulledProbeDataGrid");
        private static readonly int LightGridZParamsId = Shader.PropertyToID("_LightGridZParams");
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

        [RenderGraphResource(Name = "GBuffer0", Access = AccessFlags.Read)]
        private RenderGraphTexture m_GBuffer0;

        [RenderGraphResource(Name = "GBuffer1", Access = AccessFlags.Read)]
        private RenderGraphTexture m_GBuffer1;

        [RenderGraphResource(Name = "GBuffer2", Access = AccessFlags.Read)]
        private RenderGraphTexture m_GBuffer2;

        [RenderGraphResource(Name = "GBuffer3", Access = AccessFlags.Read)]
        private RenderGraphTexture m_GBuffer3;

        [RenderGraphResource(Name = "DiffuseIrradiance", Access = AccessFlags.Read)]
        // Keep the legacy field name as the serialized RenderGraph port key.
        private RenderGraphTexture m_GBuffer4;

        [RenderGraphResource(Name = "RealtimeDiffuseGI", Access = AccessFlags.Read)]
        private RenderGraphTexture m_RealtimeDiffuseGI;

        [RenderGraphResource(Name = "LayerAux0", Access = AccessFlags.Read)]
        private RenderGraphTexture m_LayerAux0;

        [RenderGraphResource(Name = "LayerAux1", Access = AccessFlags.Read)]
        private RenderGraphTexture m_LayerAux1;

        [RenderGraphResource(Name = "Depth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DepthTexture;

        [RenderGraphResource(
            Name = "DirectionalShadowTexture",
            Access = AccessFlags.Read)]
        private RenderGraphTexture m_DirectionalShadowTexture;

        [RenderGraphResource(Name = "GTAOTexture", Access = AccessFlags.Read)]
        private RenderGraphTexture m_GTAOTexture;

        [RenderGraphResource(
            Name = "ScreenSpaceReflectionOutput",
            Access = AccessFlags.Read)]
        private RenderGraphTexture m_ScreenSpaceReflectionTexture;

        [RenderGraphResource(Name = "Color", Access = AccessFlags.Write, AttachmentIndex = 0)]
        private RenderGraphTexture m_ColorTexture;

        [RenderGraphResource(
            Name = "DeferredLightingDebug",
            Access = AccessFlags.Write,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphTexture m_DebugTexture;

        [RenderGraphResource(
            Name = "SubsurfaceDiffuse",
            Access = AccessFlags.Write,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphTexture m_SubsurfaceDiffuse;

        [RenderGraphResource(
            Name = "SkyIBLCubemap",
            Access = AccessFlags.Read)]
        private RenderGraphTexture m_SkyIBLCubemap;

        [RenderGraphResource(Name = "MaterialTileFeatureFlags", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_MaterialTileFeatureFlags;

        [RenderGraphResource(Name = "MaterialFeatureTileList", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_MaterialFeatureTileList;

        [RenderGraphResource(Name = "MaterialFeatureIndirectArgs", Access = AccessFlags.Read)]
        private RenderGraphBuffer m_MaterialFeatureIndirectArgs;

        [RenderGraphResource(
            Name = "DirectionalLights",
            Access = AccessFlags.Read)]
        private RenderGraphBuffer m_DirectionalLightBuffer;

        [RenderGraphResource(
            Name = "PunctualLights",
            Access = AccessFlags.Read)]
        private RenderGraphBuffer m_PunctualLightBuffer;

        [RenderGraphResource(
            Name = "AreaLights",
            Access = AccessFlags.Read)]
        private RenderGraphBuffer m_AreaLightBuffer;

        [RenderGraphResource(
            Name = "ReflectionProbes",
            Access = AccessFlags.Read)]
        private RenderGraphBuffer m_ReflectionProbeBuffer;

        [RenderGraphResource(
            Name = "LayeredOffset",
            Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LayeredOffsetBuffer;

        [RenderGraphResource(
            Name = "LayeredLightList",
            Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LayeredLightListBuffer;

        [RenderGraphResource(
            Name = "LogBaseBuffer",
            Access = AccessFlags.Read)]
        private RenderGraphBuffer m_LogBaseBuffer;


        private RenderGraphTexture m_SlabLutTexture;
        private readonly DeferredDebugViewPass m_DeferredDebugView = new();

        private ComputeShader m_DeferredLitCompute;
        private int m_ClearDeferredLitKernel = -1;
        private int m_ClearSdfScreenSourceKernel = -1;
        private readonly int[] m_SdfScreenSourceKernels = new int[DeferredVariantCount];
        private VividSdfScreenTraceData m_SdfScreenSource;
        private TextureHandle m_BentNormal;
        private TextureHandle m_RoughSpecular;
        private TextureHandle m_LumenReflections;
        private TextureHandle m_LumenDiffuseHistory;
        private TextureHandle m_LumenDiffuseCoverage;
        private TextureHandle m_SdfScreenSourceRadiance;
        private TextureHandle m_SdfScreenSourceGeometry;
        private TextureHandle m_SubstrateClosureBufferHandle;
        private bool m_HasSubstrateClosureBuffer;
        private readonly int[] m_DeferredLitVariantKernels = { -1, -1, -1, -1 };
        private int m_LightingWidth = 1;
        private int m_LightingHeight = 1;
        private int m_ClearDispatchGroupCountX = 1;
        private int m_ClearDispatchGroupCountY = 1;
        private int m_MaterialTileCount = 1;
        private int m_MaterialTileCountX = 1;
        private int m_DirectionalLightCount;
        private int m_PunctualLightCount;
        private int m_AreaLightCount;
        private int m_ReflectionProbeCount;
        private int m_MainDirectionalLightIndex = -1;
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
        private bool m_SupportsClusteredPunctualLights;
        private bool m_SupportsClusteredAreaLights;
        private bool m_SupportsClusteredReflectionProbes;
        private bool m_IsLogBaseBufferEnabled;
        private Vector4 m_ClusterZParams;
        private int m_LocalLightTotalCapacity;
        private GraphicsBuffer m_LocalLightShadingBuffer;
        private GraphicsBuffer m_NumCulledProbesGridBuffer;
        private GraphicsBuffer m_CulledProbeDataGridBuffer;
        private GraphicsBuffer m_FallbackLocalLightShadingBuffer;
        private GraphicsBuffer m_FallbackUintBuffer;
        private bool m_IsPassResourceLayoutDirty;
        private bool m_UseRealtimeDiffuseGI;
        private readonly RenderGraphTexture m_LocalDiffuseIrradiance;
        private readonly RenderGraphTexture m_LocalRealtimeDiffuseGI;
        private readonly RenderGraphTexture m_LocalLayerAux0;
        private readonly RenderGraphTexture m_LocalLayerAux1;
        private readonly RenderGraphTexture m_LocalDirectionalShadowTexture;
        private readonly RenderGraphTexture m_LocalGTAOTexture;
        private readonly RenderGraphTexture m_LocalScreenSpaceReflectionTexture;
        private readonly RenderGraphBuffer m_LocalDirectionalLightBuffer;
        private readonly RenderGraphBuffer m_LocalPunctualLightBuffer;
        private readonly RenderGraphBuffer m_LocalAreaLightBuffer;
        private readonly RenderGraphBuffer m_LocalReflectionProbeBuffer;
        private RenderGraphBuffer m_ResolvedReflectionProbeBuffer;
        private readonly RenderGraphBuffer m_LocalLayeredOffsetBuffer;
        private readonly RenderGraphBuffer m_LocalLayeredLightListBuffer;
        private readonly RenderGraphBuffer m_LocalLogBaseBuffer;
        private RenderGraphTexture m_FrameContextScreenSpaceReflectionTexture;
        private Color m_SkyTextureTint = Color.white;
        private Vector4 m_SkyTextureParams;
        private Matrix4x4 m_PixelCoordToViewDirWS = Matrix4x4.identity;

        public bool IsPassResourceLayoutDirty => m_IsPassResourceLayoutDirty;
        internal RenderGraphTexture SurfaceAlbedo => m_GBuffer0;
        internal RenderGraphTexture SurfaceNormal => m_GBuffer1;

        public DeferredLightingPass()
            : this(nameof(DeferredLightingPass))
        {
        }

        protected DeferredLightingPass(string profilerName)
        {
            profilingSampler = new ProfilingSampler(profilerName);

            m_GBuffer0 = RenderGraphTexture.CreateInput("GBuffer0", GraphicsFormat.R8G8B8A8_UNorm);
            m_GBuffer1 = RenderGraphTexture.CreateInput("GBuffer1", GraphicsFormat.A2B10G10R10_UNormPack32);
            m_GBuffer2 = RenderGraphTexture.CreateInput("GBuffer2", GraphicsFormat.R8G8B8A8_UNorm);
            m_GBuffer3 = RenderGraphTexture.CreateInput("GBuffer3", GraphicsFormat.B10G11R11_UFloatPack32);
            m_LocalDiffuseIrradiance = RenderGraphTexture.CreateInput(
                "DiffuseIrradiance",
                GraphicsFormat.B10G11R11_UFloatPack32);
            m_GBuffer4 = m_LocalDiffuseIrradiance;
            m_LocalRealtimeDiffuseGI = RenderGraphTexture.CreateInput("RealtimeDiffuseGI", GraphicsFormat.R16G16B16A16_SFloat);
            m_RealtimeDiffuseGI = m_LocalRealtimeDiffuseGI;
            m_LocalLayerAux0 = RenderGraphTexture.CreateInput(
                "LayerAux0",
                GraphicsFormat.R8G8B8A8_UNorm);
            m_LocalLayerAux0.desc.FilterMode = FilterMode.Point;
            m_LocalLayerAux0.desc.WrapMode = TextureWrapMode.Clamp;
            m_LayerAux0 = m_LocalLayerAux0;
            m_LocalLayerAux1 = RenderGraphTexture.CreateInput(
                "LayerAux1",
                GraphicsFormat.R8G8B8A8_UNorm);
            m_LocalLayerAux1.desc.FilterMode = FilterMode.Point;
            m_LocalLayerAux1.desc.WrapMode = TextureWrapMode.Clamp;
            m_LayerAux1 = m_LocalLayerAux1;
            m_DepthTexture = RenderGraphTexture.CreateInput("Depth", GraphicsFormat.None, DepthBits.Depth32);
            m_LocalDirectionalShadowTexture = RenderGraphTexture.CreateInput("DirectionalShadowTexture", GraphicsFormat.R16_SFloat);
            m_LocalDirectionalShadowTexture.desc.FilterMode = FilterMode.Point;
            m_LocalDirectionalShadowTexture.desc.WrapMode = TextureWrapMode.Clamp;
            m_DirectionalShadowTexture = m_LocalDirectionalShadowTexture;
            m_LocalGTAOTexture = RenderGraphTexture.CreateInput("GTAOTexture", GraphicsFormat.R8_UNorm);
            m_LocalGTAOTexture.desc.FilterMode = FilterMode.Point;
            m_LocalGTAOTexture.desc.WrapMode = TextureWrapMode.Clamp;
            m_GTAOTexture = m_LocalGTAOTexture;
            m_LocalScreenSpaceReflectionTexture = RenderGraphTexture.CreateInput(
                "ScreenSpaceReflectionOutput",
                GraphicsFormat.R16G16B16A16_SFloat);
            m_LocalScreenSpaceReflectionTexture.desc.FilterMode = FilterMode.Point;
            m_LocalScreenSpaceReflectionTexture.desc.WrapMode = TextureWrapMode.Clamp;
            m_ScreenSpaceReflectionTexture = m_LocalScreenSpaceReflectionTexture;
            // ClearDeferredLit / ClearDeferredLitSdfSource unconditionally overwrites every pixel of Color and Debug.
            m_ColorTexture = RenderGraphTexture.CreateOutput("Color", GraphicsFormat.R16G16B16A16_SFloat);
            m_ColorTexture.desc.EnableRandomWrite = true;
            m_ColorTexture.desc.ClearBuffer = false;
            m_ColorTexture.desc.ClearColor = Color.clear;
            m_DebugTexture = RenderGraphTexture.CreateOutput("DeferredLightingDebug", GraphicsFormat.R16G16B16A16_SFloat);
            m_DebugTexture.desc.EnableRandomWrite = true;
            m_DebugTexture.desc.ClearBuffer = false;
            m_DebugTexture.desc.ClearColor = Color.clear;
            m_DebugTexture.desc.FilterMode = FilterMode.Point;
            m_DebugTexture.desc.WrapMode = TextureWrapMode.Clamp;
            m_SubsurfaceDiffuse = RenderGraphTexture.CreateOutput("SubsurfaceDiffuse", GraphicsFormat.R16G16B16A16_SFloat);
            m_SubsurfaceDiffuse.desc.EnableRandomWrite = true;
            m_SubsurfaceDiffuse.desc.ClearBuffer = false;
            m_SubsurfaceDiffuse.desc.FilterMode = FilterMode.Point;
            m_SubsurfaceDiffuse.desc.WrapMode = TextureWrapMode.Clamp;
            m_SkyIBLCubemap = CreateSkyIBLCubemapTexture("SkyIBLCubemap");
            m_MaterialTileFeatureFlags = RenderGraphBuffer.CreateStructured("MaterialTileFeatureFlags", sizeof(uint));
            m_MaterialFeatureTileList = RenderGraphBuffer.CreateStructured("MaterialFeatureTileList", sizeof(uint));
            m_MaterialFeatureIndirectArgs = CreateIndirectArgsBuffer("MaterialFeatureIndirectArgs");
            m_LocalDirectionalLightBuffer = RenderGraphBuffer.CreateStructured("DirectionalLights", VividLightData.DirectionalLightData.Stride);
            m_LocalPunctualLightBuffer = RenderGraphBuffer.CreateStructured("PunctualLights", VividLightData.PunctualLightData.Stride);
            m_LocalAreaLightBuffer = RenderGraphBuffer.CreateStructured("AreaLights", VividLightData.AreaLightData.Stride);
            m_LocalReflectionProbeBuffer = RenderGraphBuffer.CreateStructured("ReflectionProbes", VividLightData.ReflectionProbeData.Stride);
            m_LocalLayeredOffsetBuffer = RenderGraphBuffer.CreateStructured("LayeredOffset", sizeof(uint) * 2);
            m_LocalLayeredLightListBuffer = RenderGraphBuffer.CreateStructured("LayeredLightList", sizeof(uint));
            m_LocalLogBaseBuffer = RenderGraphBuffer.CreateStructured("LogBaseBuffer", sizeof(float));
            m_DirectionalLightBuffer = m_LocalDirectionalLightBuffer;
            m_PunctualLightBuffer = m_LocalPunctualLightBuffer;
            m_AreaLightBuffer = m_LocalAreaLightBuffer;
            m_ReflectionProbeBuffer = m_LocalReflectionProbeBuffer;
            m_ResolvedReflectionProbeBuffer = m_LocalReflectionProbeBuffer;
            m_LayeredOffsetBuffer = m_LocalLayeredOffsetBuffer;
            m_LayeredLightListBuffer = m_LocalLayeredLightListBuffer;
            m_LogBaseBuffer = m_LocalLogBaseBuffer;
            m_SlabLutTexture = VividSlabLut.CreateGraphTexture();
        }

        public override void Create()
        {
            m_DeferredLitCompute = PipelineResourceManager.Get<VividRPCoreResources>()?.DeferredLitCompute;

            if (m_DeferredLitCompute == null)
            {
                Debug.LogWarning($"[VividRP] Could not find compute shader resource 'Shaders/Material/DeferredLit' for {nameof(DeferredLightingPass)}.");
                return;
            }

            m_ClearDeferredLitKernel = m_DeferredLitCompute.FindKernel(ClearDeferredLitKernelName);
            for (var i = 0; i < DeferredVariantCount; i++)
                m_DeferredLitVariantKernels[i] = m_DeferredLitCompute.FindKernel(DeferredLitVariantKernelNames[i]);
            const string clearScreenSource = "ClearDeferredLitSdfSource";
            if (m_DeferredLitCompute.HasKernel(clearScreenSource))
            {
                for (var i = 0; i < DeferredVariantCount; i++)
                    m_SdfScreenSourceKernels[i] = m_DeferredLitCompute.FindKernel(SdfScreenSourceKernelNames[i]);
                m_ClearSdfScreenSourceKernel = m_DeferredLitCompute.FindKernel(clearScreenSource);
            }

            m_DeferredDebugView.Create();
        }
        

        public override void Prepare(ContextContainer frameData)
        {
            m_UseRealtimeDiffuseGI = VividRenderPipelineAsset.GetActiveAsset()?.SupportProbeVolume != true;
            var cameraData = frameData.Get<VividCameraData>();
            var width = cameraData.actualWidth > 0 ? cameraData.actualWidth : cameraData.pixelWidth;
            var height = cameraData.actualHeight > 0 ? cameraData.actualHeight : cameraData.pixelHeight;

            if (width <= 0)
                width = Mathf.Max(1, Screen.width);

            if (height <= 0)
                height = Mathf.Max(1, Screen.height);

            m_LightingWidth = width;
            m_LightingHeight = height;
            m_ClearDispatchGroupCountX = Mathf.Max(1, (width + ClearThreadGroupSizeX - 1) / ClearThreadGroupSizeX);
            m_ClearDispatchGroupCountY = Mathf.Max(1, (height + ClearThreadGroupSizeY - 1) / ClearThreadGroupSizeY);
            m_MaterialTileCountX = m_ClearDispatchGroupCountX;
            m_MaterialTileCount = Mathf.Max(1, m_ClearDispatchGroupCountX * m_ClearDispatchGroupCountY);
            m_PixelCoordToViewDirWS = cameraData.GetPixelCoordToViewDirWSMatrix();

            PrepareScreenSpaceReflectionResource(frameData);
            if (FrameResourceTable.TryGet(frameData, out var frameResources))
            {
                frameResources.UseTextureSlotForPass(this, FrameResourceSlots.LumenBentNormal, AccessFlags.Read, out m_BentNormal);
                frameResources.UseTextureSlotForPass(this, FrameResourceSlots.LumenRoughSpecular, AccessFlags.Read, out m_RoughSpecular);
                frameResources.UseTextureSlotForPass(this, FrameResourceSlots.LumenSpecularReflection, AccessFlags.Read, out m_LumenReflections);
                frameResources.UseTextureSlotForPass(this, FrameResourceSlots.LumenDiffuseHistory, AccessFlags.Read, out m_LumenDiffuseHistory);
                frameResources.UseTextureSlotForPass(this, FrameResourceSlots.LumenDiffuseCoverage, AccessFlags.Read, out m_LumenDiffuseCoverage);
            }
            else
            {
                m_BentNormal = default;
                m_RoughSpecular = default;
                m_LumenReflections = default;
                m_LumenDiffuseHistory = default;
                m_LumenDiffuseCoverage = default;
            }
            m_SdfScreenSource = m_ClearSdfScreenSourceKernel >= 0 && frameData.Contains<VividSdfScreenTraceData>()
                ? frameData.Get<VividSdfScreenTraceData>() : null;
            m_SdfScreenSourceRadiance = CameraHistoryRenderGraphBridge.ImportForPass(this,
                m_SdfScreenSource?.radiance, 0, AccessFlags.Write);
            m_SdfScreenSourceGeometry = CameraHistoryRenderGraphBridge.ImportForPass(this,
                m_SdfScreenSource?.geometry, 0, AccessFlags.Write);
            m_HasSubstrateClosureBuffer = VividSubstrateMaterialFrameData.ImportClosureBufferOrDummyForPass(
                this,
                frameData,
                width,
                height,
                out m_SubstrateClosureBufferHandle);

            m_GBuffer0.Resize(width, height);
            m_GBuffer1.Resize(width, height);
            m_GBuffer2.Resize(width, height);
            m_GBuffer3.Resize(width, height);
            if (ReferenceEquals(m_GBuffer4, m_LocalDiffuseIrradiance))
                PassRecorder.ImportTexture(m_LocalDiffuseIrradiance, RenderGraphDummyTextures.Black2D);
            else
                m_GBuffer4.Resize(width, height);
            if (ReferenceEquals(m_RealtimeDiffuseGI, m_LocalRealtimeDiffuseGI))
                PassRecorder.ImportTexture(m_LocalRealtimeDiffuseGI, RenderGraphDummyTextures.Black2D);
            if (ReferenceEquals(m_LayerAux0, m_LocalLayerAux0))
                PassRecorder.ImportTexture(m_LocalLayerAux0, RenderGraphDummyTextures.Black2D);
            if (ReferenceEquals(m_LayerAux1, m_LocalLayerAux1))
                PassRecorder.ImportTexture(m_LocalLayerAux1, RenderGraphDummyTextures.Black2D);
            if (ReferenceEquals(m_DirectionalShadowTexture, m_LocalDirectionalShadowTexture))
                PassRecorder.ImportTexture(m_LocalDirectionalShadowTexture, RenderGraphDummyTextures.White2D);
            // LayerAux inputs are owned by the Resolve producer. Keep an
            // unbound local sentinel at 1x1 and never rewrite an override's
            // descriptor from the consumer pass.
            m_DepthTexture.Resize(width, height);
            if (ReferenceEquals(m_GTAOTexture, m_LocalGTAOTexture))
                PassRecorder.ImportTexture(m_LocalGTAOTexture, RenderGraphDummyTextures.White2D);
            else
                m_GTAOTexture.Resize(width, height);
            if (ReferenceEquals(m_ScreenSpaceReflectionTexture, m_LocalScreenSpaceReflectionTexture))
                PassRecorder.ImportTexture(m_LocalScreenSpaceReflectionTexture, RenderGraphDummyTextures.Black2D);
            else
                m_ScreenSpaceReflectionTexture.Resize(width, height);
            m_ColorTexture.Resize(width, height);
            m_DebugTexture.Resize(width, height);
            m_SubsurfaceDiffuse.Resize(width, height);
            PrepareClusteredLightingParameters(frameData);
            VirtualShadowMapPrototypeRuntime.LocalShadowResolver.PrepareForDeferredPass(
                this,
                VirtualShadowMapPrototypeRuntime.LocalLightGrid);
            PrepareSlabLutResource(frameData);
            PrepareSkyTextureState(frameData.GetOrCreate<VividSkyData>());
            m_DeferredDebugView.Prepare(this, frameData, cameraData, width, height);
        }

        public void RecordGraph(RenderGraphRecordingContext context)
        {
            context.RecordDefaultComputePass(this);
            if (m_DeferredDebugView.IsPrepared)
            {
                m_DeferredDebugView.RecordSubPass(
                    context,
                    m_ColorTexture,
                    m_DepthTexture,
                    m_GBuffer0,
                    m_GBuffer1,
                    m_GBuffer2,
                    m_GBuffer3,
                    m_GBuffer4,
                    m_MaterialTileFeatureFlags,
                    m_MaterialFeatureTileList,
                    m_MaterialFeatureIndirectArgs);
            }
        }

        public void ClearPassResourceLayoutDirty()
        {
            m_IsPassResourceLayoutDirty = false;
        }

        public override void Record(ComputePassContext context)
        {
            if (m_DeferredLitCompute == null
                || m_ClearDeferredLitKernel < 0
                || !HasValidDeferredLitVariantKernels())
            {
                return;
            }

            var cmd = context.cmd;
            var nativeCmd = context.cmd;
            bool writeScreenSource = m_SdfScreenSourceRadiance.IsValid() && m_SdfScreenSourceGeometry.IsValid();
            int clearKernel = writeScreenSource ? m_ClearSdfScreenSourceKernel : m_ClearDeferredLitKernel;
            var variantKernels = writeScreenSource ? m_SdfScreenSourceKernels : m_DeferredLitVariantKernels;

            using (new ProfilingScope(nativeCmd, profilingSampler))
            {
                BindSharedParameters(context, cmd, clearKernel);
                BindSkyTextureParameters(cmd, clearKernel);
                cmd.DispatchCompute(m_DeferredLitCompute, clearKernel, m_ClearDispatchGroupCountX, m_ClearDispatchGroupCountY, 1);

                for (var variant = 0; variant < DeferredVariantCount; variant++)
                {
                    var kernel = variantKernels[variant];
                    BindSharedParameters(context, cmd, kernel);
                    BindIndirectLightingParameters(context, cmd, kernel);
                    BindLightLoopParameters(cmd, kernel);
                    BindMaterialFeatureVariantParameters(cmd, kernel, variant);
                    DispatchMaterialFeatureVariant(cmd, kernel, variant);
                }
            }
            if (writeScreenSource)
            {
                m_SdfScreenSource.radiance.MarkWritten();
                m_SdfScreenSource.geometry.MarkWritten();
            }
        }

        public override void Dispose()
        {
            m_DeferredLitCompute = null;
            m_ClearDeferredLitKernel = -1;
            m_ClearSdfScreenSourceKernel = -1;
            m_SubstrateClosureBufferHandle = default;
            m_HasSubstrateClosureBuffer = false;
            ResetDeferredLitVariantKernels();
            m_ScreenSpaceReflectionTexture = m_LocalScreenSpaceReflectionTexture;
            m_FrameContextScreenSpaceReflectionTexture = null;
            m_SlabLutTexture?.ClearImportedHandle();
            m_IsPassResourceLayoutDirty = false;
            m_DirectionalLightCount = 0;
            m_PunctualLightCount = 0;
            m_AreaLightCount = 0;
            m_ReflectionProbeCount = 0;
            m_ResolvedReflectionProbeBuffer = m_LocalReflectionProbeBuffer;
            m_MainDirectionalLightIndex = -1;
            m_ClusterTileSize = LightGridPass.ClusterTileSize;
            m_ClusterSliceCount = LightGridPass.ClusterSliceCount;
            m_ClusterTileCountX = 1;
            m_ClusterTileCountY = 1;
            m_ClusterNearClip = 0.1f;
            m_ClusterFarClip = 1000.0f;
            m_ClusterIsOrthographic = 0;
            m_ClusterScale = 0.0f;
            m_ClusterBase = LightGridPass.ClusterLogBase;
            m_ClusterLog2SliceCount = LightGridPass.ClusterLog2SliceCount;
            m_SupportsClusteredPunctualLights = false;
            m_SupportsClusteredAreaLights = false;
            m_SupportsClusteredReflectionProbes = false;
            m_IsLogBaseBufferEnabled = false;
            m_ClusterZParams = Vector4.zero;
            m_LocalLightTotalCapacity = 0;
            m_LocalLightShadingBuffer = null;
            m_NumCulledProbesGridBuffer = null;
            m_CulledProbeDataGridBuffer = null;
            m_FallbackLocalLightShadingBuffer?.Dispose();
            m_FallbackLocalLightShadingBuffer = null;
            m_FallbackUintBuffer?.Dispose();
            m_FallbackUintBuffer = null;
            m_PixelCoordToViewDirWS = Matrix4x4.identity;
            m_DeferredDebugView.Dispose();
        }

        internal static Vector4 BuildSkyTextureParams(int maxMip, float intensityMultiplier, float rotation, bool enabled)
        {
            return new Vector4(
                Mathf.Max(intensityMultiplier, 0.0f),
                rotation,
                Mathf.Max(0, maxMip),
                enabled ? 1f : 0f);
        }

        private void BindSharedParameters(ComputePassContext context,ComputeCommandBuffer cmd, int kernel)
        {
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, GBuffer0Id, m_GBuffer0.innerHandle);
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, GBuffer1Id, m_GBuffer1.innerHandle);
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, GBuffer2Id, m_GBuffer2.innerHandle);
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, GBuffer3Id, m_GBuffer3.innerHandle);
            var rgDefaultResource = context.renderGraphContext.defaultResources;
            if (ReferenceEquals(m_GBuffer4, m_LocalDiffuseIrradiance)
                || m_GBuffer4 == null
                || !m_GBuffer4.innerHandle.IsValid())
            {
                cmd.SetComputeTextureParam(
                    m_DeferredLitCompute,
                    kernel,
                    DiffuseIrradianceId,
                    rgDefaultResource.blackTexture);
            }
            else
            {
                cmd.SetComputeTextureParam(
                    m_DeferredLitCompute,
                    kernel,
                    DiffuseIrradianceId,
                    m_GBuffer4.innerHandle);
            }
            BindOptionalTexture(
                context,
                cmd,
                kernel,
                LayerAux0Id,
                m_LayerAux0,
                m_LocalLayerAux0);
            BindOptionalTexture(
                context,
                cmd,
                kernel,
                LayerAux1Id,
                m_LayerAux1,
                m_LocalLayerAux1);
            bool bindSubstrate = m_HasSubstrateClosureBuffer && m_SubstrateClosureBufferHandle.IsValid();
            cmd.SetComputeIntParam(
                m_DeferredLitCompute,
                SubstrateClosureBufferEnabledId,
                bindSubstrate ? 1 : 0);
            if (m_SubstrateClosureBufferHandle.IsValid())
            {
                cmd.SetComputeTextureParam(
                    m_DeferredLitCompute,
                    kernel,
                    SubstrateClosureBufferId,
                    m_SubstrateClosureBufferHandle);
            }
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, DepthTextureId, m_DepthTexture.innerHandle);
            if (ReferenceEquals(m_DirectionalShadowTexture, m_LocalDirectionalShadowTexture)
                || m_DirectionalShadowTexture == null
                || !m_DirectionalShadowTexture.innerHandle.IsValid())
            {
                cmd.SetComputeTextureParam(
                    m_DeferredLitCompute,
                    kernel,
                    DirectionalShadowTextureId,
                    rgDefaultResource.whiteTexture);
            }
            else
            {
                cmd.SetComputeTextureParam(
                    m_DeferredLitCompute,
                    kernel,
                    DirectionalShadowTextureId,
                    m_DirectionalShadowTexture.innerHandle);
            }
            if (ReferenceEquals(m_GTAOTexture, m_LocalGTAOTexture)
                || m_GTAOTexture == null
                || !m_GTAOTexture.innerHandle.IsValid())
            {
                cmd.SetComputeTextureParam(
                    m_DeferredLitCompute,
                    kernel,
                    GTAOTextureId,
                    rgDefaultResource.whiteTexture);
            }
            else
            {
                cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, GTAOTextureId, m_GTAOTexture.innerHandle);
            }
            if (ReferenceEquals(m_ScreenSpaceReflectionTexture, m_LocalScreenSpaceReflectionTexture)
                || m_ScreenSpaceReflectionTexture == null
                || !m_ScreenSpaceReflectionTexture.innerHandle.IsValid())
            {
                cmd.SetComputeTextureParam(
                    m_DeferredLitCompute,
                    kernel,
                    ScreenSpaceReflectionTextureId,
                    rgDefaultResource.blackTexture);
                cmd.SetComputeIntParam(m_DeferredLitCompute, ScreenSpaceReflectionEnabledId, 0);
            }
            else
            {
                cmd.SetComputeTextureParam(
                    m_DeferredLitCompute,
                    kernel,
                    ScreenSpaceReflectionTextureId,
                    m_ScreenSpaceReflectionTexture.innerHandle);
                cmd.SetComputeIntParam(m_DeferredLitCompute, ScreenSpaceReflectionEnabledId, 1);
            }
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, LightingTextureId, m_ColorTexture.innerHandle);
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, LightingDebugTextureId, m_DebugTexture.innerHandle);
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, SubsurfaceDiffuseId, m_SubsurfaceDiffuse.innerHandle);
            cmd.SetComputeIntParam(
                m_DeferredLitCompute,
                SubsurfaceSplitEnabledId,
                SubsurfaceScatteringPass.ShouldSplitDeferredDiffuse ? 1 : 0);
            if (m_SdfScreenSourceRadiance.IsValid() && m_SdfScreenSourceGeometry.IsValid())
            {
                cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, SdfScreenSourceRadianceId, m_SdfScreenSourceRadiance);
                cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, SdfScreenSourceGeometryId, m_SdfScreenSourceGeometry);
            }
        }

        private void BindOptionalTexture(
            ComputePassContext context,
            ComputeCommandBuffer cmd,
            int kernel,
            int propertyId,
            RenderGraphTexture texture,
            RenderGraphTexture localTexture)
        {
            if (ReferenceEquals(texture, localTexture)
                || texture == null
                || !texture.innerHandle.IsValid())
            {
                cmd.SetComputeTextureParam(
                    m_DeferredLitCompute,
                    kernel,
                    propertyId,
                    context.renderGraphContext.defaultResources.blackTexture);
                return;
            }

            cmd.SetComputeTextureParam(
                m_DeferredLitCompute,
                kernel,
                propertyId,
                texture.innerHandle);
        }

        private void BindIndirectLightingParameters(ComputePassContext context, ComputeCommandBuffer cmd, int kernel)
        {
            var rgDefaultResource = context.renderGraphContext.defaultResources;
            context.TryGet<VividLumenIndirectDiffuseFrameData>(out var diffuse);
            bool hasRealtimeGI = HasRealtimeDiffuseGI(diffuse);
            bool directDiffuseHistory = hasRealtimeGI && ReferenceEquals(diffuse?.Output, m_RealtimeDiffuseGI)
                && m_LumenDiffuseHistory.IsValid() && diffuse.DiffuseHistoryOutput == m_LumenDiffuseHistory
                && m_LumenDiffuseCoverage.IsValid() && diffuse.DiffuseCoverageOutput == m_LumenDiffuseCoverage;
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, RealtimeDiffuseGIId,
                directDiffuseHistory ? m_LumenDiffuseHistory
                    : hasRealtimeGI ? m_RealtimeDiffuseGI.innerHandle : rgDefaultResource.blackTexture);
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, RealtimeDiffuseGICoverageId,
                directDiffuseHistory ? m_LumenDiffuseCoverage : rgDefaultResource.blackTexture);
            cmd.SetComputeIntParam(m_DeferredLitCompute, RealtimeDiffuseGIEnabledId,
                directDiffuseHistory ? (diffuse.DiffuseHistoryPreExposed ? 3 : 2) : (hasRealtimeGI ? 1 : 0));
            bool skyHandled = false;
            bool realtimeOnly = false;
            bool openPbrDiffuse = false;
            bool bentNormal = false;
            bool compositeBent = false;
            bool roughSpecular = false;
            bool roughSpecularPreExposed = false;
            bool lumenReflections = false;
            Vector4 lumenCombineParams = Vector4.zero;
            float lumenSmoothBias = 0f;
            if (hasRealtimeGI && ReferenceEquals(diffuse?.Output, m_RealtimeDiffuseGI))
            {
                bentNormal = m_BentNormal.IsValid() && diffuse.BentNormalOutput == m_BentNormal;
                compositeBent = bentNormal && diffuse.CompositeBentNormal;
                roughSpecular = m_RoughSpecular.IsValid() && diffuse.RoughSpecularOutput == m_RoughSpecular;
                roughSpecularPreExposed = roughSpecular && diffuse.RoughSpecularPreExposed;
                lumenReflections = m_LumenReflections.IsValid()
                    && diffuse.SpecularReflectionOutput == m_LumenReflections
                    && diffuse.SpecularReflectionCombineParams.w > 0.5f;
                if (lumenReflections)
                {
                    lumenCombineParams = diffuse.SpecularReflectionCombineParams;
                    lumenSmoothBias = diffuse.SpecularReflectionSmoothBias;
                }
                skyHandled = diffuse.SkyHandled;
                realtimeOnly = diffuse.RealtimeOnly;
                openPbrDiffuse = diffuse.OpenPbrSource?.MatchesOpenPbrReceiver(
                    m_DepthTexture, m_GBuffer0, m_GBuffer1, m_GBuffer4, m_LayerAux0, m_LayerAux1) == true;
            }
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, BentNormalId,
                bentNormal && !compositeBent ? m_BentNormal : rgDefaultResource.blackTexture);
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, PackedBentNormalId,
                compositeBent ? m_BentNormal : rgDefaultResource.blackTexture);
            cmd.SetComputeIntParam(m_DeferredLitCompute, BentNormalEnabledId, compositeBent ? 2 : bentNormal ? 1 : 0);
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, RealtimeRoughSpecularId,
                roughSpecular ? m_RoughSpecular : rgDefaultResource.blackTexture);
            cmd.SetComputeIntParam(m_DeferredLitCompute, RealtimeRoughSpecularEnabledId,
                roughSpecular ? (roughSpecularPreExposed ? 2 : 1) : 0);
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, RealtimeLumenReflectionsId,
                lumenReflections ? m_LumenReflections : rgDefaultResource.blackTexture);
            cmd.SetComputeIntParam(m_DeferredLitCompute, RealtimeLumenReflectionsEnabledId, lumenReflections ? 1 : 0);
            cmd.SetComputeFloatParam(m_DeferredLitCompute, LumenReflectionMaxRoughnessId, lumenCombineParams.x);
            cmd.SetComputeFloatParam(m_DeferredLitCompute, LumenReflectionMaxRoughnessFoliageId, lumenCombineParams.y);
            cmd.SetComputeFloatParam(m_DeferredLitCompute, LumenReflectionInvRoughnessFadeId, lumenCombineParams.z);
            cmd.SetComputeFloatParam(m_DeferredLitCompute, LumenReflectionSmoothBiasId, lumenSmoothBias);
            cmd.SetComputeIntParam(m_DeferredLitCompute, RealtimeDiffuseSkyHandledId, skyHandled ? 1 : 0);
            cmd.SetComputeIntParam(m_DeferredLitCompute, RealtimeDiffuseGIOnlyId, realtimeOnly ? 1 : 0);
            cmd.SetComputeIntParam(m_DeferredLitCompute, RealtimeOpenPbrDiffuseId, openPbrDiffuse ? 1 : 0);
            bool slabLutReady = m_SlabLutTexture != null && m_SlabLutTexture.innerHandle.IsValid();
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, VividSlabLut.TextureId,
                slabLutReady ? m_SlabLutTexture.innerHandle : rgDefaultResource.blackTexture);
            cmd.SetComputeIntParam(m_DeferredLitCompute, VividSlabLut.ReadyId, slabLutReady ? 1 : 0);
            BindSkyTextureParameters(cmd, kernel);
        }

        internal bool HasRealtimeDiffuseGI(VividLumenIndirectDiffuseFrameData diffuse)
        {
            // An allocated graph texture can exist even when SDF Gather skipped
            // producing it. Other graph inputs retain the normal texture contract.
            return m_UseRealtimeDiffuseGI && !ReferenceEquals(m_RealtimeDiffuseGI, m_LocalRealtimeDiffuseGI)
                && m_RealtimeDiffuseGI?.innerHandle.IsValid() == true
                && (!ReferenceEquals(diffuse?.DeclaredOutput, m_RealtimeDiffuseGI)
                    || ReferenceEquals(diffuse.Output, m_RealtimeDiffuseGI));
        }

        private void BindSkyTextureParameters(ComputeCommandBuffer cmd, int kernel)
        {
            cmd.SetComputeTextureParam(m_DeferredLitCompute, kernel, SkyTextureId, m_SkyIBLCubemap.innerHandle);
            cmd.SetComputeVectorParam(m_DeferredLitCompute, SkyTextureTintId, m_SkyTextureTint);
            cmd.SetComputeVectorParam(m_DeferredLitCompute, SkyTextureParamsId, m_SkyTextureParams);
            cmd.SetComputeMatrixParam(m_DeferredLitCompute, PixelCoordToViewDirWSId, m_PixelCoordToViewDirWS);
        }

        private void BindLightLoopParameters(ComputeCommandBuffer cmd, int kernel)
        {
            cmd.SetComputeIntParam(m_DeferredLitCompute, DirectionalLightCountId, m_DirectionalLightCount);
            cmd.SetComputeIntParam(m_DeferredLitCompute, MainDirectionalLightIndexId, m_MainDirectionalLightIndex);
            cmd.SetComputeIntParam(m_DeferredLitCompute, LocalLightTotalCapacityId, m_LocalLightTotalCapacity);
            cmd.SetComputeIntParam(m_DeferredLitCompute, ReflectionProbeCountId, m_ReflectionProbeCount);
            cmd.SetComputeIntParam(m_DeferredLitCompute, ClusteredPunctualLightGridEnabledId, m_SupportsClusteredPunctualLights ? 1 : 0);
            cmd.SetComputeIntParam(m_DeferredLitCompute, ClusteredAreaLightGridEnabledId, m_SupportsClusteredAreaLights ? 1 : 0);
            cmd.SetComputeIntParam(m_DeferredLitCompute, ClusteredReflectionProbeGridEnabledId, m_SupportsClusteredReflectionProbes ? 1 : 0);
            cmd.SetComputeIntParam(m_DeferredLitCompute, ClusterTileSizeId, m_ClusterTileSize);
            cmd.SetComputeIntParam(m_DeferredLitCompute, ClusterSliceCountId, m_ClusterSliceCount);
            cmd.SetComputeIntParam(m_DeferredLitCompute, ClusterTileCountXId, m_ClusterTileCountX);
            cmd.SetComputeIntParam(m_DeferredLitCompute, ClusterTileCountYId, m_ClusterTileCountY);
            cmd.SetComputeIntParam(m_DeferredLitCompute, ClusterIsOrthographicId, m_ClusterIsOrthographic);
            cmd.SetComputeFloatParam(m_DeferredLitCompute, ClusterNearClipId, m_ClusterNearClip);
            cmd.SetComputeFloatParam(m_DeferredLitCompute, ClusterFarClipId, m_ClusterFarClip);
            cmd.SetComputeFloatParam(m_DeferredLitCompute, ClusterScaleId, m_ClusterScale);
            cmd.SetComputeFloatParam(m_DeferredLitCompute, ClusterBaseId, m_ClusterBase);
            cmd.SetComputeFloatParam(m_DeferredLitCompute, NearPlaneId, m_ClusterNearClip);
            cmd.SetComputeFloatParam(m_DeferredLitCompute, FarPlaneId, m_ClusterFarClip);
            cmd.SetComputeIntParam(m_DeferredLitCompute, Log2NumClustersId, m_ClusterLog2SliceCount);
            cmd.SetComputeIntParam(m_DeferredLitCompute, IsLogBaseBufferEnabledId, m_IsLogBaseBufferEnabled ? 1 : 0);
            cmd.SetComputeIntParam(m_DeferredLitCompute, NumTileClusteredXId, m_ClusterTileCountX);
            cmd.SetComputeIntParam(m_DeferredLitCompute, NumTileClusteredYId, m_ClusterTileCountY);
            cmd.SetComputeVectorParam(m_DeferredLitCompute, LightGridZParamsId, m_ClusterZParams);

            EnsureFallbackBuffers();
            SetLightLoopBuffer(cmd, kernel, DirectionalLightsId, m_DirectionalLightBuffer);
            SetLightLoopBuffer(cmd, kernel, ReflectionProbesId, m_ResolvedReflectionProbeBuffer);
            SetLightLoopBuffer(cmd, kernel, NumCulledLightsGridId, m_LayeredOffsetBuffer);
            SetLightLoopBuffer(cmd, kernel, CulledLightDataGridId, m_LayeredLightListBuffer);
            cmd.SetComputeBufferParam(
                m_DeferredLitCompute,
                kernel,
                LocalLightShadingDataId,
                m_LocalLightShadingBuffer != null && m_LocalLightShadingBuffer.IsValid()
                    ? m_LocalLightShadingBuffer
                    : m_FallbackLocalLightShadingBuffer);
            cmd.SetComputeBufferParam(
                m_DeferredLitCompute,
                kernel,
                NumCulledProbesGridId,
                m_NumCulledProbesGridBuffer != null && m_NumCulledProbesGridBuffer.IsValid()
                    ? m_NumCulledProbesGridBuffer
                    : m_FallbackUintBuffer);
            cmd.SetComputeBufferParam(
                m_DeferredLitCompute,
                kernel,
                CulledProbeDataGridId,
                m_CulledProbeDataGridBuffer != null && m_CulledProbeDataGridBuffer.IsValid()
                    ? m_CulledProbeDataGridBuffer
                    : m_FallbackUintBuffer);
            VirtualShadowMapPrototypeRuntime.LocalShadowResolver.BindToDeferredPass(cmd, m_DeferredLitCompute, kernel);
        }

        private bool HasValidDeferredLitVariantKernels()
        {
            for (var i = 0; i < DeferredVariantCount; i++)
            {
                if (m_DeferredLitVariantKernels[i] < 0)
                    return false;
            }

            return true;
        }

        private void ResetDeferredLitVariantKernels()
        {
            for (var i = 0; i < DeferredVariantCount; i++)
                m_DeferredLitVariantKernels[i] = -1;
        }

        private void BindMaterialFeatureVariantParameters(ComputeCommandBuffer cmd, int kernel, int variant)
        {
            cmd.SetComputeBufferParam(
                m_DeferredLitCompute,
                kernel,
                MaterialTileFeatureFlagsId,
                m_MaterialTileFeatureFlags.innerHandle);
            cmd.SetComputeBufferParam(
                m_DeferredLitCompute,
                kernel,
                MaterialFeatureTileListId,
                m_MaterialFeatureTileList.innerHandle);
            cmd.SetComputeIntParam(m_DeferredLitCompute, MaterialTileCountXId, m_MaterialTileCountX);
            cmd.SetComputeIntParam(m_DeferredLitCompute, MaterialFeatureTileListOffsetId, variant * m_MaterialTileCount);
        }

        private void DispatchMaterialFeatureVariant(ComputeCommandBuffer cmd, int kernel, int variant)
        {
            var indirectArgsOffset = (uint)(variant * IndirectArgsElementCount * sizeof(uint));
            cmd.DispatchCompute(m_DeferredLitCompute, kernel, m_MaterialFeatureIndirectArgs, indirectArgsOffset);
        }

        private void PrepareClusteredLightingParameters(ContextContainer frameData)
        {
            var cameraData = frameData.GetOrCreate<VividCameraData>();
            var clusteredLightingData = frameData.GetOrCreate<VividClusteredLightingData>();
            var camera = cameraData.camera;

            m_ResolvedReflectionProbeBuffer = ResolveClusteredBuffer(
                m_ReflectionProbeBuffer,
                m_LocalReflectionProbeBuffer,
                clusteredLightingData.reflectionProbes);
            m_DirectionalLightCount = 0;
            m_PunctualLightCount = 0;
            m_AreaLightCount = 0;
            m_ReflectionProbeCount = 0;
            m_MainDirectionalLightIndex = -1;
            m_ClusterTileSize = LightGridPass.ClusterTileSize;
            m_ClusterSliceCount = LightGridPass.ClusterSliceCount;
            m_ClusterTileCountX = Mathf.Max(1, Mathf.CeilToInt(m_LightingWidth / (float)m_ClusterTileSize));
            m_ClusterTileCountY = Mathf.Max(1, Mathf.CeilToInt(m_LightingHeight / (float)m_ClusterTileSize));
            m_ClusterNearClip = Mathf.Max(camera != null ? camera.nearClipPlane : 0.1f, 0.01f);
            m_ClusterFarClip = Mathf.Max(camera != null ? camera.farClipPlane : 1000.0f, m_ClusterNearClip + 0.01f);
            m_ClusterIsOrthographic = camera != null && camera.orthographic ? 1 : 0;
            m_ClusterScale = 0.0f;
            m_ClusterBase = LightGridPass.ClusterLogBase;
            m_ClusterLog2SliceCount = LightGridPass.ClusterLog2SliceCount;
            m_SupportsClusteredPunctualLights = false;
            m_SupportsClusteredAreaLights = false;
            m_SupportsClusteredReflectionProbes = false;
            m_IsLogBaseBufferEnabled = false;
            m_ClusterZParams = LightGridPass.ComputeZParams(m_ClusterNearClip, m_ClusterFarClip, m_ClusterSliceCount);
            m_LocalLightTotalCapacity = 0;
            m_LocalLightShadingBuffer = null;
            m_NumCulledProbesGridBuffer = null;
            m_CulledProbeDataGridBuffer = null;

            if (!HasClusteredLightingData(clusteredLightingData))
                return;

            m_MainDirectionalLightIndex = clusteredLightingData.mainDirectionalLightIndex;
            m_ClusterTileSize = clusteredLightingData.clusterTileSize > 0
                ? clusteredLightingData.clusterTileSize
                : LightGridPass.ClusterTileSize;
            m_ClusterSliceCount = clusteredLightingData.clusterSliceCount > 0
                ? clusteredLightingData.clusterSliceCount
                : LightGridPass.ClusterSliceCount;
            m_ClusterTileCountX = clusteredLightingData.clusterTileCountX > 0
                ? clusteredLightingData.clusterTileCountX
                : Mathf.Max(1, Mathf.CeilToInt(m_LightingWidth / (float)Mathf.Max(m_ClusterTileSize, 1)));
            m_ClusterTileCountY = clusteredLightingData.clusterTileCountY > 0
                ? clusteredLightingData.clusterTileCountY
                : Mathf.Max(1, Mathf.CeilToInt(m_LightingHeight / (float)Mathf.Max(m_ClusterTileSize, 1)));
            m_ClusterNearClip = clusteredLightingData.clusterNearClip > 0.0f
                ? clusteredLightingData.clusterNearClip
                : m_ClusterNearClip;
            m_ClusterFarClip = clusteredLightingData.clusterFarClip > m_ClusterNearClip
                ? clusteredLightingData.clusterFarClip
                : Mathf.Max(m_ClusterNearClip + 0.01f, m_ClusterFarClip);
            m_ClusterIsOrthographic = clusteredLightingData.clusterIsOrthographic;
            m_ClusterScale = clusteredLightingData.clusterScale;
            m_ClusterBase = clusteredLightingData.clusterBase > 0.0f
                ? clusteredLightingData.clusterBase
                : LightGridPass.ClusterLogBase;
            m_ClusterLog2SliceCount = clusteredLightingData.clusterLog2SliceCount > 0
                ? clusteredLightingData.clusterLog2SliceCount
                : LightGridPass.ClusterLog2SliceCount;
            m_ClusterZParams = clusteredLightingData.clusterZParams.z > 0.0f
                ? clusteredLightingData.clusterZParams
                : LightGridPass.ComputeZParams(m_ClusterNearClip, m_ClusterFarClip, m_ClusterSliceCount);
            m_LocalLightTotalCapacity = Mathf.Max(0, clusteredLightingData.localLightTotalCapacity);
            m_LocalLightShadingBuffer = clusteredLightingData.localLightShadingData;
            m_NumCulledProbesGridBuffer = clusteredLightingData.numCulledProbesGrid;
            m_CulledProbeDataGridBuffer = clusteredLightingData.culledProbeDataGrid;

            if (PassRecorder.IsPassTextureImportActive)
            {
                if (m_LocalLightShadingBuffer != null && m_LocalLightShadingBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, m_LocalLightShadingBuffer, AccessFlags.Read);
                if (m_NumCulledProbesGridBuffer != null && m_NumCulledProbesGridBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, m_NumCulledProbesGridBuffer, AccessFlags.Read);
                if (m_CulledProbeDataGridBuffer != null && m_CulledProbeDataGridBuffer.IsValid())
                    PassRecorder.ImportBufferForPass(this, m_CulledProbeDataGridBuffer, AccessFlags.Read);
            }

            if (HasBoundDirectionalLightBuffer())
                m_DirectionalLightCount = Mathf.Max(0, clusteredLightingData.directionalLightCount);
            else
                m_MainDirectionalLightIndex = -1;

            var supportsClusteredFiniteLights = clusteredLightingData.supportsClusteredPunctualLights;
            m_SupportsClusteredPunctualLights = supportsClusteredFiniteLights
                && clusteredLightingData.punctualLightCount > 0
                && HasBoundPunctualLightResources();
            m_PunctualLightCount = m_SupportsClusteredPunctualLights
                ? Mathf.Max(0, clusteredLightingData.punctualLightCount)
                : 0;
            m_SupportsClusteredAreaLights = supportsClusteredFiniteLights
                && clusteredLightingData.areaLightCount > 0
                && HasBoundAreaLightResources();
            m_AreaLightCount = m_SupportsClusteredAreaLights
                ? Mathf.Max(0, clusteredLightingData.areaLightCount)
                : 0;
            m_SupportsClusteredReflectionProbes = supportsClusteredFiniteLights
                && clusteredLightingData.reflectionProbeCount > 0
                && HasBoundReflectionProbeResources();
            m_ReflectionProbeCount = m_SupportsClusteredReflectionProbes
                ? Mathf.Max(0, clusteredLightingData.reflectionProbeCount)
                : 0;
            m_IsLogBaseBufferEnabled = false;
        }

        private bool HasBoundDirectionalLightBuffer()
        {
            return !ReferenceEquals(m_DirectionalLightBuffer, m_LocalDirectionalLightBuffer);
        }

        private bool HasBoundPunctualLightResources()
        {
            return m_LocalLightShadingBuffer != null
                && m_LocalLightShadingBuffer.IsValid()
                && !ReferenceEquals(m_LayeredOffsetBuffer, m_LocalLayeredOffsetBuffer)
                && !ReferenceEquals(m_LayeredLightListBuffer, m_LocalLayeredLightListBuffer);
        }

        private bool HasBoundAreaLightResources()
        {
            return m_LocalLightShadingBuffer != null
                && m_LocalLightShadingBuffer.IsValid()
                && !ReferenceEquals(m_LayeredOffsetBuffer, m_LocalLayeredOffsetBuffer)
                && !ReferenceEquals(m_LayeredLightListBuffer, m_LocalLayeredLightListBuffer);
        }

        private bool HasBoundReflectionProbeResources()
        {
            return !ReferenceEquals(m_ResolvedReflectionProbeBuffer, m_LocalReflectionProbeBuffer)
                && m_NumCulledProbesGridBuffer != null
                && m_NumCulledProbesGridBuffer.IsValid()
                && m_CulledProbeDataGridBuffer != null
                && m_CulledProbeDataGridBuffer.IsValid();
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

        private static bool HasClusteredLightingData(VividClusteredLightingData clusteredLightingData)
        {
            return clusteredLightingData != null
                && (clusteredLightingData.directionalLights != null
                    || clusteredLightingData.localLightShadingData != null
                    || clusteredLightingData.punctualLights != null
                    || clusteredLightingData.areaLights != null
                    || clusteredLightingData.reflectionProbes != null
                    || clusteredLightingData.clusterTileSize > 0
                    || clusteredLightingData.clusterSliceCount > 0
                    || clusteredLightingData.reflectionProbeCount > 0
                    || clusteredLightingData.areaLightCount > 0);
        }

        private static RenderGraphBuffer ResolveClusteredBuffer(
            RenderGraphBuffer graphBuffer,
            RenderGraphBuffer localFallback,
            RenderGraphBuffer frameBuffer)
        {
            if (graphBuffer != null && !ReferenceEquals(graphBuffer, localFallback))
                return graphBuffer;

            return frameBuffer ?? localFallback;
        }

        private void SetLightLoopBuffer(ComputeCommandBuffer cmd, int kernel, int propertyId, RenderGraphBuffer buffer)
        {
            if (buffer == null || !buffer.innerHandle.IsValid())
                return;

            cmd.SetComputeBufferParam(m_DeferredLitCompute, kernel, propertyId, buffer.innerHandle);
        }

        private void PrepareScreenSpaceReflectionResource(ContextContainer frameData)
        {
            if (!ReferenceEquals(m_ScreenSpaceReflectionTexture, m_LocalScreenSpaceReflectionTexture)
                && !ReferenceEquals(m_ScreenSpaceReflectionTexture, m_FrameContextScreenSpaceReflectionTexture))
            {
                return;
            }

            var resolvedTexture = m_LocalScreenSpaceReflectionTexture;
            if (frameData != null && frameData.Contains<VividScreenSpaceReflectionData>())
            {
                var ssrData = frameData.Get<VividScreenSpaceReflectionData>();
                if (ssrData?.hasValidTexture == true && ssrData.reflectionTexture != null)
                    resolvedTexture = ssrData.reflectionTexture;
            }

            if (ReferenceEquals(m_ScreenSpaceReflectionTexture, resolvedTexture))
                return;

            m_ScreenSpaceReflectionTexture = resolvedTexture;
            m_FrameContextScreenSpaceReflectionTexture = ReferenceEquals(resolvedTexture, m_LocalScreenSpaceReflectionTexture)
                ? null
                : resolvedTexture;
            m_IsPassResourceLayoutDirty = true;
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
                    Name = name
                }
            };
        }

        private static RenderGraphBuffer CreateIndirectArgsBuffer(string name)
        {
            return new RenderGraphBuffer
            {
                desc = new RenderGraphBufferDesc
                {
                    Count = DeferredVariantCount * IndirectArgsElementCount,
                    Stride = sizeof(uint),
                    Target = GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.IndirectArguments,
                    Name = name
                }
            };
        }

        private void PrepareSlabLutResource(ContextContainer frameData)
        {
            m_SlabLutTexture.ClearImportedHandle();
            if (!PassRecorder.IsPassTextureImportActive
                || frameData == null || !frameData.Contains<VividPreIntegratedFGDData>())
                return;

            // The shared subsystem still owns the Slab LUT. Legacy FGD validity
            // does not gate the native deferred evaluator.
            RTHandle source = frameData.Get<VividPreIntegratedFGDData>().slabLutTexture;
            if (source == null)
                return;
            var handle = Import(source);
            if (handle.IsValid())
                m_SlabLutTexture.SetImportedHandle(handle);
        }

        private void PrepareSkyTextureState(VividSkyData skyData)
        {
            var hasActiveSky = skyData != null && skyData.activeSkyType != SkyType.None;
            var skyMaxMip = hasActiveSky ? SkyManager.GetSpecularCubemapMaxMip(skyData) : 0;

            SkyManager.ImportSpecularCubemap(m_SkyIBLCubemap, skyData);

            m_SkyTextureTint = hasActiveSky ? skyData.tint : Color.white;
            var skyIntensityMultiplier = hasActiveSky ? skyData.exposure : 1.0f;
            var skyRotation = hasActiveSky ? skyData.rotation : 0.0f;
            m_SkyTextureParams = BuildSkyTextureParams(skyMaxMip, skyIntensityMultiplier, skyRotation, hasActiveSky);
        }
    }
}
