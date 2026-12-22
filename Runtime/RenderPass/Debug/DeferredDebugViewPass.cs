using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.GPUDriven;
using VividRP.Runtime.GPUDriven.VirtualTexture;

namespace VividRP.Runtime.RenderPass.Core
{
    public enum ReGIRDebugVisualizationMode
    {
        None = 0,
        Cells = 1,
        ReservoirOccupancy = 2,
        ReservoirWeight = 3,
    }

    internal sealed class VividReGIRFrameData : ContextItem
    {
        internal RenderGraphBuffer Parameters;
        internal RenderGraphBuffer Reservoirs;

        public override void Reset()
        {
            Parameters = null;
            Reservoirs = null;
        }
    }

    /// <summary>
    /// On-demand deferred diagnostic producer owned by <see cref="DeferredLightingPass"/>.
    /// Produces Material (GBuffer), Lighting &amp; Cluster, Virtual Texture, and ReGIR debug views
    /// into <see cref="FrameResourceSlots.DebugViewOutput"/> without editing RenderGraph assets.
    /// Zero allocations and zero RenderGraph sub-passes when no deferred debug category is active.
    /// </summary>
    internal sealed class DeferredDebugViewPass
    {
        internal const string VirtualTextureVisualizationShaderName = "Hidden/VividRP/VirtualTextureVisualization";
        internal const string ReGIRDebugShaderName = "Hidden/VividRP/ReGIRDebug";
        private const int MaterialFeatureTileSize = 8;
        private const int BigTileMaxLightCount = 511;
        private const int ClusterDebugPassIndex = 0;
        private const int MaterialFeatureVariantsOverlayPassIndex = 1;

        private static readonly ProfilingSampler s_MaterialSampler = new("DeferredDebug.Material");
        private static readonly ProfilingSampler s_ClusterSampler = new("DeferredDebug.Cluster");
        private static readonly ProfilingSampler s_VirtualTextureSampler = new("DeferredDebug.VirtualTexture");
        private static readonly ProfilingSampler s_ReGIRSampler = new("DeferredDebug.ReGIR");

        // MaterialDebug IDs
        private static readonly int s_SourceTextureId = Shader.PropertyToID("_SourceTexture");
        private static readonly int s_CameraDepthTextureId = Shader.PropertyToID("_CameraDepthTexture");
        private static readonly int s_GBuffer0Id = Shader.PropertyToID("_GBuffer0");
        private static readonly int s_GBuffer1Id = Shader.PropertyToID("_GBuffer1");
        private static readonly int s_GBuffer2Id = Shader.PropertyToID("_GBuffer2");
        private static readonly int s_GBuffer3Id = Shader.PropertyToID("_GBuffer3");
        private static readonly int s_DiffuseIrradianceId = Shader.PropertyToID("_DiffuseIrradiance");
        private static readonly int s_VisibilityBufferId = Shader.PropertyToID("_VisibilityBuffer");
        private static readonly int s_SourceTextureScaleBiasId = Shader.PropertyToID("_SourceTextureScaleBias");
        private static readonly int s_CameraDepthTextureScaleBiasId = Shader.PropertyToID("_CameraDepthTextureScaleBias");
        private static readonly int s_GBuffer0ScaleBiasId = Shader.PropertyToID("_GBuffer0ScaleBias");
        private static readonly int s_GBuffer1ScaleBiasId = Shader.PropertyToID("_GBuffer1ScaleBias");
        private static readonly int s_GBuffer2ScaleBiasId = Shader.PropertyToID("_GBuffer2ScaleBias");
        private static readonly int s_GBuffer3ScaleBiasId = Shader.PropertyToID("_GBuffer3ScaleBias");
        private static readonly int s_DiffuseIrradianceScaleBiasId = Shader.PropertyToID("_DiffuseIrradianceScaleBias");
        private static readonly int s_VisibilityBufferScaleBiasId = Shader.PropertyToID("_VisibilityBufferScaleBias");
        private static readonly int s_MaterialDebugModeId = Shader.PropertyToID("_MaterialDebugMode");
        private static readonly int s_MaterialDebugExposureId = Shader.PropertyToID("_MaterialDebugExposure");
        private static readonly int s_MaterialTileFeatureFlagsId = Shader.PropertyToID("_MaterialTileFeatureFlags");
        private static readonly int s_MaterialFeatureTileListId = Shader.PropertyToID("_MaterialFeatureTileList");
        private static readonly int s_MaterialFeatureIndirectArgsId = Shader.PropertyToID("_MaterialFeatureIndirectArgs");
        private static readonly int s_MaterialTileCountId = Shader.PropertyToID("_MaterialTileCount");
        private static readonly int s_MaterialTileCountXId = Shader.PropertyToID("_MaterialTileCountX");
        private static readonly int s_MaterialTileCountYId = Shader.PropertyToID("_MaterialTileCountY");
        private static readonly int s_MaterialFeatureDebugAvailableId = Shader.PropertyToID("_MaterialFeatureDebugAvailable");
        private static readonly int s_MaterialFeatureDebugScreenSizeId = Shader.PropertyToID("_MaterialFeatureDebugScreenSize");

