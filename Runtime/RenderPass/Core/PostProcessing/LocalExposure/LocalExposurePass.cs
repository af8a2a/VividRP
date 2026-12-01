using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    public sealed class LocalExposurePass : UnsafePass, IPostProcessSourceOverridePass, IStablePassResourceLayout
    {
        private const int TileSize = 64;
        private const int GridDepth = 32;
        private const int ThreadGroupSize = 8;
        internal const int BlurDownsampleFactor = 32;
        internal const int MaxBlurRadius = 64;
        internal const int MaxFusionLevels = LocalExposureSettingsData.DefaultFusionNumLevels;

        private const string BuildBilateralGridKernelName = "BuildBilateralGrid";
        private const string SetupLogLuminanceKernelName = "SetupLogLuminance";
        private const string BlurLogLuminanceHorizontalKernelName = "BlurLogLuminanceHorizontal";
        private const string BlurLogLuminanceVerticalKernelName = "BlurLogLuminanceVertical";
        private const string ApplyLocalExposureKernelName = "ApplyLocalExposure";
        private const string FusionSetupKernelName = "FusionSetup";
        private const string FusionDownsampleKernelName = "FusionDownsample";
        private const string FusionBlendBaseKernelName = "FusionBlendBase";
        private const string FusionBlendLaplacianKernelName = "FusionBlendLaplacian";
        private const string ApplyFusionLocalExposureKernelName = "ApplyFusionLocalExposure";
        private const string CopyKernelName = "Copy";

        private static readonly string[] s_FusionLumMipNames = CreateFusionMipNames("LocalExposureFusionLumMip");
        private static readonly string[] s_FusionWeightMipNames = CreateFusionMipNames("LocalExposureFusionWeightMip");
        private static readonly string[] s_FusionResultMipNames = CreateFusionMipNames("LocalExposureFusionResultMip");

        private static readonly int InputTextureId = Shader.PropertyToID("_LocalExposureInputTexture");
        private static readonly int OutputTextureId = Shader.PropertyToID("_LocalExposureOutputTexture");
        private static readonly int BilateralGridId = Shader.PropertyToID("_LocalExposureBilateralGrid");
        private static readonly int BilateralGridTextureId = Shader.PropertyToID("_LocalExposureBilateralGridTexture");
        private static readonly int LogLuminanceId = Shader.PropertyToID("_LocalExposureLogLuminance");
        private static readonly int LogLuminanceTextureId = Shader.PropertyToID("_LocalExposureLogLuminanceTexture");
        private static readonly int BlurTempId = Shader.PropertyToID("_LocalExposureBlurTemp");
        private static readonly int BlurTempTextureId = Shader.PropertyToID("_LocalExposureBlurTempTexture");
        private static readonly int BlurredLogLuminanceId = Shader.PropertyToID("_LocalExposureBlurredLogLuminance");
        private static readonly int BlurredLogLuminanceTextureId = Shader.PropertyToID("_LocalExposureBlurredLogLuminanceTexture");
        private static readonly int FusionLumInputId = Shader.PropertyToID("_LocalExposureFusionLumInput");
        private static readonly int FusionWeightInputId = Shader.PropertyToID("_LocalExposureFusionWeightInput");
        private static readonly int FusionCoarserLumInputId = Shader.PropertyToID("_LocalExposureFusionCoarserLumInput");
        private static readonly int FusionPrevResultInputId = Shader.PropertyToID("_LocalExposureFusionPrevResultInput");
        private static readonly int FusionLumOutputId = Shader.PropertyToID("_LocalExposureFusionLumOutput");
        private static readonly int FusionWeightOutputId = Shader.PropertyToID("_LocalExposureFusionWeightOutput");
        private static readonly int FusionResultOutputId = Shader.PropertyToID("_LocalExposureFusionResultOutput");
        private static readonly int ExposureBufferId = Shader.PropertyToID("_LocalExposureExposureBuffer");
        private static readonly int PreExposureBufferId = Shader.PropertyToID("_LocalExposurePreExposureBuffer");
        private static readonly int HighlightContrastCurveId = Shader.PropertyToID("_LocalExposureHighlightContrastCurve");
        private static readonly int ShadowContrastCurveId = Shader.PropertyToID("_LocalExposureShadowContrastCurve");
        private static readonly int Params0Id = Shader.PropertyToID("_LocalExposureParams0");
        private static readonly int Params1Id = Shader.PropertyToID("_LocalExposureParams1");
        private static readonly int Params2Id = Shader.PropertyToID("_LocalExposureParams2");
        private static readonly int ScreenSizeId = Shader.PropertyToID("_LocalExposureScreenSize");
        private static readonly int GridParamsId = Shader.PropertyToID("_LocalExposureGridParams");
        private static readonly int BlurSizeId = Shader.PropertyToID("_LocalExposureBlurSize");
        private static readonly int BlurParamsId = Shader.PropertyToID("_LocalExposureBlurParams");
        private static readonly int HighlightCurveParamsId = Shader.PropertyToID("_LocalExposureHighlightCurveParams");
        private static readonly int ShadowCurveParamsId = Shader.PropertyToID("_LocalExposureShadowCurveParams");
        private static readonly int FusionParamsId = Shader.PropertyToID("_LocalExposureFusionParams");
        private static readonly int FusionSrcSizeId = Shader.PropertyToID("_LocalExposureFusionSrcSize");
        private static readonly int FusionDstSizeId = Shader.PropertyToID("_LocalExposureFusionDstSize");

        [RenderGraphResource(Access = AccessFlags.Read)]
        private RenderGraphTexture source = new();

        [RenderGraphResource(
            Name = "LocalExposureOutput",
            Access = AccessFlags.Write,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphTexture m_OutputTexture;

        [RenderGraphResource(Name = "LocalExposureBilateralGrid", Access = AccessFlags.ReadWrite)]
        [TransientResource]
        private RenderGraphTexture m_BilateralGrid;

        [RenderGraphResource(Name = "LocalExposureLogLuminance", Access = AccessFlags.ReadWrite)]
        [TransientResource]
        private RenderGraphTexture m_LogLuminance;

        [RenderGraphResource(Name = "LocalExposureBlurTemp", Access = AccessFlags.ReadWrite)]
        [TransientResource]
        private RenderGraphTexture m_BlurTemp;

        [RenderGraphResource(Name = "LocalExposureBlurredLogLuminance", Access = AccessFlags.ReadWrite)]
        [TransientResource]
        private RenderGraphTexture m_BlurredLogLuminance;

        private ComputeShader m_Compute;
        private LocalExposureSettingsData m_Settings;
        private AutoExposureSettingsData m_AutoExposureSettings;
        private VividExposureData m_ExposureData;
        private int m_BuildBilateralGridKernel = -1;
        private int m_SetupLogLuminanceKernel = -1;
        private int m_BlurLogLuminanceHorizontalKernel = -1;
        private int m_BlurLogLuminanceVerticalKernel = -1;
        private int m_ApplyLocalExposureKernel = -1;
        private int m_FusionSetupKernel = -1;
        private int m_FusionDownsampleKernel = -1;
        private int m_FusionBlendBaseKernel = -1;
        private int m_FusionBlendLaplacianKernel = -1;
        private int m_ApplyFusionLocalExposureKernel = -1;
        private int m_CopyKernel = -1;
        private readonly RenderTexture[] m_FusionLumMips = new RenderTexture[MaxFusionLevels];
        private readonly RenderTexture[] m_FusionWeightMips = new RenderTexture[MaxFusionLevels];
        private readonly RenderTexture[] m_FusionResultMips = new RenderTexture[MaxFusionLevels];
        private readonly int[] m_FusionMipWidths = new int[MaxFusionLevels];
        private readonly int[] m_FusionMipHeights = new int[MaxFusionLevels];
        private int m_FusionMipCount = 1;
        private int m_FusionAllocatedWidth;
        private int m_FusionAllocatedHeight;
        private int m_FusionAllocatedLevels;
        private int m_Width = 1;
        private int m_Height = 1;
        private int m_GridWidth = 1;
        private int m_GridHeight = 1;
        private int m_BlurWidth = 1;
        private int m_BlurHeight = 1;
        private int m_BlurRadius;
        private float m_BlurKernelRadius = 1f;
        private bool m_IsPassResourceLayoutDirty;
        private RenderGraphTexture m_OriginalSource;
        private bool m_HasSourceTextureOverride;

        public bool IsPassResourceLayoutDirty => m_IsPassResourceLayoutDirty;

        public LocalExposurePass()
        {
            profilingSampler = new ProfilingSampler(nameof(LocalExposurePass));

            m_OutputTexture = CreatePassOwnedTexture("LocalExposureOutput", GraphicsFormat.R16G16B16A16_SFloat);
            m_BilateralGrid = CreatePassOwnedTexture("LocalExposureBilateralGrid", GraphicsFormat.R32G32_SFloat);
            m_LogLuminance = CreatePassOwnedTexture("LocalExposureLogLuminance", GraphicsFormat.R32_SFloat);
            m_BlurTemp = CreatePassOwnedTexture("LocalExposureBlurTemp", GraphicsFormat.R32_SFloat);
            m_BlurredLogLuminance = CreatePassOwnedTexture("LocalExposureBlurredLogLuminance", GraphicsFormat.R32_SFloat);
        }

        public void ClearPassResourceLayoutDirty()
        {
            m_IsPassResourceLayoutDirty = false;
        }

        internal RenderGraphTexture GetSourceTexture()
        {
            return source;
        }

        internal void SetSourceTexture(RenderGraphTexture sourceTexture)
        {
            if (sourceTexture == null)
                throw new ArgumentNullException(nameof(sourceTexture));

            if (ReferenceEquals(source, sourceTexture))
                return;

            if (!m_HasSourceTextureOverride)
                m_OriginalSource = source;

            source = sourceTexture;
            m_HasSourceTextureOverride = true;
            m_IsPassResourceLayoutDirty = true;
        }

        internal void RestoreSourceTexture()
        {
            if (!m_HasSourceTextureOverride)
                return;

            if (!ReferenceEquals(source, m_OriginalSource) && m_OriginalSource != null)
            {
                source = m_OriginalSource;
                m_IsPassResourceLayoutDirty = true;
            }

            m_OriginalSource = null;
            m_HasSourceTextureOverride = false;
        }

        RenderGraphTexture IPostProcessSourceOverridePass.GetSourceTexture() => GetSourceTexture();

        void IPostProcessSourceOverridePass.SetSourceTexture(RenderGraphTexture sourceTexture) => SetSourceTexture(sourceTexture);

        void IPostProcessSourceOverridePass.RestoreSourceTexture() => RestoreSourceTexture();

        public override void Create()
        {
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            m_Compute = resources?.LocalExposureCompute;
            ResolveKernels();
        }

        public override void Prepare(ContextContainer frameData)
        {
            var cameraData = frameData != null && frameData.Contains<VividCameraData>()
                ? frameData.Get<VividCameraData>()
                : null;
            var camera = cameraData?.camera;
            var postProcessingAllowed = camera != null && CoreUtils.ArePostProcessesEnabled(camera);

            m_Settings = postProcessingAllowed
                ? LocalExposureSettingsResolver.Resolve()
                : LocalExposureSettingsData.CreateDefault();
            m_ExposureData = frameData != null && frameData.Contains<VividExposureData>()
                ? frameData.Get<VividExposureData>()
                : null;
            m_AutoExposureSettings = m_ExposureData != null
                ? m_ExposureData.settings
                : AutoExposureSettingsData.CreateDefault();

            var sourceDescriptor = source?.desc;
            m_Width = RenderGraphTextureDescUtility.ResolveMaxExplicitWidth(
                cameraData?.actualWidth ?? 0,
                cameraData?.pixelWidth ?? 0,
                Screen.width,
                sourceDescriptor);
            m_Height = RenderGraphTextureDescUtility.ResolveMaxExplicitHeight(
                cameraData?.actualHeight ?? 0,
                cameraData?.pixelHeight ?? 0,
                Screen.height,
                sourceDescriptor);
            m_Width = Mathf.Max(1, m_Width);
            m_Height = Mathf.Max(1, m_Height);
            m_GridWidth = DivUp(m_Width, TileSize);
            m_GridHeight = DivUp(m_Height, TileSize);
            m_BlurWidth = DivUp(m_Width, BlurDownsampleFactor);
            m_BlurHeight = DivUp(m_Height, BlurDownsampleFactor);
            m_BlurKernelRadius = ResolveBlurKernelRadius(m_Settings, m_BlurWidth);
            m_BlurRadius = ResolveBlurIntegerRadius(m_BlurKernelRadius);
            m_FusionMipCount = ResolveFusionMipCount(m_Width, m_Height);
            ResolveFusionMipDimensions(m_Width, m_Height, m_FusionMipCount, m_FusionMipWidths, m_FusionMipHeights);

            if (m_Settings.enabled && m_Settings.method == LocalExposureMethod.Fusion)
                EnsureFusionPyramidResources();

            ConfigureSceneColorTexture(m_OutputTexture, sourceDescriptor, "LocalExposureOutput", m_Width, m_Height);
            ConfigureGridTexture(m_BilateralGrid, m_GridWidth, m_GridHeight);
            ConfigureScratchTexture(m_LogLuminance, "LocalExposureLogLuminance", m_BlurWidth, m_BlurHeight);
            ConfigureScratchTexture(m_BlurTemp, "LocalExposureBlurTemp", m_BlurWidth, m_BlurHeight);
            ConfigureScratchTexture(m_BlurredLogLuminance, "LocalExposureBlurredLogLuminance", m_BlurWidth, m_BlurHeight);
        }

        public override void Record(UnsafePassContext context)
        {
            var cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);

            if (source == null
                || !source.innerHandle.IsValid()
                || m_OutputTexture == null
                || !m_OutputTexture.innerHandle.IsValid())
            {
                return;
            }

            using (new ProfilingScope(context.cmd, profilingSampler))
            {
                if (!m_Settings.enabled || !SupportsLocalExposure())
                {
                    CopySource(cmd);
                    return;
                }

                ExecuteLocalExposure(cmd);
            }
        }

        public override void Dispose()
        {
            ReleaseFusionPyramidResources();
            m_Compute = null;
            m_BuildBilateralGridKernel = -1;
            m_SetupLogLuminanceKernel = -1;
            m_BlurLogLuminanceHorizontalKernel = -1;
            m_BlurLogLuminanceVerticalKernel = -1;
            m_ApplyLocalExposureKernel = -1;
            m_FusionSetupKernel = -1;
            m_FusionDownsampleKernel = -1;
            m_FusionBlendBaseKernel = -1;
            m_FusionBlendLaplacianKernel = -1;
            m_ApplyFusionLocalExposureKernel = -1;
            m_CopyKernel = -1;
            LocalExposureCurveUtility.Dispose();
            m_IsPassResourceLayoutDirty = false;
        }

        internal RenderGraphTexture GetOutputTexture()
        {
            return m_OutputTexture;
        }

        private void ResolveKernels()
        {
            m_BuildBilateralGridKernel = FindKernel(m_Compute, BuildBilateralGridKernelName);
            m_SetupLogLuminanceKernel = FindKernel(m_Compute, SetupLogLuminanceKernelName);
            m_BlurLogLuminanceHorizontalKernel = FindKernel(m_Compute, BlurLogLuminanceHorizontalKernelName);
            m_BlurLogLuminanceVerticalKernel = FindKernel(m_Compute, BlurLogLuminanceVerticalKernelName);
            m_ApplyLocalExposureKernel = FindKernel(m_Compute, ApplyLocalExposureKernelName);
            m_FusionSetupKernel = FindKernel(m_Compute, FusionSetupKernelName);
            m_FusionDownsampleKernel = FindKernel(m_Compute, FusionDownsampleKernelName);
            m_FusionBlendBaseKernel = FindKernel(m_Compute, FusionBlendBaseKernelName);
            m_FusionBlendLaplacianKernel = FindKernel(m_Compute, FusionBlendLaplacianKernelName);
            m_ApplyFusionLocalExposureKernel = FindKernel(m_Compute, ApplyFusionLocalExposureKernelName);
            m_CopyKernel = FindKernel(m_Compute, CopyKernelName);
        }

        private bool SupportsLocalExposure()
        {
            return m_Settings.method == LocalExposureMethod.Fusion
                ? SupportsFusionLocalExposure()
                : SupportsBilateralLocalExposure();
        }

        private bool SupportsBilateralLocalExposure()
        {
            return m_Compute != null
                && m_BuildBilateralGridKernel >= 0
                && m_SetupLogLuminanceKernel >= 0
                && m_BlurLogLuminanceHorizontalKernel >= 0
                && m_BlurLogLuminanceVerticalKernel >= 0
                && m_ApplyLocalExposureKernel >= 0
                && m_BilateralGrid?.innerHandle.IsValid() == true
                && m_LogLuminance?.innerHandle.IsValid() == true
                && m_BlurTemp?.innerHandle.IsValid() == true
                && m_BlurredLogLuminance?.innerHandle.IsValid() == true;
        }

        private bool SupportsFusionLocalExposure()
        {
            return m_Compute != null
                && m_FusionSetupKernel >= 0
                && m_FusionDownsampleKernel >= 0
                && m_FusionBlendBaseKernel >= 0
                && m_FusionBlendLaplacianKernel >= 0
                && m_ApplyFusionLocalExposureKernel >= 0
                && m_FusionMipCount > 0
                && AreFusionPyramidResourcesValid(m_FusionMipCount);
        }

        private void ExecuteLocalExposure(CommandBuffer cmd)
        {
            var exposureBuffer = m_ExposureData?.frameExposureBuffer
                ?? m_ExposureData?.defaultExposureBuffer
                ?? VividAutoExposureSystem.GetOrCreateDefaultExposureBuffer();
            var preExposureBuffer = VividAutoExposureSystem.ResolvePreExposureBuffer(m_ExposureData);

            if (exposureBuffer == null || preExposureBuffer == null)
            {
                CopySource(cmd);
                return;
            }

            if (m_Settings.method == LocalExposureMethod.Fusion)
            {
                ExecuteFusionLocalExposure(cmd, exposureBuffer, preExposureBuffer);
                return;
            }

            ExecuteBilateralLocalExposure(cmd, exposureBuffer, preExposureBuffer);
        }

        private void ExecuteBilateralLocalExposure(CommandBuffer cmd, GraphicsBuffer exposureBuffer, GraphicsBuffer preExposureBuffer)
        {
            BindCommonParameters(cmd, exposureBuffer, preExposureBuffer);

            cmd.SetComputeTextureParam(m_Compute, m_BuildBilateralGridKernel, InputTextureId, source.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_BuildBilateralGridKernel, BilateralGridId, m_BilateralGrid.innerHandle);
            cmd.DispatchCompute(m_Compute, m_BuildBilateralGridKernel, m_GridWidth, m_GridHeight, 1);

            cmd.SetComputeTextureParam(m_Compute, m_SetupLogLuminanceKernel, InputTextureId, source.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_SetupLogLuminanceKernel, LogLuminanceId, m_LogLuminance.innerHandle);
            cmd.DispatchCompute(m_Compute, m_SetupLogLuminanceKernel, m_BlurWidth, m_BlurHeight, 1);

            cmd.SetComputeTextureParam(m_Compute, m_BlurLogLuminanceHorizontalKernel, LogLuminanceTextureId, m_LogLuminance.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_BlurLogLuminanceHorizontalKernel, BlurTempId, m_BlurTemp.innerHandle);
            cmd.DispatchCompute(m_Compute, m_BlurLogLuminanceHorizontalKernel, DivUp(m_BlurWidth, ThreadGroupSize), DivUp(m_BlurHeight, ThreadGroupSize), 1);

            cmd.SetComputeTextureParam(m_Compute, m_BlurLogLuminanceVerticalKernel, BlurTempTextureId, m_BlurTemp.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_BlurLogLuminanceVerticalKernel, BlurredLogLuminanceId, m_BlurredLogLuminance.innerHandle);
            cmd.DispatchCompute(m_Compute, m_BlurLogLuminanceVerticalKernel, DivUp(m_BlurWidth, ThreadGroupSize), DivUp(m_BlurHeight, ThreadGroupSize), 1);

            cmd.SetComputeTextureParam(m_Compute, m_ApplyLocalExposureKernel, InputTextureId, source.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_ApplyLocalExposureKernel, OutputTextureId, m_OutputTexture.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_ApplyLocalExposureKernel, BilateralGridTextureId, m_BilateralGrid.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_ApplyLocalExposureKernel, BlurredLogLuminanceTextureId, m_BlurredLogLuminance.innerHandle);
            cmd.DispatchCompute(m_Compute, m_ApplyLocalExposureKernel, DivUp(m_Width, ThreadGroupSize), DivUp(m_Height, ThreadGroupSize), 1);
        }

        private void ExecuteFusionLocalExposure(CommandBuffer cmd, GraphicsBuffer exposureBuffer, GraphicsBuffer preExposureBuffer)
        {
            var screenSize = new Vector4(m_Width, m_Height, 1f / m_Width, 1f / m_Height);
            var params0 = new Vector4(
                m_Settings.highlightContrastScale,
                m_Settings.shadowContrastScale,
                m_Settings.detailStrength,
                m_Settings.blurredLuminanceBlend);
            var params2 = new Vector4(
                m_Settings.shadowThresholdStrength,
                m_AutoExposureSettings.histogramScale,
                m_AutoExposureSettings.histogramBias,
                m_AutoExposureSettings.luminanceMin);
            var fusionParams = new Vector4(
                LocalExposureSettingsData.DefaultFusionTargetLuminance,
                0f,
                0f,
                0f);

            cmd.SetComputeVectorParam(m_Compute, ScreenSizeId, screenSize);
            cmd.SetComputeVectorParam(m_Compute, Params0Id, params0);
            cmd.SetComputeVectorParam(m_Compute, Params2Id, params2);
            cmd.SetComputeVectorParam(m_Compute, FusionParamsId, fusionParams);
            cmd.SetComputeVectorParam(
                m_Compute,
                HighlightCurveParamsId,
                new Vector4(
                    m_Settings.highlightContrastCurveMinEV100,
                    m_Settings.highlightContrastCurveInvRange,
                    m_Settings.highlightContrastCurveEnabled ? 1f : 0f,
                    0f));
            cmd.SetComputeVectorParam(
                m_Compute,
                ShadowCurveParamsId,
                new Vector4(
                    m_Settings.shadowContrastCurveMinEV100,
                    m_Settings.shadowContrastCurveInvRange,
                    m_Settings.shadowContrastCurveEnabled ? 1f : 0f,
                    0f));

            var highlightCurveTex = m_Settings.highlightContrastCurveTexture != null
                ? m_Settings.highlightContrastCurveTexture
                : Texture2D.blackTexture;
            var shadowCurveTex = m_Settings.shadowContrastCurveTexture != null
                ? m_Settings.shadowContrastCurveTexture
                : Texture2D.blackTexture;

            // Pass 1: Full-resolution 3-bracket tonemapped luminance and Gaussian weights (UE FusionSetupCS).
            cmd.SetComputeBufferParam(m_Compute, m_FusionSetupKernel, ExposureBufferId, exposureBuffer);
            cmd.SetComputeBufferParam(m_Compute, m_FusionSetupKernel, PreExposureBufferId, preExposureBuffer);
            cmd.SetComputeTextureParam(m_Compute, m_FusionSetupKernel, HighlightContrastCurveId, highlightCurveTex);
            cmd.SetComputeTextureParam(m_Compute, m_FusionSetupKernel, ShadowContrastCurveId, shadowCurveTex);
            cmd.SetComputeTextureParam(m_Compute, m_FusionSetupKernel, InputTextureId, source.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_FusionSetupKernel, FusionLumOutputId, m_FusionLumMips[0]);
            cmd.SetComputeTextureParam(m_Compute, m_FusionSetupKernel, FusionWeightOutputId, m_FusionWeightMips[0]);
            cmd.DispatchCompute(m_Compute, m_FusionSetupKernel, DivUp(m_Width, ThreadGroupSize), DivUp(m_Height, ThreadGroupSize), 1);

            // Pass 2: Build Gaussian pyramids for Lum and Weight chains using UE 4-tap High downsample.
            for (var mip = 1; mip < m_FusionMipCount; mip++)
            {
                var srcW = m_FusionMipWidths[mip - 1];
                var srcH = m_FusionMipHeights[mip - 1];
                var dstW = m_FusionMipWidths[mip];
                var dstH = m_FusionMipHeights[mip];

                cmd.SetComputeVectorParam(m_Compute, FusionSrcSizeId, new Vector4(srcW, srcH, 1f / srcW, 1f / srcH));
                cmd.SetComputeVectorParam(m_Compute, FusionDstSizeId, new Vector4(dstW, dstH, 1f / dstW, 1f / dstH));
                cmd.SetComputeTextureParam(m_Compute, m_FusionDownsampleKernel, FusionLumInputId, m_FusionLumMips[mip - 1]);
                cmd.SetComputeTextureParam(m_Compute, m_FusionDownsampleKernel, FusionWeightInputId, m_FusionWeightMips[mip - 1]);
                cmd.SetComputeTextureParam(m_Compute, m_FusionDownsampleKernel, FusionLumOutputId, m_FusionLumMips[mip]);
                cmd.SetComputeTextureParam(m_Compute, m_FusionDownsampleKernel, FusionWeightOutputId, m_FusionWeightMips[mip]);
                cmd.DispatchCompute(m_Compute, m_FusionDownsampleKernel, DivUp(dstW, ThreadGroupSize), DivUp(dstH, ThreadGroupSize), 1);
            }

            // Pass 3: Coarsest pyramid level base blend (UE FusionBlendCS with LAPLACIAN = 0).
            var coarsestMip = m_FusionMipCount - 1;
            var coarsestW = m_FusionMipWidths[coarsestMip];
            var coarsestH = m_FusionMipHeights[coarsestMip];
            cmd.SetComputeVectorParam(m_Compute, FusionDstSizeId, new Vector4(coarsestW, coarsestH, 1f / coarsestW, 1f / coarsestH));
            cmd.SetComputeTextureParam(m_Compute, m_FusionBlendBaseKernel, FusionLumInputId, m_FusionLumMips[coarsestMip]);
            cmd.SetComputeTextureParam(m_Compute, m_FusionBlendBaseKernel, FusionWeightInputId, m_FusionWeightMips[coarsestMip]);
            cmd.SetComputeTextureParam(m_Compute, m_FusionBlendBaseKernel, FusionResultOutputId, m_FusionResultMips[coarsestMip]);
            cmd.DispatchCompute(m_Compute, m_FusionBlendBaseKernel, DivUp(coarsestW, ThreadGroupSize), DivUp(coarsestH, ThreadGroupSize), 1);

            // Pass 4: Coarse-to-fine Laplacian pyramid collapse (UE FusionBlendCS with LAPLACIAN = 1).
            for (var mip = coarsestMip - 1; mip >= 0; mip--)
            {
                var coarserW = m_FusionMipWidths[mip + 1];
                var coarserH = m_FusionMipHeights[mip + 1];
                var dstW = m_FusionMipWidths[mip];
                var dstH = m_FusionMipHeights[mip];

                cmd.SetComputeVectorParam(m_Compute, FusionSrcSizeId, new Vector4(coarserW, coarserH, 1f / coarserW, 1f / coarserH));
                cmd.SetComputeVectorParam(m_Compute, FusionDstSizeId, new Vector4(dstW, dstH, 1f / dstW, 1f / dstH));
                cmd.SetComputeTextureParam(m_Compute, m_FusionBlendLaplacianKernel, FusionLumInputId, m_FusionLumMips[mip]);
                cmd.SetComputeTextureParam(m_Compute, m_FusionBlendLaplacianKernel, FusionWeightInputId, m_FusionWeightMips[mip]);
                cmd.SetComputeTextureParam(m_Compute, m_FusionBlendLaplacianKernel, FusionCoarserLumInputId, m_FusionLumMips[mip + 1]);
                cmd.SetComputeTextureParam(m_Compute, m_FusionBlendLaplacianKernel, FusionPrevResultInputId, m_FusionResultMips[mip + 1]);
                cmd.SetComputeTextureParam(m_Compute, m_FusionBlendLaplacianKernel, FusionResultOutputId, m_FusionResultMips[mip]);
                cmd.DispatchCompute(m_Compute, m_FusionBlendLaplacianKernel, DivUp(dstW, ThreadGroupSize), DivUp(dstH, ThreadGroupSize), 1);
            }

            // Pass 5: Apply inverse-tonemapped fusion local exposure ratio onto HDR scene color.
            cmd.SetComputeBufferParam(m_Compute, m_ApplyFusionLocalExposureKernel, ExposureBufferId, exposureBuffer);
            cmd.SetComputeBufferParam(m_Compute, m_ApplyFusionLocalExposureKernel, PreExposureBufferId, preExposureBuffer);
            cmd.SetComputeTextureParam(m_Compute, m_ApplyFusionLocalExposureKernel, InputTextureId, source.innerHandle);
            cmd.SetComputeTextureParam(m_Compute, m_ApplyFusionLocalExposureKernel, FusionPrevResultInputId, m_FusionResultMips[0]);
            cmd.SetComputeTextureParam(m_Compute, m_ApplyFusionLocalExposureKernel, OutputTextureId, m_OutputTexture.innerHandle);
            cmd.DispatchCompute(m_Compute, m_ApplyFusionLocalExposureKernel, DivUp(m_Width, ThreadGroupSize), DivUp(m_Height, ThreadGroupSize), 1);
        }

        private void BindCommonParameters(CommandBuffer cmd, GraphicsBuffer exposureBuffer, GraphicsBuffer preExposureBuffer)
        {
            cmd.SetComputeBufferParam(m_Compute, m_BuildBilateralGridKernel, ExposureBufferId, exposureBuffer);
            cmd.SetComputeBufferParam(m_Compute, m_BuildBilateralGridKernel, PreExposureBufferId, preExposureBuffer);
            cmd.SetComputeBufferParam(m_Compute, m_SetupLogLuminanceKernel, PreExposureBufferId, preExposureBuffer);
            cmd.SetComputeBufferParam(m_Compute, m_ApplyLocalExposureKernel, ExposureBufferId, exposureBuffer);
            cmd.SetComputeBufferParam(m_Compute, m_ApplyLocalExposureKernel, PreExposureBufferId, preExposureBuffer);

            var screenSize = new Vector4(m_Width, m_Height, 1f / m_Width, 1f / m_Height);
            var gridParams = new Vector4(
                m_GridWidth,
                m_GridHeight,
                m_Width / (float)Mathf.Max(TileSize, m_GridWidth * TileSize),
                m_Height / (float)Mathf.Max(TileSize, m_GridHeight * TileSize));
            var blurSize = new Vector4(
                m_BlurWidth,
                m_BlurHeight,
                m_Width / (float)Mathf.Max(BlurDownsampleFactor, m_BlurWidth * BlurDownsampleFactor),
                m_Height / (float)Mathf.Max(BlurDownsampleFactor, m_BlurHeight * BlurDownsampleFactor));
            var blurParams = new Vector4(m_BlurRadius, m_BlurKernelRadius, 1f / m_BlurWidth, 1f / m_BlurHeight);
            // Matches UE 5 PostProcessLocalExposure.cpp: in Manual mode cancel
            // auto-exposure compensation from local exposure's middle grey.
            var middleGreyCompensation = m_AutoExposureSettings.mode == AutoExposureMode.Manual
                ? m_Settings.middleGreyExposureCompensation / Mathf.Max(m_AutoExposureSettings.exposureCompensationAll, 1e-4f)
                : m_Settings.middleGreyExposureCompensation;
            var params0 = new Vector4(
                m_Settings.highlightContrastScale,
                m_Settings.shadowContrastScale,
                m_Settings.detailStrength,
                m_Settings.blurredLuminanceBlend);
            var params1 = new Vector4(
                middleGreyCompensation,
                m_Settings.highlightThreshold,
                m_Settings.shadowThreshold,
                m_Settings.highlightThresholdStrength);
            var params2 = new Vector4(
                m_Settings.shadowThresholdStrength,
                m_AutoExposureSettings.histogramScale,
                m_AutoExposureSettings.histogramBias,
                m_AutoExposureSettings.luminanceMin);

            cmd.SetComputeVectorParam(m_Compute, ScreenSizeId, screenSize);
            cmd.SetComputeVectorParam(m_Compute, GridParamsId, gridParams);
            cmd.SetComputeVectorParam(m_Compute, BlurSizeId, blurSize);
            cmd.SetComputeVectorParam(m_Compute, BlurParamsId, blurParams);
            cmd.SetComputeVectorParam(m_Compute, Params0Id, params0);
            cmd.SetComputeVectorParam(m_Compute, Params1Id, params1);
            cmd.SetComputeVectorParam(m_Compute, Params2Id, params2);
            cmd.SetComputeVectorParam(
                m_Compute,
                HighlightCurveParamsId,
                new Vector4(
                    m_Settings.highlightContrastCurveMinEV100,
                    m_Settings.highlightContrastCurveInvRange,
                    m_Settings.highlightContrastCurveEnabled ? 1f : 0f,
                    0f));
            cmd.SetComputeVectorParam(
                m_Compute,
                ShadowCurveParamsId,
                new Vector4(
                    m_Settings.shadowContrastCurveMinEV100,
                    m_Settings.shadowContrastCurveInvRange,
                    m_Settings.shadowContrastCurveEnabled ? 1f : 0f,
                    0f));

            cmd.SetComputeTextureParam(
                m_Compute,
                m_ApplyLocalExposureKernel,
                HighlightContrastCurveId,
                m_Settings.highlightContrastCurveTexture != null
                    ? m_Settings.highlightContrastCurveTexture
                    : Texture2D.blackTexture);
            cmd.SetComputeTextureParam(
                m_Compute,
                m_ApplyLocalExposureKernel,
                ShadowContrastCurveId,
                m_Settings.shadowContrastCurveTexture != null
                    ? m_Settings.shadowContrastCurveTexture
                    : Texture2D.blackTexture);
        }

        private void CopySource(CommandBuffer cmd)
        {
            if (m_Compute != null && m_CopyKernel >= 0)
            {
                cmd.SetComputeVectorParam(m_Compute, ScreenSizeId, new Vector4(m_Width, m_Height, 1f / m_Width, 1f / m_Height));
                cmd.SetComputeTextureParam(m_Compute, m_CopyKernel, InputTextureId, source.innerHandle);
                cmd.SetComputeTextureParam(m_Compute, m_CopyKernel, OutputTextureId, m_OutputTexture.innerHandle);
                cmd.DispatchCompute(m_Compute, m_CopyKernel, DivUp(m_Width, ThreadGroupSize), DivUp(m_Height, ThreadGroupSize), 1);
                return;
            }

            RTHandle sourceHandle = source.innerHandle;
            RTHandle outputHandle = m_OutputTexture.innerHandle;
            if (sourceHandle != null && outputHandle != null)
                Blitter.BlitCameraTexture(cmd, sourceHandle, outputHandle, 0f, true);
        }

        private static void ConfigureSceneColorTexture(
            RenderGraphTexture texture,
            RenderGraphTextureDesc sourceDescriptor,
            string name,
            int width,
            int height)
        {
            if (texture?.desc == null)
                return;

            if (ReferenceEquals(texture.desc, sourceDescriptor))
                texture.desc = sourceDescriptor.Clone();
            else
                sourceDescriptor.Copy(texture.desc);

            texture.desc.Name = name;
            texture.desc.Width = Mathf.Max(1, width);
            texture.desc.Height = Mathf.Max(1, height);
            texture.desc.Slices = 1;
            texture.desc.Dimension = TextureDimension.Tex2D;
            texture.desc.ColorFormat = sourceDescriptor.ResolveColorFormat(
                GraphicsFormat.R16G16B16A16_SFloat);
            texture.desc.DepthBufferBits = DepthBits.None;
            texture.desc.MsaaSamples = MSAASamples.None;
            texture.desc.FilterMode = FilterMode.Bilinear;
            texture.desc.WrapMode = TextureWrapMode.Clamp;
            texture.desc.UseMipMap = false;
            texture.desc.AutoGenerateMips = false;
            texture.desc.MipCount = 1;
            texture.desc.ClearBuffer = false;
            texture.desc.EnableRandomWrite = true;
            texture.desc.BindTextureMS = false;
        }

        private static void ConfigureGridTexture(RenderGraphTexture texture, int width, int height)
        {
            if (texture?.desc == null)
                return;

            texture.desc.Name = "LocalExposureBilateralGrid";
            texture.desc.Width = Mathf.Max(1, width);
            texture.desc.Height = Mathf.Max(1, height);
            texture.desc.Slices = GridDepth;
            texture.desc.Dimension = TextureDimension.Tex3D;
            texture.desc.ColorFormat = GraphicsFormat.R32G32_SFloat;
            texture.desc.DepthBufferBits = DepthBits.None;
            texture.desc.MsaaSamples = MSAASamples.None;
            texture.desc.FilterMode = FilterMode.Bilinear;
            texture.desc.WrapMode = TextureWrapMode.Clamp;
            texture.desc.UseMipMap = false;
            texture.desc.AutoGenerateMips = false;
            texture.desc.MipCount = 1;
            texture.desc.ClearBuffer = false;
            texture.desc.EnableRandomWrite = true;
            texture.desc.BindTextureMS = false;
            texture.desc.UseDynamicScale = false;
            texture.desc.UseDynamicScaleExplicit = false;
            texture.desc.ScaleFactor = Vector2.one;
        }

        private static void ConfigureScratchTexture(RenderGraphTexture texture, string name, int width, int height)
        {
            if (texture?.desc == null)
                return;

            texture.desc.Name = name;
            texture.desc.Width = Mathf.Max(1, width);
            texture.desc.Height = Mathf.Max(1, height);
            texture.desc.Slices = 1;
            texture.desc.Dimension = TextureDimension.Tex2D;
            texture.desc.ColorFormat = GraphicsFormat.R32_SFloat;
            texture.desc.DepthBufferBits = DepthBits.None;
            texture.desc.MsaaSamples = MSAASamples.None;
            texture.desc.FilterMode = FilterMode.Bilinear;
            texture.desc.WrapMode = TextureWrapMode.Clamp;
            texture.desc.UseMipMap = false;
            texture.desc.AutoGenerateMips = false;
            texture.desc.MipCount = 1;
            texture.desc.ClearBuffer = false;
            texture.desc.EnableRandomWrite = true;
            texture.desc.BindTextureMS = false;
            texture.desc.UseDynamicScale = false;
            texture.desc.UseDynamicScaleExplicit = false;
            texture.desc.ScaleFactor = Vector2.one;
        }

        private static RenderGraphTexture CreatePassOwnedTexture(string name, GraphicsFormat format)
        {
            var texture = RenderGraphTexture.CreateOutput(name, format);
            texture.desc.ClearBuffer = false;
            texture.desc.EnableRandomWrite = true;
            texture.desc.FilterMode = FilterMode.Bilinear;
            texture.desc.WrapMode = TextureWrapMode.Clamp;
            return texture;
        }

        // Matches UE 5 PostProcessWeightedSampleSum.cpp GetBlurRadius(ViewSize, KernelSizePercent)
        // operating on the 1/32-resolution BlurredLogLuminance texture.
        internal static float ResolveBlurKernelRadius(in LocalExposureSettingsData settings, int blurWidth)
        {
            if (!settings.enabled || settings.blurredLuminanceBlend <= 0f || settings.blurredLuminanceKernelSizePercent <= 0f)
                return 0f;

            var percent = Mathf.Clamp(settings.blurredLuminanceKernelSizePercent, 0f, 100f) * 0.01f;
            var radius = Mathf.Max(1, blurWidth) * percent * 0.5f;
            return Mathf.Clamp(radius, 0f, MaxBlurRadius);
        }

        internal static int ResolveBlurIntegerRadius(float kernelRadius)
        {
            if (kernelRadius <= 1e-4f)
                return 0;

            return Mathf.Clamp(Mathf.CeilToInt(kernelRadius), 1, MaxBlurRadius);
        }

        // Matches UE 5 PostProcessLocalExposure.cpp AddLocalExposureFusionPass():
        // MaxMips = floor(log2(min(W, H))) + 1; NumMips = Clamp(16, 1, MaxMips).
        internal static int ResolveFusionMipCount(int width, int height)
        {
            var minDim = Mathf.Max(1, Mathf.Min(width, height));
            var maxMips = Mathf.FloorToInt(Mathf.Log(minDim, 2f)) + 1;
            return Mathf.Clamp(MaxFusionLevels, 1, Mathf.Max(1, maxMips));
        }

        // Matches UE 5 ScreenPass.inl GetDownscaledExtent(Extent, 2): DivideAndRoundUp(Extent, 2).
        internal static void ResolveFusionMipDimensions(int width, int height, int mipCount, int[] outWidths, int[] outHeights)
        {
            var currentWidth = Mathf.Max(1, width);
            var currentHeight = Mathf.Max(1, height);
            for (var mip = 0; mip < mipCount; mip++)
            {
                outWidths[mip] = currentWidth;
                outHeights[mip] = currentHeight;
                currentWidth = Mathf.Max(1, (currentWidth + 1) / 2);
                currentHeight = Mathf.Max(1, (currentHeight + 1) / 2);
            }
        }

        // Matches UE 5 PostProcessLocalExposure.cpp GetLocalExposureParameters() Fusion EV remap.
        internal static float ResolveFusionContrastScale(float contrast, bool isHighlight)
        {
            var ev = Mathf.Lerp(6f, 0f, contrast);
            return Mathf.Pow(2f, isHighlight ? -ev : ev);
        }

        private void EnsureFusionPyramidResources()
        {
            if (m_FusionAllocatedWidth == m_Width
                && m_FusionAllocatedHeight == m_Height
                && m_FusionAllocatedLevels == m_FusionMipCount
                && AreFusionPyramidResourcesValid(m_FusionMipCount))
            {
                return;
            }

            ReleaseFusionPyramidResources();

            for (var mip = 0; mip < m_FusionMipCount; mip++)
            {
                var w = m_FusionMipWidths[mip];
                var h = m_FusionMipHeights[mip];
                m_FusionLumMips[mip] = CreateFusionRenderTexture(s_FusionLumMipNames[mip], w, h, GraphicsFormat.R16G16B16A16_SFloat);
                m_FusionWeightMips[mip] = CreateFusionRenderTexture(s_FusionWeightMipNames[mip], w, h, GraphicsFormat.R16G16B16A16_SFloat);
                m_FusionResultMips[mip] = CreateFusionRenderTexture(s_FusionResultMipNames[mip], w, h, GraphicsFormat.R32_SFloat);
            }

            m_FusionAllocatedWidth = m_Width;
            m_FusionAllocatedHeight = m_Height;
            m_FusionAllocatedLevels = m_FusionMipCount;
        }

        private bool AreFusionPyramidResourcesValid(int mipCount)
        {
            if (mipCount <= 0 || mipCount > MaxFusionLevels)
                return false;

            for (var mip = 0; mip < mipCount; mip++)
            {
                if (m_FusionLumMips[mip] == null || !m_FusionLumMips[mip].IsCreated()
                    || m_FusionWeightMips[mip] == null || !m_FusionWeightMips[mip].IsCreated()
                    || m_FusionResultMips[mip] == null || !m_FusionResultMips[mip].IsCreated())
                {
                    return false;
                }
            }

            return true;
        }

        private void ReleaseFusionPyramidResources()
        {
            for (var mip = 0; mip < MaxFusionLevels; mip++)
            {
                ReleaseFusionRenderTexture(ref m_FusionLumMips[mip]);
                ReleaseFusionRenderTexture(ref m_FusionWeightMips[mip]);
                ReleaseFusionRenderTexture(ref m_FusionResultMips[mip]);
            }

            m_FusionAllocatedWidth = 0;
            m_FusionAllocatedHeight = 0;
            m_FusionAllocatedLevels = 0;
        }

        private static RenderTexture CreateFusionRenderTexture(string name, int width, int height, GraphicsFormat format)
        {
            var desc = new RenderTextureDescriptor(Mathf.Max(1, width), Mathf.Max(1, height))
            {
                graphicsFormat = format,
                depthBufferBits = 0,
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false,
                enableRandomWrite = true,
                dimension = TextureDimension.Tex2D,
                volumeDepth = 1
            };

            var rt = new RenderTexture(desc)
            {
                name = name,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            rt.Create();
            return rt;
        }

        private static void ReleaseFusionRenderTexture(ref RenderTexture rt)
        {
            if (rt == null)
                return;

            rt.Release();
            CoreUtils.Destroy(rt);
            rt = null;
        }

        private static string[] CreateFusionMipNames(string prefix)
        {
            var names = new string[MaxFusionLevels];
            for (var i = 0; i < MaxFusionLevels; i++)
                names[i] = $"{prefix}{i}";
            return names;
        }

        private static int FindKernel(ComputeShader shader, string kernelName)
        {
            if (shader == null || !shader.HasKernel(kernelName))
                return -1;

            return shader.FindKernel(kernelName);
        }

        private static int DivUp(int value, int divisor)
        {
            return (Mathf.Max(0, value) + divisor - 1) / divisor;
        }
    }
}
