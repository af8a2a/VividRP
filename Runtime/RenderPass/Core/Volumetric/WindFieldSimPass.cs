using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// First-class RenderGraph compute pass that updates VividRP's 2-cascade 3D dynamic wind velocity clipmap
    /// and publishes global wind bindings for FluidSmoke, GPU Particles, and Foliage/Hair consumers.
    /// </summary>
    public sealed class WindFieldSimPass : UnsafePass, IAllowGlobalStateModificationPass
    {
        private ContextContainer m_FrameData;
        private VividWindFrameData m_WindData;

        public WindFieldSimPass()
        {
            profilingSampler = new ProfilingSampler("WindField.Simulate");
        }

        public override void Create()
        {
            VividWindSystem.Initialize();
        }

        public override void Prepare(ContextContainer frameData)
        {
            m_FrameData = frameData;
            m_WindData = null;
            if (frameData == null)
                return;

            VividWindSystem.PrepareFrame(frameData);
            m_WindData = frameData.Get<VividWindFrameData>();
        }

        public override void Record(UnsafePassContext context)
        {
            if (m_WindData == null)
                return;

            var cmd = context.GetNativeCommandBuffer();
            using (new ProfilingScope(cmd, profilingSampler))
            {
                VividWindSystem.DispatchSimulation(cmd, m_FrameData, m_WindData);
            }
        }

        public override void Dispose()
        {
            m_FrameData = null;
            m_WindData = null;
        }
    }
}
