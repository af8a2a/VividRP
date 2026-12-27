using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    public enum DebugViewCategory
    {
        None = 0,
        [InspectorName("GPU Driven")]
        GPUDriven = 1,
        [InspectorName("Lumen GI")]
        Lumen = 2,
        [InspectorName("Material (GBuffer)")]
        Material = 3,
        [InspectorName("Lighting & Cluster")]
        Cluster = 4,
        [InspectorName("Exposure")]
        Exposure = 5,
        [InspectorName("Virtual Texture")]
        VirtualTexture = 6,
        [InspectorName("Reflection Probes")]
        ReflectionProbes = 7,
        [InspectorName("ReGIR")]
        ReGIR = 8,
        [InspectorName("Toon Outlines")]
        ToonOutline = 9,
    }

    public enum DebugViewPresentationMode
    {
        Fullscreen = 0,
        [InspectorName("Slider (Split Compare)")]
        Slider = 1,
        [InspectorName("Overlay (PiP)")]
        Overlay = 2,
    }

    public enum DebugViewOverlayCorner
    {
        [InspectorName("Top Right")]
        TopRight = 0,
        [InspectorName("Top Left")]
        TopLeft = 1,
        [InspectorName("Bottom Right")]
        BottomRight = 2,
        [InspectorName("Bottom Left")]
        BottomLeft = 3,
    }

    /// <summary>
    /// Shared per-frame blackboard state for the single active zero-graph-edit debug view.
    /// Producers publish their output texture to <see cref="FrameResourceSlots.DebugViewOutput"/>
    /// and populate this item; <see cref="FinalBlitPass"/> composites it via <see cref="DebugViewPresenter"/>.
    /// </summary>
    internal sealed class VividDebugViewFrameData : ContextItem
    {
        internal DebugViewCategory Category;
        internal TextureHandle Output;
        internal bool IsOverview;
        internal bool Produced;

        public override void Reset()
        {
            Category = DebugViewCategory.None;
            Output = default;
            IsOverview = false;
            Produced = false;
        }
    }

    /// <summary>
    /// Unified post-processing debug view compositor owned by <see cref="FinalBlitPass"/>.
    /// Supports Fullscreen, Slider split-compare, corner Overlay (PiP), Overview bottom strip,
    /// Opacity blending, and single-channel isolation (RGB/R/G/B/A) with zero per-frame allocations.
    /// </summary>
    internal sealed class DebugViewPresenter
    {
        private const int CompositeShaderPassIndex = 1;
        private const int ShaderModeFullscreen = 0;
        private const int ShaderModeSlider = 1;
        private const int ShaderModeOverlay = 2;
        private const int ShaderModeOverviewStrip = 3;
        private const float OverlayMarginFraction = 0.02f;

        private static readonly int s_SourceTextureId = Shader.PropertyToID("_SourceTexture");
        private static readonly int s_SourceScaleBiasId = Shader.PropertyToID("_SourceScaleBias");
        private static readonly int s_DebugTextureId = Shader.PropertyToID("_DebugTexture");
        private static readonly int s_DebugScaleBiasId = Shader.PropertyToID("_DebugScaleBias");
        private static readonly int s_CompositeParamsId = Shader.PropertyToID("_DebugCompositeParams");
        private static readonly int s_OverlayRectId = Shader.PropertyToID("_DebugOverlayRect");
        private static readonly int s_ViewportParamsId = Shader.PropertyToID("_DebugViewportParams");
        private static readonly int s_ToonOutlineParamsId = Shader.PropertyToID("_ToonOutlineDebugParams");

        private readonly MaterialPropertyBlock m_PropertyBlock = new();

        internal void Composite(
            UnsafePassContext context,
            CommandBuffer cmd,
            Material finalBlitMaterial,
            RTHandle sourceHandle,
            Vector4 sourceScaleBias,
            Rect viewport,
            TextureUVOrigin targetOrigin,
            VividDebugViewFrameData debugFrame)
        {
            RTHandle debugHandle = debugFrame.Output;
            if (debugHandle == null || finalBlitMaterial == null)
            {
                Blitter.BlitTexture(cmd, sourceHandle, sourceScaleBias, finalBlitMaterial, 0);
                return;
            }

            var settings = VividRenderingDebugDisplaySettings.Data;
            int shaderMode;
            float sliderSplit01 = 0.5f;
            float opacity = 1f;
            int channelMode = (int)OverlayDebugChannelMode.RGB;
            Vector4 overlayRect = new(0.63f, 0.02f, 0.98f, 0.37f);

            if (settings != null)
            {
                opacity = settings.debugViewOpacity;
                channelMode = (int)settings.debugViewChannelMode;
                sliderSplit01 = settings.debugViewSliderSplit * 0.01f;
                overlayRect = ComputeOverlayRect(
                    settings.debugViewOverlaySize,
                    settings.debugViewOverlayCorner);
            }

            if (debugFrame.IsOverview)
            {
                shaderMode = ShaderModeOverviewStrip;
            }
            else
            {
                var presentation = settings != null
                    ? settings.debugViewPresentationMode
                    : DebugViewPresentationMode.Fullscreen;
                shaderMode = presentation switch
                {
                    DebugViewPresentationMode.Slider => ShaderModeSlider,
                    DebugViewPresentationMode.Overlay => ShaderModeOverlay,
                    _ => ShaderModeFullscreen,
                };
            }

            // Always map debug texture to visual TopLeft coordinates (0,0 = top-left, 1,1 = bottom-right)
            // so Overlay corners, Slider split, and Overview bottom strip orient identically across
            // GameView backbuffer (TopLeft), SceneView (BottomLeft), targetTextures, and screenshots.
            // The reference was written by a camera FinalBlit into a target texture.
            bool resolvedPair = debugFrame.Category == DebugViewCategory.ToonOutline
                && settings?.EffectiveToonOutlineDebugMode == ToonOutlineDebugMode.TsrCompare;
            var debugOrigin = resolvedPair ? TextureUVOrigin.BottomLeft : context.GetTextureUVOrigin(debugFrame.Output);
            var debugVisualScaleBias = debugHandle.GetScaleBias(debugOrigin, TextureUVOrigin.TopLeft);
            float visualFlipY = targetOrigin == TextureUVOrigin.BottomLeft ? 1f : 0f;

            float width = Mathf.Max(1f, viewport.width);
            float height = Mathf.Max(1f, viewport.height);

            m_PropertyBlock.Clear();
            m_PropertyBlock.SetTexture(s_SourceTextureId, sourceHandle);
            m_PropertyBlock.SetVector(s_SourceScaleBiasId, sourceScaleBias);
            m_PropertyBlock.SetTexture(s_DebugTextureId, debugHandle);
            m_PropertyBlock.SetVector(s_DebugScaleBiasId, debugVisualScaleBias);
            m_PropertyBlock.SetVector(
                s_CompositeParamsId,
                new Vector4(shaderMode, sliderSplit01, opacity, channelMode));
            m_PropertyBlock.SetVector(s_OverlayRectId, overlayRect);
            if (debugFrame.Category == DebugViewCategory.ToonOutline && settings != null)
            {
                // Align pre-upscale coverage with the resolved image in visual top-left UV.
                Vector2 jitterNdc = !resolvedPair && context.TryGet<VividCameraData>(out var camera)
                    ? camera.GetJitter() : Vector2.zero;
                m_PropertyBlock.SetVector(s_ToonOutlineParamsId, new Vector4(
                    (int)settings.EffectiveToonOutlineDebugMode, settings.toonOutlineSplit * 0.01f,
                    0.5f * jitterNdc.x, -0.5f * jitterNdc.y));
            }
            m_PropertyBlock.SetVector(
                s_ViewportParamsId,
                new Vector4(width, height, visualFlipY, 0f));

            CoreUtils.DrawFullScreen(cmd, finalBlitMaterial, m_PropertyBlock, CompositeShaderPassIndex);
        }

        private static Vector4 ComputeOverlayRect(float size, DebugViewOverlayCorner corner)
        {
            float clampedSize = Mathf.Clamp(size, 0.15f, 0.75f);
            float margin = OverlayMarginFraction;
            float maxBound = 1f - margin;
            float minBound = margin;

            return corner switch
            {
                DebugViewOverlayCorner.TopLeft =>
                    new Vector4(minBound, minBound, minBound + clampedSize, minBound + clampedSize),
                DebugViewOverlayCorner.BottomRight =>
                    new Vector4(maxBound - clampedSize, maxBound - clampedSize, maxBound, maxBound),
                DebugViewOverlayCorner.BottomLeft =>
                    new Vector4(minBound, maxBound - clampedSize, minBound + clampedSize, maxBound),
                _ => // TopRight
                    new Vector4(maxBound - clampedSize, minBound, maxBound, minBound + clampedSize),
            };
        }
    }
}
