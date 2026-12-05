using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// First-class RenderGraph compute pass that executes the UE 5.7.4 3D Froxel VolumetricFog pipeline:
    /// MaterialSetupCS (HeightFog + LocalFogVolume voxelization) -> LightScatteringCS (+ VSM shadow
    /// + GlobalSDF upward 45-degree cone sky occlusion + temporal reprojection) -> FinalIntegrationCS.
    /// </summary>
    public sealed class VolumetricFogPass : UnsafePass, IAllowGlobalStateModificationPass
    {
        [RenderGraphResource(Name = "CameraDepth", Access = AccessFlags.Read)]
        private RenderGraphTexture m_CameraDepth;

        private ContextContainer m_FrameData;
        private VividFogFrameData m_FogData;

        public VolumetricFogPass()
        {
            profilingSampler = new ProfilingSampler("VolumetricFog.UE");
            m_CameraDepth = RenderGraphTexture.CreateInput("CameraDepth", GraphicsFormat.None, DepthBits.Depth32);
            m_CameraDepth.desc.FilterMode = FilterMode.Point;
        }

        public override void Create()
        {
            SkyManager.Initialize();
        }

        public override void Prepare(ContextContainer frameData)
        {
            m_FrameData = frameData;
            m_FogData = null;
            if (frameData == null)
                return;

            if (!frameData.Contains<VividFogFrameData>() || frameData.Get<VividFogFrameData>().updatedFrameCount != Time.frameCount)
                SkyManager.PrepareFogFrame(frameData);

            var fogData = frameData.Contains<VividFogFrameData>() ? frameData.Get<VividFogFrameData>() : null;
            if (fogData == null || !fogData.isActive || !fogData.hasVolumetricFog || fogData.volumetricComputedThisFrame)
                return;

            m_FogData = fogData;

            var shadowData = frameData.Contains<VividShadowData>() ? frameData.Get<VividShadowData>() : null;
            VirtualShadowMapWorldSampleBinding.PrepareForPass(this, shadowData);

            var cameraData = frameData.GetOrCreate<VividCameraData>();
            var width = CameraDimensionUtility.ResolveCameraDimension(cameraData.actualWidth, cameraData.pixelWidth, Screen.width);
            var height = CameraDimensionUtility.ResolveCameraDimension(cameraData.actualHeight, cameraData.pixelHeight, Screen.height);
            m_CameraDepth?.Resize(width, height);
        }

        public override void Record(UnsafePassContext context)
        {
            if (m_FogData == null || !m_FogData.isActive || !m_FogData.hasVolumetricFog)
                return;

            var depthTex = m_CameraDepth?.innerHandle.IsValid() == true
                ? m_CameraDepth.innerHandle.ResolveTexture()
                : null;

            var cmd = context.GetNativeCommandBuffer();
            using (new ProfilingScope(cmd, profilingSampler))
            {
                SkyManager.DispatchVolumetricFog(cmd, m_FrameData, m_FogData, depthTex);
            }
        }

        public override void Dispose()
        {
            m_FrameData = null;
            m_FogData = null;
        }
    }
}
