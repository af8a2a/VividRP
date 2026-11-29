using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    internal static class VTRuntimeBlockCompressor
    {
        private static readonly int s_SourcePagesId = Shader.PropertyToID("_SourcePages");
        private static readonly int s_EncodedUploadDataId = Shader.PropertyToID("_EncodedUploadData");
        private static readonly int s_OutputBC128Id = Shader.PropertyToID("_OutputBC128");
        private static readonly int s_OutputBC64Id = Shader.PropertyToID("_OutputBC64");
        private static readonly int s_OutputBC64U16Id = Shader.PropertyToID("_OutputBC64U16");
        private static readonly int s_OutputRGBA8Id = Shader.PropertyToID("_OutputRGBA8");
        private static readonly int s_ParamsId = Shader.PropertyToID("_VTBlockCompressParams");
        private static readonly int s_UploadParamsId = Shader.PropertyToID("_VTBlockUploadParams");
        private static readonly int[] s_IntParams = new int[4];

        private static ComputeShader s_Shader;
        private static int s_BC7Kernel = -1;
        private static int s_BC5Kernel = -1;
        private static int s_BC4Kernel = -1;
        private static int s_UploadBC128Kernel = -1;
        private static int s_UploadBC64Kernel = -1;
        private static int s_UploadPixels32Kernel = -1;
        private static bool s_HasUploadKernels;

        internal static bool IsAvailable(out string unavailableReason)
        {
            ComputeShader shader = PipelineResourceManager
                .Get<VividRPCoreResources>()
                ?.VirtualTextureBlockCompressCompute;
            if (shader == null)
            {
                unavailableReason = "VT GPU block compressor resource is missing.";
                return false;
            }

            if (!shader.HasKernel("EncodeBC7")
                || !shader.HasKernel("EncodeBC5")
                || !shader.HasKernel("EncodeBC4"))
            {
                unavailableReason = "VT GPU block compressor is missing a BC7, BC5, or BC4 kernel.";
                return false;
            }

            unavailableReason = string.Empty;
            return true;
        }

        internal static bool TryGetGpuUploadSpec(
            GraphicsFormat storageFormat,
            out GraphicsFormat stagingFormat,
            out int elementByteSize,
            out bool isBlockCompressed)
        {
            switch (storageFormat)
            {
                case GraphicsFormat.RGBA_BC7_UNorm:
                case GraphicsFormat.RGBA_BC7_SRGB:
                case GraphicsFormat.RG_BC5_UNorm:
                case GraphicsFormat.RGBA_DXT5_UNorm:
                case GraphicsFormat.RGBA_DXT5_SRGB:
                    stagingFormat = GraphicsFormat.R32G32B32A32_UInt;
                    elementByteSize = 16;
                    isBlockCompressed = true;
                    return true;
                case GraphicsFormat.R_BC4_UNorm:
                case GraphicsFormat.RGBA_DXT1_UNorm:
                case GraphicsFormat.RGBA_DXT1_SRGB:
                    stagingFormat = GraphicsFormat.R16G16B16A16_UInt;
                    elementByteSize = 8;
                    isBlockCompressed = true;
                    return true;
                case GraphicsFormat.R8G8B8A8_UNorm:
                case GraphicsFormat.R8G8B8A8_SRGB:
                    stagingFormat = GraphicsFormat.R8G8B8A8_UNorm;
                    elementByteSize = 4;
                    isBlockCompressed = false;
                    return true;
                default:
                    stagingFormat = GraphicsFormat.None;
                    elementByteSize = 0;
                    isBlockCompressed = false;
                    return false;
            }
        }

        internal static int GetUploadSliceByteSize(GraphicsFormat storageFormat, int physicalPageSize)
        {
            if (physicalPageSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(physicalPageSize));
            if (!TryGetGpuUploadSpec(storageFormat, out _, out int elementByteSize, out bool isBlockCompressed))
                throw new InvalidOperationException($"[VividRP] GPU buffer upload does not support {storageFormat}.");

            int dim = isBlockCompressed ? Mathf.CeilToInt(physicalPageSize / 4.0f) : physicalPageSize;
            return checked(dim * dim * elementByteSize);
        }

        internal static bool IsGpuBufferUploadSupported(GraphicsFormat storageFormat)
        {
            if (!TryGetGpuUploadSpec(storageFormat, out GraphicsFormat stagingFormat, out _, out _))
                return false;

            const CopyTextureSupport requiredCopySupport =
                CopyTextureSupport.Basic | CopyTextureSupport.RTToTexture | CopyTextureSupport.DifferentTypes;
            if ((SystemInfo.copyTextureSupport & requiredCopySupport) != requiredCopySupport)
                return false;

            if (!SystemInfo.IsFormatSupported(stagingFormat, GraphicsFormatUsage.LoadStore))
                return false;

            return TryResolveUploadKernels(out _, out _, out _, out _);
        }

        internal static void RecordEncodedBufferUpload(
            CommandBuffer cmd,
            GraphicsBuffer uploadBuffer,
            RenderTexture outputTexture,
            GraphicsFormat storageFormat,
            int physicalPageSize,
            int sliceCount,
            int dstSliceOffset = 0)
        {
            if (cmd == null)
                throw new ArgumentNullException(nameof(cmd));
            if (uploadBuffer == null)
                throw new ArgumentNullException(nameof(uploadBuffer));
            if (outputTexture == null)
                throw new ArgumentNullException(nameof(outputTexture));
            if (physicalPageSize <= 0)
                throw new ArgumentOutOfRangeException(nameof(physicalPageSize));
            if (sliceCount <= 0)
                return;

            if (!TryGetGpuUploadSpec(storageFormat, out _, out int elementByteSize, out bool isBlockCompressed))
            {
                throw new InvalidOperationException(
                    $"[VividRP] GPU buffer upload does not support {storageFormat}.");
            }

            if (!TryResolveUploadKernels(
                out ComputeShader shader,
                out int uploadBC128Kernel,
                out int uploadBC64Kernel,
                out int uploadPixels32Kernel))
            {
                throw new InvalidOperationException(
                    "[VividRP] VT GPU buffer upload compute kernels are unavailable.");
            }

            int kernel;
            int outputId;
            if (isBlockCompressed)
            {
                if (elementByteSize == 16)
                {
                    kernel = uploadBC128Kernel;
                    outputId = s_OutputBC128Id;
                }
                else
                {
                    kernel = uploadBC64Kernel;
                    outputId = s_OutputBC64U16Id;
                }
            }
            else
            {
                kernel = uploadPixels32Kernel;
                outputId = s_OutputRGBA8Id;
            }

            int dim = isBlockCompressed ? Mathf.CeilToInt(physicalPageSize / 4.0f) : physicalPageSize;
            cmd.SetComputeBufferParam(shader, kernel, s_EncodedUploadDataId, uploadBuffer);
            cmd.SetComputeTextureParam(shader, kernel, outputId, outputTexture);
            s_IntParams[0] = dim;
            s_IntParams[1] = dim;
            s_IntParams[2] = sliceCount;
            s_IntParams[3] = dstSliceOffset;
            cmd.SetComputeIntParams(shader, s_UploadParamsId, s_IntParams);
            int groupCount = Mathf.CeilToInt(dim / 8.0f);
            cmd.DispatchCompute(shader, kernel, groupCount, groupCount, sliceCount);
        }

        internal static void RecordCompression(
            CommandBuffer cmd,
            Texture sourceTexture,
            int sourceSlice,
            RenderTexture outputTexture,
            int outputSlice,
            GraphicsFormat destinationFormat,
            int sourceDimension)
        {
            if (cmd == null)
                throw new ArgumentNullException(nameof(cmd));
            if (sourceTexture == null)
                throw new ArgumentNullException(nameof(sourceTexture));
            if (outputTexture == null)
                throw new ArgumentNullException(nameof(outputTexture));
            if (sourceDimension <= 0)
                throw new ArgumentOutOfRangeException(nameof(sourceDimension));

            ResolveShader(out ComputeShader shader, out int bc7Kernel, out int bc5Kernel, out int bc4Kernel);
            int kernel;
            int outputId;
            switch (destinationFormat)
            {
                case GraphicsFormat.RGBA_BC7_UNorm:
                case GraphicsFormat.RGBA_BC7_SRGB:
                    kernel = bc7Kernel;
                    outputId = s_OutputBC128Id;
                    break;
                case GraphicsFormat.RG_BC5_UNorm:
                    kernel = bc5Kernel;
                    outputId = s_OutputBC128Id;
                    break;
                case GraphicsFormat.R_BC4_UNorm:
                    kernel = bc4Kernel;
                    outputId = s_OutputBC64Id;
                    break;
                default:
                    throw new InvalidOperationException(
                        $"[VividRP] GPU block compression does not support {destinationFormat}.");
            }

            cmd.SetComputeTextureParam(shader, kernel, s_SourcePagesId, sourceTexture);
            cmd.SetComputeTextureParam(shader, kernel, outputId, outputTexture);
            s_IntParams[0] = sourceSlice;
            s_IntParams[1] = outputSlice;
            s_IntParams[2] = sourceDimension;
            s_IntParams[3] = sourceDimension;
            cmd.SetComputeIntParams(shader, s_ParamsId, s_IntParams);
            int blockDimension = Mathf.CeilToInt(sourceDimension / 4.0f);
            int groupCount = Mathf.CeilToInt(blockDimension / 8.0f);
            cmd.DispatchCompute(shader, kernel, groupCount, groupCount, 1);
        }

        private static bool TryResolveUploadKernels(
            out ComputeShader shader,
            out int uploadBC128Kernel,
            out int uploadBC64Kernel,
            out int uploadPixels32Kernel)
        {
            shader = PipelineResourceManager
                .Get<VividRPCoreResources>()
                ?.VirtualTextureBlockCompressCompute;
            if (shader == null)
            {
                uploadBC128Kernel = -1;
                uploadBC64Kernel = -1;
                uploadPixels32Kernel = -1;
                return false;
            }

            EnsureShaderCached(shader);
            if (!s_HasUploadKernels)
            {
                uploadBC128Kernel = -1;
                uploadBC64Kernel = -1;
                uploadPixels32Kernel = -1;
                return false;
            }

            uploadBC128Kernel = s_UploadBC128Kernel;
            uploadBC64Kernel = s_UploadBC64Kernel;
            uploadPixels32Kernel = s_UploadPixels32Kernel;
            return true;
        }

        private static void ResolveShader(
            out ComputeShader shader,
            out int bc7Kernel,
            out int bc5Kernel,
            out int bc4Kernel)
        {
            shader = PipelineResourceManager
                .Get<VividRPCoreResources>()
                ?.VirtualTextureBlockCompressCompute;
            if (shader == null)
                throw new InvalidOperationException("[VividRP] VT GPU block compressor resource is missing.");

            EnsureShaderCached(shader);
            if (s_BC7Kernel < 0 || s_BC5Kernel < 0 || s_BC4Kernel < 0)
            {
                throw new InvalidOperationException(
                    "[VividRP] VT GPU block compressor is missing a BC7, BC5, or BC4 kernel.");
            }

            bc7Kernel = s_BC7Kernel;
            bc5Kernel = s_BC5Kernel;
            bc4Kernel = s_BC4Kernel;
        }

        private static void EnsureShaderCached(ComputeShader shader)
        {
            if (ReferenceEquals(s_Shader, shader))
                return;

            s_Shader = shader;
            s_BC7Kernel = shader.HasKernel("EncodeBC7") ? shader.FindKernel("EncodeBC7") : -1;
            s_BC5Kernel = shader.HasKernel("EncodeBC5") ? shader.FindKernel("EncodeBC5") : -1;
            s_BC4Kernel = shader.HasKernel("EncodeBC4") ? shader.FindKernel("EncodeBC4") : -1;
            s_UploadBC128Kernel = shader.HasKernel("UploadEncodedBC128") ? shader.FindKernel("UploadEncodedBC128") : -1;
            s_UploadBC64Kernel = shader.HasKernel("UploadEncodedBC64") ? shader.FindKernel("UploadEncodedBC64") : -1;
            s_UploadPixels32Kernel = shader.HasKernel("UploadPixels32") ? shader.FindKernel("UploadPixels32") : -1;
            s_HasUploadKernels = s_UploadBC128Kernel >= 0
                && s_UploadBC64Kernel >= 0
                && s_UploadPixels32Kernel >= 0;
        }
    }
}
