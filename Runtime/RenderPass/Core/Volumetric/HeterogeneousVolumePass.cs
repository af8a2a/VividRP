using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// First-class RenderGraph pass executing UE 5.7.4 <c>HeterogeneousVolumes</c>
    /// (<c>LiveShadingPipeline</c> + <c>Composite</c>) for active <see cref="VividFluidSmokeVolume"/> instances.
    /// Automatically dispatches fluid simulation first if <see cref="FluidSmokeSimPass"/> did not run earlier in the graph.
    /// </summary>
    public sealed class HeterogeneousVolumePass : UnsafePass, IAllowGlobalStateModificationPass
    {
        [RenderGraphResource(Name = "Color", Access = AccessFlags.ReadWrite)]
        private RenderGraphTexture m_ColorTarget;

        [RenderGraphResource(Name = "CameraDepth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_DepthTexture;

        private ContextContainer m_FrameData;
        private VividFluidSmokeFrameData m_SmokeData;

        public HeterogeneousVolumePass()
        {
            profilingSampler = new ProfilingSampler("HeterogeneousVolume.UE");
            m_ColorTarget = RenderGraphTexture.CreateInput("Color", GraphicsFormat.R16G16B16A16_SFloat);
            m_DepthTexture = RenderGraphTexture.CreateInput("CameraDepth", GraphicsFormat.None, DepthBits.Depth32);
            m_DepthTexture.desc.FilterMode = FilterMode.Point;
        }

        public override void Create()
        {
            VividFluidSmokeSystem.Initialize();
            VividHeterogeneousVolumeRenderer.Initialize();
        }

        public override void Prepare(ContextContainer frameData)
        {
            m_FrameData = frameData;
            m_SmokeData = null;
            if (frameData == null)
                return;

            var cameraData = frameData.GetOrCreate<VividCameraData>();
            if (!frameData.Contains<VividFluidSmokeFrameData>()
                || !frameData.Get<VividFluidSmokeFrameData>().IsPreparedFor(Time.frameCount, cameraData.frameIndex, cameraData.camera))
            {
                VividFluidSmokeSystem.PrepareFrame(frameData);
            }

            var smokeData = frameData.Contains<VividFluidSmokeFrameData>() ? frameData.Get<VividFluidSmokeFrameData>() : null;
            if (smokeData == null || !smokeData.isActive
                || (smokeData.activeVolumes.Count == 0 && smokeData.activeSparseVolumes.Count == 0))
                return;

            m_SmokeData = smokeData;
            VividHeterogeneousVolumeRenderer.Initialize();

            var shadowData = frameData.Contains<VividShadowData>() ? frameData.Get<VividShadowData>() : null;
            VirtualShadowMapWorldSampleBinding.PrepareForPass(this, shadowData);

            var width = CameraDimensionUtility.ResolveCameraDimension(cameraData.actualWidth, cameraData.pixelWidth, Screen.width);
            var height = CameraDimensionUtility.ResolveCameraDimension(cameraData.actualHeight, cameraData.pixelHeight, Screen.height);
            m_ColorTarget?.Resize(width, height);
            m_DepthTexture?.Resize(width, height);
        }

        public override void Record(UnsafePassContext context)
        {
            var cmd = context.GetNativeCommandBuffer();
            if (m_SmokeData == null || !m_SmokeData.isActive)
            {
                VividHeterogeneousVolumeRenderer.BindInactiveBeerShadowMapGlobals(cmd);
                return;
            }

            var colorTex = m_ColorTarget?.innerHandle.IsValid() == true
                ? m_ColorTarget.innerHandle.ResolveTexture() as RenderTexture
                : null;
            if (colorTex == null)
                return;

            var depthTex = m_DepthTexture?.innerHandle.IsValid() == true
                ? m_DepthTexture.innerHandle.ResolveTexture()
                : null;

            using (new ProfilingScope(cmd, profilingSampler))
            {
                if (!m_SmokeData.simulatedThisFrame)
                    VividFluidSmokeSystem.DispatchSimulation(cmd, m_FrameData, m_SmokeData);

                VividHeterogeneousVolumeRenderer.RecordRender(cmd, m_FrameData, m_SmokeData, colorTex, depthTex);
            }
        }

        public override void Dispose()
        {
            m_FrameData = null;
            m_SmokeData = null;
        }
    }
}
