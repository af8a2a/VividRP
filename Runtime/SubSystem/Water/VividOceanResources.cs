using UnityEngine;

namespace VividRP.Runtime
{
    [PipelineResource]
    internal sealed class VividOceanResources
    {
        [VividResourcePath("Shaders/Core/Private/Water/OceanFftSpectrum.compute")]
        public ComputeShader OceanFftSpectrumCompute;

        internal static ComputeShader ResolveOceanFftSpectrumCompute()
        {
            return PipelineResourceManager.Get<VividOceanResources>()?.OceanFftSpectrumCompute;
        }
    }
}
