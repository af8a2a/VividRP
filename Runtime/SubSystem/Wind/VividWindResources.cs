using UnityEngine;

namespace VividRP.Runtime
{
    [PipelineResource]
    internal sealed class VividWindResources
    {
        [VividResourcePath("Shaders/Core/Private/Wind/WindFieldSim.compute")]
        public ComputeShader WindFieldSimCompute;

        internal static ComputeShader ResolveWindFieldSimCompute()
        {
            return PipelineResourceManager.Get<VividWindResources>()?.WindFieldSimCompute;
        }
    }
}
