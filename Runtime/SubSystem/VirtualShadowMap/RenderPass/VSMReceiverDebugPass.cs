using VividRP.Runtime.VirtualShadowMap;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    public enum VSMReceiverDebugMode
    {
        PreferredLevel,
        SampledLevel,
        FallbackLevels,
        TexelFootprint,
        SamplingWork,
        Availability,
        QualityPolicy,
        SMRTWork,
        [InspectorName("Cache State (Preferred Page)")]
        CacheState,
        [InspectorName("Virtual Page (Preferred Level)")]
        VirtualPage,
        ShadowMask,
        [InspectorName("Local Shadow Mask")]
        LocalShadowMask,
        [InspectorName("Local Light Count (Cluster)")]
        LocalLightCount,
        [InspectorName("Local Selected Mip")]
        LocalSelectedMip,
        [InspectorName("Local Cache State")]
        LocalCacheState,
        [InspectorName("Local SMRT Cost")]
        LocalSMRTWork,
    }

    // Opt-in graph node: absent from the shipping graph means no diagnostic
    // dispatch, texture, readback, or per-pixel instrumentation in normal resolve.
    [FrameResourceSlot(FrameResourceSlots.SubstrateClosureBufferName, AccessFlags.Read, Optional = true)]
    public sealed class VSMReceiverDebugPass : ComputePass, IBlueNoiseConsumerPass
    {
        private static readonly int DepthId = Shader.PropertyToID("_DepthTexture");
        private static readonly int NormalId = Shader.PropertyToID("_GBuffer1");
        private static readonly int SubstrateClosureBufferId = Shader.PropertyToID("_SubstrateClosureBuffer");
        private static readonly int SubstrateClosureBufferEnabledId = Shader.PropertyToID("_SubstrateClosureBufferEnabled");
        private static readonly int ShadowId = Shader.PropertyToID("_VSMReceiverDebugShadow");
        private static readonly int OutputId = Shader.PropertyToID("_VSMReceiverDebugOutput");
        private static readonly int DataId = Shader.PropertyToID("_VSMReceiverDebugData");
        private static readonly int ModeId = Shader.PropertyToID("_VSMReceiverDebugMode");
        private static readonly int InvViewProjectionId = Shader.PropertyToID("_CSMInvViewProjMatrix");
        private static readonly int WidthId = Shader.PropertyToID("_CSMOutputWidth");
        private static readonly int HeightId = Shader.PropertyToID("_CSMOutputHeight");
        private static readonly int PhysicalPoolId = Shader.PropertyToID("_VSMPhysicalPagePool");
        private static readonly int TableId = Shader.PropertyToID("_VSMPrototypePageTable");
        private static readonly int MetadataId = Shader.PropertyToID("_VSMPrototypePageMetadata");
        private static readonly int RequestFlagsId = Shader.PropertyToID("_VSMPageRequestFlags");
        private static readonly int EnabledId = Shader.PropertyToID("_VSMPrototypeEnabled");
        private static readonly int ParametersId = Shader.PropertyToID("_VSMReceiverParameters");
        private static readonly int HistoryParametersId = Shader.PropertyToID("_VSMHistoryParameters");
        private static readonly int FrameIndexId = Shader.PropertyToID("_CSMFrameIndex");
        private static readonly int ResolutionId = Shader.PropertyToID("_VSMPrototypeVirtualResolution");
        private static readonly int PageSizeId = Shader.PropertyToID("_VSMPrototypePageSize");
        private static readonly int PagesPerAxisId = Shader.PropertyToID("_VSMPrototypePagesPerAxis");
        private static readonly int PagesPerRowId = Shader.PropertyToID("_VSMPrototypePhysicalPagesPerRow");
        private static readonly int DebugLocalLightIndexId = Shader.PropertyToID("_VSMDebugLocalLightIndex");
        private static readonly int PageTableEntryCountId = Shader.PropertyToID("_VSMPrototypePageTableEntryCount");
        private static readonly int ReceiverOffsetParametersId = Shader.PropertyToID("_VSMReceiverOffsetParameters");
        private static readonly int ReceiverViewForwardId = Shader.PropertyToID("_VSMReceiverViewForward");

        [RenderGraphResource(Name = "Depth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_Depth;
        [RenderGraphResource(Name = "GBuffer1", Access = AccessFlags.Read)]
        private RenderGraphTexture m_Normal;
        // Mandatory dependency on the completed resolve, not just the shadow pool.
        [RenderGraphResource(Name = "DirectionalShadowTexture", Access = AccessFlags.Read)]
        private RenderGraphTexture m_Shadow;
        [RenderGraphResource(Name = "OutputTexture", Access = AccessFlags.Write)]
        private RenderGraphTexture m_Output;
        [RenderGraphResource(Name = "DiagnosticData", Access = AccessFlags.Write)]
        private RenderGraphTexture m_Data;

        private VSMReceiverDebugMode m_ResolvedVisualizationMode = VSMReceiverDebugMode.TexelFootprint;

        // Keep the scripting API, with the same shared source of truth as Rendering Debugger.
        public VSMReceiverDebugMode VisualizationMode
        {
            get => VividRenderingDebugDisplaySettings.Data.vsmReceiverDebugMode;
            set => VividRenderingDebugDisplaySettings.Data.vsmReceiverDebugMode = value;
        }

        public int LocalLightIndex
        {
            get => VividRenderingDebugDisplaySettings.Data.vsmDebugLocalLightIndex;
            set => VividRenderingDebugDisplaySettings.Data.vsmDebugLocalLightIndex = value;
        }

        private ComputeShader m_Compute;
        private int m_Kernel = -1;
        private int m_LocalKernel = -1;
        private bool m_Ready;
        private bool m_LocalReady;
        private int m_ResolvedLocalLightIndex = -1;
        private ulong m_CameraId;
        private int m_FrameIndex;
        private int m_SMRTSampleIndexOffset;
        private Matrix4x4 m_ViewProjection;
        private Matrix4x4 m_InvViewProjection;
        private Vector4 m_Parameters;
        private Vector4 m_Quality;
        private Vector4 m_SMRTParameters, m_SMRTSettings;
        private Vector4 m_LocalSMRTParameters, m_LocalSMRTSettings;
        private Vector4 m_ReceiverOffsetParameters, m_ReceiverViewForward;
        private bool m_AdaptiveRays;
        private TextureHandle m_PhysicalPool;
        private TextureHandle m_LocalPool;
        private TextureHandle m_LocalMask;
        private TextureHandle m_SubstrateClosureBufferHandle;
        private bool m_HasSubstrateClosureBuffer;
        private BufferHandle m_Table, m_Metadata, m_RequestFlags, m_Projections;
        private VividShadowData m_LevelHintShadowData;

        public VSMReceiverDebugPass()
        {
            profilingSampler = new ProfilingSampler(nameof(VSMReceiverDebugPass));
            m_Depth = RenderGraphTexture.CreateInput("Depth", GraphicsFormat.None, DepthBits.Depth32);
            m_Normal = RenderGraphTexture.CreateInput("GBuffer1", GraphicsFormat.A2B10G10R10_UNormPack32);
            m_Shadow = RenderGraphTexture.CreateInput("DirectionalShadowTexture", GraphicsFormat.R16_SFloat);
            m_Output = CreateOutput("VSMReceiverDebugOutput", GraphicsFormat.R8G8B8A8_UNorm, Color.magenta);
            m_Data = CreateOutput("VSMReceiverDiagnosticData", GraphicsFormat.R32G32B32A32_SFloat, new Color(-1, -1, -1, -1));
        }

        private static RenderGraphTexture CreateOutput(string name, GraphicsFormat format, Color clear)
        {
            var texture = RenderGraphTexture.CreateOutput(name, format);
            texture.desc.EnableRandomWrite = true;
            texture.desc.FilterMode = FilterMode.Point;
            texture.desc.WrapMode = TextureWrapMode.Clamp;
            texture.desc.ClearBuffer = true;
            texture.desc.ClearColor = clear;
            return texture;
        }

        public override void Create()
        {
            m_Compute = PipelineResourceManager.Get<VividRPCoreResources>()?.ScreenSpaceShadowCompute;
            m_Kernel = m_Compute != null && m_Compute.HasKernel("VSMReceiverDebug")
                ? m_Compute.FindKernel("VSMReceiverDebug") : -1;
            m_LocalKernel = m_Compute != null && m_Compute.HasKernel("VSMLocalReceiverDebug")
                ? m_Compute.FindKernel("VSMLocalReceiverDebug") : -1;
        }

        public override void Prepare(ContextContainer frameData)
        {
            m_ResolvedVisualizationMode = VisualizationMode;
            m_ResolvedLocalLightIndex = LocalLightIndex;
            m_Ready = false;
            m_LocalReady = false;
            m_PhysicalPool = default;
            m_LocalPool = default;
            m_LocalMask = default;
            m_SubstrateClosureBufferHandle = default;
            m_HasSubstrateClosureBuffer = false;
            m_Table = m_Metadata = m_RequestFlags = m_Projections = default;
            var camera = frameData.GetOrCreate<VividCameraData>();
            ConfigureOutputSize(camera.actualWidth, camera.actualHeight);
            if (DebugPassCameraUtility.ShouldSkipExecution(camera)) return;
            var settings = VividVolumeManagerUtility.GetVirtualShadowMapVolume();
            var shadow = frameData.GetOrCreate<VividShadowData>();
            m_LevelHintShadowData = shadow;
            if (settings == null || !settings.UseVirtualShadowMaps || !shadow.isCSMActive
                || !VirtualShadowMapPrototypeRuntime.HasPageRequestResources
                || !VirtualShadowMapPrototypeRuntime.IsFramePrepared) return;
            m_CameraId = camera.camera != null ? EntityId.ToULong(camera.camera.GetEntityId()) : 0ul;
            m_FrameIndex = camera.frameIndex >= 0 ? camera.frameIndex : Time.frameCount;
            m_SMRTSampleIndexOffset = VirtualShadowMapReceiverQuality.BuildSMRTSampleIndexOffset(
                settings, camera.additionalData, m_FrameIndex);
            m_ViewProjection = camera.GetGPUViewProjectionMatrix(renderIntoTexture: true);
            m_InvViewProjection = m_ViewProjection.inverse;
            m_Quality = VirtualShadowMapReceiverQuality.BuildParameters(settings, camera, shadow.clipmaps.Resolution);
            var lightData = frameData.GetOrCreate<VividLightData>();
            float angle = VividAdditionalLightData.DefaultCelestialBodyAngularDiameter;
            if (DirectionalRayTracedShadowPass.TryResolveMainDirectionalLight(lightData, out _, out var additional)
                && additional != null) angle = additional.angularDiameter;
            m_SMRTParameters = VirtualShadowMapReceiverQuality.BuildSMRTParameters(settings, angle);
            m_SMRTSettings = VirtualShadowMapReceiverQuality.BuildSMRTSettings(settings);
            m_AdaptiveRays = VirtualShadowMapReceiverQuality.BuildSMRTAdaptiveEnabled(settings, m_SMRTParameters);
            m_Parameters = new Vector4(0,
                shadow.depthBias, shadow.slopeScaleDepthBias, 0);
            m_HasSubstrateClosureBuffer = VividSubstrateMaterialFrameData.ImportClosureBufferOrDummyForPass(
                this,
                frameData,
                camera.actualWidth,
                camera.actualHeight,
                out m_SubstrateClosureBufferHandle);

            if (IsLocalMode(m_ResolvedVisualizationMode))
            {
                var localGrid = VirtualShadowMapPrototypeRuntime.LocalLightGrid;
                var localPipeline = VirtualShadowMapPrototypeRuntime.LocalCasterPipeline;
                var localResolver = VirtualShadowMapPrototypeRuntime.LocalShadowResolver;
                if (localGrid.Active && localPipeline.Active && localResolver.Active
                    && localPipeline.PhysicalPagePool?.rt != null
                    && localResolver.LocalShadowMaskBits?.rt != null)
                {
                    m_LocalSMRTParameters = VirtualShadowMapLocalShadowResolver.BuildLocalSMRTParameters(settings);
                    m_LocalSMRTSettings = VirtualShadowMapLocalShadowResolver.BuildLocalSMRTSettings(settings, BlueNoise.Instance != null);
                    var receiverProjection = camera.GetGPUProjectionMatrix(renderIntoTexture: true);
                    bool orthographic = camera.camera != null && camera.camera.orthographic;
                    m_ReceiverOffsetParameters = orthographic
                        ? new Vector4(0.0005f, 0f, 0.01f, 1f)
                        : new Vector4(0.0005f / Mathf.Abs(receiverProjection.m00),
                            0.015f / Mathf.Abs(receiverProjection.m11), 0f, 0f);
                    m_ReceiverViewForward = -camera.GetViewMatrix().GetRow(2);
                    m_LocalPool = PassRecorder.ImportTextureForPass(this, localPipeline.PhysicalPagePool, AccessFlags.Read);
                    m_LocalMask = PassRecorder.ImportTextureForPass(this, localResolver.LocalShadowMaskBits, AccessFlags.Read);
                    PassRecorder.ImportBufferForPass(this, localPipeline.PageTable, AccessFlags.Read);
                    PassRecorder.ImportBufferForPass(this, localPipeline.PageMetadata, AccessFlags.Read);
                    PassRecorder.ImportBufferForPass(this, localGrid.LocalPageRequestFlags, AccessFlags.Read);
                    PassRecorder.ImportBufferForPass(this, localGrid.UnifiedProjections, AccessFlags.Read);
                    PassRecorder.ImportBufferForPass(this, localGrid.PrunedLightOffsetCount, AccessFlags.Read);
                    PassRecorder.ImportBufferForPass(this, localGrid.PrunedLightIndices, AccessFlags.Read);
                    PassRecorder.ImportBufferForPass(this, localGrid.PunctualLightVSMInfo, AccessFlags.Read);
                    PassRecorder.ImportBufferForPass(this, localGrid.SourceResidentShadingData, AccessFlags.Read);
                    PassRecorder.ImportBufferForPass(this, localGrid.SourcePunctualLights, AccessFlags.Read);
                    PassRecorder.ImportBufferForPass(this, localGrid.SourceLogBaseBuffer, AccessFlags.Read);
                    m_LocalReady = m_LocalPool.IsValid() && m_LocalMask.IsValid();
                }
                return;
            }

            m_PhysicalPool = PassRecorder.ImportTextureForPass(this, VirtualShadowMapPrototypeRuntime.PhysicalPagePool, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PagePressure, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PhysicalReceiverMasks, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PossibleMappedLevels, AccessFlags.Read);
            PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.Projections.PageOffsetsBuffer, AccessFlags.Read);
            m_Table = PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PageTable, AccessFlags.Read);
            m_Metadata = PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PageMetadata, AccessFlags.Read);
            m_RequestFlags = PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PageRequestFlags, AccessFlags.Read);
            m_Projections = PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.Projections.Buffer, AccessFlags.Read);
            m_Ready = m_PhysicalPool.IsValid() && m_Table.IsValid()
                && m_Metadata.IsValid() && m_RequestFlags.IsValid() && m_Projections.IsValid();
        }

        internal void ConfigureOutputSize(int width, int height)
        {
            m_Output.Resize(Mathf.Max(width, 1), Mathf.Max(height, 1));
            m_Data.Resize(Mathf.Max(width, 1), Mathf.Max(height, 1));
        }

        internal static bool IsLocalMode(VSMReceiverDebugMode mode) =>
            mode >= VSMReceiverDebugMode.LocalShadowMask && mode <= VSMReceiverDebugMode.LocalSMRTWork;

        internal static VSMReceiverDebugMode NormalizeMode(VSMReceiverDebugMode mode) =>
            mode >= VSMReceiverDebugMode.PreferredLevel && mode <= VSMReceiverDebugMode.LocalSMRTWork
                ? mode : VSMReceiverDebugMode.TexelFootprint;

        public override void Record(ComputePassContext context)
        {
            if (IsLocalMode(m_ResolvedVisualizationMode))
            {
                if (!m_LocalReady || m_Compute == null || m_LocalKernel < 0
                    || !m_Depth.innerHandle.IsValid() || !m_Normal.innerHandle.IsValid()
                    || !m_Output.innerHandle.IsValid() || !m_Data.innerHandle.IsValid()) return;
                var localGrid = VirtualShadowMapPrototypeRuntime.LocalLightGrid;
                var localPipeline = VirtualShadowMapPrototypeRuntime.LocalCasterPipeline;
                var lcmd = context.cmd;
                BlueNoise.Instance?.Bind(lcmd, m_Compute, m_LocalKernel);
                lcmd.SetComputeTextureParam(m_Compute, m_LocalKernel, DepthId, m_Depth.innerHandle);
                lcmd.SetComputeTextureParam(m_Compute, m_LocalKernel, NormalId, m_Normal.innerHandle);
                bool bindLocalSubstrate = m_HasSubstrateClosureBuffer && m_SubstrateClosureBufferHandle.IsValid();
                lcmd.SetComputeIntParam(m_Compute, SubstrateClosureBufferEnabledId, bindLocalSubstrate ? 1 : 0);
                if (m_SubstrateClosureBufferHandle.IsValid())
                    lcmd.SetComputeTextureParam(m_Compute, m_LocalKernel, SubstrateClosureBufferId, m_SubstrateClosureBufferHandle);
                lcmd.SetComputeTextureParam(m_Compute, m_LocalKernel, PhysicalPoolId, m_LocalPool);
                lcmd.SetComputeTextureParam(m_Compute, m_LocalKernel, VirtualShadowMapLocalShadowResolver.LocalShadowMaskBitsId, m_LocalMask);
                lcmd.SetComputeTextureParam(m_Compute, m_LocalKernel, OutputId, m_Output.innerHandle);
                lcmd.SetComputeTextureParam(m_Compute, m_LocalKernel, DataId, m_Data.innerHandle);
                lcmd.SetComputeBufferParam(m_Compute, m_LocalKernel, TableId, localPipeline.PageTable);
                lcmd.SetComputeBufferParam(m_Compute, m_LocalKernel, MetadataId, localPipeline.PageMetadata);
                lcmd.SetComputeBufferParam(m_Compute, m_LocalKernel, RequestFlagsId, localGrid.LocalPageRequestFlags);
                lcmd.SetComputeBufferParam(m_Compute, m_LocalKernel, VirtualShadowMapProjectionSet.BufferId, localGrid.UnifiedProjections);
                lcmd.SetComputeBufferParam(m_Compute, m_LocalKernel, VirtualShadowMapLocalLightGrid.PrunedLightOffsetCountId, localGrid.PrunedLightOffsetCount);
                lcmd.SetComputeBufferParam(m_Compute, m_LocalKernel, VirtualShadowMapLocalLightGrid.PrunedLightIndicesId, localGrid.PrunedLightIndices);
                lcmd.SetComputeBufferParam(m_Compute, m_LocalKernel, VirtualShadowMapLocalLightGrid.PunctualLightVSMInfoId, localGrid.PunctualLightVSMInfo);
                lcmd.SetComputeBufferParam(m_Compute, m_LocalKernel, VirtualShadowMapLocalLightGrid.ResidentLocalLightShadingDataId, localGrid.SourceResidentShadingData);
                lcmd.SetComputeBufferParam(m_Compute, m_LocalKernel, VirtualShadowMapLocalLightGrid.PunctualLightsId, localGrid.SourcePunctualLights);
                lcmd.SetComputeBufferParam(m_Compute, m_LocalKernel, VirtualShadowMapLocalLightGrid.LogBaseBufferId, localGrid.SourceLogBaseBuffer);
                lcmd.SetComputeIntParam(m_Compute, VirtualShadowMapProjectionSet.CountId, localGrid.UnifiedProjectionCount);
                lcmd.SetComputeIntParam(m_Compute, PageTableEntryCountId, localGrid.UnifiedPageTableEntryCount);
                lcmd.SetComputeIntParam(m_Compute, PageSizeId, VirtualShadowMapPrototypeRuntime.PageSize);
                lcmd.SetComputeIntParam(m_Compute, VirtualShadowMapLocalLightGrid.ClusterCountId, localGrid.ClusterCount);
                lcmd.SetComputeIntParam(m_Compute, VirtualShadowMapLocalLightGrid.PunctualLightCountId, localGrid.PunctualLightCount);
                lcmd.SetComputeIntParam(m_Compute, VirtualShadowMapLocalLightGrid.UseResidentLightGridId, localGrid.UsesResidentLightGrid ? 1 : 0);
                lcmd.SetComputeIntParam(m_Compute, VirtualShadowMapLocalLightGrid.ResidentLocalLightCapacityId, localGrid.ResidentLocalLightCapacity);
                lcmd.SetComputeIntParam(m_Compute, VirtualShadowMapLocalLightGrid.LocalPagePressureEnabledId, 0);
                lcmd.SetComputeIntParam(m_Compute, ModeId, (int)m_ResolvedVisualizationMode);
                lcmd.SetComputeIntParam(m_Compute, DebugLocalLightIndexId, m_ResolvedLocalLightIndex);
                lcmd.SetComputeIntParam(m_Compute, FrameIndexId, m_FrameIndex);
                lcmd.SetComputeIntParam(m_Compute, WidthId, m_Output.desc.Width);
                lcmd.SetComputeIntParam(m_Compute, HeightId, m_Output.desc.Height);
                lcmd.SetComputeMatrixParam(m_Compute, InvViewProjectionId, m_InvViewProjection);
                lcmd.SetComputeMatrixParam(m_Compute, VirtualShadowMapLocalLightGrid.CameraViewMatrixId, localGrid.CameraViewMatrix);
                lcmd.SetComputeVectorParam(m_Compute, VirtualShadowMapLocalLightGrid.CameraViewParamsId, localGrid.CameraViewParams);
                lcmd.SetComputeVectorParam(m_Compute, VirtualShadowMapLocalLightGrid.ClusterParamsId, localGrid.ClusterParams);
                lcmd.SetComputeVectorParam(m_Compute, VirtualShadowMapLocalLightGrid.ClusterDepthParamsId, localGrid.ClusterDepthParams);
                lcmd.SetComputeVectorParam(m_Compute, VirtualShadowMapLocalLightGrid.ClusterZParamsId, localGrid.ClusterZParams);
                lcmd.SetComputeVectorParam(m_Compute, ReceiverOffsetParametersId, m_ReceiverOffsetParameters);
                lcmd.SetComputeVectorParam(m_Compute, ReceiverViewForwardId, m_ReceiverViewForward);
                lcmd.SetComputeVectorParam(m_Compute, VirtualShadowMapLocalShadowResolver.LocalSMRTParametersId, m_LocalSMRTParameters);
                lcmd.SetComputeVectorParam(m_Compute, VirtualShadowMapLocalShadowResolver.LocalSMRTSettingsId, m_LocalSMRTSettings);
                lcmd.DispatchCompute(m_Compute, m_LocalKernel, CoreUtils.DivRoundUp(m_Output.desc.Width, 8), CoreUtils.DivRoundUp(m_Output.desc.Height, 8), 1);
                return;
            }

            if (!m_Ready || m_Compute == null || m_Kernel < 0
                || !VirtualShadowMapPrototypeRuntime.HasReceiverDebugSnapshot(m_CameraId, m_FrameIndex)
                || !m_Depth.innerHandle.IsValid() || !m_Normal.innerHandle.IsValid()
                || !m_Shadow.innerHandle.IsValid() || !m_Output.innerHandle.IsValid() || !m_Data.innerHandle.IsValid()) return;
            var cmd = context.cmd;
            cmd.SetComputeBufferParam(m_Compute, m_Kernel, VirtualShadowMapProjectionSet.PageOffsetsId,
                VirtualShadowMapPrototypeRuntime.Projections.PageOffsetsBuffer);
            cmd.SetComputeBufferParam(m_Compute, m_Kernel, VirtualShadowMapPrototypeRuntime.PossibleMappedLevelsId,
                VirtualShadowMapPrototypeRuntime.PossibleMappedLevels);
            // Availability diagnoses every failed candidate, including skipped ones.
            cmd.SetComputeIntParam(m_Compute, VirtualShadowMapPrototypeRuntime.AvailableLevelHintsEnabledId,
                m_ResolvedVisualizationMode != VSMReceiverDebugMode.Availability
                && m_LevelHintShadowData != null && m_LevelHintShadowData.virtualShadowMapRendered
                && m_LevelHintShadowData.virtualShadowMapLevelHintsRendered && VirtualShadowMapPrototypeRuntime.AvailableLevelHintsEnabled ? 1 : 0);
            BlueNoise.Instance?.Bind(cmd, m_Compute, m_Kernel);
            cmd.SetComputeIntParam(m_Compute, VirtualShadowMapPrototypeRuntime.ReceiverMaskEnabledId, 1);
            cmd.SetComputeBufferParam(m_Compute, m_Kernel, VirtualShadowMapPrototypeRuntime.PhysicalReceiverMasksId,
                VirtualShadowMapPrototypeRuntime.PhysicalReceiverMasks);
            cmd.SetComputeBufferParam(m_Compute, m_Kernel, VirtualShadowMapReceiverQuality.PressureId,
                VirtualShadowMapPrototypeRuntime.PagePressure);
            cmd.SetComputeTextureParam(m_Compute, m_Kernel, DepthId, m_Depth.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_Kernel, NormalId, m_Normal.innerHandle);
            bool bindSubstrate = m_HasSubstrateClosureBuffer && m_SubstrateClosureBufferHandle.IsValid();
            cmd.SetComputeIntParam(m_Compute, SubstrateClosureBufferEnabledId, bindSubstrate ? 1 : 0);
            if (m_SubstrateClosureBufferHandle.IsValid())
                cmd.SetComputeTextureParam(m_Compute, m_Kernel, SubstrateClosureBufferId, m_SubstrateClosureBufferHandle);
            cmd.SetComputeTextureParam(m_Compute, m_Kernel, ShadowId, m_Shadow.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_Kernel, OutputId, m_Output.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_Kernel, DataId, m_Data.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_Kernel, PhysicalPoolId, m_PhysicalPool);
            cmd.SetComputeBufferParam(m_Compute, m_Kernel, TableId, m_Table);
            cmd.SetComputeBufferParam(m_Compute, m_Kernel, MetadataId, m_Metadata);
            cmd.SetComputeBufferParam(m_Compute, m_Kernel, RequestFlagsId, m_RequestFlags);
            cmd.SetComputeBufferParam(m_Compute, m_Kernel, VirtualShadowMapProjectionSet.BufferId, m_Projections);
            cmd.SetComputeIntParam(m_Compute, VirtualShadowMapProjectionSet.CountId, VirtualShadowMapPrototypeRuntime.Projections.Count);
            cmd.SetComputeIntParam(m_Compute, ModeId, (int)m_ResolvedVisualizationMode);
            cmd.SetComputeMatrixParam(m_Compute, VirtualShadowMapReceiverQuality.ViewProjectionId, m_ViewProjection);
            cmd.SetComputeVectorParam(m_Compute, VirtualShadowMapReceiverQuality.ParametersId, m_Quality);
            cmd.SetComputeMatrixParam(m_Compute, InvViewProjectionId, m_InvViewProjection);
            cmd.SetComputeVectorParam(m_Compute, ParametersId, m_Parameters);
            cmd.SetComputeVectorParam(m_Compute, VirtualShadowMapReceiverQuality.SMRTParametersId, m_SMRTParameters);
            cmd.SetComputeVectorParam(m_Compute, VirtualShadowMapReceiverQuality.SMRTSettingsId, m_SMRTSettings);
            cmd.SetComputeVectorParam(m_Compute, HistoryParametersId, new Vector4(0, m_AdaptiveRays ? 1 : 0, 4, 0));
            cmd.SetComputeIntParam(m_Compute, VirtualShadowMapReceiverQuality.SMRTSampleIndexOffsetId, m_SMRTSampleIndexOffset);
            cmd.SetComputeIntParam(m_Compute, FrameIndexId, m_FrameIndex);
            cmd.SetComputeIntParam(m_Compute, WidthId, m_Output.desc.Width);
            cmd.SetComputeIntParam(m_Compute, HeightId, m_Output.desc.Height);
            cmd.SetComputeIntParam(m_Compute, EnabledId, 1);
            cmd.SetComputeIntParam(m_Compute, ResolutionId, VirtualShadowMapPrototypeRuntime.VirtualResolution);
            cmd.SetComputeIntParam(m_Compute, PageSizeId, VirtualShadowMapPrototypeRuntime.PageSize);
            cmd.SetComputeIntParam(m_Compute, PagesPerAxisId, VirtualShadowMapPrototypeRuntime.PagesPerAxis);
            cmd.SetComputeIntParam(m_Compute, PagesPerRowId, VirtualShadowMapPrototypeRuntime.PhysicalPagesPerRow);
            cmd.DispatchCompute(m_Compute, m_Kernel, CoreUtils.DivRoundUp(m_Output.desc.Width, 8), CoreUtils.DivRoundUp(m_Output.desc.Height, 8), 1);
        }

        public override void Dispose()
        {
            m_Compute = null;
            m_Kernel = -1;
            m_LocalKernel = -1;
            m_Ready = false;
            m_LocalReady = false;
            m_PhysicalPool = default;
            m_LocalPool = default;
            m_LocalMask = default;
            m_SubstrateClosureBufferHandle = default;
            m_HasSubstrateClosureBuffer = false;
            m_Table = m_Metadata = m_RequestFlags = m_Projections = default;
        }
    }
}