        // ClusterDebug IDs
        private static readonly int s_TileClusterDebugId = Shader.PropertyToID("_TileClusterDebug");
        private static readonly int s_ViewTilesFlagsId = Shader.PropertyToID("_ViewTilesFlags");
        private static readonly int s_MaterialFeatureDebugId = Shader.PropertyToID("_MaterialFeatureDebug");
        private static readonly int s_ClusterDebugModeId = Shader.PropertyToID("_ClusterDebugMode");
        private static readonly int s_ClusterDebugDistanceId = Shader.PropertyToID("_ClusterDebugDistance");
        private static readonly int s_ClusterDebugLightViewportSizeId = Shader.PropertyToID("_ClusterDebugLightViewportSize");
        private static readonly int s_ClusterDebugMaxLightCountId = Shader.PropertyToID("_ClusterDebugMaxLightCount");
        private static readonly int s_LocalLightShadingDataId = Shader.PropertyToID("_VividLocalLightShadingData");
        private static readonly int s_LocalLightTotalCapacityId = Shader.PropertyToID("_VividLocalLightTotalCapacity");
        private static readonly int s_DecalDataId = Shader.PropertyToID("_DecalData");
        private static readonly int s_BigTileLightListId = Shader.PropertyToID("g_vBigTileLightList");
        private static readonly int s_BigTileLightListEnabledId = Shader.PropertyToID("_BigTileLightListEnabled");
        private static readonly int s_PunctualLightCountId = Shader.PropertyToID("_PunctualLightCount");
        private static readonly int s_AreaLightCountId = Shader.PropertyToID("_AreaLightCount");
        private static readonly int s_ReflectionProbeCountId = Shader.PropertyToID("_ReflectionProbeCount");
        private static readonly int s_DecalCountId = Shader.PropertyToID("_DecalCount");
        private static readonly int s_ClusteredPunctualLightGridEnabledId = Shader.PropertyToID("_ClusteredPunctualLightGridEnabled");
        private static readonly int s_ClusteredAreaLightGridEnabledId = Shader.PropertyToID("_ClusteredAreaLightGridEnabled");
        private static readonly int s_ClusteredReflectionProbeGridEnabledId = Shader.PropertyToID("_ClusteredReflectionProbeGridEnabled");
        private static readonly int s_ClusteredDecalGridEnabledId = Shader.PropertyToID("_ClusteredDecalGridEnabled");
        private static readonly int s_NumCulledLightsGridId = Shader.PropertyToID("_NumCulledLightsGrid");
        private static readonly int s_CulledLightDataGridId = Shader.PropertyToID("_CulledLightDataGrid");
        private static readonly int s_NumCulledProbesGridId = Shader.PropertyToID("_NumCulledProbesGrid");
        private static readonly int s_CulledProbeDataGridId = Shader.PropertyToID("_CulledProbeDataGrid");
        private static readonly int s_LightGridZParamsId = Shader.PropertyToID("_LightGridZParams");
        private static readonly int s_ClusterScaleId = Shader.PropertyToID("g_fClustScale");
        private static readonly int s_ClusterBaseId = Shader.PropertyToID("g_fClustBase");
        private static readonly int s_NearPlaneId = Shader.PropertyToID("g_fNearPlane");
        private static readonly int s_FarPlaneId = Shader.PropertyToID("g_fFarPlane");
        private static readonly int s_Log2NumClustersId = Shader.PropertyToID("g_iLog2NumClusters");
        private static readonly int s_IsLogBaseBufferEnabledId = Shader.PropertyToID("g_isLogBaseBufferEnabled");
        private static readonly int s_NumTileClusteredXId = Shader.PropertyToID("_NumTileClusteredX");
        private static readonly int s_NumTileClusteredYId = Shader.PropertyToID("_NumTileClusteredY");
        private static readonly int s_NumTileBigTileXId = Shader.PropertyToID("_NumTileBigTileX");
        private static readonly int s_NumTileBigTileYId = Shader.PropertyToID("_NumTileBigTileY");
        private static readonly int s_ClusterTileSizeId = Shader.PropertyToID("_ClusterTileSize");
        private static readonly int s_BigTileSizeId = Shader.PropertyToID("_BigTileSize");
        private static readonly int s_ClusterSliceCountId = Shader.PropertyToID("_ClusterSliceCount");
        private static readonly int s_ClusterTileCountXId = Shader.PropertyToID("_ClusterTileCountX");
        private static readonly int s_ClusterTileCountYId = Shader.PropertyToID("_ClusterTileCountY");
        private static readonly int s_ClusterNearClipId = Shader.PropertyToID("_ClusterNearClip");
        private static readonly int s_ClusterFarClipId = Shader.PropertyToID("_ClusterFarClip");
        private static readonly int s_ClusterIsOrthographicId = Shader.PropertyToID("_ClusterIsOrthographic");

        // VirtualTextureVisualization IDs
        private static readonly int s_DepthTextureId = Shader.PropertyToID("_DepthTexture");
        private static readonly int s_DepthTextureScaleBiasId = Shader.PropertyToID("_DepthTextureScaleBias");
        private static readonly int s_VTVisualizationModeId = Shader.PropertyToID("_VTVisualizationMode");
        private static readonly int s_VTVisualizationLayerId = Shader.PropertyToID("_VTVisualizationLayer");
        private static readonly int s_VTVisualizationAvailableId = Shader.PropertyToID("_VTVisualizationAvailable");
        private static readonly int s_VTVisualizationSpaceId = Shader.PropertyToID("_VTVisualizationSpaceId");
        private static readonly int s_VTVisualizationWorldPageSizeId = Shader.PropertyToID("_VTVisualizationWorldPageSize");
        private static readonly int s_TerrainRVTVisualizationModeId = Shader.PropertyToID("_TerrainRVTVisualizationMode");

        // ReGIRDebug IDs
        private static readonly int s_ReGIRParametersId = Shader.PropertyToID("_ReGIRParameters");
        private static readonly int s_ReGIRReservoirsId = Shader.PropertyToID("_ReGIRReservoirs");
        private static readonly int s_ReGIRDebugModeId = Shader.PropertyToID("_ReGIRDebugMode");
        private static readonly int s_ReGIRDebugOpacityId = Shader.PropertyToID("_ReGIRDebugOpacity");
        private static readonly int s_ReGIRDebugViewportSizeId = Shader.PropertyToID("_ReGIRDebugViewportSize");

        private sealed class DeferredDebugPassData
        {
            public DeferredDebugViewPass Owner;
            public DebugViewCategory Category;
            public TextureHandle Output;
            public TextureHandle Color;
            public TextureHandle Depth;
            public TextureHandle GBuffer0;
            public TextureHandle GBuffer1;
            public TextureHandle GBuffer2;
            public TextureHandle GBuffer3;
            public TextureHandle GBuffer4;
            public TextureHandle VisibilityBuffer;
            public BufferHandle MaterialTileFeatureFlags;
            public BufferHandle MaterialFeatureTileList;
            public BufferHandle MaterialFeatureIndirectArgs;
            public BufferHandle ReGIRParameters;
            public BufferHandle ReGIRReservoirs;
            public VividDebugViewFrameData DebugFrame;
        }

        private static readonly BaseRenderFunc<DeferredDebugPassData, UnsafeGraphContext> s_ExecuteFunc = ExecuteSubPass;

        private readonly RenderGraphTexture m_HdrOutputDesc = CreateTarget("Deferred Debug View (HDR)", GraphicsFormat.R16G16B16A16_SFloat);
        private readonly RenderGraphTexture m_LdrOutputDesc = CreateTarget("Deferred Debug View", GraphicsFormat.R8G8B8A8_UNorm);
        private readonly MaterialPropertyBlock m_PropertyBlock = new();
        private readonly float[] m_VTSpaceParams = new float[VirtualTextureSpaceShaderParams.IntCount];
        private readonly float[] m_VTMipOffsets = new float[VirtualTextureFeedbackProcessor.MaxMipCount];
        private readonly Vector4[] m_VTLayerFallbacks = new Vector4[VTStackDesc.MaxLayerCount];

        private Material m_MaterialDebugMaterial;
        private Material m_ClusterDebugMaterial;
        private Material m_VTDebugMaterial;
        private Material m_ReGIRDebugMaterial;

        private DebugViewCategory m_ActiveCategory;
        private TextureHandle m_OutputHandle;
        private int m_Width;
        private int m_Height;
        private VividClusteredLightingData m_ClusteredLightingData;
        private VividVirtualTextureFrameData m_VirtualTextureFrameData;
        private RenderGraphTexture m_VisibilityBuffer;
        private RenderGraphBuffer m_ReGIRParameters;
        private RenderGraphBuffer m_ReGIRReservoirs;

        internal bool IsPrepared => m_ActiveCategory != DebugViewCategory.None && m_OutputHandle.IsValid();

        internal static string ModeDescription(VividRenderingDebugSettingsData data)
        {
            if (data == null)
                return string.Empty;

            return data.debugViewCategory switch
            {
                DebugViewCategory.Material => MaterialModeDescription(data.EffectiveMaterialDebugMode),
                DebugViewCategory.Cluster => ClusterModeDescription(data.EffectiveClusterDebugMode),
                DebugViewCategory.VirtualTexture => VTModeDescription(data),
                DebugViewCategory.ReGIR => ReGIRModeDescription(data.EffectiveReGIRDebugMode),
                _ => string.Empty,
            };
        }

