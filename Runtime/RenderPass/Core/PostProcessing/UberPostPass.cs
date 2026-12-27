using System;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    [FrameResourceSlot(FrameResourceSlots.DebugViewOutputName, AccessFlags.Write, Optional = true)]
    public class UberPostPass : UnsafePass, IRenderGizmoPrePostProcessBoundaryPass, IPostProcessSourceOverridePass, IStablePassResourceLayout
    {
        private static readonly int ColorGradingLutId = Shader.PropertyToID("_VividColorGradingLut");
        private static readonly int ColorGradingParamsId = Shader.PropertyToID("_VividColorGradingParams");
        private static readonly int TonemappingParamsId = Shader.PropertyToID("_VividTonemappingParams");
        private static readonly int AutoExposureBufferId = Shader.PropertyToID("_VividAutoExposureBuffer");
        private static readonly int AutoExposureMaterialParamsId = Shader.PropertyToID("_VividAutoExposureParams");
        private static readonly int HDROutputParamsId = Shader.PropertyToID("_HDROutputParams");
        private static readonly int HDROutputParams2Id = Shader.PropertyToID("_HDROutputParams2");
        private static readonly int FilmGrainTextureId = Shader.PropertyToID("_VividFilmGrainTexture");
        private static readonly int FilmGrainParamsId = Shader.PropertyToID("_VividFilmGrainParams");
        private static readonly int FilmGrainTexParamsId = Shader.PropertyToID("_VividFilmGrainTexParams");
        private static readonly int VignetteParams1Id = Shader.PropertyToID("_VividVignetteParams1");
        private static readonly int VignetteParams2Id = Shader.PropertyToID("_VividVignetteParams2");
        private static readonly int VignetteColorId = Shader.PropertyToID("_VividVignetteColor");
        private static readonly int VignetteMaskId = Shader.PropertyToID("_VividVignetteMask");
        private static readonly int VignetteScreenParamsId = Shader.PropertyToID("_VividVignetteScreenParams");
        private static readonly ProfilerMarker s_PrepareCameraMarker = new("VividRP.RenderPass.UberPost.Prepare.Camera");
        private static readonly ProfilerMarker s_PrepareSettingsMarker = new("VividRP.RenderPass.UberPost.Prepare.Settings");
        private static readonly ProfilerMarker s_PrepareColorGradingSettingsMarker = new("VividRP.RenderPass.UberPost.Prepare.Settings.ColorGrading");
        private static readonly ProfilerMarker s_PrepareFilmGrainSettingsMarker = new("VividRP.RenderPass.UberPost.Prepare.Settings.FilmGrain");
        private static readonly ProfilerMarker s_PrepareBloomSettingsMarker = new("VividRP.RenderPass.UberPost.Prepare.Settings.Bloom");
        private static readonly ProfilerMarker s_PrepareLensFlareSettingsMarker = new("VividRP.RenderPass.UberPost.Prepare.Settings.LensFlare");
        private static readonly ProfilerMarker s_PrepareVignetteSettingsMarker = new("VividRP.RenderPass.UberPost.Prepare.Settings.Vignette");
        private static readonly ProfilerMarker s_PrepareExposureMarker = new("VividRP.RenderPass.UberPost.Prepare.Exposure");

        [RenderGraphResource(Access = AccessFlags.Read)]
        private RenderGraphTexture source = new();

        [RenderGraphResource(Name = "ColorGradingTexture", Access = AccessFlags.Read)]
        private RenderGraphTexture colorGradingLut = new();

        [RenderGraphResource(Name = "BloomTexture", Access = AccessFlags.Read)]
        private RenderGraphTexture bloomTexture = new();

        [RenderGraphResource(Name = "UberPostOutput", Access = AccessFlags.Write)]
        private RenderGraphTexture m_OutputTexture =
            RenderGraphTexture.CreateColorTarget("UberPostOutput", GraphicsFormat.R16G16B16A16_SFloat);

        private readonly ExposureDebugViewPass m_ExposureDebugView = new();
        private Material m_Material;
        private ColorGradingSettingsData m_ColorGradingSettings;
        private FilmGrainSettingsData m_FilmGrainSettings;
        private BloomSettingsData m_BloomSettings;
        private ScreenSpaceLensFlareSettingsData m_ScreenSpaceLensFlareSettings;
        private VignetteSettingsData m_VignetteSettings;
        private VividExposureData m_ExposureData;
        private bool m_PostProcessingAllowed;
        private bool m_HDROutputActive;
        private bool m_EnableExposure;
        private Rect m_Viewport;
        private int m_FrameCount;
        private bool m_IsPassResourceLayoutDirty;
        private RenderGraphTexture m_OriginalSource;
        private bool m_HasSourceTextureOverride;

        public bool IsPassResourceLayoutDirty => m_IsPassResourceLayoutDirty;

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
            {
                m_OriginalSource = source;
            }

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

        public override void Prepare(ContextContainer frameData)
        {
            Camera camera;

            using (s_PrepareCameraMarker.Auto())
            {
                var cameraData = frameData.Get<VividCameraData>();
                camera = cameraData?.camera;
                m_HDROutputActive = cameraData != null && cameraData.hdrOutputActive;
                PrepareOutput(frameData.Get<VividAntialiasingData>());
                m_PostProcessingAllowed = camera != null && CoreUtils.ArePostProcessesEnabled(camera);
            }

            using (s_PrepareSettingsMarker.Auto())
            {
                using (s_PrepareColorGradingSettingsMarker.Auto())
                {
                    if (!m_PostProcessingAllowed && !m_HDROutputActive)
                    {
                        m_ColorGradingSettings = ColorGradingSettingsData.CreateDefault();
                    }
                    else if (!m_PostProcessingAllowed)
                    {
                        m_ColorGradingSettings = ColorGradingSettingsResolver.ResolveHDROutput(frameData);
                    }
                    else if (ColorGradingSettingsResolver.TryGetResolved(
                                 frameData,
                                 out var colorGradingSettings,
                                 out _))
                    {
                        m_ColorGradingSettings = colorGradingSettings;
                    }
                    else
                    {
                        m_ColorGradingSettings = ColorGradingSettingsResolver.Resolve(frameData, out _);
                    }
                }

                using (s_PrepareFilmGrainSettingsMarker.Auto())
                {
                    m_FilmGrainSettings = m_PostProcessingAllowed
                        ? FilmGrainSettingsResolver.Resolve()
                        : FilmGrainSettingsData.CreateDefault();
                }

                using (s_PrepareBloomSettingsMarker.Auto())
                {
                    m_BloomSettings = m_PostProcessingAllowed
                        ? BloomSettingsResolver.Resolve()
                        : BloomSettingsData.CreateDefault();
                }

                using (s_PrepareLensFlareSettingsMarker.Auto())
                {
                    m_ScreenSpaceLensFlareSettings = m_PostProcessingAllowed
                        ? ScreenSpaceLensFlareSettingsResolver.Resolve()
                        : ScreenSpaceLensFlareSettingsData.CreateDefault();
                }

                using (s_PrepareVignetteSettingsMarker.Auto())
                {
                    m_VignetteSettings = m_PostProcessingAllowed
                        ? VignetteSettingsResolver.Resolve()
                        : VignetteSettingsData.CreateDefault();
                }
            }

            using (s_PrepareExposureMarker.Auto())
            {
                m_ExposureData = frameData.Get<VividExposureData>();

                m_FrameCount = Time.frameCount;
                m_EnableExposure = m_PostProcessingAllowed
                    && m_ExposureData != null
                    && m_ExposureData.exposureEnabled;

                var exposureBuffer = m_EnableExposure
                    ? m_ExposureData?.frameExposureBuffer
                    : m_ExposureData?.defaultExposureBuffer;
                if (exposureBuffer != null)
                {
                    PassRecorder.ImportBufferForPass(
                        this,
                        exposureBuffer,
                        AccessFlags.Read);
                }
            }

            var debugCameraData = frameData.Get<VividCameraData>();
            int debugWidth = Mathf.Max(1, Mathf.RoundToInt(m_Viewport.width));
            int debugHeight = Mathf.Max(1, Mathf.RoundToInt(m_Viewport.height));
            m_ExposureDebugView.Prepare(
                this,
                frameData,
                debugCameraData,
                debugWidth,
                debugHeight,
                m_ExposureData,
                in m_ColorGradingSettings);
        }

        public override void Create()
        {
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();

            m_Material = CoreUtils.CreateEngineMaterial(resources.UberPostShader);
            m_ExposureDebugView.Create();
        }

        public override void Record(UnsafePassContext context)
        {
            if (m_Material == null)
                return;

            var cmd = context.cmd;
            var unsafeCmd = CommandBufferHelpers.GetNativeCommandBuffer(cmd);
            RTHandle sourceHandle = source.innerHandle;
            if (sourceHandle == null)
                return;

            var defaultExposureBuffer = m_ExposureData?.defaultExposureBuffer;
            var autoExposureBuffer = m_EnableExposure
                ? m_ExposureData?.frameExposureBuffer ?? defaultExposureBuffer
                : defaultExposureBuffer;

            if (autoExposureBuffer != null)
                m_Material.SetBuffer(AutoExposureBufferId, autoExposureBuffer);

            m_Material.SetVector(
                AutoExposureMaterialParamsId,
                new Vector4(m_EnableExposure ? 1f : 0f, 0f, 0f, 0f));

            ConfigureMaterialHDROutput(
                m_Material,
                m_ColorGradingSettings.hdrOutputActive,
                m_ColorGradingSettings.hdrDisplayColorGamut);
            if (m_ColorGradingSettings.hdrOutputActive)
            {
                m_Material.SetVector(HDROutputParamsId, m_ColorGradingSettings.hdrOutputParameters);
                m_Material.SetVector(HDROutputParams2Id, m_ColorGradingSettings.hdrOutputParameters2);
            }

            var useColorGradingLut = m_PostProcessingAllowed
                || m_ColorGradingSettings.hdrOutputActive;
            useColorGradingLut = useColorGradingLut
                && m_ColorGradingSettings.RequiresLut
                && colorGradingLut != null
                && colorGradingLut.innerHandle.IsValid();

            m_Material.SetVector(
                ColorGradingParamsId,
                new Vector4(
                    1f / ColorGradingLutBuilder.LutSize,
                    ColorGradingLutBuilder.LutSize - 1f,
                    useColorGradingLut ? 1f : 0f,
                    m_ColorGradingSettings.postExposureLinear));

            var useAnalyticKhronosPbr = m_PostProcessingAllowed
                && m_ColorGradingSettings.UseAnalyticKhronosPbrTonemapping;
            m_Material.SetVector(
                TonemappingParamsId,
                new Vector4(useAnalyticKhronosPbr ? 1f : 0f, 0f, 0f, 0f));

            if (useColorGradingLut)
                cmd.SetGlobalTexture(ColorGradingLutId, colorGradingLut.innerHandle);

            if (m_FilmGrainSettings.enabled && m_FilmGrainSettings.texture != null)
            {
                m_Material.SetTexture(FilmGrainTextureId, m_FilmGrainSettings.texture);
                m_Material.SetVector(
                    FilmGrainParamsId,
                    FilmGrainRuntimeUtility.CreateMaterialParams(m_FilmGrainSettings));

                var texWidth = (float)m_FilmGrainSettings.texture.width;
                var texHeight = (float)m_FilmGrainSettings.texture.height;
                var screenWidth = m_Viewport.width > 0f ? m_Viewport.width : Screen.width;
                var screenHeight = m_Viewport.height > 0f ? m_Viewport.height : Screen.height;

                var offsetX = Random01FromFrame(m_FrameCount, 0);
                var offsetY = Random01FromFrame(m_FrameCount, 1);

                m_Material.SetVector(
                    FilmGrainTexParamsId,
                    new Vector4(
                        screenWidth / texWidth,
                        screenHeight / texHeight,
                        offsetX,
                        offsetY));

                CoreUtils.SetKeyword(m_Material, "_FILM_GRAIN", true);
            }
            else
            {
                CoreUtils.SetKeyword(m_Material, "_FILM_GRAIN", false);
            }

            if (m_VignetteSettings.enabled)
            {
                m_Material.SetVector(VignetteParams1Id, VignetteRuntimeUtility.CreateParams1(m_VignetteSettings));
                m_Material.SetVector(VignetteParams2Id, VignetteRuntimeUtility.CreateParams2(m_VignetteSettings));
                m_Material.SetVector(VignetteColorId, VignetteRuntimeUtility.CreateColor(m_VignetteSettings));
                m_Material.SetVector(VignetteScreenParamsId, VignetteRuntimeUtility.CreateScreenParams(m_Viewport));

                if (!m_VignetteSettings.IsProcedural)
                    m_Material.SetTexture(VignetteMaskId, m_VignetteSettings.mask != null ? m_VignetteSettings.mask : Texture2D.blackTexture);

                CoreUtils.SetKeyword(m_Material, "_VIGNETTE", true);
            }
            else
            {
                CoreUtils.SetKeyword(m_Material, "_VIGNETTE", false);
            }

            // Bloom and screen-space lens flare share the BloomTexture contribution.
            var bloomContributionEnabled = m_BloomSettings.enabled || m_ScreenSpaceLensFlareSettings.enabled;
            if (bloomContributionEnabled)
            {
                CoreUtils.SetKeyword(m_Material, "_BLOOM", true);
                CoreUtils.SetKeyword(m_Material, "_BLOOM_HQ", m_BloomSettings.enabled && m_BloomSettings.highQualityFiltering);
                if (m_BloomSettings.enabled && m_BloomSettings.dirtTexture != null && m_BloomSettings.dirtIntensity > 0f)
                    CoreUtils.SetKeyword(m_Material, "_BLOOM_DIRT", true);
                else
                    CoreUtils.SetKeyword(m_Material, "_BLOOM_DIRT", false);
            }
            else
            {
                CoreUtils.SetKeyword(m_Material, "_BLOOM", false);
                CoreUtils.SetKeyword(m_Material, "_BLOOM_HQ", false);
                CoreUtils.SetKeyword(m_Material, "_BLOOM_DIRT", false);
            }

            var scaleBias = sourceHandle.GetScaleBias(
                context.GetTextureUVOrigin(source.innerHandle),
                context.GetTextureUVOrigin(m_OutputTexture.innerHandle));
            cmd.SetRenderTarget(m_OutputTexture.innerHandle);
            cmd.SetViewport(m_Viewport);
            Blitter.BlitTexture(unsafeCmd, sourceHandle, scaleBias, m_Material, 0);

            if (m_ExposureDebugView.IsPrepared)
                m_ExposureDebugView.Record(unsafeCmd, context, source);
        }

        public override void Dispose()
        {
            if (m_Material != null)
            {
                CoreUtils.Destroy(m_Material);
                m_Material = null;
            }

            m_ExposureDebugView.Dispose();
        }

        private static long HashFrame(int frame, int state)
        {
            long hash = frame * 747796405 + 2891336453 + state * 197;
            hash = ((hash >> 16) ^ hash) * 45679;
            hash = ((hash >> 16) ^ hash) * 45679;
            hash = (hash >> 16) ^ hash;
            return hash & 0x7FFFFFFF;
        }

        private static float Random01FromFrame(int frame, int state)
        {
            return (HashFrame(frame, state) & 0xFFFFFF) / 16777216f;
        }

        private static void ConfigureMaterialHDROutput(Material material, bool hdrOutputActive, ColorGamut gamut)
        {
            if (material == null)
                return;

            if (hdrOutputActive)
            {
                HDROutputUtils.ConfigureHDROutput(
                    material,
                    gamut,
                    HDROutputUtils.Operation.ColorConversion);
                return;
            }

            CoreUtils.SetKeyword(material, HDROutputUtils.ShaderKeywords.HDR_ENCODING, false);
            CoreUtils.SetKeyword(material, HDROutputUtils.ShaderKeywords.HDR_COLORSPACE_CONVERSION, false);
            CoreUtils.SetKeyword(material, HDROutputUtils.ShaderKeywords.HDR_COLORSPACE_CONVERSION_AND_ENCODING, false);
            CoreUtils.SetKeyword(material, HDROutputUtils.ShaderKeywords.HDR_INPUT, false);
        }

        internal void PrepareOutput(VividAntialiasingData antialiasingData)
        {
            var descriptor = m_OutputTexture.desc;
            source.desc.Copy(descriptor);
            descriptor.Name = "UberPostOutput";
            descriptor.ColorFormat = GraphicsFormat.R16G16B16A16_SFloat;
            descriptor.DepthBufferBits = DepthBits.None;
            descriptor.MsaaSamples = MSAASamples.None;
            descriptor.BindTextureMS = false;
            descriptor.EnableRandomWrite = false;
            descriptor.ClearBuffer = false;
            descriptor.UseMipMap = false;
            descriptor.AutoGenerateMips = false;
            descriptor.MipCount = 1;
            descriptor.FilterMode = FilterMode.Bilinear;
            descriptor.WrapMode = TextureWrapMode.Clamp;
#if DLSS_PLUGIN_INTEGRATE
            // NR requires color and guides at the same exact input resolution.
            if (antialiasingData?.effectiveMode == VividAntialiasingMode.DLSSNeuralRendering)
            {
                descriptor.Width = Mathf.Max(1, antialiasingData.renderSize.x);
                descriptor.Height = Mathf.Max(1, antialiasingData.renderSize.y);
                descriptor.UseDynamicScale = false;
                descriptor.UseDynamicScaleExplicit = false;
                descriptor.ScaleFactor = Vector2.one;
            }
#endif
            m_Viewport = new Rect(0f, 0f, Mathf.Max(1, descriptor.Width), Mathf.Max(1, descriptor.Height));
        }
    }
}
