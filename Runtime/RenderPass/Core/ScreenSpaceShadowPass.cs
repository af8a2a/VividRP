using VividRP.Runtime.VirtualShadowMap;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Scripting.APIUpdating;

namespace VividRP.Runtime.RenderPass.Core
{
    [FrameResourceSlot(FrameResourceSlots.SubstrateClosureBufferName, AccessFlags.Read, Optional = true)]
    [FrameResourceSlot(FrameResourceSlots.VirtualShadowMapLocalMaskName, AccessFlags.ReadWrite, Optional = true)]
    [MovedFrom(true, sourceNamespace: "VividRP.Runtime.RenderPass.Core", sourceAssembly: "VividRP.Runtime", sourceClassName: "CSMShadowResolvePass")]
    public sealed class ScreenSpaceShadowPass : ComputePass, IBlueNoiseConsumerPass
    {
#if UNITY_EDITOR
        // Opt-in diagnostics run after resolve with this camera's live graph resources.
        // No subscriber means no texture resolution, dispatch, readback, or allocation.
        internal static event System.Action<ComputePassContext, Texture, Texture, Texture> EditorReceiverCapture;
        internal static event System.Action<ScreenSpaceShadowPass, ComputePassContext, int, int> EditorSMRTCostCapture;
#endif
        private const int ThreadGroupSizeX = 8;
        private const int ThreadGroupSizeY = 8;
        private const string KernelName = "ScreenSpaceShadow";

        private static readonly int DepthTextureId = Shader.PropertyToID("_DepthTexture");
        private static readonly int GBuffer1Id = Shader.PropertyToID("_GBuffer1");
        private static readonly int SubstrateClosureBufferId = Shader.PropertyToID("_SubstrateClosureBuffer");
        private static readonly int SubstrateClosureBufferEnabledId = Shader.PropertyToID("_SubstrateClosureBufferEnabled");
        private static readonly int CSMShadowAtlasId = Shader.PropertyToID("_CSMShadowAtlas");
        private static readonly int VSMPhysicalPagePoolId =
            Shader.PropertyToID("_VSMPhysicalPagePool");

        private static readonly int VSMPrototypePageTableId = Shader.PropertyToID("_VSMPrototypePageTable");
        private static readonly int VSMPrototypePageMetadataId = Shader.PropertyToID("_VSMPrototypePageMetadata");
        private static readonly int VSMPrototypeEnabledId = Shader.PropertyToID("_VSMPrototypeEnabled");
        private static readonly int VSMReceiverParametersId = Shader.PropertyToID("_VSMReceiverParameters");
        private static readonly int VSMPrototypeRequestEnabledId = Shader.PropertyToID("_VSMPrototypeRequestEnabled");
        private static readonly int VSMPrototypePageSizeId = Shader.PropertyToID("_VSMPrototypePageSize");
        private static readonly int VSMPrototypeVirtualResolutionId = Shader.PropertyToID("_VSMPrototypeVirtualResolution");
        private static readonly int VSMPrototypePagesPerAxisId = Shader.PropertyToID("_VSMPrototypePagesPerAxis");
        private static readonly int VSMPrototypePhysicalPagesPerRowId = Shader.PropertyToID("_VSMPrototypePhysicalPagesPerRow");
        private static readonly int VSMPrototypePageTableEntryCountId = Shader.PropertyToID("_VSMPrototypePageTableEntryCount");
        private static readonly int DirectionalShadowTextureId = Shader.PropertyToID("_DirectionalShadowTexture");
        private static readonly int CSMShadowFilterSourceId = Shader.PropertyToID("_CSMShadowFilterSource");
        private static readonly int CSMShadowFilterTextureId = Shader.PropertyToID("_CSMShadowFilterTexture");
        private static readonly int CSMViewProjMatricesId = Shader.PropertyToID("_CSMViewProjMatrices");
        private static readonly int CSMCascadeSpheresId = Shader.PropertyToID("_CSMCascadeSpheres");
        private static readonly int CSMCascadeCountId = Shader.PropertyToID("_CSMCascadeCount");
        private static readonly int CSMMaxShadowDistanceId = Shader.PropertyToID("_CSMMaxShadowDistance");
        private static readonly int CSMNormalBiasId = Shader.PropertyToID("_CSMNormalBias");
        private static readonly int CSMInvViewProjMatrixId = Shader.PropertyToID("_CSMInvViewProjMatrix");
        private static readonly int CSMOutputWidthId = Shader.PropertyToID("_CSMOutputWidth");
        private static readonly int CSMOutputHeightId = Shader.PropertyToID("_CSMOutputHeight");
        private static readonly int CSMLightDirectionWSId = Shader.PropertyToID("_CSMLightDirectionWS");
        private static readonly int CSMCascadeResolutionId = Shader.PropertyToID("_CSMCascadeResolution");
        private static readonly int CSMCascadeWorldTexelSizesId = Shader.PropertyToID("_CSMCascadeWorldTexelSizes");
        private static readonly int CSMCascadeBordersId = Shader.PropertyToID("_CSMCascadeBorders");
        private static readonly int CSMShadowQualityId = Shader.PropertyToID("_CSMShadowQuality");
        private static readonly int CSMLightAngularDiameterId = Shader.PropertyToID("_CSMLightAngularDiameter");
        private static readonly int CSMFrameIndexId = Shader.PropertyToID("_CSMFrameIndex");
        private static readonly int CSMPCSSBlockerSampleCountId = Shader.PropertyToID("_CSMPCSSBlockerSampleCount");
        private static readonly int CSMPCSSFilterSampleCountId = Shader.PropertyToID("_CSMPCSSFilterSampleCount");
        private static readonly int CSMPCSSMaxPenumbraSizeId = Shader.PropertyToID("_CSMPCSSMaxPenumbraSize");
        private static readonly int CSMPCSSMaxSamplingDistanceId = Shader.PropertyToID("_CSMPCSSMaxSamplingDistance");
        private static readonly int CSMPCSSMinFilterSizeTexelsId = Shader.PropertyToID("_CSMPCSSMinFilterSizeTexels");
        private static readonly int CSMPCSSMinFilterMaxAngularDiameterId = Shader.PropertyToID("_CSMPCSSMinFilterMaxAngularDiameter");
        private static readonly int CSMPCSSBlockerSearchAngularDiameterId = Shader.PropertyToID("_CSMPCSSBlockerSearchAngularDiameter");
        private static readonly int CSMPCSSBlockerSamplingClumpExponentId = Shader.PropertyToID("_CSMPCSSBlockerSamplingClumpExponent");

