using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.ToonCharacter;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// Lightweight depth-only pass that rasterizes character bangs
    /// (LightMode = "VividToonBangDepth") into a dedicated camera-resolution Depth32 map
    /// and publishes it to <see cref="FrameResourceSlots.ToonBangDepth"/> for pixel-sharp
    /// screen-space bang shadows on faces and sclera without self-shadowing nose/brow acne.
    /// </summary>
    [FrameResourceSlot(FrameResourceSlots.ToonBangDepthName, AccessFlags.Write, Optional = true)]
    public sealed class ToonBangDepthPass : RasterPass, IRenderGraphRecordingPass
    {
        public static bool EnableBangDepth { get; set; } = true;

        [RenderGraphResource(
            Name = "RenderList",
            Access = AccessFlags.Read,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphRenderList m_RenderList;

        [RenderGraphResource(
            Name = "BangDepth",
            Access = AccessFlags.Write,
            IsDepthAttachment = true,
            BindingMode = RenderGraphResourceBindingMode.PassOwnedOverrideable)]
        private RenderGraphTexture m_BangDepth;

        internal RenderGraphTexture BangDepthTexture => m_BangDepth;

        public ToonBangDepthPass()
        {
            profilingSampler = new ProfilingSampler(nameof(ToonBangDepthPass));

            m_RenderList = new RenderGraphRenderList
            {
                desc = RenderGraphRenderListDesc.CreateOpaque(VividToonConstants.BangDepthShaderTagName)
            };

            m_BangDepth = RenderGraphTexture.CreateDepthTarget("ToonBangDepth", DepthBits.Depth32);
            m_BangDepth.desc.ClearBuffer = true;
            m_BangDepth.desc.FilterMode = FilterMode.Point;
            m_BangDepth.desc.WrapMode = TextureWrapMode.Clamp;
        }

        public override void Create()
        {
        }

        public override bool IsActive(ContextContainer frameData)
        {
            if (!EnableBangDepth || VividToonRenderingVolume.GetActive()?.useStencilBangShadow.value == true)
                return false;

            VividToonRenderingVolume.ResolveGlobalParameters(
                out _, out bool bangDepthEnabled, out _, out _, out _, out _);
            return bangDepthEnabled;
        }

        public override void Prepare(ContextContainer frameData)
        {
            var cameraData = frameData.Get<VividCameraData>();
            int width = CameraDimensionUtility.ResolveCameraDimension(
                cameraData?.actualWidth ?? 0, cameraData?.pixelWidth ?? 0, Screen.width);
            int height = CameraDimensionUtility.ResolveCameraDimension(
                cameraData?.actualHeight ?? 0, cameraData?.pixelHeight ?? 0, Screen.height);

            m_BangDepth.Resize(width, height);
            m_BangDepth.desc.ClearBuffer = true;
            m_BangDepth.desc.FilterMode = FilterMode.Point;
            m_BangDepth.desc.WrapMode = TextureWrapMode.Clamp;
        }

        public void RecordGraph(RenderGraphRecordingContext context)
        {
            context.RecordDefaultRasterPass(this);

            if (m_BangDepth == null || !FrameResourceTable.TryGet(context.FrameData, out var frameResources))
                return;

            if (context.TextureCache != null
                && context.TextureCache.TryGetValue(m_BangDepth, out var cachedHandle)
                && cachedHandle.IsValid())
            {
                frameResources.PublishTexture(FrameResourceSlots.ToonBangDepth, cachedHandle);
            }
            else if (m_BangDepth.innerHandle.IsValid())
            {
                frameResources.PublishTexture(FrameResourceSlots.ToonBangDepth, m_BangDepth.innerHandle);
            }
        }

        public override void Record(RasterPassContext context)
        {
            if (m_RenderList == null || !m_RenderList.IsValid)
                return;

            context.cmd.DrawRendererList(m_RenderList);
        }

        public override void Dispose()
        {
        }
    }
}