        internal void Create()
        {
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            m_MaterialDebugMaterial = CreateOptionalMaterial(
                resources?.MaterialDebugShader ?? Shader.Find(MaterialDebugPass.MaterialDebugShaderName));
            m_ClusterDebugMaterial = CreateOptionalMaterial(
                resources?.ClusterDebugShader ?? Shader.Find(ClusterDebugPass.ClusterDebugShaderName));
            m_VTDebugMaterial = CreateOptionalMaterial(
                Shader.Find(VirtualTextureVisualizationShaderName));
            m_ReGIRDebugMaterial = CreateOptionalMaterial(
                resources?.ReGIRDebugShader ?? Shader.Find(ReGIRDebugShaderName));
        }

        internal void Prepare(
            IRenderPass owner,
            ContextContainer frameData,
            VividCameraData cameraData,
            int width,
            int height)
        {
            m_ActiveCategory = DebugViewCategory.None;
            m_OutputHandle = default;
            m_ClusteredLightingData = null;
            m_VirtualTextureFrameData = null;
            m_VisibilityBuffer = null;
            m_ReGIRParameters = null;
            m_ReGIRReservoirs = null;

            var settings = VividRenderingDebugDisplaySettings.Data;
            if (settings == null
                || !PassRecorder.HasActiveRenderGraph
                || DebugPassCameraUtility.ShouldSkipExecution(cameraData))
            {
                return;
            }

            DebugViewCategory activeCategory = ResolveActiveDeferredCategory(settings);
            if (activeCategory == DebugViewCategory.None)
                return;

            if (!HasMaterialForCategory(activeCategory))
                return;

            m_Width = Mathf.Max(1, width);
            m_Height = Mathf.Max(1, height);

            bool useHdr = activeCategory == DebugViewCategory.Material;
            RenderGraphTexture targetDesc = useHdr ? m_HdrOutputDesc : m_LdrOutputDesc;
            targetDesc.Resize(m_Width, m_Height);
            TextureDesc outputTextureDesc = targetDesc.desc;
            var handle = FrameResourceTable.GetOrCreate(frameData).CreateAndPublishTextureForPass(
                owner,
                FrameResourceSlots.DebugViewOutput,
                in outputTextureDesc,
                AccessFlags.Write);
            if (!handle.IsValid())
                return;

            m_ActiveCategory = activeCategory;
            m_OutputHandle = handle;

            var debugFrame = frameData.GetOrCreate<VividDebugViewFrameData>();
            debugFrame.Category = activeCategory;
            debugFrame.Output = handle;
            debugFrame.IsOverview = false;
            debugFrame.Produced = false;

            if (activeCategory == DebugViewCategory.Material)
            {
                if (frameData.Contains<VividSdfReceiverFrameData>())
                    m_VisibilityBuffer = frameData.Get<VividSdfReceiverFrameData>().Visibility;
            }
            else if (activeCategory == DebugViewCategory.Cluster)
            {
                m_ClusteredLightingData = frameData.GetOrCreate<VividClusteredLightingData>();
            }
            else if (activeCategory == DebugViewCategory.VirtualTexture)
            {
                m_VirtualTextureFrameData = frameData.GetOrCreate<VividVirtualTextureFrameData>();
                VirtualTextureSystem.RegisterPageTableReadDependencies(owner, m_VirtualTextureFrameData);
            }
            else if (activeCategory == DebugViewCategory.ReGIR)
            {
                if (frameData.Contains<VividReGIRFrameData>())
                {
                    var regir = frameData.Get<VividReGIRFrameData>();
                    m_ReGIRParameters = regir.Parameters;
                    m_ReGIRReservoirs = regir.Reservoirs;
                }
            }
        }

        internal void RecordSubPass(
            RenderGraphRecordingContext context,
            RenderGraphTexture colorTexture,
            RenderGraphTexture depthTexture,
            RenderGraphTexture gBuffer0,
            RenderGraphTexture gBuffer1,
            RenderGraphTexture gBuffer2,
            RenderGraphTexture gBuffer3,
            RenderGraphTexture gBuffer4,
            RenderGraphBuffer materialTileFeatureFlags,
            RenderGraphBuffer materialFeatureTileList,
            RenderGraphBuffer materialFeatureIndirectArgs)
        {
            if (!IsPrepared || context.RenderGraph == null || context.FrameData == null)
                return;

            if (!context.FrameData.Contains<VividDebugViewFrameData>())
                return;

            var debugFrame = context.FrameData.Get<VividDebugViewFrameData>();
            if (debugFrame.Category != m_ActiveCategory || !debugFrame.Output.IsValid())
                return;

            string passName = m_ActiveCategory switch
            {
                DebugViewCategory.Material => "DeferredDebug.Material",
                DebugViewCategory.Cluster => "DeferredDebug.Cluster",
                DebugViewCategory.VirtualTexture => "DeferredDebug.VirtualTexture",
                DebugViewCategory.ReGIR => "DeferredDebug.ReGIR",
                _ => "DeferredDebug",
            };

            using var builder = context.RenderGraph.AddUnsafePass<DeferredDebugPassData>(passName, out var passData);
            passData.Owner = this;
            passData.Category = m_ActiveCategory;
            passData.Output = debugFrame.Output;
            passData.DebugFrame = debugFrame;
            passData.Color = UseReadTexture(builder, colorTexture);
            passData.Depth = UseReadTexture(builder, depthTexture);
            passData.GBuffer0 = default;
            passData.GBuffer1 = default;
            passData.GBuffer2 = default;
            passData.GBuffer3 = default;
            passData.GBuffer4 = default;
            passData.VisibilityBuffer = default;
            passData.MaterialTileFeatureFlags = default;
            passData.MaterialFeatureTileList = default;
            passData.MaterialFeatureIndirectArgs = default;
            passData.ReGIRParameters = default;
            passData.ReGIRReservoirs = default;

            builder.UseTexture(passData.Output, AccessFlags.Write);

            if (m_ActiveCategory == DebugViewCategory.Material)
            {
                passData.GBuffer0 = UseReadTexture(builder, gBuffer0);
                passData.GBuffer1 = UseReadTexture(builder, gBuffer1);
                passData.GBuffer2 = UseReadTexture(builder, gBuffer2);
                passData.GBuffer3 = UseReadTexture(builder, gBuffer3);
                passData.GBuffer4 = UseReadTexture(builder, gBuffer4);
                passData.VisibilityBuffer = UseReadTexture(builder, m_VisibilityBuffer);
                passData.MaterialTileFeatureFlags = UseReadBuffer(builder, materialTileFeatureFlags);
            }
            else if (m_ActiveCategory == DebugViewCategory.Cluster)
            {
                passData.MaterialTileFeatureFlags = UseReadBuffer(builder, materialTileFeatureFlags);
                passData.MaterialFeatureTileList = UseReadBuffer(builder, materialFeatureTileList);
                passData.MaterialFeatureIndirectArgs = UseReadBuffer(builder, materialFeatureIndirectArgs);
                UseReadBuffer(builder, m_ClusteredLightingData?.punctualLights);
                UseReadBuffer(builder, m_ClusteredLightingData?.areaLights);
                UseReadBuffer(builder, m_ClusteredLightingData?.decalData);
                UseReadBuffer(builder, m_ClusteredLightingData?.bigTileLightList);
                UseReadBuffer(builder, m_ClusteredLightingData?.layeredOffset);
                UseReadBuffer(builder, m_ClusteredLightingData?.layeredLightList);
                UseReadBuffer(builder, m_ClusteredLightingData?.logBaseBuffer);
            }
            else if (m_ActiveCategory == DebugViewCategory.ReGIR)
            {
                passData.ReGIRParameters = UseReadBuffer(builder, m_ReGIRParameters);
                passData.ReGIRReservoirs = UseReadBuffer(builder, m_ReGIRReservoirs);
            }

            builder.SetRenderFunc(s_ExecuteFunc);
        }

