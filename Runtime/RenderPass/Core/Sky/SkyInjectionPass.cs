using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    public class SkyInjectionPass : UnsafePass, IAllowGlobalStateModificationPass
    {
        [RenderGraphResource(Name = "Color", Access = AccessFlags.ReadWrite, AttachmentIndex = 0)]
        private RenderGraphTexture m_ColorTarget;

        [RenderGraphResource(Name = "Depth", Access = AccessFlags.ReadWrite, IsDepthAttachment = true)]
        private RenderGraphTexture m_DepthTexture;

        [RenderGraphResource(Name = "SkyViewLUT", Access = AccessFlags.Read)]
        private RenderGraphTexture m_SkyViewLUT;

        [RenderGraphResource(Name = "DirectionalShadowTexture", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DirectionalShadowTexture;

        [RenderGraphResource(Name = "CSMShadowAtlas", Access = AccessFlags.Read)]
        private RenderGraphTexture m_CSMShadowAtlas;

        private readonly RenderGraphTexture m_LocalCSMShadowAtlas;
        private bool m_ShouldInject;
        private ContextContainer m_FrameData;
        private VividFogFrameData m_UeFogData;

        public SkyInjectionPass()
        {
            profilingSampler = new ProfilingSampler(nameof(SkyInjectionPass));

            m_ColorTarget = RenderGraphTexture.CreateInput("SkyColor", GraphicsFormat.R8G8B8A8_SRGB);
            m_DepthTexture = RenderGraphTexture.CreateInput("CameraDepth", GraphicsFormat.None, DepthBits.Depth32);
            m_SkyViewLUT = RenderGraphTexture.CreateInput("SkyViewLUT", GraphicsFormat.R16G16B16A16_SFloat);
            m_DirectionalShadowTexture = RenderGraphTexture.CreateInput("DirectionalShadowTexture", GraphicsFormat.R16_SFloat);
            m_LocalCSMShadowAtlas = RenderGraphTexture.CreateInput("CSMShadowAtlas", GraphicsFormat.None, DepthBits.Depth16);
            m_LocalCSMShadowAtlas.desc.IsShadowMap = true;
            m_LocalCSMShadowAtlas.desc.Dimension = TextureDimension.Tex2DArray;
            m_LocalCSMShadowAtlas.desc.Slices = VividShadowData.MaxCascadeCount;
            m_CSMShadowAtlas = m_LocalCSMShadowAtlas;
        }

        public override void Create()
        {
            SkyManager.Initialize();
        }

        public override void Dispose()
        {
        }

        public override void Prepare(ContextContainer frameData)
        {
            var cameraData = frameData?.GetOrCreate<VividCameraData>();
            ConfigureRenderTargets(cameraData);

            var shadowData = frameData != null && frameData.Contains<VividShadowData>()
                ? frameData.Get<VividShadowData>() : null;
            VividRP.Runtime.VirtualShadowMap.VirtualShadowMapWorldSampleBinding.PrepareForPass(this, shadowData);

            m_FrameData = frameData;
            m_UeFogData = null;
            if (frameData != null)
            {
                if (!frameData.Contains<VividFogFrameData>() || frameData.Get<VividFogFrameData>().updatedFrameCount != Time.frameCount)
                    SkyManager.PrepareFogFrame(frameData);
                var fogData = frameData.Contains<VividFogFrameData>() ? frameData.Get<VividFogFrameData>() : null;
                if (fogData != null && fogData.isActive)
                    m_UeFogData = fogData;
            }

            m_ShouldInject = SkyManager.PrepareSkyInjection(
                frameData,
                m_ColorTarget,
                m_DepthTexture,
                m_SkyViewLUT,
                m_DirectionalShadowTexture,
                m_CSMShadowAtlas,
                !ReferenceEquals(m_CSMShadowAtlas, m_LocalCSMShadowAtlas));
        }

        public override void Record(UnsafePassContext context)
        {
            if (!m_ShouldInject && m_UeFogData == null)
                return;

            var nativeCmd = context.GetNativeCommandBuffer();
            using (new ProfilingScope(nativeCmd, profilingSampler))
            {
                if (m_UeFogData != null && m_UeFogData.isActive)
                {
                    var depthTex = m_DepthTexture?.innerHandle.IsValid() == true
                        ? m_DepthTexture.innerHandle.ResolveTexture()
                        : null;
                    if (!m_UeFogData.lfvCulledThisFrame)
                        SkyManager.DispatchLocalFogVolumeCulling(nativeCmd, m_UeFogData, null);
                    if (m_UeFogData.hasVolumetricFog && !m_UeFogData.volumetricComputedThisFrame)
                        SkyManager.DispatchVolumetricFog(nativeCmd, m_FrameData, m_UeFogData, depthTex);
                }

                if (!m_ShouldInject)
                    return;

                if (SkyManager.PendingSkyInjectionUsesColorOnlyTarget)
                    nativeCmd.SetRenderTarget(m_ColorTarget);
                else
                    nativeCmd.SetRenderTarget(m_ColorTarget, m_DepthTexture);
                SkyManager.RenderSkyInjection(context);
            }
        }

        private void ConfigureRenderTargets(VividCameraData cameraData)
        {
            var width = cameraData?.actualWidth > 0 ? cameraData.actualWidth : cameraData?.pixelWidth ?? 0;
            var height = cameraData?.actualHeight > 0 ? cameraData.actualHeight : cameraData?.pixelHeight ?? 0;

            if (width <= 0)
                width = Mathf.Max(1, Screen.width);

            if (height <= 0)
                height = Mathf.Max(1, Screen.height);

            m_ColorTarget.Resize(width, height);
            m_DepthTexture.Resize(width, height);
        }
    }
}
