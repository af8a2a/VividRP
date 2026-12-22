#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime
{
    /// <summary>
    /// Data handed to a frame-capture recorder right after a graph pass was recorded
    /// (or skipped because it was inactive). Only built while a capture is armed.
    /// </summary>
    internal readonly struct VividFrameCapturePassEvent
    {
        internal VividFrameCapturePassEvent(
            RenderGraph renderGraph,
            int passIndex,
            IRenderPass pass,
            PassResource resources,
            RenderGraphPassDefinition passDefinition,
            bool active,
            bool asyncCompute,
            string displayName,
            string recordMarkerName,
            Dictionary<RenderGraphTexture, TextureHandle> textureCache,
            Dictionary<RenderGraphBuffer, BufferHandle> bufferCache)
        {
            RenderGraph = renderGraph;
            PassIndex = passIndex;
            Pass = pass;
            Resources = resources;
            PassDefinition = passDefinition;
            Active = active;
            AsyncCompute = asyncCompute;
            DisplayName = displayName;
            RecordMarkerName = recordMarkerName;
            TextureCache = textureCache;
            BufferCache = bufferCache;
        }

        internal RenderGraph RenderGraph { get; }
        internal int PassIndex { get; }
        internal IRenderPass Pass { get; }
        internal PassResource Resources { get; }
        internal RenderGraphPassDefinition PassDefinition { get; }
        internal bool Active { get; }
        internal bool AsyncCompute { get; }
        /// <summary>Graph pass name (authored pass name, or the C# type name when unnamed).</summary>
        internal string DisplayName { get; }
        /// <summary>Name of the per-pass GPU profiling sampler wrapped around Record().</summary>
        internal string RecordMarkerName { get; }
        internal Dictionary<RenderGraphTexture, TextureHandle> TextureCache { get; }
        internal Dictionary<RenderGraphBuffer, BufferHandle> BufferCache { get; }
    }

    /// <summary>
    /// Editor-only, exclusive observer of <see cref="PassRecorder.RecordRenderGraph"/>.
    /// Implementations may add their own render graph passes from <see cref="PassRecorded"/>
    /// and must handle their own failures; exceptions are logged and end the capture hook for that graph.
    /// </summary>
    internal interface IVividFrameCaptureRecorder
    {
        /// <summary>Return true to observe the graph that is about to be recorded.</summary>
        bool BeginGraph(RenderGraph renderGraph, ContextContainer frameData, RenderGraphData graphAsset);

        void PassRecorded(in VividFrameCapturePassEvent passEvent);

        void EndGraph(RenderGraph renderGraph);
    }

    public static partial class PassRecorder
    {
        // Idle cost in RecordRenderGraph: one static reference read per graph and one
        // null check per pass. No delegates, reflection or allocations unless armed.
        private static IVividFrameCaptureRecorder s_FrameCaptureRecorder;

        internal static bool TryAcquireFrameCaptureRecorder(IVividFrameCaptureRecorder recorder)
        {
            if (recorder == null || s_FrameCaptureRecorder != null)
                return false;

            s_FrameCaptureRecorder = recorder;
            return true;
        }

        internal static void ReleaseFrameCaptureRecorder(IVividFrameCaptureRecorder recorder)
        {
            if (ReferenceEquals(s_FrameCaptureRecorder, recorder))
                s_FrameCaptureRecorder = null;
        }

        internal static bool IsFrameCaptureRecorderActive => s_FrameCaptureRecorder != null;

        /// <summary>True when the texture is backed by an external (imported) resource this frame.</summary>
        internal static bool IsTextureImportedForFrameCapture(RenderGraphTexture texture)
        {
            return texture != null
                && (s_ImportedRTHandles.ContainsKey(texture) || texture.HasImportedHandle);
        }

        /// <summary>The RTHandle registered through <see cref="ImportTexture"/>, if any.</summary>
        internal static bool TryGetImportedRTHandleForFrameCapture(RenderGraphTexture texture, out RTHandle rtHandle)
        {
            rtHandle = null;
            return texture != null && s_ImportedRTHandles.TryGetValue(texture, out rtHandle) && rtHandle != null;
        }

        internal static bool IsBufferImportedForFrameCapture(RenderGraphBuffer buffer)
        {
            return buffer != null && (buffer.HasImportedBuffer || buffer.HasImportedHandle);
        }

        private static IVividFrameCaptureRecorder BeginFrameCapture(
            IVividFrameCaptureRecorder recorder,
            RenderGraph renderGraph,
            RenderGraphData graphAsset)
        {
            try
            {
                return recorder.BeginGraph(renderGraph, s_FrameData, graphAsset) ? recorder : null;
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
                return null;
            }
        }

        private static IVividFrameCaptureRecorder NotifyFrameCapturePass(
            IVividFrameCaptureRecorder recorder,
            RenderGraph renderGraph,
            int passIndex,
            IRenderPass pass,
            PassResource resources,
            RenderGraphPassDefinition passDefinition,
            bool active,
            bool enableAsyncCompute,
            RenderPassProfilerMarkers markers,
            Dictionary<RenderGraphTexture, TextureHandle> textureCache,
            Dictionary<RenderGraphBuffer, BufferHandle> bufferCache)
        {
            try
            {
                var asyncCompute = active
                    && (pass is ComputePass || pass is UnsafePass)
                    && ShouldEnableAsyncCompute(enableAsyncCompute, pass, passDefinition);
                recorder.PassRecorded(new VividFrameCapturePassEvent(
                    renderGraph,
                    passIndex,
                    pass,
                    resources,
                    passDefinition,
                    active,
                    asyncCompute,
                    markers?.GraphName,
                    markers?.Record?.name,
                    textureCache,
                    bufferCache));
                return recorder;
            }
            catch (Exception exception)
            {
                // Stop observing this graph; the recorder notices the missing EndGraph.
                Debug.LogException(exception);
                return null;
            }
        }

        private static void EndFrameCapture(IVividFrameCaptureRecorder recorder, RenderGraph renderGraph)
        {
            try
            {
                recorder.EndGraph(renderGraph);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
        }
    }
}
#endif