        internal void Dispose()
        {
            DestroyMaterial(ref m_MaterialDebugMaterial);
            DestroyMaterial(ref m_ClusterDebugMaterial);
            DestroyMaterial(ref m_VTDebugMaterial);
            DestroyMaterial(ref m_ReGIRDebugMaterial);
            m_ActiveCategory = DebugViewCategory.None;
            m_OutputHandle = default;
            m_ClusteredLightingData = null;
            m_VirtualTextureFrameData = null;
            m_VisibilityBuffer = null;
            m_ReGIRParameters = null;
            m_ReGIRReservoirs = null;
        }

        private static void ExecuteSubPass(DeferredDebugPassData data, UnsafeGraphContext context)
        {
            var owner = data?.Owner;
            if (owner == null || !data.Output.IsValid())
                return;

            var cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
            switch (data.Category)
            {
                case DebugViewCategory.Material:
                    owner.RecordMaterialDebug(cmd, data);
                    break;
                case DebugViewCategory.Cluster:
                    owner.RecordClusterDebug(cmd, data);
                    break;
                case DebugViewCategory.VirtualTexture:
                    owner.RecordVirtualTextureDebug(cmd, data);
                    break;
                case DebugViewCategory.ReGIR:
                    owner.RecordReGIRDebug(cmd, data);
                    break;
            }
        }

        private void RecordMaterialDebug(CommandBuffer cmd, DeferredDebugPassData data)
        {
            if (m_MaterialDebugMaterial == null)
                return;

            var settings = VividRenderingDebugDisplaySettings.Data;
            var mode = settings != null ? settings.EffectiveMaterialDebugMode : MaterialDebugVisualizationMode.None;
            if (mode == MaterialDebugVisualizationMode.None)
                return;

            Texture sourceTex = data.Color.ResolveTexture() ?? Texture2D.blackTexture;
            Texture depthTex = data.Depth.ResolveTexture() ?? Texture2D.whiteTexture;
            Texture g0 = data.GBuffer0.ResolveTexture() ?? Texture2D.blackTexture;
            Texture g1 = data.GBuffer1.ResolveTexture() ?? Texture2D.blackTexture;
            Texture g2 = data.GBuffer2.ResolveTexture() ?? Texture2D.blackTexture;
            Texture g3 = data.GBuffer3.ResolveTexture() ?? Texture2D.blackTexture;
            Texture g4 = data.GBuffer4.ResolveTexture() ?? Texture2D.blackTexture;
            Texture visTex = data.VisibilityBuffer.ResolveTexture() ?? Texture2D.blackTexture;

            int tileCountX = Mathf.Max(1, CoreUtils.DivRoundUp(m_Width, MaterialFeatureTileSize));
            int tileCountY = Mathf.Max(1, CoreUtils.DivRoundUp(m_Height, MaterialFeatureTileSize));
            int tileCount = Mathf.Max(1, tileCountX * tileCountY);

            using (new ProfilingScope(cmd, s_MaterialSampler))
            {
                cmd.SetRenderTarget((RTHandle)data.Output);
                cmd.SetViewport(new Rect(0f, 0f, m_Width, m_Height));

                m_PropertyBlock.Clear();
                m_PropertyBlock.SetTexture(s_SourceTextureId, sourceTex);
                m_PropertyBlock.SetTexture(s_CameraDepthTextureId, depthTex);
                m_PropertyBlock.SetTexture(s_GBuffer0Id, g0);
                m_PropertyBlock.SetTexture(s_GBuffer1Id, g1);
                m_PropertyBlock.SetTexture(s_GBuffer2Id, g2);
                m_PropertyBlock.SetTexture(s_GBuffer3Id, g3);
                m_PropertyBlock.SetTexture(s_DiffuseIrradianceId, g4);
                m_PropertyBlock.SetTexture(s_VisibilityBufferId, visTex);
                m_PropertyBlock.SetVector(s_SourceTextureScaleBiasId, data.Color.GetScaleBias());
                m_PropertyBlock.SetVector(s_CameraDepthTextureScaleBiasId, data.Depth.GetScaleBias());
                m_PropertyBlock.SetVector(s_GBuffer0ScaleBiasId, data.GBuffer0.GetScaleBias());
                m_PropertyBlock.SetVector(s_GBuffer1ScaleBiasId, data.GBuffer1.GetScaleBias());
                m_PropertyBlock.SetVector(s_GBuffer2ScaleBiasId, data.GBuffer2.GetScaleBias());
                m_PropertyBlock.SetVector(s_GBuffer3ScaleBiasId, data.GBuffer3.GetScaleBias());
                m_PropertyBlock.SetVector(s_DiffuseIrradianceScaleBiasId, data.GBuffer4.GetScaleBias());
                m_PropertyBlock.SetVector(s_VisibilityBufferScaleBiasId, data.VisibilityBuffer.GetScaleBias());
                m_PropertyBlock.SetInt(s_MaterialDebugModeId, (int)mode);
                m_PropertyBlock.SetFloat(s_MaterialDebugExposureId, settings.debugViewExposure);
                m_PropertyBlock.SetVector(
                    s_MaterialFeatureDebugScreenSizeId,
                    new Vector4(m_Width, m_Height, 1f / m_Width, 1f / m_Height));
                m_PropertyBlock.SetInt(s_MaterialTileCountId, tileCount);
                m_PropertyBlock.SetInt(s_MaterialTileCountXId, tileCountX);
                if (data.MaterialTileFeatureFlags.IsValid())
                {
                    m_PropertyBlock.SetBuffer(s_MaterialTileFeatureFlagsId, (GraphicsBuffer)data.MaterialTileFeatureFlags);
                    m_PropertyBlock.SetInt(s_MaterialFeatureDebugAvailableId, 1);
                }
                else
                {
                    m_PropertyBlock.SetInt(s_MaterialFeatureDebugAvailableId, 0);
                }

                CoreUtils.DrawFullScreen(cmd, m_MaterialDebugMaterial, m_PropertyBlock, 0);
                data.DebugFrame.Produced = true;
            }
        }

