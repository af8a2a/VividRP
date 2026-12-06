using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass
{
    public sealed class AutoExposurePass :
        UnsafePass,
        IPostProcessSourceOverridePass,
        IRenderGraphSideEffectPass
    {
        private const int HistogramBucketCount = 64;
        private const int PartialHistogramGroupCountX = 8;
        private const int PartialHistogramGroupCountY = 8;
        private const int PartialHistogramSliceCount = PartialHistogramGroupCountX * PartialHistogramGroupCountY;
        private const int PartialHistogramBufferElementCount = HistogramBucketCount * PartialHistogramSliceCount;
        private const string BuildHistogramKernelName = "BuildHistogram";
        private const string ResolveExposureKernelName = "ResolveExposure";
        private const string ResolveBasicExposureKernelName = "ResolveBasicExposure";
        private const string ExportExposureTextureKernelName = "ExportExposureTexture";

        private static readonly int AutoExposureInputTextureId = Shader.PropertyToID("_InputColor");
        private static readonly int AutoExposureHistogramBufferId = Shader.PropertyToID("_HistogramBuffer");
        private static readonly int AutoExposurePartialHistogramBufferId = Shader.PropertyToID("_PartialHistogramBuffer");
        private static readonly int AutoExposurePartialHistogramBufferSrvId = Shader.PropertyToID("_PartialHistogramBufferSRV");
        private static readonly int AutoExposurePreviousBufferId = Shader.PropertyToID("_PreviousExposureBuffer");
        private static readonly int AutoExposureCurrentBufferId = Shader.PropertyToID("_CurrentExposureBuffer");
        private static readonly int AutoExposureCurrentBufferSrvId = Shader.PropertyToID("_CurrentExposureBufferSRV");
        private static readonly int DlssExposureTextureId = Shader.PropertyToID("_DLSSExposureTexture");
        private static readonly int AutoExposureMeterMaskId = Shader.PropertyToID("_AutoExposureMeterMask");
        private static readonly int AutoExposureCompensationCurveId = Shader.PropertyToID("_AutoExposureCompensationCurve");
        private static readonly int AutoExposureParams0Id = Shader.PropertyToID("_AutoExposureParams0");
        private static readonly int AutoExposureParams1Id = Shader.PropertyToID("_AutoExposureParams1");
        private static readonly int AutoExposureParams2Id = Shader.PropertyToID("_AutoExposureParams2");
        private static readonly int AutoExposureParams3Id = Shader.PropertyToID("_AutoExposureParams3");
        private static readonly int AutoExposureCurveParamsId = Shader.PropertyToID("_AutoExposureCurveParams");
        private static readonly int AutoExposureScreenSizeId = Shader.PropertyToID("_AutoExposureScreenSize");
        private static readonly int AutoExposureMethodParamsId = Shader.PropertyToID("_AutoExposureMethodParams");

        [RenderGraphResource(Access = AccessFlags.Read)]
        private RenderGraphTexture source = new();

        private ComputeShader m_AutoExposureCompute;
        private GraphicsBuffer m_AutoExposureHistogramBuffer;
        private GraphicsBuffer m_PartialHistogramBuffer;
        private RenderTexture m_FallbackExposureTexture;
        private int m_BuildHistogramKernel = -1;
        private int m_ResolveExposureKernel = -1;
        private int m_ResolveBasicExposureKernel = -1;
        private int m_ExportExposureTextureKernel = -1;

        private AutoExposureSettingsData m_AutoExposureSettings;
        private VividExposureData m_ExposureData;
        private Camera m_Camera;
        private bool m_PostProcessingAllowed;
        private bool m_EnableExposure;
        private bool m_EnableAutoExposure;
        private int m_AutoExposureWidth;
        private int m_AutoExposureHeight;
        private bool m_IsPassResourceLayoutDirty;
        private RenderGraphTexture m_OriginalSource;
        private bool m_HasSourceTextureOverride;

        public bool IsPassResourceLayoutDirty => m_IsPassResourceLayoutDirty;

        public AutoExposurePass()
        {
            profilingSampler = new ProfilingSampler(nameof(AutoExposurePass));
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
            RefreshComputeShader();
            EnsureHistogramBuffer();
            EnsurePartialHistogramBuffer();
        }

        public override void Prepare(ContextContainer frameData)
        {
            var cameraData = frameData.Get<VividCameraData>();
            m_Camera = cameraData?.camera;
            m_PostProcessingAllowed = m_Camera != null && CoreUtils.ArePostProcessesEnabled(m_Camera);
            m_ExposureData = frameData.Get<VividExposureData>();
            m_AutoExposureSettings = m_ExposureData != null
                ? m_ExposureData.settings
                : AutoExposureSettingsData.CreateDefault();

            var viewport = ResolveViewport(cameraData);
            m_AutoExposureWidth = ResolveAutoExposureDimension(
                viewport.width,
                cameraData != null ? cameraData.actualWidth : 0,
                cameraData != null ? cameraData.pixelWidth : 0,
                Screen.width);
            m_AutoExposureHeight = ResolveAutoExposureDimension(
                viewport.height,
                cameraData != null ? cameraData.actualHeight : 0,
                cameraData != null ? cameraData.pixelHeight : 0,
                Screen.height);

            RefreshComputeShader();
            EnsureHistogramBuffer();
            EnsurePartialHistogramBuffer();

            m_EnableAutoExposure = m_PostProcessingAllowed
                && m_ExposureData != null
                && m_ExposureData.autoExposureEnabled
                && SupportsAutoExposurePath();
            m_EnableExposure = m_PostProcessingAllowed
                && m_ExposureData != null
                && m_ExposureData.exposureEnabled;

            RegisterExposureBufferAccess();
        }

        public override void Record(UnsafePassContext context)
        {
            var cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
            var exposureBuffer = m_ExposureData?.frameExposureBuffer;
            var exposureUpdated = false;
            var exposureTextureUpdated = false;

            if (m_EnableAutoExposure)
            {
                if (ExecuteAutoExposure(cmd, out exposureTextureUpdated))
                {
                    exposureBuffer = m_ExposureData?.currentExposureBuffer ?? exposureBuffer;
                    exposureUpdated = exposureBuffer != null;
                }
            }
            else if (m_EnableExposure
                     && m_AutoExposureSettings.mode == AutoExposureMode.Manual)
            {
                if (m_ExposureData?.currentExposureBuffer != null)
                {
                    exposureBuffer = m_ExposureData.currentExposureBuffer;
                    exposureUpdated = true;
                    exposureTextureUpdated = ExportDLSSExposureTexture(cmd, exposureBuffer);
                }
            }

            var usesHistogramBuffer = m_EnableAutoExposure
                && m_AutoExposureSettings.mode == AutoExposureMode.Histogram;

            if (m_ExposureData != null)
            {
                m_ExposureData.frameExposureBuffer = exposureBuffer;
                m_ExposureData.histogramBuffer = usesHistogramBuffer
                    ? m_AutoExposureHistogramBuffer
                    : null;
            }

#if UNITY_EDITOR
            var preExposureBuffer = m_EnableExposure
                ? VividAutoExposureSystem.ResolvePreExposureBuffer(m_ExposureData)
                : null;
            AutoExposureStatsReadbackBridge.Request(
                cmd,
                m_Camera,
                m_AutoExposureSettings,
                m_EnableExposure,
                m_EnableAutoExposure,
                m_ExposureData != null && m_ExposureData.hasValidHistory,
                m_EnableExposure ? exposureBuffer : null,
                preExposureBuffer,
                usesHistogramBuffer ? m_AutoExposureHistogramBuffer : null);
#endif

            if (exposureUpdated)
                VividAutoExposureSystem.CommitFrame(m_Camera, exposureTextureUpdated);
        }

        public override void Dispose()
        {
            m_AutoExposureHistogramBuffer?.Dispose();
            m_AutoExposureHistogramBuffer = null;
            m_PartialHistogramBuffer?.Dispose();
            m_PartialHistogramBuffer = null;
            if (m_FallbackExposureTexture != null)
            {
                m_FallbackExposureTexture.Release();
                CoreUtils.Destroy(m_FallbackExposureTexture);
                m_FallbackExposureTexture = null;
            }
            m_AutoExposureCompute = null;
            m_BuildHistogramKernel = -1;
            m_ResolveExposureKernel = -1;
            m_ResolveBasicExposureKernel = -1;
            m_ExportExposureTextureKernel = -1;
        }

        internal static int ResolvePartialHistogramBufferCount()
        {
            return PartialHistogramBufferElementCount;
        }

        private bool ExecuteAutoExposure(CommandBuffer cmd, out bool exposureTextureUpdated)
        {
            exposureTextureUpdated = false;
            var computeShader = m_AutoExposureCompute;
            if (cmd == null
                || computeShader == null
                || m_AutoExposureHistogramBuffer == null
                || m_PartialHistogramBuffer == null
                || m_ExposureData?.defaultExposureBuffer == null
                || m_ExposureData.currentExposureBuffer == null)
            {
                return false;
            }

            var hasMeterMask = m_AutoExposureSettings.exposureMeteringMask != null;
            var meterMask = hasMeterMask
                ? m_AutoExposureSettings.exposureMeteringMask
                : Texture2D.whiteTexture;
            var resolveKernel = m_AutoExposureSettings.mode == AutoExposureMode.Basic
                ? m_ResolveBasicExposureKernel
                : m_ResolveExposureKernel;
            var previousExposureBuffer = m_ExposureData.hasValidHistory
                ? m_ExposureData.previousExposureBuffer
                : m_ExposureData.defaultExposureBuffer;

            if (previousExposureBuffer == null || source?.innerHandle.IsValid() != true)
                return false;

            var exposureTexture = m_ExposureData.currentExposureTexture;
            var writeExposureTexture = exposureTexture != null;
            var boundExposureTexture = writeExposureTexture
                ? exposureTexture
                : GetOrCreateFallbackExposureTexture();
            var compensationCurveTexture = m_AutoExposureSettings.exposureCompensationCurveTexture != null
                ? m_AutoExposureSettings.exposureCompensationCurveTexture
                : Texture2D.whiteTexture;

            BindAutoExposureUniforms(cmd, computeShader, hasMeterMask, writeExposureTexture);

            cmd.SetComputeTextureParam(computeShader, m_BuildHistogramKernel, AutoExposureInputTextureId, source.innerHandle);
            cmd.SetComputeTextureParam(computeShader, m_BuildHistogramKernel, AutoExposureMeterMaskId, meterMask);
            cmd.SetComputeBufferParam(computeShader, m_BuildHistogramKernel, AutoExposurePartialHistogramBufferId, m_PartialHistogramBuffer);
            cmd.SetComputeBufferParam(computeShader, m_BuildHistogramKernel, AutoExposurePreviousBufferId, previousExposureBuffer);
            cmd.DispatchCompute(
                computeShader,
                m_BuildHistogramKernel,
                PartialHistogramGroupCountX,
                PartialHistogramGroupCountY,
                1);

            // Resolve binds _PartialHistogramBufferSRV (read-only SRV) so D3D12/Vulkan
            // emits an intra-command-list UAV->SRV barrier with no queue fence or CL split.
            cmd.SetComputeTextureParam(computeShader, resolveKernel, AutoExposureCompensationCurveId, compensationCurveTexture);
            cmd.SetComputeBufferParam(computeShader, resolveKernel, AutoExposurePartialHistogramBufferSrvId, m_PartialHistogramBuffer);
            cmd.SetComputeBufferParam(computeShader, resolveKernel, AutoExposureHistogramBufferId, m_AutoExposureHistogramBuffer);
            cmd.SetComputeBufferParam(computeShader, resolveKernel, AutoExposurePreviousBufferId, previousExposureBuffer);
            cmd.SetComputeBufferParam(computeShader, resolveKernel, AutoExposureCurrentBufferId, m_ExposureData.currentExposureBuffer);
            cmd.SetComputeTextureParam(computeShader, resolveKernel, DlssExposureTextureId, boundExposureTexture);
            cmd.DispatchCompute(computeShader, resolveKernel, 1, 1, 1);

            exposureTextureUpdated = writeExposureTexture;
            return true;
        }

        private bool ExportDLSSExposureTexture(
            CommandBuffer cmd,
            GraphicsBuffer exposureBuffer)
        {
            var computeShader = m_AutoExposureCompute;
            var exposureTexture = m_ExposureData?.currentExposureTexture;
            if (cmd == null
                || exposureBuffer == null
                || exposureTexture == null
                || computeShader == null
                || m_ExportExposureTextureKernel < 0)
            {
                return false;
            }

            cmd.SetComputeBufferParam(
                computeShader,
                m_ExportExposureTextureKernel,
                AutoExposureCurrentBufferSrvId,
                exposureBuffer);
            cmd.SetComputeTextureParam(
                computeShader,
                m_ExportExposureTextureKernel,
                DlssExposureTextureId,
                exposureTexture);
            cmd.DispatchCompute(computeShader, m_ExportExposureTextureKernel, 1, 1, 1);
            return true;
        }

        private void RegisterExposureBufferAccess()
        {
            if (!m_EnableExposure
                || !m_EnableAutoExposure
                || m_ExposureData?.currentExposureBuffer == null)
            {
                return;
            }

            // Publish the exact buffer UberPost will consume during Prepare.
            // The exposure buffer is camera history owned outside RenderGraph,
            // so it must be imported explicitly to establish the UAV-write to
            // fragment-read dependency and resource transition.
            m_ExposureData.frameExposureBuffer = m_ExposureData.currentExposureBuffer;
            PassRecorder.ImportBufferForPass(
                this,
                m_ExposureData.currentExposureBuffer,
                AccessFlags.Write);
        }

        private void BindAutoExposureUniforms(
            CommandBuffer cmd,
            ComputeShader computeShader,
            bool hasMeterMask,
            bool writeExposureTexture)
        {
            if (cmd == null || computeShader == null)
                return;

            cmd.SetComputeVectorParam(
                computeShader,
                AutoExposureParams0Id,
                new Vector4(
                    m_AutoExposureSettings.exposureLowPercent,
                    m_AutoExposureSettings.exposureHighPercent,
                    m_AutoExposureSettings.minAverageLuminance,
                    m_AutoExposureSettings.maxAverageLuminance));
            cmd.SetComputeVectorParam(
                computeShader,
                AutoExposureParams1Id,
                new Vector4(
                    m_AutoExposureSettings.exposureSpeedUp,
                    m_AutoExposureSettings.exposureSpeedDown,
                    m_AutoExposureSettings.exposureCompensationSettings,
                    m_AutoExposureSettings.deltaTime));
            cmd.SetComputeVectorParam(
                computeShader,
                AutoExposureParams2Id,
                new Vector4(
                    m_AutoExposureSettings.histogramScale,
                    m_AutoExposureSettings.histogramBias,
                    m_AutoExposureSettings.luminanceMin,
                    m_AutoExposureSettings.forceTarget));
            cmd.SetComputeVectorParam(
                computeShader,
                AutoExposureParams3Id,
                new Vector4(
                    m_AutoExposureSettings.exponentialUpM,
                    m_AutoExposureSettings.exponentialDownM,
                    m_AutoExposureSettings.startDistance,
                    0f));
            cmd.SetComputeVectorParam(
                computeShader,
                AutoExposureCurveParamsId,
                new Vector4(
                    m_AutoExposureSettings.exposureCompensationCurveScale,
                    m_AutoExposureSettings.exposureCompensationCurveBias,
                    m_AutoExposureSettings.exposureCompensationCurveEnabled ? 1f : 0f,
                    0f));
            cmd.SetComputeVectorParam(
                computeShader,
                AutoExposureScreenSizeId,
                new Vector4(
                    m_AutoExposureWidth,
                    m_AutoExposureHeight,
                    1f / Mathf.Max(1, m_AutoExposureWidth),
                    1f / Mathf.Max(1, m_AutoExposureHeight)));
            cmd.SetComputeVectorParam(
                computeShader,
                AutoExposureMethodParamsId,
                new Vector4(
                    m_AutoExposureSettings.mode == AutoExposureMode.Basic ? 1f : 0f,
                    m_AutoExposureSettings.blackHistogramBucketInfluence,
                    hasMeterMask ? 1f : 0f,
                    writeExposureTexture ? 1f : 0f));
        }

        private RenderTexture GetOrCreateFallbackExposureTexture()
        {
            if (m_FallbackExposureTexture != null && m_FallbackExposureTexture.IsCreated())
                return m_FallbackExposureTexture;

            if (m_FallbackExposureTexture != null)
            {
                m_FallbackExposureTexture.Release();
                CoreUtils.Destroy(m_FallbackExposureTexture);
            }

            m_FallbackExposureTexture = new RenderTexture(1, 1, 0, GraphicsFormat.R32G32_SFloat)
            {
                name = "VividRP Auto Exposure Fallback Texture",
                enableRandomWrite = true,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            m_FallbackExposureTexture.Create();
            return m_FallbackExposureTexture;
        }

        private bool SupportsAutoExposurePath()
        {
            return m_AutoExposureCompute != null
                && m_BuildHistogramKernel >= 0
                && m_ResolveExposureKernel >= 0
                && m_ResolveBasicExposureKernel >= 0;
        }

        private void RefreshComputeShader()
        {
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            var computeShader = resources?.AutoExposureCompute;
            if (m_AutoExposureCompute == computeShader)
                return;

            m_AutoExposureCompute = computeShader;
            ResolveAutoExposureKernels();
        }

        private void ResolveAutoExposureKernels()
        {
            m_BuildHistogramKernel = -1;
            m_ResolveExposureKernel = -1;
            m_ResolveBasicExposureKernel = -1;
            m_ExportExposureTextureKernel = -1;

            if (VividAutoExposureSystem.SupportsDispatch(m_AutoExposureCompute))
            {
                m_BuildHistogramKernel = m_AutoExposureCompute.FindKernel(BuildHistogramKernelName);
                m_ResolveExposureKernel = m_AutoExposureCompute.FindKernel(ResolveExposureKernelName);
                m_ResolveBasicExposureKernel = m_AutoExposureCompute.FindKernel(ResolveBasicExposureKernelName);
                if (m_AutoExposureCompute.HasKernel(ExportExposureTextureKernelName))
                    m_ExportExposureTextureKernel = m_AutoExposureCompute.FindKernel(ExportExposureTextureKernelName);
            }
            else
            {
                Debug.LogWarning("[VividRP] Auto exposure compute shader is missing required Unreal Eye Adaptation kernels.");
            }
        }

        private void EnsureHistogramBuffer()
        {
            if (m_AutoExposureHistogramBuffer != null
                && m_AutoExposureHistogramBuffer.count == HistogramBucketCount
                && m_AutoExposureHistogramBuffer.stride == sizeof(uint))
            {
                return;
            }

            m_AutoExposureHistogramBuffer?.Dispose();
            m_AutoExposureHistogramBuffer = new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                HistogramBucketCount,
                sizeof(uint));
            m_AutoExposureHistogramBuffer.name = "VividRP Auto Exposure Histogram";
        }

        private void EnsurePartialHistogramBuffer()
        {
            const int requiredCount = PartialHistogramBufferElementCount;
            if (m_PartialHistogramBuffer != null
                && m_PartialHistogramBuffer.count == requiredCount
                && m_PartialHistogramBuffer.stride == sizeof(uint))
            {
                return;
            }

            m_PartialHistogramBuffer?.Dispose();
            m_PartialHistogramBuffer = new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                requiredCount,
                sizeof(uint));
            m_PartialHistogramBuffer.name = "VividRP Auto Exposure Partial Histogram";
        }

        private static int ResolveAutoExposureDimension(float viewportDimension, int preferredDimension, int fallbackDimension, int screenDimension)
        {
            var roundedViewport = Mathf.RoundToInt(viewportDimension);
            if (roundedViewport > 0)
                return roundedViewport;

            if (preferredDimension > 0)
                return preferredDimension;

            if (fallbackDimension > 0)
                return fallbackDimension;

            return Mathf.Max(1, screenDimension);
        }

        private static Rect ResolveViewport(VividCameraData cameraData)
        {
            if (cameraData == null)
                return new Rect(0f, 0f, Screen.width, Screen.height);

            if (cameraData.pixelRect.width > 0f && cameraData.pixelRect.height > 0f)
                return cameraData.pixelRect;

            var width = cameraData.actualWidth > 0 ? cameraData.actualWidth : cameraData.pixelWidth;
            var height = cameraData.actualHeight > 0 ? cameraData.actualHeight : cameraData.pixelHeight;

            if (width <= 0 || height <= 0)
                return new Rect(0f, 0f, Screen.width, Screen.height);

            return new Rect(0f, 0f, width, height);
        }
    }
}
