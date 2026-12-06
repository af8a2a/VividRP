using UnityEngine;

namespace VividRP.Runtime
{
    [PipelineResource]
    internal sealed class VividFluidSmokeResources
    {
        [VividResourcePath("Shaders/Core/Private/FluidSmoke/FluidSmokeSim.compute")]
        public ComputeShader FluidSmokeSimCompute;

        [VividResourcePath("Shaders/Core/Private/FluidSmoke/HeterogeneousVolumeLiveShading.compute")]
        public ComputeShader HeterogeneousVolumeLiveShadingCompute;

        [VividResourcePath("Shaders/Core/Private/FluidSmoke/HeterogeneousVolumeComposite.compute")]
        public ComputeShader HeterogeneousVolumeCompositeCompute;

        [VividResourcePath("Shaders/Core/Private/FluidSmoke/HeterogeneousVolumeComposite")]
        public Shader HeterogeneousVolumeCompositeShader;

        internal static ComputeShader ResolveFluidSmokeSimCompute()
        {
            return PipelineResourceManager.Get<VividFluidSmokeResources>()?.FluidSmokeSimCompute;
        }

        internal static ComputeShader ResolveHeterogeneousVolumeLiveShadingCompute()
        {
            return PipelineResourceManager.Get<VividFluidSmokeResources>()?.HeterogeneousVolumeLiveShadingCompute;
        }

        internal static ComputeShader ResolveHeterogeneousVolumeCompositeCompute()
        {
            return PipelineResourceManager.Get<VividFluidSmokeResources>()?.HeterogeneousVolumeCompositeCompute;
        }

        internal static Shader ResolveHeterogeneousVolumeCompositeShader()
        {
            var shader = PipelineResourceManager.Get<VividFluidSmokeResources>()?.HeterogeneousVolumeCompositeShader;
            return shader != null ? shader : Shader.Find("Hidden/VividRP/HeterogeneousVolumeComposite");
        }
    }
}
