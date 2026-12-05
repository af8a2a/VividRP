using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// First-class RenderGraph compute pass that culls <see cref="VividLocalFogVolume"/> instances
    /// into 128x128 screen tiles with optional HZB occlusion testing.
    /// </summary>
    public sealed class LocalFogVolumeCullPass : UnsafePass, IAllowGlobalStateModificationPass
    {
        [RenderGraphResource(Name = "HZB", Access = AccessFlags.Read)]
        private RenderGraphTexture m_HzbTexture;

        private readonly RenderGraphTexture m_LocalHzbTexture;
        private VividFogFrameData m_FogData;

        public LocalFogVolumeCullPass()
        {
            profilingSampler = new ProfilingSampler("LocalFogVolume.Cull");
            m_LocalHzbTexture = RenderGraphTexture.CreateInput("LocalFogVolumeFallbackHZB", GraphicsFormat.R32_SFloat);
            m_HzbTexture = m_LocalHzbTexture;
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
            if (fogData != null && fogData.isActive && !fogData.lfvCulledThisFrame)
                m_FogData = fogData;
        }

        public override void Record(UnsafePassContext context)
        {
            if (m_FogData == null || !m_FogData.isActive)
                return;

            var hzb = !ReferenceEquals(m_HzbTexture, m_LocalHzbTexture) && m_HzbTexture?.innerHandle.IsValid() == true
                ? m_HzbTexture.innerHandle.ResolveTexture()
                : null;

            var cmd = context.GetNativeCommandBuffer();
            using (new ProfilingScope(cmd, profilingSampler))
            {
                SkyManager.DispatchLocalFogVolumeCulling(cmd, m_FogData, hzb);
            }
        }

        public override void Dispose()
        {
            m_FogData = null;
        }
    }
}
