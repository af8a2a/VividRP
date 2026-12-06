using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// First-class RenderGraph raster pass that composites UE 5.7.4 Exponential Height Fog,
    /// far-field Local Fog Volumes, and near-field 3D Volumetric Fog directly onto SceneColor
    /// via hardware <c>Blend One SrcAlpha</c> with zero extra copy RT.
    /// </summary>
    public sealed class HeightFogCompositePass : RasterPass
    {
        [RenderGraphResource(Name = "Color", Access = AccessFlags.ReadWrite, AttachmentIndex = 0)]
        private RenderGraphTexture m_ColorTarget;

        [RenderGraphResource(Name = "CameraDepth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DepthTexture;

        private VividFogFrameData m_FogData;
        private VividFluidSmokeFrameData m_FluidSmokeData;

        public HeightFogCompositePass()
        {
            profilingSampler = new ProfilingSampler("HeightFog.Composite");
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
            m_FogData = null;
            if (frameData == null)
                return;

            if (!frameData.Contains<VividFogFrameData>() || frameData.Get<VividFogFrameData>().updatedFrameCount != Time.frameCount)
                SkyManager.PrepareFogFrame(frameData);

            var fogData = frameData.Contains<VividFogFrameData>() ? frameData.Get<VividFogFrameData>() : null;
            if (fogData != null && fogData.isActive && !fogData.hasRenderedCompositeThisFrame)
                m_FogData = fogData;

            m_FluidSmokeData = VividFluidSmokeSceneRegistry.VolumeCount > 0
                ? frameData.GetOrCreate<VividFluidSmokeFrameData>()
                : null;

            if (m_FogData != null && m_FogData.hasLocalFogVolumes)
            {
                var shadowData = frameData.Contains<VividShadowData>() ? frameData.Get<VividShadowData>() : null;
                VividRP.Runtime.VirtualShadowMap.VirtualShadowMapWorldSampleBinding.PrepareForPass(this, shadowData);
            }

            var cameraData = frameData.GetOrCreate<VividCameraData>();
            var width = CameraDimensionUtility.ResolveCameraDimension(cameraData.actualWidth, cameraData.pixelWidth, Screen.width);
            var height = CameraDimensionUtility.ResolveCameraDimension(cameraData.actualHeight, cameraData.pixelHeight, Screen.height);
            m_ColorTarget?.Resize(width, height);
            m_DepthTexture?.Resize(width, height);
        }

        public override void Record(RasterPassContext context)
        {
            if (m_FogData != null && m_FogData.isActive)
            {
                var depthTex = m_DepthTexture?.innerHandle.ResolveTexture() ?? Texture2D.whiteTexture;
                var mpb = context.renderGraphPool.GetTempMaterialPropertyBlock();
                SkyManager.RecordHeightFogComposite(context.cmd, m_FogData, depthTex, mpb);
            }

            if (m_FluidSmokeData != null && m_FluidSmokeData.isActive && !m_FluidSmokeData.compositedThisFrame)
            {
                var hvMpb = context.renderGraphPool.GetTempMaterialPropertyBlock();
                VividHeterogeneousVolumeRenderer.RecordRasterComposite(context.cmd, m_FluidSmokeData, hvMpb);
            }
        }

        public override void Dispose()
        {
            m_FogData = null;
            m_FluidSmokeData = null;
        }
    }
}
