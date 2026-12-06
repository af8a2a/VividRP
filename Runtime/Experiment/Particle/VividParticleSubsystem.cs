using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.Particle.GPU;

namespace VividRP.Runtime.Particle
{
    /// <summary>
    /// VividSubsystem adapter integrating VividParticleSystemManager with VividRenderPipeline lifecycle,
    /// startup isolation, per-camera frame synchronization (prior to VividLightSystem culling), and
    /// PreGraph CommandBuffer GPU upload dispatch.
    /// </summary>
    public sealed class VividParticleSubsystem : VividSubsystem<VividParticleSubsystem>
    {
        private static readonly ProfilerMarker s_PrepareForCameraMarker =
            new("VividRP.ParticleSubsystem.PrepareForCamera");
        private static readonly ProfilerMarker s_PreRenderUploadMarker =
            new("VividRP.ParticleSubsystem.PreRenderUpload");

        internal static void EnsureInitialized()
        {
            if (!IsInitialized)
                Initialize();
        }

        /// <summary>
        /// Completes particle simulation, dynamic particle lights, and CPU staging uploads for the
        /// current pipeline frame before VividLightSystem culling and ScriptableRenderContext.Cull.
        /// GPU scatter-copy commands are deferred to <see cref="OnUpdate"/> so they execute cleanly
        /// on the PreGraph CommandBuffer before RenderGraph draws.
        /// </summary>
        internal static void PrepareForCamera(Camera camera, int frameIndex)
        {
            if (camera == null || camera.cameraType == CameraType.Preview)
                return;

            if (VividParticleSystemManager.registeredSystemCount == 0
                && VividGpuParticleManager.registeredSystemCount == 0)
                return;

            EnsureInitialized();
            using (s_PrepareForCameraMarker.Auto())
            {
                if (VividParticleSystemManager.registeredSystemCount > 0)
                    VividParticleSystemManager.PrepareForPipelineCamera(camera, frameIndex);
                if (VividGpuParticleManager.registeredSystemCount > 0)
                    VividGpuParticleManager.PrepareForCamera(camera, frameIndex);
            }
        }

        protected override void OnInitialize()
        {
            VividParticleSystemManager.Initialize();
        }

        protected override void OnDeinitialize()
        {
            VividParticleSystemManager.Shutdown();
        }

        protected override void OnUpdate(ContextContainer frameData, CommandBuffer cmd)
        {
            if (cmd == null)
                return;

            using (s_PreRenderUploadMarker.Auto())
            {
                VividParticleSystemManager.FlushDeferredGpuUpload(cmd);
                VividGpuParticleManager.ExecuteSimulation(frameData, cmd);
            }
        }
    }
}
