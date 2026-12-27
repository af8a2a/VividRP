using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    [FrameResourceSlot(FrameResourceSlots.DebugViewOutputName, AccessFlags.Read, Optional = true)]
    public class FinalBlitPass : UnsafePass, IPostProcessSourceOverridePass, IStablePassResourceLayout, IRenderGraphPreparePass, IRenderGraphSideEffectPass
    {
        private static readonly int HDROutputParamsId = Shader.PropertyToID("_HDROutputParams");

        [RenderGraphResource(Access = AccessFlags.Read)]
        private RenderGraphTexture source = new();

        private readonly DebugViewPresenter m_DebugViewPresenter = new();
        private readonly ReflectionProbeAtlasDebugViewPass m_ReflectionProbeDebugView = new();
        private Material m_Material;
        private ColorGradingSettingsData m_ColorGradingSettings;
        private RenderTargetIdentifier m_CameraBackBufferTarget;
        private TextureUVOrigin m_CameraBackBufferTextureUVOrigin;
        private bool m_ShouldSetViewport;
        private Rect m_Viewport;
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
            var cameraData = frameData.Get<VividCameraData>();
            var camera = cameraData?.camera;
            var hasTargetTexture = camera != null && camera.targetTexture != null;
            var cameraType = camera != null ? camera.cameraType : CameraType.Game;
            m_CameraBackBufferTarget = hasTargetTexture
                ? new RenderTargetIdentifier(camera.targetTexture)
                : BuiltinRenderTextureType.CameraTarget;
            m_CameraBackBufferTextureUVOrigin = GetCameraBackBufferTextureUVOrigin(cameraType, hasTargetTexture);
            m_ShouldSetViewport = ShouldSetViewport(cameraType);
            m_Viewport = cameraData != null
                ? GetViewport(cameraData)
                : new Rect(0f, 0f, Screen.width, Screen.height);
            var postProcessingAllowed = camera != null && CoreUtils.ArePostProcessesEnabled(camera);
            m_ColorGradingSettings = postProcessingAllowed
                && ColorGradingSettingsResolver.TryGetResolved(frameData, out var settings, out _)
                ? settings
                : ColorGradingSettingsResolver.ResolveHDROutput(frameData);

            int debugWidth = Mathf.Max(1, Mathf.RoundToInt(m_Viewport.width));
            int debugHeight = Mathf.Max(1, Mathf.RoundToInt(m_Viewport.height));
            m_ReflectionProbeDebugView.Prepare(this, frameData, cameraData, debugWidth, debugHeight);

            var comparison = cameraData?.toonOutlineComparison;
            if (comparison == null)
                return;

            if (comparison.Reference == camera)
            {
                // Preserve the source's projection conventions, even for a real backbuffer.
                m_CameraBackBufferTarget = new RenderTargetIdentifier(comparison.Target.rt);
                m_CameraBackBufferTextureUVOrigin = TextureUVOrigin.BottomLeft;
                m_ShouldSetViewport = true;
                m_Viewport = new Rect(0f, 0f, comparison.Target.rt.width, comparison.Target.rt.height);
            }
            else if (comparison.HasReference && PassRecorder.HasActiveRenderGraph)
            {
                var debug = frameData.GetOrCreate<VividDebugViewFrameData>();
                debug.Category = DebugViewCategory.ToonOutline;
                debug.Output = PassRecorder.ImportTextureHandle(comparison.Target);
                debug.IsOverview = false;
                debug.Produced = false;
                FrameResourceTable.GetOrCreate(frameData).PublishTexture(FrameResourceSlots.DebugViewOutput, debug.Output);
            }
        }

        public override void Create()
        {
            var resources = PipelineResourceManager.Get<VividRPCoreResources>();
            m_Material = CoreUtils.CreateEngineMaterial(resources.FinalBlitShader);
            m_ReflectionProbeDebugView.Create();
        }

        public void PrepareRenderGraph(ContextContainer frameData)
        {
            if (m_ReflectionProbeDebugView.IsPrepared)
                return;

            if (FrameResourceTable.TryGet(frameData, out var frameResources)
                && frameResources.UseTextureSlotForPass(this, FrameResourceSlots.DebugViewOutput, AccessFlags.Read, out _))
            {
                return;
            }

            if (frameData.Contains<VividDebugViewFrameData>())
            {
                var debug = frameData.Get<VividDebugViewFrameData>();
                if (debug.Output.IsValid())
                    PassRecorder.RegisterImportedTextureForPass(this, debug.Output);
            }
        }

        public override void Record(UnsafePassContext context)
        {
            if (m_Material == null)
                return;

            RTHandle sourceHandle = source.innerHandle;
            if (sourceHandle == null)
                return;

            ConfigureMaterialHDROutput(
                m_Material,
                m_ColorGradingSettings.hdrOutputActive,
                m_ColorGradingSettings.hdrDisplayColorGamut);
            m_Material.SetVector(HDROutputParamsId, m_ColorGradingSettings.hdrOutputParameters);

            var cmd = context.cmd;
            var unsafeCmd = CommandBufferHelpers.GetNativeCommandBuffer(cmd);
            if (m_ReflectionProbeDebugView.IsPrepared)
                m_ReflectionProbeDebugView.Record(unsafeCmd, context);

            var sourceTextureUVOrigin = context.GetTextureUVOrigin(source.innerHandle);
            var scaleBias = sourceHandle.GetScaleBias(sourceTextureUVOrigin, m_CameraBackBufferTextureUVOrigin);
            var cameraData = context.Get<VividCameraData>();
            var comparison = cameraData.toonOutlineComparison;
            if (comparison != null && comparison.CanPresent && context.TryGet<VividDebugViewFrameData>(out var resolved))
            {
                resolved.Produced = resolved.Output.IsValid();
                if (resolved.Produced)
                    comparison.UpdatePointer(cameraData.camera);
            }

            var debugFrame = context.TryGet<VividDebugViewFrameData>(out var activeDebug)
                && activeDebug.Produced
                && activeDebug.Output.IsValid()
                ? activeDebug
                : null;
            cmd.SetRenderTarget(m_CameraBackBufferTarget);
            if (m_ShouldSetViewport)
                cmd.SetViewport(m_Viewport);
            BlitDisplay(context, unsafeCmd, sourceHandle, scaleBias, m_Viewport, m_CameraBackBufferTextureUVOrigin, debugFrame);
            if (comparison != null && comparison.Reference == cameraData.camera)
                comparison.MarkReferenceWritten();

#if UNITY_EDITOR
            var camera = cameraData.camera;
            if (VividAdditionalCameraData.TryGetFinalFrameScreenshotCaptureTarget(camera, out var screenshotTarget))
            {
                var screenshotScaleBias = sourceHandle.GetScaleBias(sourceTextureUVOrigin, TextureUVOrigin.BottomLeft);
                cmd.SetRenderTarget(screenshotTarget);
                var screenshotViewport = new Rect(0f, 0f, screenshotTarget.width, screenshotTarget.height);
                cmd.SetViewport(screenshotViewport);
                BlitDisplay(context, unsafeCmd, sourceHandle, screenshotScaleBias, screenshotViewport, TextureUVOrigin.BottomLeft, debugFrame);
                VividAdditionalCameraData.MarkFinalFrameScreenshotCaptureTargetWritten(camera);

                cmd.SetRenderTarget(m_CameraBackBufferTarget);
                if (m_ShouldSetViewport)
                    cmd.SetViewport(m_Viewport);
            }
#endif
        }

        private void BlitDisplay(UnsafePassContext context, CommandBuffer cmd, RTHandle sourceHandle,
            Vector4 scaleBias, Rect viewport, TextureUVOrigin targetOrigin, VividDebugViewFrameData debugFrame)
        {
            if (debugFrame == null)
            {
                Blitter.BlitTexture(cmd, sourceHandle, scaleBias, m_Material, 0);
                return;
            }

            m_DebugViewPresenter.Composite(
                context,
                cmd,
                m_Material,
                sourceHandle,
                scaleBias,
                viewport,
                targetOrigin,
                debugFrame);
        }

        public override void Dispose()
        {
            if (m_Material != null)
            {
                CoreUtils.Destroy(m_Material);
                m_Material = null;
            }

            m_ReflectionProbeDebugView.Dispose();
        }

        private static TextureUVOrigin GetCameraBackBufferTextureUVOrigin(CameraType cameraType, bool hasTargetTexture)
        {
            var useActualBackbufferOrientation = cameraType != CameraType.SceneView
                && cameraType != CameraType.Preview
                && !hasTargetTexture;

            if (!useActualBackbufferOrientation)
                return TextureUVOrigin.BottomLeft;

            return SystemInfo.graphicsUVStartsAtTop ? TextureUVOrigin.TopLeft : TextureUVOrigin.BottomLeft;
        }

        private static bool ShouldSetViewport(CameraType cameraType)
        {
            return cameraType != CameraType.SceneView;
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
                    HDROutputUtils.Operation.ColorEncoding);
                return;
            }

            CoreUtils.SetKeyword(material, HDROutputUtils.ShaderKeywords.HDR_ENCODING, false);
            CoreUtils.SetKeyword(material, HDROutputUtils.ShaderKeywords.HDR_COLORSPACE_CONVERSION, false);
            CoreUtils.SetKeyword(material, HDROutputUtils.ShaderKeywords.HDR_COLORSPACE_CONVERSION_AND_ENCODING, false);
            CoreUtils.SetKeyword(material, HDROutputUtils.ShaderKeywords.HDR_INPUT, false);
        }

        private static Rect GetViewport(VividCameraData cameraData)
        {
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