        private void RecordClusterDebug(CommandBuffer cmd, DeferredDebugPassData data)
        {
            if (m_ClusterDebugMaterial == null)
                return;

            var settings = VividRenderingDebugDisplaySettings.Data;
            var tileClusterDebug = settings != null ? settings.EffectiveClusterDebugMode : TileClusterDebug.None;
            if (tileClusterDebug == TileClusterDebug.None)
                return;

            Texture sourceTex = data.Color.ResolveTexture() ?? Texture2D.blackTexture;
            Texture depthTex = data.Depth.ResolveTexture() ?? Texture2D.whiteTexture;
            bool isMaterialFeatureVariant = tileClusterDebug == TileClusterDebug.MaterialFeatureVariants;
            if (depthTex == Texture2D.whiteTexture && tileClusterDebug == TileClusterDebug.Cluster)
                tileClusterDebug = TileClusterDebug.None;

            int tileCountX = Mathf.Max(1, CoreUtils.DivRoundUp(m_Width, MaterialFeatureTileSize));
            int tileCountY = Mathf.Max(1, CoreUtils.DivRoundUp(m_Height, MaterialFeatureTileSize));
            int tileCount = Mathf.Max(1, tileCountX * tileCountY);
            Vector4 viewportSize = new(m_Width, m_Height, 1f / m_Width, 1f / m_Height);

            ApplyClusteredLightingToMaterial(m_ClusterDebugMaterial, m_ClusteredLightingData);

            using (new ProfilingScope(cmd, s_ClusterSampler))
            {
                cmd.SetRenderTarget((RTHandle)data.Output);
                cmd.SetViewport(new Rect(0f, 0f, m_Width, m_Height));

                m_PropertyBlock.Clear();
                m_PropertyBlock.SetTexture(s_SourceTextureId, sourceTex);
                m_PropertyBlock.SetTexture(s_CameraDepthTextureId, depthTex);
                m_PropertyBlock.SetVector(s_SourceTextureScaleBiasId, data.Color.GetScaleBias());
                m_PropertyBlock.SetVector(s_CameraDepthTextureScaleBiasId, data.Depth.GetScaleBias());
                m_PropertyBlock.SetInt(
                    s_TileClusterDebugId,
                    isMaterialFeatureVariant ? (int)TileClusterDebug.None : (int)tileClusterDebug);
                m_PropertyBlock.SetInt(s_ViewTilesFlagsId, (int)settings.tileClusterDebugByCategory);
                m_PropertyBlock.SetInt(s_MaterialFeatureDebugId, (int)settings.materialFeatureVariantDebug);
                m_PropertyBlock.SetInt(s_MaterialTileCountId, tileCount);
                m_PropertyBlock.SetInt(s_MaterialTileCountXId, tileCountX);
                m_PropertyBlock.SetInt(s_MaterialTileCountYId, tileCountY);
                m_PropertyBlock.SetInt(s_ClusterDebugModeId, (int)settings.clusterDebugMode);
                m_PropertyBlock.SetFloat(s_ClusterDebugDistanceId, Mathf.Max(0f, settings.clusterDebugDistance));
                m_PropertyBlock.SetVector(s_ClusterDebugLightViewportSizeId, viewportSize);
                m_PropertyBlock.SetFloat(
                    s_ClusterDebugMaxLightCountId,
                    tileClusterDebug == TileClusterDebug.Tile
                        ? BigTileMaxLightCount
                        : LightGridPass.ClusterMaxLightsPerCluster);

                if (data.MaterialTileFeatureFlags.IsValid())
                {
                    m_PropertyBlock.SetBuffer(s_MaterialTileFeatureFlagsId, (GraphicsBuffer)data.MaterialTileFeatureFlags);
                    m_PropertyBlock.SetInt(s_MaterialFeatureDebugAvailableId, 1);
                }
                else
                {
                    m_PropertyBlock.SetInt(s_MaterialFeatureDebugAvailableId, 0);
                }

                CoreUtils.DrawFullScreen(cmd, m_ClusterDebugMaterial, m_PropertyBlock, ClusterDebugPassIndex);

                if (isMaterialFeatureVariant
                    && data.MaterialTileFeatureFlags.IsValid()
                    && data.MaterialFeatureTileList.IsValid()
                    && data.MaterialFeatureIndirectArgs.IsValid())
                {
                    m_ClusterDebugMaterial.SetBuffer(s_MaterialTileFeatureFlagsId, (GraphicsBuffer)data.MaterialTileFeatureFlags);
                    m_ClusterDebugMaterial.SetBuffer(s_MaterialFeatureTileListId, (GraphicsBuffer)data.MaterialFeatureTileList);
                    m_ClusterDebugMaterial.SetBuffer(s_MaterialFeatureIndirectArgsId, (GraphicsBuffer)data.MaterialFeatureIndirectArgs);
                    m_ClusterDebugMaterial.SetInt(s_MaterialFeatureDebugId, (int)settings.materialFeatureVariantDebug);
                    m_ClusterDebugMaterial.SetInt(s_MaterialFeatureDebugAvailableId, 1);
                    m_ClusterDebugMaterial.SetInt(s_MaterialTileCountId, tileCount);
                    m_ClusterDebugMaterial.SetInt(s_MaterialTileCountXId, tileCountX);
                    m_ClusterDebugMaterial.SetInt(s_MaterialTileCountYId, tileCountY);
                    m_ClusterDebugMaterial.SetVector(s_ClusterDebugLightViewportSizeId, viewportSize);
                    cmd.DrawProcedural(
                        Matrix4x4.identity,
                        m_ClusterDebugMaterial,
                        MaterialFeatureVariantsOverlayPassIndex,
                        MeshTopology.Triangles,
                        tileCount * 6,
                        1);
                }

                data.DebugFrame.Produced = true;
            }
        }

        private void RecordVirtualTextureDebug(CommandBuffer cmd, DeferredDebugPassData data)
        {
            if (m_VTDebugMaterial == null)
                return;

            var settings = VividRenderingDebugDisplaySettings.Data;
            if (settings == null)
                return;

            var visMode = settings.EffectiveVirtualTextureVisualizationMode;
            var rvtMode = settings.EffectiveTerrainRVTDebugMode;
            if (visMode == VirtualTextureVisualizationMode.None
                && rvtMode == TerrainRuntimeVirtualTextureDebugMode.None)
            {
                return;
            }

            Texture sourceTex = data.Color.ResolveTexture() ?? Texture2D.blackTexture;
            Texture depthTex = data.Depth.ResolveTexture();

            int gpuDrivenAllocationId = VividGPUDrivenSystem.TryGetVirtualTextureAllocationId(out int allocationId)
                ? allocationId
                : 0;
            VirtualTextureVisualizationTarget effectiveTarget = ResolveVTVisualizationTarget(
                settings.virtualTextureVisualizationTarget,
                rvtMode);
            bool hasBinding = TryResolveVTVisualizationBinding(
                m_VirtualTextureFrameData,
                effectiveTarget,
                gpuDrivenAllocationId,
                out VirtualTextureSpaceBinding binding);
            bool requiresDepth = rvtMode != TerrainRuntimeVirtualTextureDebugMode.None
                || visMode == VirtualTextureVisualizationMode.ResolvedWorldPosition;
            bool available = hasBinding && (!requiresDepth || depthTex != null);

            using (new ProfilingScope(cmd, s_VirtualTextureSampler))
            {
                cmd.SetRenderTarget((RTHandle)data.Output);
                cmd.SetViewport(new Rect(0f, 0f, m_Width, m_Height));

                m_PropertyBlock.Clear();
                m_PropertyBlock.SetTexture(s_SourceTextureId, sourceTex);
                m_PropertyBlock.SetVector(s_SourceTextureScaleBiasId, data.Color.GetScaleBias());
                m_PropertyBlock.SetTexture(s_DepthTextureId, depthTex != null ? depthTex : Texture2D.blackTexture);
                m_PropertyBlock.SetVector(s_DepthTextureScaleBiasId, data.Depth.GetScaleBias());
                m_PropertyBlock.SetInt(s_VTVisualizationModeId, (int)visMode);
                m_PropertyBlock.SetInt(s_TerrainRVTVisualizationModeId, (int)rvtMode);
                m_PropertyBlock.SetInt(s_VTVisualizationLayerId, (int)settings.virtualTextureVisualizationLayer);
                m_PropertyBlock.SetFloat(
                    s_VTVisualizationWorldPageSizeId,
                    settings.virtualTextureVisualizationWorldPageSize);
                m_PropertyBlock.SetInt(s_VTVisualizationAvailableId, available ? 1 : 0);
                m_PropertyBlock.SetInt(s_VTVisualizationSpaceId, hasBinding ? binding.SpaceId : 0);

                if (hasBinding)
                    BindVTSpaceProperties(m_PropertyBlock, in binding);

                CoreUtils.DrawFullScreen(cmd, m_VTDebugMaterial, m_PropertyBlock, 0);
                data.DebugFrame.Produced = true;
            }
        }

