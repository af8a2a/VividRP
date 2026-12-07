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

        private bool m_ShouldInject;
        private ContextContainer m_FrameData;
        private VividFogFrameData m_UeFogData;
        private VividWindFrameData m_WindData;
        private VividFluidSmokeFrameData m_FluidSmokeData;

        public SkyInjectionPass()
        {
            profilingSampler = new ProfilingSampler(nameof(SkyInjectionPass));

            m_ColorTarget = RenderGraphTexture.CreateInput("SkyColor", GraphicsFormat.R8G8B8A8_SRGB);
            m_DepthTexture = RenderGraphTexture.CreateInput("CameraDepth", GraphicsFormat.None, DepthBits.Depth32);
            m_SkyViewLUT = RenderGraphTexture.CreateInput("SkyViewLUT", GraphicsFormat.R16G16B16A16_SFloat);
            m_DirectionalShadowTexture = RenderGraphTexture.CreateInput("DirectionalShadowTexture", GraphicsFormat.R16_SFloat);
            m_CSMShadowAtlas = RenderGraphTexture.CreateInput("CSMShadowAtlas", GraphicsFormat.None, DepthBits.Depth16);
            m_CSMShadowAtlas.desc.IsShadowMap = true;
            m_CSMShadowAtlas.desc.Dimension = TextureDimension.Tex2DArray;
            m_CSMShadowAtlas.desc.Slices = VividShadowData.MaxCascadeCount;
        }

        public override void Create()
        {
            SkyManager.Initialize();
        }

        public override void Dispose()
        {
            m_FrameData = null;
            m_UeFogData = null;
            m_WindData = null;
            m_FluidSmokeData = null;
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
            m_WindData = null;
            m_FluidSmokeData = null;
            if (frameData != null)
            {
                if (!frameData.Contains<VividFogFrameData>() || frameData.Get<VividFogFrameData>().updatedFrameCount != Time.frameCount)
                    SkyManager.PrepareFogFrame(frameData);
                var fogData = frameData.Contains<VividFogFrameData>() ? frameData.Get<VividFogFrameData>() : null;
                if (fogData != null && fogData.isActive)
                    m_UeFogData = fogData;

                if (VividWindSceneRegistry.HasAnyWind)
                {
                    if (!frameData.Contains<VividWindFrameData>()
                        || frameData.Get<VividWindFrameData>().updatedFrameCount != Time.frameCount)
                    {
                        VividWindSystem.PrepareFrame(frameData);
                    }
                    var windData = frameData.Contains<VividWindFrameData>() ? frameData.Get<VividWindFrameData>() : null;
                    if (windData != null && windData.isActive)
                        m_WindData = windData;
                }

                if (VividFluidSmokeSceneRegistry.VolumeCount > 0 || VividSparseVolumeSceneRegistry.VolumeCount > 0)
                {
                    var activeCam = cameraData?.camera;
                    var camFrameIdx = cameraData != null ? cameraData.frameIndex : -1;
                    if (!frameData.Contains<VividFluidSmokeFrameData>()
                        || !frameData.Get<VividFluidSmokeFrameData>().IsPreparedFor(Time.frameCount, camFrameIdx, activeCam))
                    {
                        VividFluidSmokeSystem.PrepareFrame(frameData);
                    }
                    var smokeData = frameData.Contains<VividFluidSmokeFrameData>() ? frameData.Get<VividFluidSmokeFrameData>() : null;
                    if (smokeData != null && smokeData.isActive)
                    {
                        m_FluidSmokeData = smokeData;
                        VividHeterogeneousVolumeRenderer.Initialize();
                    }
                }
            }

            m_ShouldInject = SkyManager.PrepareSkyInjection(
                frameData,
                m_ColorTarget,
                m_DepthTexture);
        }

        public override void Record(UnsafePassContext context)
        {
            if (!m_ShouldInject && m_UeFogData == null && m_WindData == null && m_FluidSmokeData == null)
                return;

            var nativeCmd = context.GetNativeCommandBuffer();
            using (new ProfilingScope(nativeCmd, profilingSampler))
            {
                var depthTex = m_DepthTexture?.innerHandle.IsValid() == true
                    ? m_DepthTexture.innerHandle.ResolveTexture()
                    : null;

                // 1. Advance shared 3D Wind + FluidSmoke simulation BEFORE VolumetricFog so
                //    optional VolumetricFog low-frequency smoke injection samples fresh densities.
                if (m_WindData != null && m_WindData.isActive)
                {
                    if (!m_WindData.simulatedThisFrame)
                        VividWindSystem.DispatchSimulation(nativeCmd, m_FrameData, m_WindData);
                }
                else if (m_FluidSmokeData != null && m_FluidSmokeData.isActive)
                {
                    VividWindSystem.BindGlobals(nativeCmd);
                }

                if (m_FluidSmokeData != null && m_FluidSmokeData.isActive && !m_FluidSmokeData.simulatedThisFrame)
                    VividFluidSmokeSystem.DispatchSimulation(nativeCmd, m_FrameData, m_FluidSmokeData);

                // 2. LocalFogVolume culling & VolumetricFog (now able to voxelize opt-in FluidSmoke volumes)
                if (m_UeFogData != null && m_UeFogData.isActive)
                {
                    if (!m_UeFogData.lfvCulledThisFrame)
                        SkyManager.DispatchLocalFogVolumeCulling(nativeCmd, m_UeFogData, null);
                    if (m_UeFogData.hasVolumetricFog && !m_UeFogData.volumetricComputedThisFrame)
                        SkyManager.DispatchVolumetricFog(nativeCmd, m_FrameData, m_UeFogData, depthTex);
                    SkyManager.PushHeightFogConstantBuffer(nativeCmd, m_FrameData, m_UeFogData);
                }

                // 3. Sky background injection
                if (m_ShouldInject)
                {
                    if (SkyManager.PendingSkyInjectionUsesColorOnlyTarget)
                        nativeCmd.SetRenderTarget(m_ColorTarget);
                    else
                        nativeCmd.SetRenderTarget(m_ColorTarget, m_DepthTexture);
                    SkyManager.RenderSkyInjection(context);
                }

                // 4. HeterogeneousVolumes live shading + camera-space BeerShadowMap publish
                if (m_FluidSmokeData != null && m_FluidSmokeData.isActive)
                {
                    if (!m_FluidSmokeData.renderedThisFrame)
                    {
                        var colorTex = m_ColorTarget?.innerHandle.IsValid() == true
                            ? m_ColorTarget.innerHandle.ResolveTexture()
                            : null;
                        var width = colorTex != null ? colorTex.width : (m_ColorTarget?.desc?.Width ?? Screen.width);
                        var height = colorTex != null ? colorTex.height : (m_ColorTarget?.desc?.Height ?? Screen.height);
                        VividHeterogeneousVolumeRenderer.RecordCompute(nativeCmd, m_FrameData, m_FluidSmokeData, width, height, depthTex);
                    }
                }
                else
                {
                    VividHeterogeneousVolumeRenderer.BindInactiveBeerShadowMapGlobals(nativeCmd);
                }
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
