using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// First-class RenderGraph compute pass that steps active <see cref="VividFluidSmokeVolume"/>
    /// instances at most once per world frame (after <c>GlobalSdfClipmapPass</c>).
    /// </summary>
    public sealed class FluidSmokeSimPass : UnsafePass, IAllowGlobalStateModificationPass
    {
        private ContextContainer m_FrameData;
        private VividFluidSmokeFrameData m_SmokeData;

        public FluidSmokeSimPass()
        {
            profilingSampler = new ProfilingSampler("FluidSmoke.Simulate");
        }

        public override void Create()
        {
            VividFluidSmokeSystem.Initialize();
        }

        public override void Prepare(ContextContainer frameData)
        {
            m_FrameData = frameData;
            m_SmokeData = null;

            if (frameData == null)
                return;

            if (!VividFluidSmokeSystem.PrepareFrame(frameData))
                return;

            m_SmokeData = frameData.Get<VividFluidSmokeFrameData>();
        }

        public override void Record(UnsafePassContext context)
        {
            if (m_SmokeData == null || !m_SmokeData.isActive)
                return;

            var cmd = context.GetNativeCommandBuffer();
            using (new ProfilingScope(cmd, profilingSampler))
            {
                VividFluidSmokeSystem.DispatchSimulation(cmd, m_FrameData, m_SmokeData);
            }
        }

        public override void Dispose()
        {
            m_FrameData = null;
            m_SmokeData = null;
        }
    }
}