        private void RecordReGIRDebug(CommandBuffer cmd, DeferredDebugPassData data)
        {
            if (m_ReGIRDebugMaterial == null)
                return;

            var settings = VividRenderingDebugDisplaySettings.Data;
            var mode = settings != null ? settings.EffectiveReGIRDebugMode : ReGIRDebugVisualizationMode.None;
            if (mode == ReGIRDebugVisualizationMode.None)
                return;

            if (!data.ReGIRParameters.IsValid() || !data.ReGIRReservoirs.IsValid())
                return;

            Texture sourceTex = data.Color.ResolveTexture() ?? Texture2D.blackTexture;
            Texture depthTex = data.Depth.ResolveTexture() ?? Texture2D.whiteTexture;

            using (new ProfilingScope(cmd, s_ReGIRSampler))
            {
                cmd.SetRenderTarget((RTHandle)data.Output);
                cmd.SetViewport(new Rect(0f, 0f, m_Width, m_Height));

                m_PropertyBlock.Clear();
                m_PropertyBlock.SetTexture(s_SourceTextureId, sourceTex);
                m_PropertyBlock.SetTexture(s_CameraDepthTextureId, depthTex);
                m_PropertyBlock.SetVector(s_SourceTextureScaleBiasId, data.Color.GetScaleBias());
                m_PropertyBlock.SetVector(s_CameraDepthTextureScaleBiasId, data.Depth.GetScaleBias());
                m_PropertyBlock.SetBuffer(s_ReGIRParametersId, (GraphicsBuffer)data.ReGIRParameters);
                m_PropertyBlock.SetBuffer(s_ReGIRReservoirsId, (GraphicsBuffer)data.ReGIRReservoirs);
                m_PropertyBlock.SetInt(s_ReGIRDebugModeId, (int)mode);
                m_PropertyBlock.SetFloat(s_ReGIRDebugOpacityId, Mathf.Clamp01(settings.reGIRDebugOpacity));
                m_PropertyBlock.SetVector(
                    s_ReGIRDebugViewportSizeId,
                    new Vector4(m_Width, m_Height, 1f / m_Width, 1f / m_Height));

                CoreUtils.DrawFullScreen(cmd, m_ReGIRDebugMaterial, m_PropertyBlock, 0);
                data.DebugFrame.Produced = true;
            }
        }

        private void BindVTSpaceProperties(MaterialPropertyBlock mpb, in VirtualTextureSpaceBinding binding)
        {
            Array.Clear(m_VTSpaceParams, 0, m_VTSpaceParams.Length);
            Array.Clear(m_VTMipOffsets, 0, m_VTMipOffsets.Length);
            Array.Clear(m_VTLayerFallbacks, 0, m_VTLayerFallbacks.Length);

            binding.ShaderParams.CopyTo(m_VTSpaceParams);

            int[] mipOffsets = binding.MipOffsets;
            if (mipOffsets != null)
            {
                for (int i = 0; i < mipOffsets.Length && i < m_VTMipOffsets.Length; i++)
                    m_VTMipOffsets[i] = mipOffsets[i];
            }

            Vector4[] layerFallbacks = binding.LayerFallbacks;
            if (layerFallbacks != null)
            {
                for (int i = 0; i < layerFallbacks.Length && i < m_VTLayerFallbacks.Length; i++)
                    m_VTLayerFallbacks[i] = layerFallbacks[i];
            }

            mpb.SetBuffer(VirtualTextureShaderIDs._VTPageTable, binding.PageTableBuffer);
            Texture2D fallback = binding.PhysicalCache;
            var physicalCaches = binding.PhysicalCaches;
            int[] shaderIds = VirtualTextureShaderIDs.PhysicalCaches;
            for (int group = 0; group < shaderIds.Length; group++)
            {
                Texture2D cache = physicalCaches != null && group < physicalCaches.Count
                    ? physicalCaches[group]
                    : null;
                mpb.SetTexture(shaderIds[group], cache != null ? cache : fallback);
            }
            mpb.SetFloatArray(VirtualTextureShaderIDs._VTSpaceParams, m_VTSpaceParams);
            mpb.SetFloatArray(VirtualTextureShaderIDs._VTMipOffsets, m_VTMipOffsets);
            mpb.SetVectorArray(VirtualTextureShaderIDs._VTLayerFallbacks, m_VTLayerFallbacks);
            mpb.SetFloat(
                VirtualTextureShaderIDs._VTAdaptiveMipBias,
                m_VirtualTextureFrameData != null ? m_VirtualTextureFrameData.AdaptiveMipBias : 0f);
        }

