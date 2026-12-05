using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// First-class RenderGraph raster pass that composites UE 5.7.4 SkyAtmosphere
    /// (FastSky + soft sun disk + FastAerialPerspective, or space raymarch fallback)
    /// directly onto SceneColor via hardware <c>Blend One SrcAlpha</c> with zero extra copy RT.
    /// </summary>
    public sealed class SkyAtmosphereCompositePass : RasterPass
    {
        [RenderGraphResource(Name = "Color", Access = AccessFlags.ReadWrite, AttachmentIndex = 0)]
        private RenderGraphTexture m_ColorTarget;

        [RenderGraphResource(Name = "CameraDepth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DepthTexture;

        private VividSkyAtmosphereFrameData m_AtmosData;

        public SkyAtmosphereCompositePass()
        {
            profilingSampler = new ProfilingSampler("SkyAtmosphere.Composite");
            m_ColorTarget = RenderGraphTexture.CreateInput("Color", GraphicsFormat.R16G16B16A16_SFloat);
            m_DepthTexture = RenderGraphTexture.CreateInput("CameraDepth", GraphicsFormat.None, DepthBits.Depth32);
            m_DepthTexture.desc.FilterMode = FilterMode.Point;
        }

        public override void Create()
        {
            SkyManager.Initialize();
        }

        public override void Prepare(ContextContainer frameData)
        {
            m_AtmosData = frameData != null && frameData.Contains<VividSkyAtmosphereFrameData>()
                ? frameData.Get<VividSkyAtmosphereFrameData>()
                : null;

            var cameraData = frameData?.GetOrCreate<VividCameraData>();
            var width = CameraDimensionUtility.ResolveCameraDimension(
                cameraData?.actualWidth ?? 0,
                cameraData?.pixelWidth ?? 0,
                Screen.width);
            var height = CameraDimensionUtility.ResolveCameraDimension(
                cameraData?.actualHeight ?? 0,
                cameraData?.pixelHeight ?? 0,
                Screen.height);

            m_ColorTarget?.Resize(width, height);
            m_DepthTexture?.Resize(width, height);
        }

        public override void Record(RasterPassContext context)
        {
            if (m_AtmosData == null || !m_AtmosData.isActive || !m_AtmosData.lutsReady)
                return;

            var depthTexture = m_DepthTexture?.innerHandle.ResolveTexture() ?? Texture2D.whiteTexture;
            var mpb = context.renderGraphPool.GetTempMaterialPropertyBlock();
            SkyManager.RecordSkyAtmosphereComposite(context.cmd, m_AtmosData, depthTexture, mpb, skyOnly: false);
        }

        public override void Dispose()
        {
            m_AtmosData = null;
        }
    }
}
