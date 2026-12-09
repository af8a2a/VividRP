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

        internal static ComputeShader ResolveOceanFftSpectrumCompute()
        {
            return PipelineResourceManager.Get<VividOceanResources>()?.OceanFftSpectrumCompute;
        }

        internal static Shader ResolveOceanUnderwaterShader()
        {
            Shader shader = PipelineResourceManager.Get<VividOceanResources>()?.OceanUnderwaterShader;
            return shader != null ? shader : Shader.Find("Hidden/VividRP/OceanUnderwater");
        }
    }
}
