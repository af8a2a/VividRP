using UnityEngine;

namespace VividRP.Runtime
{
    [PipelineResource]
    internal sealed class VividShallowWaterResources
    {
        [VividResourcePath("Shaders/Core/Private/Water/ShallowWaterSim.compute")]
        public ComputeShader ShallowWaterSimCompute;

        internal static ComputeShader ResolveShallowWaterSimCompute()
        {
            return PipelineResourceManager.Get<VividShallowWaterResources>()?.ShallowWaterSimCompute;
        }
    }
}
