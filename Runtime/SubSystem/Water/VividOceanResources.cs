using UnityEngine;

namespace VividRP.Runtime
{
    [PipelineResource]
    internal sealed class VividOceanResources
    {
        [VividResourcePath("Shaders/Core/Private/Water/OceanFftSpectrum.compute")]
        public ComputeShader OceanFftSpectrumCompute;

        [VividResourcePath("Shaders/Core/Private/Water/OceanUnderwater.shader")]
        public Shader OceanUnderwaterShader;

        [VividResourcePath("Shaders/Core/Private/Water/OceanSpraySim.compute")]
        public ComputeShader OceanSpraySimCompute;

        [VividResourcePath("Shaders/Core/Private/Water/OceanSprayParticle.shader")]
        public Shader OceanSprayParticleShader;

        [VividResourcePath("Shaders/Core/Private/Water/OceanShoreHeightCapture.shader")]
        public Shader OceanShoreHeightCaptureShader;

        [VividResourcePath("Shaders/Core/Private/Water/OceanShoreFieldJfa.compute")]
        public ComputeShader OceanShoreFieldJfaCompute;

        [VividResourcePath("Texture/Water/OceanWhitecapMask_1024.png")]
        public Texture2D OceanWhitecapMaskTexture;

        internal static ComputeShader ResolveOceanFftSpectrumCompute()
        {
            return PipelineResourceManager.Get<VividOceanResources>()?.OceanFftSpectrumCompute;
        }

        internal static Shader ResolveOceanUnderwaterShader()
        {
            Shader shader = PipelineResourceManager.Get<VividOceanResources>()?.OceanUnderwaterShader;
            return shader != null ? shader : Shader.Find("Hidden/VividRP/OceanUnderwater");
        }

        internal static ComputeShader ResolveOceanSpraySimCompute()
        {
            return PipelineResourceManager.Get<VividOceanResources>()?.OceanSpraySimCompute;
        }

        internal static Shader ResolveOceanSprayParticleShader()
        {
            Shader shader = PipelineResourceManager.Get<VividOceanResources>()?.OceanSprayParticleShader;
            return shader != null ? shader : Shader.Find("Hidden/VividRP/OceanSprayParticle");
        }

        internal static Shader ResolveOceanShoreHeightCaptureShader()
        {
            Shader shader = PipelineResourceManager.Get<VividOceanResources>()?.OceanShoreHeightCaptureShader;
            return shader != null ? shader : Shader.Find("Hidden/VividRP/OceanShoreHeightCapture");
        }

        internal static ComputeShader ResolveOceanShoreFieldJfaCompute()
        {
            return PipelineResourceManager.Get<VividOceanResources>()?.OceanShoreFieldJfaCompute;
        }

        internal static Texture2D ResolveOceanWhitecapMaskTexture()
        {
            return PipelineResourceManager.Get<VividOceanResources>()?.OceanWhitecapMaskTexture;
        }
    }
}
