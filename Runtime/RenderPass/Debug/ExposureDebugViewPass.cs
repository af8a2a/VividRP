using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    public enum ExposureDebugMode
    {
        None = 0,
        [InspectorName("Scene EV100 Values")]
        SceneEV100Values = 1,
        [InspectorName("Metering Weighted")]
        MeteringWeighted = 2,
        [InspectorName("Histogram View")]
        HistogramView = 3,
    }

    /// <summary>
    /// On-demand exposure diagnostic producer owned by <see cref="UberPostPass"/>.
    /// Reads the pre-post linear HDR scene color and <see cref="VividExposureData"/> and writes
    /// to <see cref="FrameResourceSlots.DebugViewOutput"/> without editing RenderGraph assets.
    /// </summary>
    internal sealed class ExposureDebugViewPass
    {
        internal const string ExposureDebugShaderName = "Hidden/VividRP/Debug/Exposure";
        private const int HistogramBucketCount = 64;
        private const float MeteringModeAverage = 0f;
        private const float MeteringModeMaskWeighted = 3f;

        private static readonly ProfilingSampler s_Sampler = new(nameof(ExposureDebugViewPass));
        private static readonly uint[] s_ZeroHistogramData = new uint[HistogramBucketCount];

        private static readonly int s_SourceTextureId = Shader.PropertyToID("_SourceTexture");
        private static readonly int s_AutoExposureMeterMaskId = Shader.PropertyToID("_AutoExposureMeterMask");
        private static readonly int s_AutoExposureHistogramBufferId = Shader.PropertyToID("_AutoExposureHistogramBuffer");
        private static readonly int s_AutoExposureCurrentExposureBufferId = Shader.PropertyToID("_AutoExposureCurrentExposureBuffer");
        private static readonly int s_SourceTextureScaleBiasId = Shader.PropertyToID("_SourceTextureScaleBias");
        private static readonly int s_ExposureDebugStateId = Shader.PropertyToID("_ExposureDebugState");
        private static readonly int s_ExposureDebugViewParamsId = Shader.PropertyToID("_ExposureDebugViewParams");
        private static readonly int s_ExposureDebugRangeParamsId = Shader.PropertyToID("_ExposureDebugRangeParams");
        private static readonly int s_ExposureDebugHistogramTransformId = Shader.PropertyToID("_ExposureDebugHistogramTransform");
        private static readonly int s_ExposureDebugMeteringParamsId = Shader.PropertyToID("_ExposureDebugMeteringParams");
        private static readonly int s_MousePixelCoordId = Shader.PropertyToID("_MousePixelCoord");
        private static readonly int s_DebugTonemapModeId = Shader.PropertyToID("_DebugTonemapMode");
        private static readonly int s_LogLut3DId = Shader.PropertyToID("_LogLut3D");
        private static readonly int s_LogLut3DParamsId = Shader.PropertyToID("_LogLut3D_Params");
        private static readonly int s_CustomToneCurveId = Shader.PropertyToID("_CustomToneCurve");
        private static readonly int s_ToeSegmentAId = Shader.PropertyToID("_ToeSegmentA");
        private static readonly int s_ToeSegmentBId = Shader.PropertyToID("_ToeSegmentB");
        private static readonly int s_MidSegmentAId = Shader.PropertyToID("_MidSegmentA");
        private static readonly int s_MidSegmentBId = Shader.PropertyToID("_MidSegmentB");
        private static readonly int s_ShoSegmentAId = Shader.PropertyToID("_ShoSegmentA");
        private static readonly int s_ShoSegmentBId = Shader.PropertyToID("_ShoSegmentB");

        private readonly RenderGraphTexture m_OutputDesc = CreateTarget("Exposure Debug View", GraphicsFormat.R16G16B16A16_SFloat);
        private readonly MaterialPropertyBlock m_PropertyBlock = new();

        private Material m_Material;
        private GraphicsBuffer m_ZeroHistogramBuffer;
        private ExposureDebugMode m_Mode;
        private int m_Width;
        private int m_Height;
        private VividExposureData m_ExposureData;
        private ColorGradingSettingsData m_ColorGradingSettings;
        private Vector4 m_ExposureDebugState;
        private Vector4 m_ExposureDebugViewParams;
        private Vector4 m_ExposureDebugRangeParams;
        private Vector4 m_ExposureDebugHistogramTransform;
        private Vector4 m_ExposureDebugMeteringParams;
        private Vector4 m_MousePixelCoord;
        private Vector4 m_LogLut3DParams;
        private Texture m_ExternalLut;

        internal bool IsPrepared => m_Mode != ExposureDebugMode.None && m_Material != null;

        internal static string ModeDescription(ExposureDebugMode mode) => mode switch
        {
            ExposureDebugMode.SceneEV100Values =>
                "False-color scene EV100 luminance heatmap relative to current exposure (use Exposure EV for offset).",
            ExposureDebugMode.MeteringWeighted =>
                "Visualizes auto-exposure metering weights / mask contribution over the scene.",
            ExposureDebugMode.HistogramView =>
                "Luminance histogram overlay with low/high percentile thresholds and optional tone curve.",
            _ => "Auto-exposure and scene luminance diagnostic view.",
        };

        internal void Create()
        {
            if (m_Material != null)
                return;

            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            var shader = resources?.ExposureDebugShader ?? Shader.Find(ExposureDebugShaderName);
            if (shader != null)
                m_Material = CoreUtils.CreateEngineMaterial(shader);
        }

        internal void Prepare(
            IRenderPass owner,
            ContextContainer frameData,
            VividCameraData cameraData,
            int width,
            int height,
            VividExposureData exposureData,
            in ColorGradingSettingsData colorGradingSettings)
        {
            m_Mode = ExposureDebugMode.None;
            m_ExposureData = null;
            m_ExternalLut = null;

            var settings = VividRenderingDebugDisplaySettings.Data;
            var mode = settings != null ? settings.EffectiveExposureDebugMode : ExposureDebugMode.None;
            if (mode == ExposureDebugMode.None
                || m_Material == null
                || !PassRecorder.HasActiveRenderGraph
                || DebugPassCameraUtility.ShouldSkipExecution(cameraData))
            {
                return;
            }

            m_Width = Mathf.Max(1, width);
            m_Height = Mathf.Max(1, height);
            m_OutputDesc.Resize(m_Width, m_Height);
            TextureDesc outputTextureDesc = m_OutputDesc.desc;
            var handle = FrameResourceTable.GetOrCreate(frameData).CreateAndPublishTextureForPass(
                owner,
                FrameResourceSlots.DebugViewOutput,
                in outputTextureDesc,
                AccessFlags.Write);
            if (!handle.IsValid())
                return;

            m_Mode = mode;
            m_ExposureData = exposureData;
            m_ColorGradingSettings = colorGradingSettings;

            if (exposureData?.histogramBuffer != null)
                PassRecorder.ImportBufferForPass(owner, exposureData.histogramBuffer, AccessFlags.Read);
            var currentExposureBuffer = ResolveCurrentExposureBuffer();
            if (currentExposureBuffer != null)
                PassRecorder.ImportBufferForPass(owner, currentExposureBuffer, AccessFlags.Read);

            var exposureSettings = exposureData != null
                ? exposureData.settings
                : AutoExposureSettingsData.CreateDefault();
            bool histogramAvailable = exposureData != null
                && exposureData.autoExposureEnabled
                && exposureData.histogramBuffer != null;
            Texture meterMask = exposureSettings.exposureMeteringMask;

            m_ExposureDebugState = new Vector4(
                exposureData != null && exposureData.exposureEnabled ? 1f : 0f,
                histogramAvailable ? 1f : 0f,
                meterMask != null ? 1f : 0f,
                exposureData != null && exposureData.autoExposureEnabled ? 1f : 0f);
            m_ExposureDebugViewParams = new Vector4(
                settings.debugViewExposure,
                settings.centerHistogramAroundMiddleGrey ? 1f : 0f,
                settings.showTonemapCurveAlongHistogramView ? 1f : 0f,
                settings.displayOnSceneOverlay ? 1f : 0f);
            m_ExposureDebugRangeParams = new Vector4(
                AutoExposureSettingsResolver.ResolveAverageSceneEV100FromLuminance(exposureSettings.minAverageLuminance),
                AutoExposureSettingsResolver.ResolveAverageSceneEV100FromLuminance(exposureSettings.maxAverageLuminance),
                exposureSettings.exposureLowPercent,
                exposureSettings.exposureHighPercent);
            m_ExposureDebugHistogramTransform = ResolveHistogramTransform(exposureSettings);
            m_ExposureDebugMeteringParams = new Vector4(
                settings.displayMaskOnly ? 1f : 0f,
                meterMask != null ? MeteringModeMaskWeighted : MeteringModeAverage,
                0f,
                0f);
            m_MousePixelCoord = ResolveMousePixelCoordinate(cameraData?.camera, m_Width, m_Height);
            m_ExternalLut = colorGradingSettings.externalLut;
            m_LogLut3DParams = ResolveExternalLutParams(
                colorGradingSettings.externalLut,
                colorGradingSettings.externalLutContribution);

            var debugFrame = frameData.GetOrCreate<VividDebugViewFrameData>();
            debugFrame.Category = DebugViewCategory.Exposure;
            debugFrame.Output = handle;
            debugFrame.IsOverview = false;
            debugFrame.Produced = false;
        }

        internal void Record(
            CommandBuffer cmd,
            UnsafePassContext context,
            RenderGraphTexture sourceTexture)
        {
            if (!IsPrepared
                || sourceTexture?.innerHandle.IsValid() != true
                || !context.TryGet<VividDebugViewFrameData>(out var debug)
                || debug.Category != DebugViewCategory.Exposure
                || !debug.Output.IsValid())
            {
                return;
            }

            Texture srcTex = sourceTexture.innerHandle.ResolveTexture();
            if (srcTex == null)
                return;

            EnsureFallbackHistogramBuffer();
            var exposureSettings = m_ExposureData != null
                ? m_ExposureData.settings
                : AutoExposureSettingsData.CreateDefault();
            var currentExposureBuffer = ResolveCurrentExposureBuffer();
            var histogramBuffer = m_ExposureData?.histogramBuffer ?? m_ZeroHistogramBuffer;
            Texture meterMask = exposureSettings.exposureMeteringMask != null
                ? exposureSettings.exposureMeteringMask
                : Texture2D.whiteTexture;

            using (new ProfilingScope(cmd, s_Sampler))
            {
                m_Material.SetBuffer(s_AutoExposureHistogramBufferId, histogramBuffer);
                m_Material.SetBuffer(s_AutoExposureCurrentExposureBufferId, currentExposureBuffer);

                m_PropertyBlock.Clear();
                m_PropertyBlock.SetTexture(s_SourceTextureId, srcTex);
                m_PropertyBlock.SetTexture(s_AutoExposureMeterMaskId, meterMask);
                m_PropertyBlock.SetVector(s_SourceTextureScaleBiasId, sourceTexture.innerHandle.GetScaleBias());
                m_PropertyBlock.SetVector(s_ExposureDebugStateId, m_ExposureDebugState);
                m_PropertyBlock.SetVector(s_ExposureDebugViewParamsId, m_ExposureDebugViewParams);
                m_PropertyBlock.SetVector(s_ExposureDebugRangeParamsId, m_ExposureDebugRangeParams);
                m_PropertyBlock.SetVector(s_ExposureDebugHistogramTransformId, m_ExposureDebugHistogramTransform);
                m_PropertyBlock.SetVector(s_ExposureDebugMeteringParamsId, m_ExposureDebugMeteringParams);
                m_PropertyBlock.SetVector(s_MousePixelCoordId, m_MousePixelCoord);
                m_PropertyBlock.SetInt(s_DebugTonemapModeId, (int)m_ColorGradingSettings.tonemappingMode);
                m_PropertyBlock.SetVector(s_LogLut3DParamsId, m_LogLut3DParams);
                m_PropertyBlock.SetVector(s_CustomToneCurveId, m_ColorGradingSettings.customToneCurve);
                m_PropertyBlock.SetVector(s_ToeSegmentAId, m_ColorGradingSettings.toeSegmentA);
                m_PropertyBlock.SetVector(s_ToeSegmentBId, m_ColorGradingSettings.toeSegmentB);
                m_PropertyBlock.SetVector(s_MidSegmentAId, m_ColorGradingSettings.midSegmentA);
                m_PropertyBlock.SetVector(s_MidSegmentBId, m_ColorGradingSettings.midSegmentB);
                m_PropertyBlock.SetVector(s_ShoSegmentAId, m_ColorGradingSettings.shoSegmentA);
                m_PropertyBlock.SetVector(s_ShoSegmentBId, m_ColorGradingSettings.shoSegmentB);

                if (m_ExternalLut != null)
                    m_PropertyBlock.SetTexture(s_LogLut3DId, m_ExternalLut);

                cmd.SetRenderTarget((RTHandle)debug.Output);
                cmd.SetViewport(new Rect(0f, 0f, m_Width, m_Height));
                CoreUtils.DrawFullScreen(cmd, m_Material, m_PropertyBlock, ResolvePassIndex(m_Mode));
                debug.Produced = true;
            }
        }

        internal void Dispose()
        {
            if (m_Material != null)
            {
                CoreUtils.Destroy(m_Material);
                m_Material = null;
            }

            m_ZeroHistogramBuffer?.Dispose();
            m_ZeroHistogramBuffer = null;
            m_ExposureData = null;
            m_ExternalLut = null;
            m_Mode = ExposureDebugMode.None;
        }

        private void EnsureFallbackHistogramBuffer()
        {
            if (m_ZeroHistogramBuffer != null
                && m_ZeroHistogramBuffer.count == HistogramBucketCount
                && m_ZeroHistogramBuffer.stride == sizeof(uint))
            {
                return;
            }

            m_ZeroHistogramBuffer?.Dispose();
            m_ZeroHistogramBuffer = new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                HistogramBucketCount,
                sizeof(uint));
            m_ZeroHistogramBuffer.name = "VividRP Exposure Debug View Empty Histogram";
            m_ZeroHistogramBuffer.SetData(s_ZeroHistogramData);
        }

        private GraphicsBuffer ResolveCurrentExposureBuffer()
        {
            return m_ExposureData?.currentExposureBuffer
                ?? m_ExposureData?.previousExposureBuffer
                ?? m_ExposureData?.defaultExposureBuffer
                ?? VividAutoExposureSystem.GetOrCreateDefaultExposureBuffer();
        }

        private static Vector4 ResolveHistogramTransform(AutoExposureSettingsData settings)
        {
            float histogramScale = Mathf.Abs(settings.histogramScale) > 1e-6f ? settings.histogramScale : 1f;
            float middleGreyOffsetEV100 = -Mathf.Log(AutoExposureSettingsResolver.MiddleGrey, 2f);
            float minWhite = -settings.histogramBias / histogramScale;
            float maxWhite = (1f - settings.histogramBias) / histogramScale;
            if (maxWhite <= minWhite)
                maxWhite = minWhite + 1f;
            float minAvg = minWhite + middleGreyOffsetEV100;
            float maxAvg = maxWhite + middleGreyOffsetEV100;
            float range = Mathf.Max(maxAvg - minAvg, 1e-4f);
            return new Vector4(minAvg, maxAvg, 1f / range, middleGreyOffsetEV100);
        }

        private static Vector4 ResolveExternalLutParams(Texture externalLut, float contribution)
        {
            if (externalLut == null)
                return Vector4.zero;

            int lutSize = externalLut switch
            {
                Texture3D tex3D => tex3D.width,
                RenderTexture rt when rt.dimension == TextureDimension.Tex3D => rt.width,
                _ => 0,
            };
            lutSize = Mathf.Max(2, lutSize);
            return new Vector4(1f / lutSize, lutSize - 1f, Mathf.Clamp01(contribution), 0f);
        }

        private static Vector4 ResolveMousePixelCoordinate(Camera camera, int width, int height)
        {
            if (width <= 0 || height <= 0)
                return Vector4.zero;

            var fallback = new Vector4(width * 0.5f, height * 0.5f, 0f, 0f);
            if (camera == null || !Input.mousePresent)
                return fallback;

            var mousePos = Input.mousePosition;
            var pixelRect = camera.pixelRect;
            if (pixelRect.width <= 0f || pixelRect.height <= 0f)
                return fallback;

            float nx = Mathf.Clamp01((mousePos.x - pixelRect.x) / pixelRect.width);
            float ny = Mathf.Clamp01((mousePos.y - pixelRect.y) / pixelRect.height);
            return new Vector4(nx * width, (1f - ny) * height, 0f, 0f);
        }

        private static int ResolvePassIndex(ExposureDebugMode mode) => mode switch
        {
            ExposureDebugMode.SceneEV100Values => 0,
            ExposureDebugMode.MeteringWeighted => 1,
            ExposureDebugMode.HistogramView => 2,
            _ => 3,
        };

        private static RenderGraphTexture CreateTarget(string name, GraphicsFormat format)
        {
            var result = RenderGraphTexture.CreateColorTarget(name, format);
            result.desc.ClearBuffer = false;
            result.desc.FilterMode = FilterMode.Bilinear;
            result.desc.WrapMode = TextureWrapMode.Clamp;
            result.desc.UseMipMap = false;
            result.desc.AutoGenerateMips = false;
            result.desc.MipCount = 1;
            return result;
        }
    }
}