        private static void ApplyClusteredLightingToMaterial(Material material, VividClusteredLightingData data)
        {
            bool hasLayered = data?.layeredOffset?.ImportedGraphicsBuffer != null
                && data.layeredLightList?.ImportedGraphicsBuffer != null;
            bool hasShadingPool = data?.localLightShadingData != null && data.localLightShadingData.IsValid();
            bool hasProbeGrid = data?.numCulledProbesGrid != null && data.numCulledProbesGrid.IsValid()
                && data.culledProbeDataGrid != null && data.culledProbeDataGrid.IsValid();
            bool supportsFinite = data != null && data.supportsClusteredPunctualLights;
            bool hasPunctual = supportsFinite && data.punctualLightCount > 0 && hasShadingPool && hasLayered;
            bool hasArea = supportsFinite && data.areaLightCount > 0 && hasShadingPool && hasLayered;
            bool hasProbes = supportsFinite && data.reflectionProbeCount > 0 && hasProbeGrid;
            bool hasDecals = supportsFinite && data.decalCount > 0
                && data.decalData?.ImportedGraphicsBuffer != null && hasLayered;
            bool hasBigTile = supportsFinite
                && (data.punctualLightCount + data.areaLightCount + data.reflectionProbeCount + data.decalCount) > 0
                && data.bigTileLightList?.ImportedGraphicsBuffer != null;

            material.SetInt(s_ClusteredPunctualLightGridEnabledId, hasPunctual ? 1 : 0);
            material.SetInt(s_ClusteredAreaLightGridEnabledId, hasArea ? 1 : 0);
            material.SetInt(s_ClusteredReflectionProbeGridEnabledId, hasProbes ? 1 : 0);
            material.SetInt(s_ClusteredDecalGridEnabledId, hasDecals ? 1 : 0);
            material.SetInt(s_BigTileLightListEnabledId, hasBigTile ? 1 : 0);
            material.SetInt(s_PunctualLightCountId, data?.punctualLightCount ?? 0);
            material.SetInt(s_AreaLightCountId, data?.areaLightCount ?? 0);
            material.SetInt(s_ReflectionProbeCountId, data?.reflectionProbeCount ?? 0);
            material.SetInt(s_DecalCountId, data?.decalCount ?? 0);
            material.SetInt(s_LocalLightTotalCapacityId, data?.localLightTotalCapacity ?? 0);
            material.SetInt(s_ClusterTileSizeId, data != null ? data.clusterTileSize : LightGridPass.ClusterTileSize);
            material.SetInt(s_BigTileSizeId, LightGridPass.ClusterBigTileSize);
            material.SetInt(s_ClusterSliceCountId, data != null ? data.clusterSliceCount : LightGridPass.ClusterSliceCount);
            material.SetInt(s_ClusterTileCountXId, data != null ? Mathf.Max(1, data.clusterTileCountX) : 1);
            material.SetInt(s_ClusterTileCountYId, data != null ? Mathf.Max(1, data.clusterTileCountY) : 1);
            material.SetInt(s_ClusterIsOrthographicId, data?.clusterIsOrthographic ?? 0);
            material.SetFloat(s_ClusterNearClipId, data != null ? data.clusterNearClip : 0.1f);
            material.SetFloat(s_ClusterFarClipId, data != null ? data.clusterFarClip : 1000f);
            material.SetFloat(s_ClusterScaleId, data?.clusterScale ?? 0f);
            material.SetFloat(s_ClusterBaseId, data != null ? data.clusterBase : LightGridPass.ClusterLogBase);
            material.SetFloat(s_NearPlaneId, data != null ? data.clusterNearClip : 0.1f);
            material.SetFloat(s_FarPlaneId, data != null ? data.clusterFarClip : 1000f);
            material.SetInt(s_Log2NumClustersId, data != null ? data.clusterLog2SliceCount : LightGridPass.ClusterLog2SliceCount);
            material.SetInt(s_IsLogBaseBufferEnabledId, 0);
            material.SetInt(s_NumTileClusteredXId, data != null ? Mathf.Max(1, data.clusterTileCountX) : 1);
            material.SetInt(s_NumTileClusteredYId, data != null ? Mathf.Max(1, data.clusterTileCountY) : 1);
            material.SetInt(s_NumTileBigTileXId, data != null ? Mathf.Max(1, data.bigTileCountX) : 1);
            material.SetInt(s_NumTileBigTileYId, data != null ? Mathf.Max(1, data.bigTileCountY) : 1);
            material.SetVector(
                s_LightGridZParamsId,
                data != null && data.clusterZParams.z > 0.0f
                    ? data.clusterZParams
                    : LightGridPass.ComputeZParams(
                        data != null ? data.clusterNearClip : 0.1f,
                        data != null ? data.clusterFarClip : 1000f,
                        data != null && data.clusterSliceCount > 0 ? data.clusterSliceCount : LightGridPass.ClusterSliceCount));

            if (hasShadingPool)
                material.SetBuffer(s_LocalLightShadingDataId, data.localLightShadingData);
            if (data?.decalData?.ImportedGraphicsBuffer != null)
                material.SetBuffer(s_DecalDataId, data.decalData.ImportedGraphicsBuffer);
            if (data?.bigTileLightList?.ImportedGraphicsBuffer != null)
                material.SetBuffer(s_BigTileLightListId, data.bigTileLightList.ImportedGraphicsBuffer);
            if (data?.layeredOffset?.ImportedGraphicsBuffer != null)
                material.SetBuffer(s_NumCulledLightsGridId, data.layeredOffset.ImportedGraphicsBuffer);
            if (data?.layeredLightList?.ImportedGraphicsBuffer != null)
                material.SetBuffer(s_CulledLightDataGridId, data.layeredLightList.ImportedGraphicsBuffer);
            if (hasProbeGrid)
            {
                material.SetBuffer(s_NumCulledProbesGridId, data.numCulledProbesGrid);
                material.SetBuffer(s_CulledProbeDataGridId, data.culledProbeDataGrid);
            }
        }

        internal static ReGIRDebugVisualizationMode NormalizeReGIRVisualizationMode(
            ReGIRDebugVisualizationMode mode)
        {
            return mode is >= ReGIRDebugVisualizationMode.None and <= ReGIRDebugVisualizationMode.ReservoirWeight
                ? mode
                : ReGIRDebugVisualizationMode.None;
        }

        internal static VirtualTextureVisualizationTarget ResolveVTVisualizationTarget(
            VirtualTextureVisualizationTarget target,
            TerrainRuntimeVirtualTextureDebugMode terrainRVTMode)
        {
            return terrainRVTMode == TerrainRuntimeVirtualTextureDebugMode.None
                ? target
                : VirtualTextureVisualizationTarget.GPUDriven;
        }

        internal static bool TryResolveVTVisualizationBinding(
            VividVirtualTextureFrameData frameData,
            VirtualTextureVisualizationTarget target,
            int gpuDrivenAllocationId,
            out VirtualTextureSpaceBinding binding)
        {
            binding = default;
            if (frameData == null)
                return false;

            switch (target)
            {
                case VirtualTextureVisualizationTarget.GPUDriven:
                    return TryGetGPUDrivenVTBinding(frameData, gpuDrivenAllocationId, out binding);
                case VirtualTextureVisualizationTarget.FirstPublic:
                    return TryGetFirstValidVTBinding(frameData, includePrivateSpaces: false, out binding);
                case VirtualTextureVisualizationTarget.FirstAvailable:
                    return TryGetFirstValidVTBinding(frameData, includePrivateSpaces: true, out binding);
                default:
                    if (TryGetGPUDrivenVTBinding(frameData, gpuDrivenAllocationId, out binding))
                        return true;
                    if (TryGetFirstValidVTBinding(frameData, includePrivateSpaces: false, out binding))
                        return true;
                    return TryGetFirstValidVTBinding(frameData, includePrivateSpaces: true, out binding);
            }
        }

