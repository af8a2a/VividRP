using UnityEngine;

namespace VividRP.Runtime
{
    [PipelineResource]
    internal sealed class VividSparseVolumeResources
    {
        [VividResourcePath("Shaders/Core/Private/SparseVolume/SparseVolumeUpload.compute")]
        public ComputeShader SparseVolumeUploadCompute;

        internal static ComputeShader ResolveSparseVolumeUploadCompute()
        {
            return PipelineResourceManager.Get<VividSparseVolumeResources>()?.SparseVolumeUploadCompute;
        }
    }
}