        [RenderGraphResource(Name = "Depth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DepthTexture;

        [RenderGraphResource(Name = "GBuffer1", Access = AccessFlags.Read)]
        private RenderGraphTexture m_GBuffer1;

        [RenderGraphResource(Name = "CSMShadowAtlas", Access = AccessFlags.Read)]
        private RenderGraphTexture m_CSMShadowAtlas;

        [RenderGraphResource(Name = "DirectionalShadowTexture", Access = AccessFlags.Write)]
        private RenderGraphTexture m_DirectionalShadowTexture;

        [RenderGraphResource(Name = "CSMShadowFilterTexture", Access = AccessFlags.ReadWrite)]
        [TransientResource]
        private RenderGraphTexture m_FilterTexture;

        // The camera history service owns the persistent textures. These wrappers are
        // bound explicitly so existing graph assets need no new resource connections.
        private readonly RenderGraphTexture m_VSMHistoryPrevious = RenderGraphTexture.CreateInput("VSMShadowHistory", GraphicsFormat.R16G16B16A16_SFloat);
        private readonly RenderGraphTexture m_VSMHistoryCurrent = RenderGraphTexture.CreateOutput("VSMShadowHistory", GraphicsFormat.R16G16B16A16_SFloat);
        private readonly RenderGraphTexture m_VSMDepthPrevious = RenderGraphTexture.CreateInput("VSMShadowHistoryDepth", GraphicsFormat.R32_SFloat);
        private readonly RenderGraphTexture m_VSMDepthCurrent = RenderGraphTexture.CreateOutput("VSMShadowHistoryDepth", GraphicsFormat.R32_SFloat);
        private static readonly CameraHistoryId VSMHistoryId = CameraHistoryId.Create("VSMShadowHistory");
        private static readonly CameraHistoryId VSMDepthHistoryId = CameraHistoryId.Create("VSMShadowHistoryDepth");
        private static readonly int VSMHistoryPreviousId = Shader.PropertyToID("_VSMHistoryPrevious");
        private static readonly int VSMHistoryCurrentId = Shader.PropertyToID("_VSMHistoryCurrent");
        private static readonly int VSMDepthPreviousId = Shader.PropertyToID("_VSMDepthPrevious");
        private static readonly int VSMDepthCurrentId = Shader.PropertyToID("_VSMDepthCurrent");
        private static readonly int VSMHistoryParametersId = Shader.PropertyToID("_VSMHistoryParameters");
        private static readonly int VSMPreviousViewProjectionId = Shader.PropertyToID("_VSMPreviousViewProjection");
        private static readonly int VSMPreviousViewId = Shader.PropertyToID("_VSMPreviousView");
        private static readonly int VSMCurrentViewId = Shader.PropertyToID("_VSMCurrentView");
        private static readonly int VSMReceiverOffsetParametersId = Shader.PropertyToID("_VSMReceiverOffsetParameters");
        private static readonly int VSMReceiverViewForwardId = Shader.PropertyToID("_VSMReceiverViewForward");
        private Vector4 m_VSMReceiverOffsetParameters, m_VSMReceiverViewForward;
        private readonly CameraRelativeSystem<ShadowHistoryState> m_ShadowHistoryStates = new();
        internal sealed class ShadowHistoryState : CameraRelativeState
        {
            internal Vector4 SMRTSettings;
            internal Matrix4x4 ViewProjection, View;
            internal Vector4 Light, Receiver, Quality, SMRT;
            internal Vector4 Layout, FilterSettings;
            internal bool Adaptive;
            public override void Dispose() { }
        }
        private ShadowHistoryState m_ShadowHistoryState;
        private CameraHistoryTexture m_ShadowHistory, m_ShadowDepthHistory;
        private bool m_EnableVSMTemporal, m_HasVSMHistory, m_EnableAdaptiveRays;
        private Matrix4x4 m_PreviousViewProjection, m_PreviousView, m_CurrentView;
        private Vector4 m_VSMHistoryLayout, m_VSMHistoryFilterSettings;
        private int m_VSMTemporalKernel = -1;
        private readonly int[] m_SMRTPermutations = new int[12];
        private int m_VSMKernel = -1;
        private int m_VSMAdaptiveKernel = -1;
        private int m_VSMHintsKernel = -1;
        private int m_VSMAdaptiveHintsKernel = -1;
        private int m_VSMLocalResolveKernel = -1;
        private int m_VSMLocalResolvePunctualKernel = -1;
        private int m_VSMLocalResolvePunctualS2Kernel = -1;
        private int m_VSMLocalResolvePunctualS4Kernel = -1;
        private int m_VSMLocalResolveAllS4Kernel = -1;
        private int m_VSMResetLocalResolveArgsKernel = -1;
        private int m_VSMBuildLocalResolveTilesKernel = -1;
        private bool m_VSMLocalResolveActive;
        private VirtualShadowMapVolume m_CachedCsmSettings;

        private ComputeShader m_ResolveCompute;
        private int m_Kernel = -1;
        private int m_VSMBilateralFilterHKernel = -1;
        private int m_VSMBilateralFilterVKernel = -1;
        private bool m_IsActive;
        private bool m_EnableBilateralDenoise;
        private bool m_VirtualShadowMapPrototypeActive;
        private Vector4 m_VSMReceiverParameters;
        private Vector4 m_VSMReceiverQuality;
        private Vector4 m_VSMSMRTParameters, m_VSMSMRTSettings;
        private TextureHandle m_VSMPhysicalPagePool;
        private TextureHandle m_SubstrateClosureBufferHandle;
        private bool m_HasSubstrateClosureBuffer;

        private BufferHandle m_VirtualShadowMapPrototypePageTable;
        private BufferHandle m_VirtualShadowMapPrototypePageMetadata;
        private int m_DispatchGroupCountX = 1;
        private int m_DispatchGroupCountY = 1;
        private Matrix4x4 m_ViewProjMatrix = Matrix4x4.identity;
        private Matrix4x4 m_InvViewProjMatrix = Matrix4x4.identity;
        private Vector4 m_LightDirectionWS;

        // Cached shadow data for shader upload
        private VividShadowData m_LevelHintShadowData;
        private readonly Matrix4x4[] m_ViewProjMatrices = new Matrix4x4[VividShadowData.MaxCascadeCount];
        private readonly Vector4[] m_CascadeSpheres = new Vector4[VividShadowData.MaxCascadeCount];
        private Vector4 m_CascadeWorldTexelSizes = Vector4.zero;
        private Vector4 m_CascadeBorders = Vector4.zero;
        private int m_CascadeCount;
        private float m_MaxShadowDistance;
        private float m_NormalBias;
        private int m_CascadeResolution;
        private int m_ShadowQuality = (int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.Low;
        private float m_LightAngularDiameter = VividAdditionalLightData.DefaultCelestialBodyAngularDiameter;
        private int m_FrameIndex;
        private int m_SMRTSampleIndexOffset;
        private ulong m_CameraEntityId;
        private int m_PCSSBlockerSampleCount = VividAdditionalLightData.DefaultDirLightPCSSBlockerSampleCount;
        private int m_PCSSFilterSampleCount = VividAdditionalLightData.DefaultDirLightPCSSFilterSampleCount;
        private float m_PCSSMaxPenumbraSize = VividAdditionalLightData.DefaultDirLightPCSSMaxPenumbraSize;
        private float m_PCSSMaxSamplingDistance = VividAdditionalLightData.DefaultDirLightPCSSMaxSamplingDistance;
        private float m_PCSSMinFilterSizeTexels = VividAdditionalLightData.DefaultDirLightPCSSMinFilterSizeTexels;
        private float m_PCSSMinFilterMaxAngularDiameter = VividAdditionalLightData.DefaultDirLightPCSSMinFilterMaxAngularDiameter;
        private float m_PCSSBlockerSearchAngularDiameter = VividAdditionalLightData.DefaultDirLightPCSSBlockerSearchAngularDiameter;
        private float m_PCSSBlockerSamplingClumpExponent = VividAdditionalLightData.DefaultDirLightPCSSBlockerSamplingClumpExponent;

        public ScreenSpaceShadowPass()
        {
            profilingSampler = new ProfilingSampler(nameof(ScreenSpaceShadowPass));
            m_DepthTexture = RenderGraphTexture.CreateInput("Depth", GraphicsFormat.None, DepthBits.Depth32);
            m_GBuffer1 = RenderGraphTexture.CreateInput("GBuffer1", GraphicsFormat.A2B10G10R10_UNormPack32);
            m_CSMShadowAtlas = RenderGraphTexture.CreateInput("CSMShadowAtlas", GraphicsFormat.None, DepthBits.Depth16);
            m_CSMShadowAtlas.desc.IsShadowMap = true;
            m_CSMShadowAtlas.desc.Dimension = TextureDimension.Tex2DArray;
            m_CSMShadowAtlas.desc.Slices = VividShadowData.MaxCascadeCount;
            m_DirectionalShadowTexture = RenderGraphTexture.CreateOutput("DirectionalShadowTexture", GraphicsFormat.R16_SFloat);
            m_DirectionalShadowTexture.desc.ClearBuffer = true;
            m_DirectionalShadowTexture.desc.ClearColor = Color.white;
            m_DirectionalShadowTexture.desc.FilterMode = FilterMode.Point;
            m_DirectionalShadowTexture.desc.WrapMode = TextureWrapMode.Clamp;
            m_DirectionalShadowTexture.desc.EnableRandomWrite = true;
            m_FilterTexture = RenderGraphTexture.CreateOutput("CSMShadowFilterTexture", GraphicsFormat.R16_SFloat);
            m_FilterTexture.desc.ClearBuffer = false;
            m_FilterTexture.desc.ClearColor = Color.white;
            m_FilterTexture.desc.FilterMode = FilterMode.Point;
            m_FilterTexture.desc.WrapMode = TextureWrapMode.Clamp;
            m_FilterTexture.desc.EnableRandomWrite = true;
        }

        public override void Create()
        {
            m_ResolveCompute = PipelineResourceManager.Get<VividRPCoreResources>()?.ScreenSpaceShadowCompute;

            if (m_ResolveCompute == null)
            {
                Debug.LogWarning(
                    $"[VividRP] Could not find compute shader resource for {nameof(ScreenSpaceShadowPass)}.");
                return;
            }

            m_Kernel = FindKernelOrInvalid(m_ResolveCompute, KernelName);
            m_VSMBilateralFilterHKernel = FindKernelOrInvalid(m_ResolveCompute, "VSMShadowBilateralFilterH");
            m_VSMBilateralFilterVKernel = FindKernelOrInvalid(m_ResolveCompute, "VSMShadowBilateralFilterV");
            m_VSMTemporalKernel = FindKernelOrInvalid(m_ResolveCompute, "VSMShadowTemporalV");
            m_VSMKernel = FindKernelOrInvalid(m_ResolveCompute, "VSMShadowResolve");
            for (int i = 0; i < m_SMRTPermutations.Length; i++)
                m_SMRTPermutations[i] = FindKernelOrInvalid(m_ResolveCompute, "VSMShadowResolveUE" + i);
            m_VSMAdaptiveKernel = FindKernelOrInvalid(m_ResolveCompute, "VSMShadowResolveAdaptive");
            m_VSMHintsKernel = FindKernelOrInvalid(m_ResolveCompute, "VSMShadowResolveHints");
            m_VSMAdaptiveHintsKernel = FindKernelOrInvalid(m_ResolveCompute, "VSMShadowResolveAdaptiveHints");
            m_VSMLocalResolveKernel = FindKernelOrInvalid(m_ResolveCompute, VirtualShadowMapLocalShadowResolver.ResolveLocalKernelName);
            m_VSMLocalResolvePunctualKernel = FindKernelOrInvalid(m_ResolveCompute, VirtualShadowMapLocalShadowResolver.ResolveLocalPunctualKernelName);
            m_VSMLocalResolvePunctualS2Kernel = FindKernelOrInvalid(m_ResolveCompute, VirtualShadowMapLocalShadowResolver.ResolveLocalPunctualS2KernelName);
            m_VSMLocalResolvePunctualS4Kernel = FindKernelOrInvalid(m_ResolveCompute, VirtualShadowMapLocalShadowResolver.ResolveLocalPunctualS4KernelName);
            m_VSMLocalResolveAllS4Kernel = FindKernelOrInvalid(m_ResolveCompute, VirtualShadowMapLocalShadowResolver.ResolveLocalAllS4KernelName);
            m_VSMResetLocalResolveArgsKernel = FindKernelOrInvalid(m_ResolveCompute, VirtualShadowMapLocalShadowResolver.ResetResolveArgsKernelName);
            m_VSMBuildLocalResolveTilesKernel = FindKernelOrInvalid(m_ResolveCompute, VirtualShadowMapLocalShadowResolver.BuildResolveTilesKernelName);
        }

        public override void Prepare(ContextContainer frameData)
        {
            m_EnableVSMTemporal = m_HasVSMHistory = m_EnableAdaptiveRays = false;
            m_ShadowHistory = m_ShadowDepthHistory = null;
            m_ShadowHistoryState = null;
            m_IsActive = false;
            m_EnableBilateralDenoise = false;
            m_VirtualShadowMapPrototypeActive = false;
            m_VSMPhysicalPagePool = default;
            m_SubstrateClosureBufferHandle = default;
            m_HasSubstrateClosureBuffer = false;

            m_VirtualShadowMapPrototypePageTable = default;
            m_VirtualShadowMapPrototypePageMetadata = default;
            m_LightDirectionWS = Vector4.zero;
            m_ViewProjMatrix = Matrix4x4.identity;
            m_InvViewProjMatrix = Matrix4x4.identity;
            m_ShadowQuality = (int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.Low;
            m_LightAngularDiameter = VividAdditionalLightData.DefaultCelestialBodyAngularDiameter;
            m_FrameIndex = 0;
            m_SMRTSampleIndexOffset = 0;
            m_CameraEntityId = 0ul;
            m_CascadeWorldTexelSizes = Vector4.zero;
            m_CascadeBorders = Vector4.zero;
            m_PCSSBlockerSampleCount = VividAdditionalLightData.DefaultDirLightPCSSBlockerSampleCount;
            m_PCSSFilterSampleCount = VividAdditionalLightData.DefaultDirLightPCSSFilterSampleCount;
            m_PCSSMaxPenumbraSize = VividAdditionalLightData.DefaultDirLightPCSSMaxPenumbraSize;
            m_PCSSMaxSamplingDistance = VividAdditionalLightData.DefaultDirLightPCSSMaxSamplingDistance;
            m_PCSSMinFilterSizeTexels = VividAdditionalLightData.DefaultDirLightPCSSMinFilterSizeTexels;
            m_PCSSMinFilterMaxAngularDiameter = VividAdditionalLightData.DefaultDirLightPCSSMinFilterMaxAngularDiameter;
            m_PCSSBlockerSearchAngularDiameter = VividAdditionalLightData.DefaultDirLightPCSSBlockerSearchAngularDiameter;
            m_PCSSBlockerSamplingClumpExponent = VividAdditionalLightData.DefaultDirLightPCSSBlockerSamplingClumpExponent;

            var cameraData = frameData.GetOrCreate<VividCameraData>();
            var width = cameraData.actualWidth;
            var height = cameraData.actualHeight;

            m_DirectionalShadowTexture.Resize(width, height);
            m_DirectionalShadowTexture.desc.ClearBuffer = true;
            m_FilterTexture.Resize(1, 1);
            m_FilterTexture.desc.ClearBuffer = false;
            m_DispatchGroupCountX = CoreUtils.DivRoundUp(width, ThreadGroupSizeX);
            m_DispatchGroupCountY = CoreUtils.DivRoundUp(height, ThreadGroupSizeY);
            m_HasSubstrateClosureBuffer = VividSubstrateMaterialFrameData.ImportClosureBufferOrDummyForPass(
                this,
                frameData,
                width,
                height,
                out m_SubstrateClosureBufferHandle);

            var shadowData = frameData.GetOrCreate<VividShadowData>();
            m_LevelHintShadowData = shadowData;
            var csmSettings = VividVolumeManagerUtility.GetVirtualShadowMapVolume();
            m_CachedCsmSettings = csmSettings;
            m_ViewProjMatrix = cameraData.GetGPUViewProjectionMatrix(renderIntoTexture: true);
            m_InvViewProjMatrix = m_ViewProjMatrix.inverse;
            var receiverProjection = cameraData.GetGPUProjectionMatrix(renderIntoTexture: true);
            bool orthographic = cameraData.camera != null && cameraData.camera.orthographic;
            m_VSMReceiverOffsetParameters = orthographic
                ? new Vector4(0.0005f, 0, 0.01f, 1)
                : new Vector4(0.0005f / Mathf.Abs(receiverProjection.m00),
                    0.015f / Mathf.Abs(receiverProjection.m11), 0, 0);
            m_VSMReceiverViewForward = -cameraData.GetViewMatrix().GetRow(2);
            m_FrameIndex = cameraData.frameIndex >= 0
                ? cameraData.frameIndex
                : Time.frameCount;

            if (m_VSMLocalResolveKernel >= 0
                && VirtualShadowMapPrototypeRuntime.LocalLightGrid.Active
                && VirtualShadowMapPrototypeRuntime.LocalCasterPipeline.Active)
            {
                m_VSMLocalResolveActive = VirtualShadowMapPrototypeRuntime.LocalShadowResolver.PrepareForResolvePass(
                    this,
                    width,
                    height,
                    VirtualShadowMapPrototypeRuntime.LocalLightGrid,
                    VirtualShadowMapPrototypeRuntime.LocalCasterPipeline);
            }
            else
            {
                m_VSMLocalResolveActive = false;
                VirtualShadowMapPrototypeRuntime.LocalShadowResolver.Disable();
            }

            if (!shadowData.isCSMActive)
                return;

            m_IsActive = true;
            // Full-screen resolve kernels write every pixel (including sky = 1.0); only clear to white when inactive.
            m_DirectionalShadowTexture.desc.ClearBuffer = m_Kernel < 0;

            m_CascadeCount = shadowData.cascadeCount;
            m_MaxShadowDistance = shadowData.maxShadowDistance;
            m_NormalBias = shadowData.normalBias;
            m_CascadeResolution = shadowData.cascadeResolution;
            m_CascadeWorldTexelSizes = Vector4.zero;
            m_CascadeBorders = Vector4.zero;
            m_CameraEntityId = cameraData.camera != null
                ? EntityId.ToULong(cameraData.camera.GetEntityId())
                : 0ul;

            for (int i = 0; i < VividShadowData.MaxCascadeCount; i++)
            {
                m_ViewProjMatrices[i] = shadowData.viewProjMatrices[i];
                m_CascadeSpheres[i] = shadowData.cascadeSpheres[i];
                m_CascadeWorldTexelSizes[i] = shadowData.cascadeWorldTexelSizes[i];
                m_CascadeBorders[i] = shadowData.cascadeBorders[i];
            }

            var lightData = frameData.GetOrCreate<VividLightData>();
            if (lightData.hasMainDirectionalLight)
            {
                var dir = lightData.mainDirectionalLight.directionWS;
                m_LightDirectionWS = new Vector4(dir.x, dir.y, dir.z, 0f);

                if (DirectionalRayTracedShadowPass.TryResolveMainDirectionalLight(lightData, out _, out var additionalLightData)
                    && additionalLightData != null)
                {
                    m_ShadowQuality = (int)additionalLightData.screenSpaceShadowQuality;
                    m_LightAngularDiameter = Mathf.Max(additionalLightData.angularDiameter, 0.0f);
                    m_PCSSBlockerSampleCount = additionalLightData.dirLightPCSSBlockerSampleCount;
                    m_PCSSFilterSampleCount = additionalLightData.dirLightPCSSFilterSampleCount;
                    m_PCSSMaxPenumbraSize = additionalLightData.dirLightPCSSMaxPenumbraSize;
                    m_PCSSMaxSamplingDistance = additionalLightData.dirLightPCSSMaxSamplingDistance;
                    m_PCSSMinFilterSizeTexels = additionalLightData.dirLightPCSSMinFilterSizeTexels;
                    m_PCSSMinFilterMaxAngularDiameter = additionalLightData.dirLightPCSSMinFilterMaxAngularDiameter;
                    m_PCSSBlockerSearchAngularDiameter = additionalLightData.dirLightPCSSBlockerSearchAngularDiameter;
                    m_PCSSBlockerSamplingClumpExponent = additionalLightData.dirLightPCSSBlockerSamplingClumpExponent;
                }
            }

            m_SMRTSampleIndexOffset = VirtualShadowMapReceiverQuality.BuildSMRTSampleIndexOffset(
                csmSettings, cameraData.additionalData, m_FrameIndex);
            m_VSMReceiverQuality = VirtualShadowMapReceiverQuality.BuildParameters(csmSettings, cameraData, shadowData.clipmaps.Resolution);
            m_VSMSMRTParameters = VirtualShadowMapReceiverQuality.BuildSMRTParameters(csmSettings, m_LightAngularDiameter);
            m_VSMSMRTSettings = VirtualShadowMapReceiverQuality.BuildSMRTSettings(csmSettings);
            bool enableVSMPcf = csmSettings != null && csmSettings.virtualShadowMapPCF.value;
            m_VSMReceiverParameters = new Vector4(enableVSMPcf ? 1.0f : 0.0f,
                shadowData.depthBias, shadowData.slopeScaleDepthBias,
                0);
            m_EnableBilateralDenoise = csmSettings != null && csmSettings.screenSpaceShadowDenoise.value;

            if (VirtualShadowMapPrototypeRuntime.EnsurePhysicalPageForBinding())
            {
                PassRecorder.ImportBufferForPass(this,
                    VirtualShadowMapPrototypeRuntime.Projections.Buffer, AccessFlags.Read);
                PassRecorder.ImportBufferForPass(this,
                    VirtualShadowMapPrototypeRuntime.PagePressure, AccessFlags.Read);
                m_VSMPhysicalPagePool = PassRecorder.ImportTextureForPass(
                    this,
                    VirtualShadowMapPrototypeRuntime.PhysicalPagePool,
                    AccessFlags.Read);

                m_VirtualShadowMapPrototypePageTable = PassRecorder.ImportBufferForPass(
                    this,
                    VirtualShadowMapPrototypeRuntime.PageTable,
                    AccessFlags.Read);
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PhysicalReceiverMasks, AccessFlags.Read);
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.PossibleMappedLevels, AccessFlags.Read);
                PassRecorder.ImportBufferForPass(this, VirtualShadowMapPrototypeRuntime.Projections.PageOffsetsBuffer, AccessFlags.Read);
                m_VirtualShadowMapPrototypePageMetadata = PassRecorder.ImportBufferForPass(
                    this,
                    VirtualShadowMapPrototypeRuntime.PageMetadata,
                    AccessFlags.Read);
            }

            if (csmSettings != null
                && csmSettings.UseVirtualShadowMaps
                && VirtualShadowMapPrototypeRuntime.IsSupportedOnCurrentPlatform()
                && VirtualShadowMapPrototypeRuntime.IsFramePrepared
                && m_VSMPhysicalPagePool.IsValid()
                && m_VirtualShadowMapPrototypePageTable.IsValid())
            {
                m_VirtualShadowMapPrototypeActive = true;
                m_EnableAdaptiveRays = VirtualShadowMapReceiverQuality.BuildSMRTAdaptiveEnabled(
                    csmSettings, m_VSMSMRTParameters) && m_VSMAdaptiveKernel >= 0;
                // Keep UE raw visibility when scene temporal AA (TAA/TSR/DLSS/FSR3/STP) is active.
                // Without temporal AA, opt-in Screen Space Denoise enables edge-preserving bilateral
                // filtering (and optional short-history temporal accumulation for SMRT).
                bool allowVSMDenoise = ShouldEnableVSMDenoise(csmSettings, cameraData.additionalData)
                    && m_VSMBilateralFilterHKernel >= 0
                    && m_VSMBilateralFilterVKernel >= 0;
                m_EnableBilateralDenoise = allowVSMDenoise;
                if (m_EnableBilateralDenoise)
                    m_FilterTexture.Resize(width, height);
                m_EnableVSMTemporal = m_HasVSMHistory = false;
                if (allowVSMDenoise
                    && m_VSMTemporalKernel >= 0
                    && cameraData.camera != null
                    && ShouldEnableVSMTemporalDenoise(csmSettings, cameraData.additionalData, m_VSMSMRTParameters))
                {
                    PrepareVSMHistory(cameraData, frameData.GetOrCreate<VividTemporalData>(), csmSettings);
                }
            }
        }

        internal static bool ShouldEnableVSMDenoise(
            VirtualShadowMapVolume settings,
            VividAdditionalCameraData additionalCameraData)
        {
            if (settings == null || !settings.screenSpaceShadowDenoise.value)
                return false;
            return additionalCameraData == null || !additionalCameraData.usesTemporalAntialiasing;
        }

        internal static bool ShouldEnableVSMTemporalDenoise(
            VirtualShadowMapVolume settings,
            VividAdditionalCameraData additionalCameraData,
            Vector4 smrtParameters)
        {
            return ShouldEnableVSMDenoise(settings, additionalCameraData)
                && settings.virtualShadowMapSMRTTemporalDenoise.value
                && smrtParameters.x > 0.0f
                && smrtParameters.w > 0.0f;
        }

        private void PrepareVSMHistory(VividCameraData cameraData, VividTemporalData temporal,
            VirtualShadowMapVolume settings)
        {
            m_ShadowHistoryStates.PurgeDestroyedCameras();
            m_ShadowHistoryState = m_ShadowHistoryStates.GetOrCreateBase(cameraData.camera);
            m_CurrentView = cameraData.camera.worldToCameraMatrix;
            m_PreviousViewProjection = m_ShadowHistoryState.ViewProjection;
            m_PreviousView = m_ShadowHistoryState.View;
            m_VSMHistoryLayout = new Vector4(VirtualShadowMapPrototypeRuntime.VirtualResolution,
                VirtualShadowMapPrototypeRuntime.PhysicalPageCapacity, settings.virtualShadowMapClipmapFirstLevel.value,
                settings.maxShadowDistance.value);
            m_VSMHistoryFilterSettings = new Vector4(m_NormalBias, settings.virtualShadowMapTransition.value,
                settings.virtualShadowMapClipmapLastLevel.value, settings.virtualShadowMapClipmapZRangeScale.value);
            ConfigureHistoryDescriptor(m_VSMHistoryCurrent.desc, cameraData.actualWidth, cameraData.actualHeight);
            ConfigureHistoryDescriptor(m_VSMDepthCurrent.desc, cameraData.actualWidth, cameraData.actualHeight);
            bool signalValid = CameraHistoryRenderGraphBridge.PrepareTexturePair(this, cameraData.camera,
                VSMHistoryId, m_VSMHistoryPrevious, m_VSMHistoryCurrent, m_VSMHistoryCurrent.desc, out m_ShadowHistory);
            bool depthValid = CameraHistoryRenderGraphBridge.PrepareTexturePair(this, cameraData.camera,
                VSMDepthHistoryId, m_VSMDepthPrevious, m_VSMDepthCurrent, m_VSMDepthCurrent.desc, out m_ShadowDepthHistory);
            m_EnableVSMTemporal = m_ShadowHistory != null && m_ShadowDepthHistory != null;
            m_HasVSMHistory = signalValid && depthValid && !temporal.isFirstFrame
                && !temporal.resetPostProcessingHistory
                && m_ShadowHistoryState.Light == m_LightDirectionWS
                && m_ShadowHistoryState.Receiver == m_VSMReceiverParameters
                && m_ShadowHistoryState.Quality == m_VSMReceiverQuality
                && m_ShadowHistoryState.SMRTSettings == m_VSMSMRTSettings
                && m_ShadowHistoryState.SMRT == m_VSMSMRTParameters
                && m_ShadowHistoryState.Layout == m_VSMHistoryLayout
                && m_ShadowHistoryState.FilterSettings == m_VSMHistoryFilterSettings
                && m_ShadowHistoryState.Adaptive == m_EnableAdaptiveRays;
        }

        internal static void ConfigureHistoryDescriptor(RenderGraphTextureDesc descriptor, int width, int height)
        {
            descriptor.Width = width;
            descriptor.Height = height;
            descriptor.ClearBuffer = false;
            descriptor.EnableRandomWrite = true;
            descriptor.FilterMode = FilterMode.Point;
            descriptor.WrapMode = TextureWrapMode.Clamp;
        }

        private void BindVSMHistory(ComputeCommandBuffer cmd, int kernel)
        {
            cmd.SetComputeBufferParam(m_ResolveCompute, kernel,
                VirtualShadowMapReceiverQuality.PressureId, VirtualShadowMapPrototypeRuntime.PagePressure);
            // Always bind compatible textures, even when the branch is disabled.
            cmd.SetComputeTextureParam(m_ResolveCompute, kernel, VSMHistoryPreviousId,
                m_EnableVSMTemporal ? m_VSMHistoryPrevious.innerHandle : m_GBuffer1.innerHandle);
            cmd.SetComputeTextureParam(m_ResolveCompute, kernel, VSMDepthPreviousId,
                m_EnableVSMTemporal ? m_VSMDepthPrevious.innerHandle : m_DepthTexture.innerHandle);
        }

        private void RecordVSMHistory(ComputeCommandBuffer cmd)
        {
            BindFilterTextures(cmd, m_VSMTemporalKernel, m_FilterTexture, m_DirectionalShadowTexture);
            BindVSMHistory(cmd, m_VSMTemporalKernel);
            cmd.SetComputeTextureParam(m_ResolveCompute, m_VSMTemporalKernel, VSMHistoryCurrentId, m_VSMHistoryCurrent.innerHandle);
            cmd.SetComputeTextureParam(m_ResolveCompute, m_VSMTemporalKernel, VSMDepthCurrentId, m_VSMDepthCurrent.innerHandle);
            cmd.DispatchCompute(m_ResolveCompute, m_VSMTemporalKernel, m_DispatchGroupCountX, m_DispatchGroupCountY, 1);
            m_ShadowHistory.MarkWritten();
            m_ShadowDepthHistory.MarkWritten();
            m_ShadowHistoryState.ViewProjection = m_ViewProjMatrix;
            m_ShadowHistoryState.View = m_CurrentView;
            m_ShadowHistoryState.Light = m_LightDirectionWS;
            m_ShadowHistoryState.Receiver = m_VSMReceiverParameters;
            m_ShadowHistoryState.Quality = m_VSMReceiverQuality;
            m_ShadowHistoryState.SMRT = m_VSMSMRTParameters;
            m_ShadowHistoryState.SMRTSettings = m_VSMSMRTSettings;
            m_ShadowHistoryState.Layout = m_VSMHistoryLayout;
            m_ShadowHistoryState.FilterSettings = m_VSMHistoryFilterSettings;
            m_ShadowHistoryState.Adaptive = m_EnableAdaptiveRays;
        }

        public override void Record(ComputePassContext context)
        {
            if (m_ResolveCompute == null)
                return;

            var cmd = context.cmd;
            if (m_VSMLocalResolveActive
                && m_VSMLocalResolveKernel >= 0
                && m_DepthTexture.innerHandle.IsValid()
                && m_GBuffer1.innerHandle.IsValid())
            {
                var localGrid = VirtualShadowMapPrototypeRuntime.LocalLightGrid;
                Vector4 localSmrtParams = VirtualShadowMapLocalShadowResolver.BuildLocalSMRTParameters(m_CachedCsmSettings);
                int resolveLocalKernel = VirtualShadowMapLocalShadowResolver.SelectResolveLocalKernel(
                    m_VSMLocalResolveKernel,
                    m_VSMLocalResolvePunctualKernel,
                    m_VSMLocalResolvePunctualS2Kernel,
                    m_VSMLocalResolvePunctualS4Kernel,
                    m_VSMLocalResolveAllS4Kernel,
                    localGrid.HasCollectedAreaLights,
                    localSmrtParams);
                VirtualShadowMapPrototypeRuntime.LocalShadowResolver.RecordResolve(
                    cmd,
                    m_ResolveCompute,
                    m_VSMLocalResolveKernel,
                    resolveLocalKernel,
                    m_VSMResetLocalResolveArgsKernel,
                    m_VSMBuildLocalResolveTilesKernel,
                    localGrid,
                    VirtualShadowMapPrototypeRuntime.LocalCasterPipeline,
                    m_DepthTexture.innerHandle,
                    m_GBuffer1.innerHandle,
                    m_InvViewProjMatrix,
                    m_FrameIndex,
                    m_VSMReceiverOffsetParameters,
                    m_VSMReceiverViewForward,
                    m_CachedCsmSettings,
                    m_SubstrateClosureBufferHandle,
                    m_HasSubstrateClosureBuffer);
            }

            if (!m_IsActive || m_Kernel < 0)
                return;

            if (!m_DepthTexture.innerHandle.IsValid()
                || !m_GBuffer1.innerHandle.IsValid()
                || (!m_VirtualShadowMapPrototypeActive && !m_CSMShadowAtlas.innerHandle.IsValid())
                || !m_DirectionalShadowTexture.innerHandle.IsValid())
                return;

            // A prepared VSM frame can still fail during raster. Never promote
            // fallback CSM output to SMRT history or use it for the next ray budget.
            m_EnableVSMTemporal &= VirtualShadowMapPrototypeRuntime.IsFrameActive;

            RecordFullScreenShadowResolve(context);
            if (m_VirtualShadowMapPrototypeActive && VirtualShadowMapPrototypeRuntime.IsFrameActive)
                VirtualShadowMapPrototypeRuntime.MarkReceiverResolveProduced(
                    m_CameraEntityId, m_FrameIndex);
#if UNITY_EDITOR
            EditorReceiverCapture?.Invoke(context, m_DepthTexture.innerHandle.ResolveTexture(),
                m_GBuffer1.innerHandle.ResolveTexture(), m_DirectionalShadowTexture.innerHandle.ResolveTexture());
#endif
        }

        public override void Dispose()
        {
            m_ShadowHistoryStates.Dispose();
            m_VSMTemporalKernel = -1;
            m_VSMKernel = m_VSMAdaptiveKernel = -1;
            m_VSMHintsKernel = m_VSMAdaptiveHintsKernel = -1;
            m_VSMLocalResolveKernel = -1;
            m_VSMLocalResolvePunctualKernel = -1;
            m_VSMLocalResolvePunctualS2Kernel = -1;
            m_VSMLocalResolvePunctualS4Kernel = -1;
            m_VSMLocalResolveAllS4Kernel = -1;
            m_VSMResetLocalResolveArgsKernel = -1;
            m_VSMBuildLocalResolveTilesKernel = -1;
            m_VSMLocalResolveActive = false;
            m_CachedCsmSettings = null;
            m_LevelHintShadowData = null;
            m_ResolveCompute = null;
            m_Kernel = -1;
            m_VSMBilateralFilterHKernel = -1;
            m_VSMBilateralFilterVKernel = -1;
            m_EnableVSMTemporal = m_HasVSMHistory = m_EnableAdaptiveRays = false;
            m_ShadowHistory = m_ShadowDepthHistory = null;
            m_ShadowHistoryState = null;
            m_IsActive = false;
            m_EnableBilateralDenoise = false;
            m_VirtualShadowMapPrototypeActive = false;
            m_VSMPhysicalPagePool = default;
            m_SubstrateClosureBufferHandle = default;
            m_HasSubstrateClosureBuffer = false;

            m_VirtualShadowMapPrototypePageTable = default;
            m_VirtualShadowMapPrototypePageMetadata = default;
            m_DispatchGroupCountX = 1;
            m_DispatchGroupCountY = 1;
            m_FrameIndex = 0;
            m_SMRTSampleIndexOffset = 0;
            m_CameraEntityId = 0ul;
            m_ViewProjMatrix = Matrix4x4.identity;
            m_InvViewProjMatrix = Matrix4x4.identity;
            m_CascadeWorldTexelSizes = Vector4.zero;
            m_CascadeBorders = Vector4.zero;
        }

        private void RecordFullScreenShadowResolve(ComputePassContext context)
        {
            var cmd = context.cmd;
            using var resolveScope = new ProfilingScope(cmd,
                m_VirtualShadowMapPrototypeActive ? VSMProfiling.Resolve : null);
            using (new ProfilingScope(cmd,
                m_VirtualShadowMapPrototypeActive ? VSMProfiling.ResolveTrace : null))
            {
                int kernel = m_Kernel;
                if (m_VirtualShadowMapPrototypeActive)
                {
                    // Request-only VSM must retain the generic CSM output path.
                    int vsmKernel = m_EnableAdaptiveRays ? m_VSMAdaptiveKernel : m_VSMKernel;
                    if (vsmKernel >= 0) kernel = vsmKernel;
                    int hintsKernel = m_EnableAdaptiveRays ? m_VSMAdaptiveHintsKernel : m_VSMHintsKernel;
                    if (CanUseAvailableLevelHints && hintsKernel >= 0) kernel = hintsKernel;
                    if (m_VSMSMRTParameters.x > 0)
                    {
                        int permutation = VirtualShadowMapReceiverQuality.SMRTPermutationIndex(
                            (int)m_VSMSMRTParameters.y, m_EnableAdaptiveRays, m_VSMSMRTSettings.x > 0);
                        if (m_SMRTPermutations[permutation] >= 0) kernel = m_SMRTPermutations[permutation];
                    }
                }
                BindCommonTextures(cmd, kernel);
                BindVSMHistory(cmd, kernel);
                BindShadowParameters(cmd);

                cmd.DispatchCompute(m_ResolveCompute, kernel,
                    m_DispatchGroupCountX, m_DispatchGroupCountY, 1);
            }

#if UNITY_EDITOR
            if (m_VirtualShadowMapPrototypeActive && VirtualShadowMapPrototypeRuntime.IsFrameActive)
                EditorSMRTCostCapture?.Invoke(this, context, m_DirectionalShadowTexture.desc.Width, m_DirectionalShadowTexture.desc.Height);
#endif
            // VSM resolves the full screen and does not produce the PCSS tile list.
            // Both filter passes write every pixel, so no copy/clear dispatch is needed.
            if (m_VirtualShadowMapPrototypeActive && m_EnableBilateralDenoise
                && m_FilterTexture?.innerHandle.IsValid() == true)
            {
                using (new ProfilingScope(cmd, VSMProfiling.FilterHorizontal))
                {
                    BindFilterTextures(cmd, m_VSMBilateralFilterHKernel, m_DirectionalShadowTexture, m_FilterTexture);
                    cmd.DispatchCompute(m_ResolveCompute, m_VSMBilateralFilterHKernel,
                        m_DispatchGroupCountX, m_DispatchGroupCountY, 1);
                }
                using (new ProfilingScope(cmd, m_EnableVSMTemporal
                    ? VSMProfiling.FilterTemporalVertical : VSMProfiling.FilterVertical))
                {
                    if (m_EnableVSMTemporal)
                        RecordVSMHistory(cmd);
                    else
                    {
                        BindFilterTextures(cmd, m_VSMBilateralFilterVKernel, m_FilterTexture, m_DirectionalShadowTexture);
                        cmd.DispatchCompute(m_ResolveCompute, m_VSMBilateralFilterVKernel,
                            m_DispatchGroupCountX, m_DispatchGroupCountY, 1);
                    }
                }
            }
        }

#if UNITY_EDITOR
        internal void RecordSMRTCost(ComputePassContext context, GraphicsBuffer output)
        {
            // Called only by an explicit Editor diagnostic. Reuse this pass's
            // exact receiver inputs, blue noise and parameters before filtering.
            var cmd = context.cmd;
            int kernel = m_ResolveCompute.FindKernel("VSMReceiverCost");
            BindCommonTextures(cmd, kernel);
            cmd.SetComputeBufferParam(m_ResolveCompute, kernel, "_VSMSMRTCostOutput", output);
            cmd.SetComputeTextureParam(m_ResolveCompute, kernel, "_VSMSMRTCostReference", m_DirectionalShadowTexture.innerHandle);
            cmd.DispatchCompute(m_ResolveCompute, kernel, m_DispatchGroupCountX, m_DispatchGroupCountY, 1);
        }
#endif

        private bool CanUseAvailableLevelHints => m_LevelHintShadowData != null
            && m_LevelHintShadowData.virtualShadowMapRendered
            && m_LevelHintShadowData.virtualShadowMapLevelHintsRendered
            && VirtualShadowMapPrototypeRuntime.AvailableLevelHintsEnabled;

        private void BindCommonTextures(ComputeCommandBuffer cmd, int kernel)
        {
            BlueNoise.Instance?.Bind(cmd, m_ResolveCompute, kernel);
            cmd.SetComputeBufferParam(m_ResolveCompute, kernel, VirtualShadowMapProjectionSet.PageOffsetsId,
                VirtualShadowMapPrototypeRuntime.Projections.PageOffsetsBuffer);
            cmd.SetComputeBufferParam(m_ResolveCompute, kernel, VirtualShadowMapPrototypeRuntime.PossibleMappedLevelsId,
                VirtualShadowMapPrototypeRuntime.PossibleMappedLevels);
            cmd.SetComputeIntParam(m_ResolveCompute, VirtualShadowMapPrototypeRuntime.AvailableLevelHintsEnabledId,
                CanUseAvailableLevelHints ? 1 : 0);
            cmd.SetComputeIntParam(m_ResolveCompute, VirtualShadowMapPrototypeRuntime.ReceiverMaskEnabledId, 1);
            cmd.SetComputeBufferParam(m_ResolveCompute, kernel, VirtualShadowMapPrototypeRuntime.PhysicalReceiverMasksId,
                VirtualShadowMapPrototypeRuntime.PhysicalReceiverMasks);
            cmd.SetComputeBufferParam(m_ResolveCompute, kernel,
                VirtualShadowMapReceiverQuality.PressureId, VirtualShadowMapPrototypeRuntime.PagePressure);
            TextureHandle virtualShadowMapPool =
                m_VSMPhysicalPagePool.IsValid()
                ? m_VSMPhysicalPagePool
                : m_GBuffer1.innerHandle;
            cmd.SetComputeBufferParam(m_ResolveCompute, kernel,
                VirtualShadowMapProjectionSet.BufferId, VirtualShadowMapPrototypeRuntime.Projections.Buffer);
            cmd.SetComputeTextureParam(m_ResolveCompute, kernel, DepthTextureId, m_DepthTexture.innerHandle);
            cmd.SetComputeTextureParam(m_ResolveCompute, kernel, GBuffer1Id, m_GBuffer1.innerHandle);
            bool bindSubstrate = m_HasSubstrateClosureBuffer && m_SubstrateClosureBufferHandle.IsValid();
            cmd.SetComputeIntParam(m_ResolveCompute, SubstrateClosureBufferEnabledId, bindSubstrate ? 1 : 0);
            if (m_SubstrateClosureBufferHandle.IsValid())
                cmd.SetComputeTextureParam(m_ResolveCompute, kernel, SubstrateClosureBufferId, m_SubstrateClosureBufferHandle);
            if (m_CSMShadowAtlas.innerHandle.IsValid())
                cmd.SetComputeTextureParam(m_ResolveCompute, kernel, CSMShadowAtlasId, m_CSMShadowAtlas.innerHandle);
            cmd.SetComputeTextureParam(
                m_ResolveCompute,
                kernel,
                VSMPhysicalPagePoolId,
                virtualShadowMapPool);

            if (VirtualShadowMapPrototypeRuntime.PageTable != null)
                cmd.SetComputeBufferParam(
                    m_ResolveCompute,
                    kernel,
                    VSMPrototypePageTableId,
                    VirtualShadowMapPrototypeRuntime.PageTable);
            if (VirtualShadowMapPrototypeRuntime.PageMetadata != null)
                cmd.SetComputeBufferParam(
                    m_ResolveCompute,
                    kernel,
                    VSMPrototypePageMetadataId,
                    VirtualShadowMapPrototypeRuntime.PageMetadata);
            cmd.SetComputeTextureParam(m_ResolveCompute, kernel, DirectionalShadowTextureId, m_DirectionalShadowTexture.innerHandle);
        }

        private void BindFilterTextures(
            ComputeCommandBuffer cmd,
            int kernel,
            RenderGraphTexture source,
            RenderGraphTexture destination)
        {
            cmd.SetComputeTextureParam(m_ResolveCompute, kernel, DepthTextureId, m_DepthTexture.innerHandle);
            cmd.SetComputeTextureParam(m_ResolveCompute, kernel, GBuffer1Id, m_GBuffer1.innerHandle);
            cmd.SetComputeTextureParam(m_ResolveCompute, kernel, CSMShadowFilterSourceId, source.innerHandle);
            cmd.SetComputeTextureParam(m_ResolveCompute, kernel, CSMShadowFilterTextureId, destination.innerHandle);
        }

        private void BindShadowParameters(ComputeCommandBuffer cmd)
        {
            cmd.SetComputeVectorParam(m_ResolveCompute, VSMHistoryParametersId,
                new Vector4(m_EnableVSMTemporal && m_HasVSMHistory ? 1 : 0,
                    m_EnableAdaptiveRays ? 1 : 0, 4, 0));
            cmd.SetComputeMatrixParam(m_ResolveCompute, VSMPreviousViewProjectionId, m_PreviousViewProjection);
            cmd.SetComputeMatrixParam(m_ResolveCompute, VSMPreviousViewId, m_PreviousView);
            cmd.SetComputeMatrixParam(m_ResolveCompute, VSMCurrentViewId, m_CurrentView);
            cmd.SetComputeVectorParam(m_ResolveCompute, VSMReceiverOffsetParametersId, m_VSMReceiverOffsetParameters);
            cmd.SetComputeVectorParam(m_ResolveCompute, VSMReceiverViewForwardId, m_VSMReceiverViewForward);
            cmd.SetComputeVectorParam(m_ResolveCompute, VirtualShadowMapReceiverQuality.ParametersId, m_VSMReceiverQuality);
            cmd.SetComputeMatrixParam(m_ResolveCompute, VirtualShadowMapReceiverQuality.ViewProjectionId, m_ViewProjMatrix);
            cmd.SetComputeVectorParam(m_ResolveCompute, VSMReceiverParametersId, m_VSMReceiverParameters);
            cmd.SetComputeVectorParam(m_ResolveCompute, VirtualShadowMapReceiverQuality.SMRTParametersId, m_VSMSMRTParameters);
            cmd.SetComputeVectorParam(m_ResolveCompute, VirtualShadowMapReceiverQuality.SMRTSettingsId, m_VSMSMRTSettings);
            cmd.SetComputeIntParam(m_ResolveCompute, VirtualShadowMapReceiverQuality.SMRTSampleIndexOffsetId, m_SMRTSampleIndexOffset);
            cmd.SetComputeIntParam(m_ResolveCompute, VirtualShadowMapProjectionSet.CountId,
                VirtualShadowMapPrototypeRuntime.Projections.Count);
            cmd.SetComputeMatrixArrayParam(m_ResolveCompute, CSMViewProjMatricesId, m_ViewProjMatrices);
            cmd.SetComputeVectorArrayParam(m_ResolveCompute, CSMCascadeSpheresId, m_CascadeSpheres);
            cmd.SetComputeIntParam(m_ResolveCompute, CSMCascadeCountId, m_CascadeCount);
            cmd.SetComputeFloatParam(m_ResolveCompute, CSMMaxShadowDistanceId, m_MaxShadowDistance);
            cmd.SetComputeFloatParam(m_ResolveCompute, CSMNormalBiasId, m_NormalBias);
            cmd.SetComputeMatrixParam(m_ResolveCompute, CSMInvViewProjMatrixId, m_InvViewProjMatrix);
            cmd.SetComputeIntParam(m_ResolveCompute, CSMOutputWidthId, m_DirectionalShadowTexture.desc.Width);
            cmd.SetComputeIntParam(m_ResolveCompute, CSMOutputHeightId, m_DirectionalShadowTexture.desc.Height);
            cmd.SetComputeVectorParam(m_ResolveCompute, CSMLightDirectionWSId, m_LightDirectionWS);
            cmd.SetComputeIntParam(m_ResolveCompute, CSMCascadeResolutionId, m_CascadeResolution);
            cmd.SetComputeVectorParam(m_ResolveCompute, CSMCascadeWorldTexelSizesId, m_CascadeWorldTexelSizes);
            cmd.SetComputeVectorParam(m_ResolveCompute, CSMCascadeBordersId, m_CascadeBorders);
            cmd.SetComputeIntParam(m_ResolveCompute, CSMShadowQualityId, ResolveCSMFilteringQuality(m_ShadowQuality));
            cmd.SetComputeIntParam(
                m_ResolveCompute,
                VSMPrototypeEnabledId,
                m_VirtualShadowMapPrototypeActive
                    && VirtualShadowMapPrototypeRuntime.IsFrameActive
                        ? 1
                        : 0);
            cmd.SetComputeIntParam(
                m_ResolveCompute,
                VSMPrototypeRequestEnabledId,
                0);
            cmd.SetComputeIntParam(
                m_ResolveCompute,
                VSMPrototypePageSizeId,
                VirtualShadowMapPrototypeRuntime.PageSize);
            cmd.SetComputeIntParam(
                m_ResolveCompute,
                VSMPrototypeVirtualResolutionId,
                Mathf.Max(VirtualShadowMapPrototypeRuntime.VirtualResolution, 1));
            cmd.SetComputeIntParam(
                m_ResolveCompute,
                VSMPrototypePagesPerAxisId,
                Mathf.Max(VirtualShadowMapPrototypeRuntime.PagesPerAxis, 1));
            cmd.SetComputeIntParam(
                m_ResolveCompute,
                VSMPrototypePhysicalPagesPerRowId,
                Mathf.Max(VirtualShadowMapPrototypeRuntime.PhysicalPagesPerRow, 1));
            cmd.SetComputeIntParam(
                m_ResolveCompute,
                VSMPrototypePageTableEntryCountId,
                Mathf.Max(VirtualShadowMapPrototypeRuntime.PageTableEntryCount, 1));
            cmd.SetComputeFloatParam(m_ResolveCompute, CSMLightAngularDiameterId, m_LightAngularDiameter);
            cmd.SetComputeIntParam(m_ResolveCompute, CSMFrameIndexId, m_FrameIndex);
            cmd.SetComputeIntParam(m_ResolveCompute, CSMPCSSBlockerSampleCountId, m_PCSSBlockerSampleCount);
            cmd.SetComputeIntParam(m_ResolveCompute, CSMPCSSFilterSampleCountId, m_PCSSFilterSampleCount);
            cmd.SetComputeFloatParam(m_ResolveCompute, CSMPCSSMaxPenumbraSizeId, m_PCSSMaxPenumbraSize);
            cmd.SetComputeFloatParam(m_ResolveCompute, CSMPCSSMaxSamplingDistanceId, m_PCSSMaxSamplingDistance);
            cmd.SetComputeFloatParam(m_ResolveCompute, CSMPCSSMinFilterSizeTexelsId, m_PCSSMinFilterSizeTexels);
            cmd.SetComputeFloatParam(m_ResolveCompute, CSMPCSSMinFilterMaxAngularDiameterId, m_PCSSMinFilterMaxAngularDiameter);
            cmd.SetComputeFloatParam(m_ResolveCompute, CSMPCSSBlockerSearchAngularDiameterId, m_PCSSBlockerSearchAngularDiameter);
            cmd.SetComputeFloatParam(m_ResolveCompute, CSMPCSSBlockerSamplingClumpExponentId, m_PCSSBlockerSamplingClumpExponent);
        }

        internal static int ResolveCSMFilteringQuality(int quality)
        {
            return (VividAdditionalLightData.CSMScreenSpaceShadowQuality)quality switch
            {
                VividAdditionalLightData.CSMScreenSpaceShadowQuality.Low =>
                    (int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.Low,
                VividAdditionalLightData.CSMScreenSpaceShadowQuality.Medium =>
                    (int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.Medium,
                VividAdditionalLightData.CSMScreenSpaceShadowQuality.High =>
                    (int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.High,
                VividAdditionalLightData.CSMScreenSpaceShadowQuality.VeryHigh =>
                    (int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.VeryHigh,
                VividAdditionalLightData.CSMScreenSpaceShadowQuality.Unreal =>
                    (int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.High,
                _ => (int)VividAdditionalLightData.CSMScreenSpaceShadowQuality.Medium
            };
        }

        private static int FindKernelOrInvalid(ComputeShader shader, string kernelName)
        {
            return shader != null && shader.HasKernel(kernelName) ? shader.FindKernel(kernelName) : -1;
        }
    }
}
