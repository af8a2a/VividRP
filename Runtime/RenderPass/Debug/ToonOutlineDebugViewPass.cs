using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    // Keep these values in sync with the outline views in FinalBlit.shader.
    public enum ToonOutlineDebugMode
    {
        None = 0,
        [InspectorName("Compare (Wipe)")]
        Compare = 1,
        [InspectorName("Side by Side")]
        SideBySide = 2,
        [InspectorName("Baseline (Hull)")]
        Baseline = 3,
        [InspectorName("Hand Drawn (All)")]
        HandDrawn = 4,
        [InspectorName("Added Ink Only")]
        AddedInk = 5,
        [InspectorName("Stroke Sources")]
        Sources = 6,
        [InspectorName("Added Ink on Scene")]
        InkOnScene = 7,
        [InspectorName("Compare (TSR Final)")]
        TsrCompare = 8,
    }

    /// <summary>
    /// Replays only the line coverage against the finished toon depth. No material swaps,
    /// camera rerenders or writes to scene color, depth, stencil, motion vectors or history.
    /// R = hull, G = surface stroke, B = contour ribbon. FinalBlit presents both sides
    /// from this one mask so the camera, skinning, visibility and jitter are identical.
    /// </summary>
    internal sealed class ToonOutlineDebugViewPass
    {
        private static readonly ProfilingSampler s_Sampler = new(nameof(ToonOutlineDebugViewPass));
        private readonly RenderGraphTexture m_Output = RenderGraphTexture.CreateColorTarget(
            "Toon Outline Coverage", GraphicsFormat.R8G8B8A8_UNorm);
        private readonly PassResourceEntry m_Ink = CreateList("VividToonSurfaceInkDebug");
        private readonly PassResourceEntry m_Contour = CreateList("VividToonOutlineDebug");
        private readonly PassResource m_Resources = new();

        internal bool IsPrepared { get; private set; }

        internal static ToonOutlineDebugMode Normalize(ToonOutlineDebugMode mode) =>
            mode is >= ToonOutlineDebugMode.None and <= ToonOutlineDebugMode.TsrCompare
                ? mode : ToonOutlineDebugMode.None;

        internal static string ModeDescription(ToonOutlineDebugMode mode, OverlayDebugChannelMode channel) => channel switch
        {
            _ when mode == ToonOutlineDebugMode.TsrCompare =>
                "Left = hull. Right = hand drawn. Drag the divider in Play Mode or use Hull / Ink Split. Requires TSR and SDR output. Renders twice.",
            OverlayDebugChannelMode.Red => "R = inverted hull coverage.",
            OverlayDebugChannelMode.Green => "G = surface ink coverage.",
            OverlayDebugChannelMode.Blue => "B = GPU contour coverage.",
            OverlayDebugChannelMode.Alpha => "A = combined coverage. Select RGB to compare on white paper.",
            _ => mode switch
            {
                ToonOutlineDebugMode.Compare => "Left = original hull. Right = hull + surface ink + GPU contour. Move Hull / Ink Split to inspect the same stroke.",
                ToonOutlineDebugMode.SideBySide => "Same pose at half size. Left = original hull. Right = hand drawn.",
                ToonOutlineDebugMode.Baseline => "Inverted hull only, preserving the current vertex widths and distance falloff.",
                ToonOutlineDebugMode.HandDrawn => "Hull, surface ink and GPU contour on white paper, before temporal reconstruction.",
                ToonOutlineDebugMode.AddedInk => "Extra coverage beyond the original hull. White means no additional ink.",
                ToonOutlineDebugMode.Sources => "Graphite = hull. Blue = surface ink. Vermilion = GPU contour.",
                ToonOutlineDebugMode.InkOnScene => "Cyan = surface ink. Orange = GPU contour. Original hull remains unmarked.",
                _ => string.Empty,
            },
        };

        internal void Prepare(IRenderPass owner, ContextContainer frameData, VividCameraData camera, int width, int height)
        {
            IsPrepared = false;
            var settings = VividRenderingDebugDisplaySettings.Data;
            if (settings == null || settings.EffectiveToonOutlineDebugMode is ToonOutlineDebugMode.None or ToonOutlineDebugMode.TsrCompare
                || !PassRecorder.HasActiveRenderGraph || DebugPassCameraUtility.ShouldSkipExecution(camera))
                return;

            m_Output.desc.ClearBuffer = false;
            m_Output.desc.FilterMode = FilterMode.Bilinear;
            m_Output.desc.WrapMode = TextureWrapMode.Clamp;
            m_Output.Resize(width, height);
            TextureDesc desc = m_Output.desc;
            var output = FrameResourceTable.GetOrCreate(frameData).CreateAndPublishTextureForPass(
                owner, FrameResourceSlots.DebugViewOutput, in desc, AccessFlags.Write);
            if (!output.IsValid())
                return;

            var debug = frameData.GetOrCreate<VividDebugViewFrameData>();
            debug.Category = DebugViewCategory.ToonOutline;
            debug.Output = output;
            debug.IsOverview = false;
            debug.Produced = false;
            IsPrepared = true;
        }

        private static PassResourceEntry CreateList(string tag)
        {
            var desc = RenderGraphRenderListDesc.CreateOpaque(tag);
            desc.RendererConfiguration = PerObjectData.MotionVectors;
            return new PassResourceEntry
            {
                Name = tag,
                ResourceType = PassResourceType.RenderList,
                Access = AccessFlags.Read,
                Descriptor = new RenderGraphRenderList { desc = desc }
            };
        }

        internal PassResource WithLists(PassResource source, RenderGraphRenderList outline)
        {
            // Match graph overrides without mutating the cached list used by the regular draw.
            var filter = outline.desc;
            CopyFilter(filter, m_Ink.RenderList.desc);
            CopyFilter(filter, m_Contour.RenderList.desc);
            int count = source.RenderLists.Length;
            if (m_Resources.RenderLists.Length != count + 2)
            {
                m_Resources.RenderLists = new PassResourceEntry[count + 2];
                m_Resources.RenderLists[count] = m_Ink;
                m_Resources.RenderLists[count + 1] = m_Contour;
            }
            Array.Copy(source.RenderLists, m_Resources.RenderLists, count);
            m_Resources.Textures = source.Textures;
            m_Resources.Buffers = source.Buffers;
            m_Resources.AccelerationStructures = source.AccelerationStructures;
            m_Resources.BypassRules = source.BypassRules;
            return m_Resources;
        }

        private static void CopyFilter(RenderGraphRenderListDesc source, RenderGraphRenderListDesc destination)
        {
            destination.LayerMask = source.LayerMask;
            destination.RenderingLayerMask = source.RenderingLayerMask;
            destination.RenderQueueRange = source.RenderQueueRange;
            destination.SortingCriteria = source.SortingCriteria;
            destination.ExcludeObjectMotionVectors = source.ExcludeObjectMotionVectors;
        }

        internal void Record(CommandBuffer cmd, UnsafePassContext context, TextureHandle depth)
        {
            if (!IsPrepared || !m_Ink.RenderList.IsValid || !m_Contour.RenderList.IsValid
                || !context.TryGet<VividDebugViewFrameData>(out var debug)
                || debug.Category != DebugViewCategory.ToonOutline || !debug.Output.IsValid())
                return;

            using (new ProfilingScope(cmd, s_Sampler))
            {
                CoreUtils.SetRenderTarget(cmd, debug.Output, depth, ClearFlag.Color, Color.clear);
                cmd.DrawRendererList(m_Ink.RenderList);
                cmd.DrawRendererList(m_Contour.RenderList);
            }
            debug.Produced = true;
        }
    }
}
