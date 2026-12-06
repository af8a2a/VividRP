using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    internal sealed class SkyAmbientProbeConvolution
    {
        private enum AmbientProbeConvolutionRebuildReason
        {
            None,
            MissingBuffer,
            SkyChanged,
            FrameRefresh
        }

        private const string DiffuseVolumetricKernelName = "AmbientProbeConvolutionDiffuseVolumetric";
        private const int AmbientProbeCoefficientCount = 27;
        private const int AmbientProbeCoefficientStride = sizeof(float);
        private const int AmbientProbeScratchStride = sizeof(uint);
        private const int AmbientProbePackedCoefficientCount = 7;
        private const int AmbientProbePackedCoefficientStride = sizeof(float) * 4;

        private static readonly int AmbientProbeInputCubemapId = Shader.PropertyToID("_AmbientProbeInputCubemap");
        private static readonly int AmbientProbeOutputBufferId = Shader.PropertyToID("_AmbientProbeOutputBuffer");
        private static readonly int DiffuseAmbientProbeOutputBufferId = Shader.PropertyToID("_DiffuseAmbientProbeOutputBuffer");
        private static readonly int VolumetricAmbientProbeOutputBufferId = Shader.PropertyToID("_VolumetricAmbientProbeOutputBuffer");
        private static readonly int VolumetricAmbientProbeBufferId = Shader.PropertyToID("_VolumetricAmbientProbeBuffer");
        private static readonly int FogParametersId = Shader.PropertyToID("_FogParameters");
        private static readonly int AmbientProbeInputScaleId = Shader.PropertyToID("_AmbientProbeInputScale");
        private static readonly int ScratchBufferId = Shader.PropertyToID("_ScratchBuffer");
        private static readonly int VividAmbientProbeDataId = Shader.PropertyToID("_VividAmbientProbeData");
        private static readonly int VividEnvAmbientProbeBufferId = Shader.PropertyToID("_VividEnvAmbientProbeBuffer");
        private static readonly ProfilingSampler s_ConvolutionMissingBufferSampler = new("SkyAmbientProbeConvolution.Convolve (MissingBuffer)");
        private static readonly ProfilingSampler s_ConvolutionSkyChangedSampler = new("SkyAmbientProbeConvolution.Convolve (SkyChanged)");
        private static readonly ProfilingSampler s_ConvolutionFrameRefreshSampler = new("SkyAmbientProbeConvolution.Convolve (FrameRefresh)");
        private static readonly Vector4[] s_DefaultAmbientProbeData =
        {
            Vector4.zero,
            Vector4.zero,
            Vector4.zero,
            Vector4.zero,
            Vector4.zero,
            Vector4.zero,
            new Vector4(0.0f, 0.0f, 0.0f, 1.0f)
        };

        private ComputeShader m_ComputeShader;
        private int m_Kernel = -1;
        private GraphicsBuffer m_AmbientProbeBuffer;
        private GraphicsBuffer m_VolumetricAmbientProbeBuffer;
        private GraphicsBuffer m_AmbientProbeCoefficientBuffer;
        private GraphicsBuffer m_AmbientProbeScratchBuffer;
        private GraphicsBuffer m_DefaultAmbientProbeBuffer;
        private GraphicsBuffer m_DefaultVolumetricAmbientProbeBuffer;
        private bool m_HasConvolvedSkyHash;
        private int m_ConvolvedSkyHash;

        internal bool IsSupported =>
            m_ComputeShader != null
            && m_Kernel >= 0
            && SystemInfo.supportsComputeShaders;

        internal void Build(VividRPCoreResources resources)
        {
            Cleanup();

            m_ComputeShader = resources?.SkyAmbientProbeConvolutionCompute;
            m_Kernel = m_ComputeShader != null && m_ComputeShader.HasKernel(DiffuseVolumetricKernelName)
                ? m_ComputeShader.FindKernel(DiffuseVolumetricKernelName)
                : -1;
            EnsureDefaultAmbientProbeBuffer();
        }

        internal void Cleanup()
        {
            m_AmbientProbeBuffer?.Release();
            m_AmbientProbeBuffer = null;
            m_VolumetricAmbientProbeBuffer?.Release();
            m_VolumetricAmbientProbeBuffer = null;
            m_AmbientProbeCoefficientBuffer?.Release();
            m_AmbientProbeCoefficientBuffer = null;
            m_AmbientProbeScratchBuffer?.Release();
            m_AmbientProbeScratchBuffer = null;
            m_DefaultAmbientProbeBuffer?.Release();
            m_DefaultAmbientProbeBuffer = null;
            m_DefaultVolumetricAmbientProbeBuffer?.Release();
            m_DefaultVolumetricAmbientProbeBuffer = null;
            m_ComputeShader = null;
            m_Kernel = -1;
            m_HasConvolvedSkyHash = false;
            m_ConvolvedSkyHash = 0;
        }

        internal void RequestUpdate(
            CommandBuffer cmd,
            Texture sourceCubemap,
            int skyHash,
            Vector4 fogParameters,
            bool forceRebuild = false,
            Vector4 inputScale = default)
        {
            if (!IsSupported || cmd == null || sourceCubemap == null)
                return;

            var rebuildReason = ResolveRebuildReason(skyHash);
            if (forceRebuild && rebuildReason == AmbientProbeConvolutionRebuildReason.None)
                rebuildReason = AmbientProbeConvolutionRebuildReason.FrameRefresh;
            if (rebuildReason == AmbientProbeConvolutionRebuildReason.None)
                return;

            EnsureAmbientProbeBuffers();
            var effectiveInputScale = inputScale.w > 0.0f ? inputScale : Vector4.one;

            using (new ProfilingScope(cmd, GetConvolutionSampler(rebuildReason)))
            {
                cmd.SetComputeTextureParam(m_ComputeShader, m_Kernel, AmbientProbeInputCubemapId, sourceCubemap);
                cmd.SetComputeVectorParam(m_ComputeShader, AmbientProbeInputScaleId, effectiveInputScale);
                cmd.SetComputeBufferParam(m_ComputeShader, m_Kernel, AmbientProbeOutputBufferId, m_AmbientProbeCoefficientBuffer);
                cmd.SetComputeBufferParam(m_ComputeShader, m_Kernel, DiffuseAmbientProbeOutputBufferId, m_AmbientProbeBuffer);
                cmd.SetComputeBufferParam(m_ComputeShader, m_Kernel, VolumetricAmbientProbeOutputBufferId, m_VolumetricAmbientProbeBuffer);
                cmd.SetComputeBufferParam(m_ComputeShader, m_Kernel, ScratchBufferId, m_AmbientProbeScratchBuffer);
                cmd.SetComputeVectorParam(m_ComputeShader, FogParametersId, fogParameters);

                Hammersley.BindConstants(cmd, m_ComputeShader);
                cmd.DispatchCompute(m_ComputeShader, m_Kernel, 1, 1, 1);
            }

            m_HasConvolvedSkyHash = true;
            m_ConvolvedSkyHash = skyHash;
        }

        internal void BindGlobalBuffer(CommandBuffer cmd, bool useDefault = false)
        {
            if (cmd == null)
                return;

            EnsureDefaultAmbientProbeBuffer();
            var activeBuffer = useDefault || m_AmbientProbeBuffer == null ? m_DefaultAmbientProbeBuffer : m_AmbientProbeBuffer;
            var activeVolumetricBuffer = useDefault || m_VolumetricAmbientProbeBuffer == null
                ? m_DefaultVolumetricAmbientProbeBuffer
                : m_VolumetricAmbientProbeBuffer;
            cmd.SetGlobalBuffer(VividAmbientProbeDataId, activeBuffer);
            cmd.SetGlobalBuffer(VividEnvAmbientProbeBufferId, activeBuffer);
            cmd.SetGlobalBuffer(VolumetricAmbientProbeBufferId, activeVolumetricBuffer);
        }

        private bool HasValidBuffers()
        {
            return m_AmbientProbeBuffer != null
                && m_VolumetricAmbientProbeBuffer != null
                && m_AmbientProbeCoefficientBuffer != null
                && m_AmbientProbeScratchBuffer != null;
        }

        private void EnsureAmbientProbeBuffers()
        {
            m_AmbientProbeBuffer ??= new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                AmbientProbePackedCoefficientCount,
                AmbientProbePackedCoefficientStride);

            m_VolumetricAmbientProbeBuffer ??= new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                AmbientProbePackedCoefficientCount,
                AmbientProbePackedCoefficientStride);

            m_AmbientProbeCoefficientBuffer ??= new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                AmbientProbeCoefficientCount,
                AmbientProbeCoefficientStride);

            m_AmbientProbeScratchBuffer ??= new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                AmbientProbeCoefficientCount,
                AmbientProbeScratchStride);
        }

        private void EnsureDefaultAmbientProbeBuffer()
        {
            if (m_DefaultAmbientProbeBuffer == null)
            {
                m_DefaultAmbientProbeBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    AmbientProbePackedCoefficientCount,
                    AmbientProbePackedCoefficientStride);
                m_DefaultAmbientProbeBuffer.SetData(s_DefaultAmbientProbeData);
            }

            if (m_DefaultVolumetricAmbientProbeBuffer == null)
            {
                m_DefaultVolumetricAmbientProbeBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    AmbientProbePackedCoefficientCount,
                    AmbientProbePackedCoefficientStride);
                m_DefaultVolumetricAmbientProbeBuffer.SetData(s_DefaultAmbientProbeData);
            }
        }

        private AmbientProbeConvolutionRebuildReason ResolveRebuildReason(int skyHash)
        {
            if (!HasValidBuffers())
                return AmbientProbeConvolutionRebuildReason.MissingBuffer;

            return m_HasConvolvedSkyHash && m_ConvolvedSkyHash == skyHash
                ? AmbientProbeConvolutionRebuildReason.None
                : AmbientProbeConvolutionRebuildReason.SkyChanged;
        }

        private static ProfilingSampler GetConvolutionSampler(AmbientProbeConvolutionRebuildReason reason)
        {
            return reason switch
            {
                AmbientProbeConvolutionRebuildReason.SkyChanged => s_ConvolutionSkyChangedSampler,
                AmbientProbeConvolutionRebuildReason.FrameRefresh => s_ConvolutionFrameRefreshSampler,
                _ => s_ConvolutionMissingBufferSampler,
            };
        }
    }
}
