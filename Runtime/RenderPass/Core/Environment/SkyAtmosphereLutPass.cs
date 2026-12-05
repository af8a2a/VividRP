using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.RenderPass.Core
{
    /// <summary>
    /// First-class RenderGraph compute pass that ensures UE 5.7.4 SkyAtmosphere LUTs
    /// (Transmittance, MultiScattering, DistantSkyLight, SkyView, CameraAerialPerspectiveVolume)
    /// are up-to-date for the current frame.
    /// </summary>
    public sealed class SkyAtmosphereLutPass : UnsafePass, IAllowGlobalStateModificationPass
    {
        private ContextContainer m_FrameData;
        private bool m_ShouldRun;

        public SkyAtmosphereLutPass()
        {
            profilingSampler = new ProfilingSampler("SkyAtmosphere.LUTs");
        }

        public override void Create()
        {
            SkyManager.Initialize();
        }

        public override void Prepare(ContextContainer frameData)
        {
            m_FrameData = frameData;
            if (frameData == null)
            {
                m_ShouldRun = false;
                return;
            }

            var atmosData = frameData.Contains<VividSkyAtmosphereFrameData>()
                ? frameData.Get<VividSkyAtmosphereFrameData>()
                : null;
            // Skip duplicate dispatch if SkyManager already updated LUTs this frame.
            m_ShouldRun = atmosData == null || !atmosData.lutsReady || atmosData.updatedFrameCount != Time.frameCount;
        }

        public override void Record(UnsafePassContext context)
        {
            if (!m_ShouldRun || m_FrameData == null)
                return;

            var cmd = context.GetNativeCommandBuffer();
            using (new ProfilingScope(cmd, profilingSampler))
            {
                SkyManager.UpdateSkyAtmosphereLuts(m_FrameData, cmd);
            }
        }

        public override void Dispose()
        {
            m_FrameData = null;
            m_ShouldRun = false;
        }
    }
}