        private static bool TryGetGPUDrivenVTBinding(
            VividVirtualTextureFrameData frameData,
            int gpuDrivenAllocationId,
            out VirtualTextureSpaceBinding binding)
        {
            if (gpuDrivenAllocationId > 0
                && frameData.TryGetBindingForAllocation(gpuDrivenAllocationId, out binding)
                && binding.IsValid)
            {
                return true;
            }

            var bindings = frameData.Bindings;
            for (int i = 0; i < bindings.Count; i++)
            {
                VirtualTextureSpaceBinding candidate = bindings[i];
                if (!candidate.IsValid
                    || !string.Equals(
                        candidate.SpaceName,
                        VirtualTextureGPUDrivenTextureBackend.SpaceName,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                binding = candidate;
                return true;
            }

            binding = default;
            return false;
        }

        private static bool TryGetFirstValidVTBinding(
            VividVirtualTextureFrameData frameData,
            bool includePrivateSpaces,
            out VirtualTextureSpaceBinding binding)
        {
            var bindings = frameData.Bindings;
            for (int i = 0; i < bindings.Count; i++)
            {
                VirtualTextureSpaceBinding candidate = bindings[i];
                if (!candidate.IsValid || (!includePrivateSpaces && candidate.PrivateSpace))
                    continue;

                binding = candidate;
                return true;
            }

            binding = default;
            return false;
        }

        private static DebugViewCategory ResolveActiveDeferredCategory(VividRenderingDebugSettingsData settings)
        {
            if (settings.EffectiveMaterialDebugMode != MaterialDebugVisualizationMode.None)
                return DebugViewCategory.Material;
            if (settings.EffectiveClusterDebugMode != TileClusterDebug.None)
                return DebugViewCategory.Cluster;
            if (settings.EffectiveVirtualTextureVisualizationMode != VirtualTextureVisualizationMode.None
                || settings.EffectiveTerrainRVTDebugMode != TerrainRuntimeVirtualTextureDebugMode.None)
                return DebugViewCategory.VirtualTexture;
            if (settings.EffectiveReGIRDebugMode != ReGIRDebugVisualizationMode.None)
                return DebugViewCategory.ReGIR;
            return DebugViewCategory.None;
        }

        private bool HasMaterialForCategory(DebugViewCategory category) => category switch
        {
            DebugViewCategory.Material => m_MaterialDebugMaterial != null,
            DebugViewCategory.Cluster => m_ClusterDebugMaterial != null,
            DebugViewCategory.VirtualTexture => m_VTDebugMaterial != null,
            DebugViewCategory.ReGIR => m_ReGIRDebugMaterial != null,
            _ => false,
        };

        private static TextureHandle UseReadTexture(IUnsafeRenderGraphBuilder builder, RenderGraphTexture texture)
        {
            if (texture == null || !texture.innerHandle.IsValid())
                return default;
            builder.UseTexture(texture.innerHandle, AccessFlags.Read);
            return texture.innerHandle;
        }

        private static BufferHandle UseReadBuffer(IUnsafeRenderGraphBuilder builder, RenderGraphBuffer buffer)
        {
            if (buffer == null || !buffer.innerHandle.IsValid())
                return default;
            builder.UseBuffer(buffer.innerHandle, AccessFlags.Read);
            return buffer.innerHandle;
        }

        private static Material CreateOptionalMaterial(Shader shader) =>
            shader != null ? CoreUtils.CreateEngineMaterial(shader) : null;

        private static void DestroyMaterial(ref Material material)
        {
            if (material != null)
            {
                CoreUtils.Destroy(material);
                material = null;
            }
        }

        private static RenderGraphTexture CreateTarget(string name, GraphicsFormat format)
        {
            var result = RenderGraphTexture.CreateColorTarget(name, format);
            result.desc.ClearBuffer = false;
            result.desc.FilterMode = FilterMode.Point;
            result.desc.WrapMode = TextureWrapMode.Clamp;
            result.desc.UseMipMap = false;
            result.desc.AutoGenerateMips = false;
            result.desc.MipCount = 1;
            return result;
        }

        private static string MaterialModeDescription(MaterialDebugVisualizationMode mode) => mode switch
        {
            MaterialDebugVisualizationMode.BaseColor => "GBuffer0 Albedo / BaseColor (sRGB/linear surface reflectance).",
            MaterialDebugVisualizationMode.DiffuseColor => "Effective diffuse reflectance after metallic attenuation.",
            MaterialDebugVisualizationMode.NormalWS => "World-space shading normal mapped from [-1, 1] to [0, 1].",
            MaterialDebugVisualizationMode.NormalViewSpace => "View-space shading normal mapped from [-1, 1] to [0, 1].",
            MaterialDebugVisualizationMode.LinearRoughness => "Linear GGX roughness (alpha = perceptualRoughness²).",
            MaterialDebugVisualizationMode.PerceptualRoughness => "Perceptual roughness stored in GBuffer.",
            MaterialDebugVisualizationMode.Smoothness => "Surface smoothness (1 - perceptualRoughness).",
            MaterialDebugVisualizationMode.Metallic => "Surface metallic mask (0 = dielectric, 1 = conductor).",
            MaterialDebugVisualizationMode.AmbientOcclusion => "Baked / surface ambient occlusion.",
            MaterialDebugVisualizationMode.SpecularOcclusion => "Derived specular occlusion factor.",
            MaterialDebugVisualizationMode.MaterialFeatures => "Per-8x8-tile classified deferred material feature mask.",
            MaterialDebugVisualizationMode.MaterialId => "Per-pixel GBuffer / visibility material ID.",
            MaterialDebugVisualizationMode.Emissive => "HDR self-emission radiance (use Exposure EV to inspect range).",
            MaterialDebugVisualizationMode.BakedGI => "Diffuse irradiance / baked GI buffer (use Exposure EV).",
            MaterialDebugVisualizationMode.Depth => "Linearized scene depth.",
            _ => "GBuffer / Material channel diagnostic view directly from DeferredLightingPass.",
        };

        private static string ClusterModeDescription(TileClusterDebug mode) => mode switch
        {
            TileClusterDebug.Tile => "Big-tile light/probe/decal density heatmap across selected categories.",
            TileClusterDebug.Cluster => "3D frustum cluster light/probe/decal density heatmap.",
            TileClusterDebug.MaterialFeatureVariants => "8x8 deferred lighting classification tile variants overlay.",
            _ => "Clustered lighting and deferred tile classification diagnostic view.",
        };

        private static string VTModeDescription(VividRenderingDebugSettingsData data)
        {
            if (data.EffectiveTerrainRVTDebugMode != TerrainRuntimeVirtualTextureDebugMode.None)
                return "Terrain Runtime Virtual Texture clipmap/residency/surface diagnostic view.";
            return data.EffectiveVirtualTextureVisualizationMode switch
            {
                VirtualTextureVisualizationMode.PhysicalAtlas => "Virtual Texture physical cache atlas for the selected layer.",
                VirtualTextureVisualizationMode.PageTableResidency => "Page table residency map across mip levels.",
                VirtualTextureVisualizationMode.PhysicalAtlasAndPageTableResidency => "Combined physical atlas and page table residency overlay.",
                VirtualTextureVisualizationMode.PageTableResolvedMip => "Resolved mip level per virtual page.",
                VirtualTextureVisualizationMode.PageTablePhysicalPage => "Physical page slot assignment per virtual page.",
                VirtualTextureVisualizationMode.ResolvedWorldPosition => "World-space XZ virtual page projection using scene depth.",
                _ => "Virtual Texture cache and page-table diagnostic view.",
            };
        }

        private static string ReGIRModeDescription(ReGIRDebugVisualizationMode mode) => mode switch
        {
            ReGIRDebugVisualizationMode.Cells => "World-space ReGIR grid/onion cells (requires ReGIRGridBuildPass in graph).",
            ReGIRDebugVisualizationMode.ReservoirOccupancy => "Active light reservoir occupancy per ReGIR cell.",
            ReGIRDebugVisualizationMode.ReservoirWeight => "ReGIR reservoir weight magnitude per cell.",
            _ => "ReGIR light reservoir diagnostic view.",
        };
    }
}
