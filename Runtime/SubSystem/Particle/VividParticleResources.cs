using UnityEngine;

namespace VividRP.Runtime.Particle
{
    [PipelineResource]
    internal sealed class VividParticleResources
    {
        private const string LegacyBufferCopyResourceName = "VividParticleBufferCopy";

        [VividResourcePath("Shaders/Particles/ParticleUnlit")]
        public Shader ParticleUnlitShader;

        [VividResourcePath("Shaders/Particles/ParticleLit")]
        public Shader ParticleLitShader;

        [VividResourcePath("Shaders/Particles/ParticleTrailUnlit")]
        public Shader ParticleTrailUnlitShader;

        [VividResourcePath("Shaders/Particles/Resources/VividParticleBufferCopy")]
        public ComputeShader ParticleBufferCopyShader;

        [VividResourcePath("Shaders/Particles/VividGpuParticleSimulate")]
        public ComputeShader GpuParticleSimulateShader;

        internal static Shader ResolveParticleUnlitShader()
        {
            Shader shader = PipelineResourceManager.Get<VividParticleResources>()?.ParticleUnlitShader;
            return shader != null ? shader : Shader.Find(VividParticleSystemManager.DefaultShaderName);
        }

        internal static Shader ResolveParticleLitShader()
        {
            Shader shader = PipelineResourceManager.Get<VividParticleResources>()?.ParticleLitShader;
            return shader != null ? shader : Shader.Find("VividRP/Particles/Lit");
        }

        internal static Shader ResolveParticleTrailUnlitShader()
        {
            Shader shader = PipelineResourceManager.Get<VividParticleResources>()?.ParticleTrailUnlitShader;
            return shader != null ? shader : Shader.Find("VividRP/Particles/TrailUnlit");
        }

        internal static ComputeShader ResolveBufferCopyShader()
        {
            ComputeShader shader = PipelineResourceManager.Get<VividParticleResources>()?.ParticleBufferCopyShader;
            return shader != null ? shader : Resources.Load<ComputeShader>(LegacyBufferCopyResourceName);
        }

        internal static ComputeShader ResolveGpuSimulateShader()
        {
            return PipelineResourceManager.Get<VividParticleResources>()?.GpuParticleSimulateShader;
        }
    }
}
