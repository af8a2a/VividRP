using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    internal static class VirtualTextureFeedbackBindingUtility
    {
        internal const int MaxFeedbackTileShift = 15;
        internal const int RequestsUavSlot = 5;
        internal const int CounterUavSlot = 6;
        internal const int HashUavSlot = 7;

        internal static int ResolveFeedbackTileShift(int feedbackSampleRate)
        {
            int sampleRate = Mathf.Max(1, feedbackSampleRate);
            int shift = 0;
            int tileArea = 1;

            while (tileArea < sampleRate && shift < MaxFeedbackTileShift)
            {
                shift += 1;
                tileArea = 1 << (shift * 2);
            }

            return shift;
        }

        internal static int ResolveFeedbackSampleArea(int feedbackSampleRate)
        {
            int shift = ResolveFeedbackTileShift(feedbackSampleRate);
            return 1 << (shift * 2);
        }

        internal static Vector4 BuildFeedbackViewParams(int feedbackSampleRate, int frameIndex)
        {
            int shift = ResolveFeedbackTileShift(feedbackSampleRate);
            int tileSize = 1 << shift;
            int tileArea = tileSize * tileSize;
            int jitterOffset = tileArea > 1 ? PositiveModulo(frameIndex, tileArea) : 0;

            return new Vector4(tileSize - 1, shift, jitterOffset, 1);
        }

        internal static void BindSpaceGlobals(
            CommandBuffer cmd,
            in VirtualTextureSpaceBinding binding,
            float[] spaceParams,
            float[] mipOffsets,
            Vector4[] layerFallbacks,
            int frameIndex,
            int feedbackSampleRate,
            float adaptiveMipBias,
            VirtualTextureDebugMode debugMode)
        {
            if (cmd == null)
                return;

            ClearArray(spaceParams);
            ClearArray(mipOffsets);
            ClearArray(layerFallbacks);

            binding.ShaderParams.CopyTo(spaceParams);
            CopyMipOffsets(binding.MipOffsets, mipOffsets);
            CopyLayerFallbacks(binding.LayerFallbacks, layerFallbacks);

            cmd.SetGlobalBuffer(VirtualTextureShaderIDs._VTPageTable, binding.PageTableBuffer);
            BindPhysicalCaches(cmd, binding);
            cmd.SetGlobalFloatArray(VirtualTextureShaderIDs._VTSpaceParams, spaceParams);
            cmd.SetGlobalFloatArray(VirtualTextureShaderIDs._VTMipOffsets, mipOffsets);
            cmd.SetGlobalVectorArray(VirtualTextureShaderIDs._VTLayerFallbacks, layerFallbacks);
            cmd.SetGlobalInt(VirtualTextureShaderIDs._VTFeedbackEnabled, binding.HasFeedback ? 1 : 0);
            binding.RegisterFeedbackSampling(frameIndex, feedbackSampleRate);
            cmd.SetGlobalVector(
                VirtualTextureShaderIDs._VTFeedbackViewParams,
                BuildFeedbackViewParams(feedbackSampleRate, frameIndex));
            cmd.SetGlobalInt(VirtualTextureShaderIDs._VTFeedbackFrameIndex, frameIndex);
            cmd.SetGlobalInt(
                VirtualTextureShaderIDs._VTFeedbackSampleRate,
                ResolveFeedbackSampleArea(feedbackSampleRate));
            cmd.SetGlobalInt(
                VirtualTextureShaderIDs._VTFeedbackRequestCapacity,
                binding.HasFeedback ? binding.FeedbackRequestCapacity : 0);
            cmd.SetGlobalInt(
                VirtualTextureShaderIDs._VTFeedbackResidentHashCapacity,
                binding.HasFeedback ? binding.FeedbackResidentHashCapacity : 0);
            cmd.SetGlobalFloat(
                VirtualTextureShaderIDs._VTAdaptiveMipBias,
                VirtualTextureSystem.ResolveAdaptiveMipBias(
                    binding.SpaceId,
                    adaptiveMipBias));
            cmd.SetGlobalInt(VirtualTextureShaderIDs._VTDebugMode, (int)debugMode);
        }

        internal static void BindReadOnlySpaceGlobals(
            CommandBuffer cmd,
            in VirtualTextureSpaceBinding binding,
            float[] spaceParams,
            float[] mipOffsets,
            Vector4[] layerFallbacks,
            int frameIndex,
            float adaptiveMipBias)
        {
            if (cmd == null)
                return;

            ClearArray(spaceParams);
            ClearArray(mipOffsets);
            ClearArray(layerFallbacks);

            binding.ShaderParams.CopyTo(spaceParams);
            CopyMipOffsets(binding.MipOffsets, mipOffsets);
            CopyLayerFallbacks(binding.LayerFallbacks, layerFallbacks);

            cmd.SetGlobalBuffer(VirtualTextureShaderIDs._VTPageTable, binding.PageTableBuffer);
            BindPhysicalCaches(cmd, binding);
            cmd.SetGlobalFloatArray(VirtualTextureShaderIDs._VTSpaceParams, spaceParams);
            cmd.SetGlobalFloatArray(VirtualTextureShaderIDs._VTMipOffsets, mipOffsets);
            cmd.SetGlobalVectorArray(VirtualTextureShaderIDs._VTLayerFallbacks, layerFallbacks);
            cmd.SetGlobalInt(VirtualTextureShaderIDs._VTFeedbackEnabled, 0);
            cmd.SetGlobalVector(VirtualTextureShaderIDs._VTFeedbackViewParams, Vector4.zero);
            cmd.SetGlobalInt(VirtualTextureShaderIDs._VTFeedbackFrameIndex, frameIndex);
            cmd.SetGlobalInt(VirtualTextureShaderIDs._VTFeedbackSampleRate, 1);
            cmd.SetGlobalInt(VirtualTextureShaderIDs._VTFeedbackRequestCapacity, 0);
            cmd.SetGlobalInt(VirtualTextureShaderIDs._VTFeedbackResidentHashCapacity, 0);
            cmd.SetGlobalFloat(
                VirtualTextureShaderIDs._VTAdaptiveMipBias,
                VirtualTextureSystem.ResolveAdaptiveMipBias(
                    binding.SpaceId,
                    adaptiveMipBias));
            cmd.SetGlobalInt(VirtualTextureShaderIDs._VTDebugMode, (int)VirtualTextureDebugMode.None);
        }

        internal static bool BindReadOnlySpaceToCompute(
            CommandBuffer cmd,
            ComputeShader computeShader,
            int kernelIndex,
            in VirtualTextureSpaceBinding binding,
            float[] spaceParams,
            float[] mipOffsets,
            Vector4[] layerFallbacks,
            int frameIndex,
            float adaptiveMipBias)
        {
            if (cmd == null || computeShader == null || kernelIndex < 0 || !binding.IsValid)
                return false;

            ClearArray(spaceParams);
            ClearArray(mipOffsets);
            ClearArray(layerFallbacks);

            binding.ShaderParams.CopyTo(spaceParams);
            CopyMipOffsets(binding.MipOffsets, mipOffsets);
            CopyLayerFallbacks(binding.LayerFallbacks, layerFallbacks);

            cmd.SetComputeBufferParam(
                computeShader,
                kernelIndex,
                VirtualTextureShaderIDs._VTPageTable,
                binding.PageTableBuffer);
            BindPhysicalCachesToCompute(cmd, computeShader, kernelIndex, binding);
            // HLSL `float _VTSpaceParams[N]` / `float _VTMipOffsets[M]` place each element in
            // its own 16-byte cbuffer slot (.x). Unity's CommandBuffer.SetComputeFloatParams
            // packs 4 floats per float4 slot, which shifts every element after index 0;
            // upload via Vector4[] + SetComputeVectorArrayParam to match HLSL array layout.
            PackFloatArrayToVectors(spaceParams, ref s_SpaceParamsVectors);
            PackFloatArrayToVectors(mipOffsets, ref s_MipOffsetsVectors);
            cmd.SetComputeVectorArrayParam(computeShader, VirtualTextureShaderIDs._VTSpaceParams, s_SpaceParamsVectors);
            cmd.SetComputeVectorArrayParam(computeShader, VirtualTextureShaderIDs._VTMipOffsets, s_MipOffsetsVectors);
            cmd.SetComputeVectorArrayParam(computeShader, VirtualTextureShaderIDs._VTLayerFallbacks, layerFallbacks);
            cmd.SetComputeIntParam(computeShader, VirtualTextureShaderIDs._VTFeedbackEnabled, 0);
            cmd.SetComputeVectorParam(computeShader, VirtualTextureShaderIDs._VTFeedbackViewParams, Vector4.zero);
            cmd.SetComputeIntParam(computeShader, VirtualTextureShaderIDs._VTFeedbackFrameIndex, frameIndex);
            cmd.SetComputeIntParam(computeShader, VirtualTextureShaderIDs._VTFeedbackSampleRate, 1);
            cmd.SetComputeIntParam(computeShader, VirtualTextureShaderIDs._VTFeedbackRequestCapacity, 0);
            cmd.SetComputeIntParam(computeShader, VirtualTextureShaderIDs._VTFeedbackResidentHashCapacity, 0);
            cmd.SetComputeFloatParam(
                computeShader,
                VirtualTextureShaderIDs._VTAdaptiveMipBias,
                VirtualTextureSystem.ResolveAdaptiveMipBias(
                    binding.SpaceId,
                    adaptiveMipBias));
            cmd.SetComputeIntParam(
                computeShader,
                VirtualTextureShaderIDs._VTDebugMode,
                (int)VirtualTextureDebugMode.None);
            return true;
        }

        internal static bool BindFeedbackTargets(CommandBuffer cmd, in VirtualTextureSpaceBinding binding)
        {
            if (cmd == null || !binding.HasFeedback)
                return false;

            cmd.SetRandomWriteTarget(
                RequestsUavSlot,
                binding.FeedbackRequests,
                preserveCounterValue: false);
            cmd.SetRandomWriteTarget(
                CounterUavSlot,
                binding.FeedbackCounter,
                preserveCounterValue: true);
            cmd.SetRandomWriteTarget(
                HashUavSlot,
                binding.FeedbackResidentHash,
                preserveCounterValue: true);
            return true;
        }

        private static ComputeBuffer s_DummyFeedbackRequests;
        private static ComputeBuffer s_DummyFeedbackCounter;
        private static ComputeBuffer s_DummyFeedbackHash;
        private static bool s_DummyCleanupRegistered;
        private static readonly Vector4[] s_PhysicalCacheParams = new Vector4[4];
        private static Vector4[] s_SpaceParamsVectors = new Vector4[VirtualTextureSpaceShaderParams.IntCount];
        private static Vector4[] s_MipOffsetsVectors = new Vector4[VirtualTextureFeedbackProcessor.MaxMipCount];

        private static void PackFloatArrayToVectors(float[] source, ref Vector4[] destination)
        {
            if (source == null)
            {
                if (destination != null)
                    Array.Clear(destination, 0, destination.Length);
                return;
            }

            if (destination == null || destination.Length != source.Length)
                destination = new Vector4[source.Length];

            for (int i = 0; i < source.Length; i++)
                destination[i] = new Vector4(source[i], 0.0f, 0.0f, 0.0f);
        }

        private static void ReleaseDummyFeedbackBuffers()
        {
            s_DummyFeedbackRequests?.Release();
            s_DummyFeedbackRequests = null;
            s_DummyFeedbackCounter?.Release();
            s_DummyFeedbackCounter = null;
            s_DummyFeedbackHash?.Release();
            s_DummyFeedbackHash = null;
        }

        private static void EnsureDummyFeedbackBuffers()
        {
            if (!s_DummyCleanupRegistered)
            {
                s_DummyCleanupRegistered = true;
                AppDomain.CurrentDomain.DomainUnload += (_, _) => ReleaseDummyFeedbackBuffers();
            }
            if (s_DummyFeedbackRequests == null || !s_DummyFeedbackRequests.IsValid())
                s_DummyFeedbackRequests = new ComputeBuffer(1, sizeof(uint) * 4, ComputeBufferType.Structured);
            if (s_DummyFeedbackCounter == null || !s_DummyFeedbackCounter.IsValid())
                s_DummyFeedbackCounter = new ComputeBuffer(1, sizeof(uint), ComputeBufferType.Structured);
            if (s_DummyFeedbackHash == null || !s_DummyFeedbackHash.IsValid())
                s_DummyFeedbackHash = new ComputeBuffer(1, sizeof(uint), ComputeBufferType.Structured);
        }

        internal static bool BindFeedbackComputeTargets(
            CommandBuffer cmd,
            ComputeShader computeShader,
            int kernelIndex,
            in VirtualTextureSpaceBinding binding)
        {
            if (cmd == null || computeShader == null || kernelIndex < 0)
                return false;

            if (!binding.HasFeedback)
            {
                // Compute shaders compiled with VIVID_GPU_DRIVEN_TEXTURE_BACKEND_VIRTUAL_TEXTURE
                // still declare the feedback RWStructuredBuffers even when _VTFeedbackEnabled == 0.
                // Bind 1-element dummy UAVs so Unity/D3D12 never drops the dispatch.
                EnsureDummyFeedbackBuffers();
                cmd.SetComputeBufferParam(computeShader, kernelIndex, VirtualTextureShaderIDs._VTFeedbackRequests, s_DummyFeedbackRequests);
                cmd.SetComputeBufferParam(computeShader, kernelIndex, VirtualTextureShaderIDs._VTFeedbackCounter, s_DummyFeedbackCounter);
                cmd.SetComputeBufferParam(computeShader, kernelIndex, VirtualTextureShaderIDs._VTFeedbackResidentHash, s_DummyFeedbackHash);
                return false;
            }

            cmd.SetComputeBufferParam(
                computeShader,
                kernelIndex,
                VirtualTextureShaderIDs._VTFeedbackRequests,
                binding.FeedbackRequests);
            cmd.SetComputeBufferParam(
                computeShader,
                kernelIndex,
                VirtualTextureShaderIDs._VTFeedbackCounter,
                binding.FeedbackCounter);
            cmd.SetComputeBufferParam(
                computeShader,
                kernelIndex,
                VirtualTextureShaderIDs._VTFeedbackResidentHash,
                binding.FeedbackResidentHash);
            return true;
        }

        private static void CopyMipOffsets(int[] source, float[] destination)
        {
            if (source == null || destination == null)
                return;

            int length = Mathf.Min(source.Length, destination.Length);
            for (int index = 0; index < length; index++)
                destination[index] = source[index];
        }

        private static void CopyLayerFallbacks(Vector4[] source, Vector4[] destination)
        {
            if (source == null || destination == null)
                return;

            int length = Mathf.Min(source.Length, destination.Length);
            Array.Copy(source, destination, length);
        }

        private static void ClearArray(float[] values)
        {
            if (values != null)
                Array.Clear(values, 0, values.Length);
        }

        private static void ClearArray(Vector4[] values)
        {
            if (values != null)
                Array.Clear(values, 0, values.Length);
        }

        private static void PopulatePhysicalCacheParams(in VirtualTextureSpaceBinding binding, Vector4[] outputParams)
        {
            Texture2D fallback = binding.PhysicalCache;
            var physicalCaches = binding.PhysicalCaches;
            int physicalPageSize = Mathf.Max(binding.ShaderParams.PhysicalPageSize, 1);
            for (int physicalGroup = 0; physicalGroup < outputParams.Length; physicalGroup++)
            {
                Texture2D cache = physicalCaches != null && physicalGroup < physicalCaches.Count
                    ? physicalCaches[physicalGroup]
                    : null;
                Texture2D resolved = cache != null ? cache : fallback;
                if (resolved != null && resolved.width > 0 && resolved.height > 0)
                {
                    int tileCountX = Mathf.Max(resolved.width / physicalPageSize, 1);
                    outputParams[physicalGroup] = new Vector4(
                        1.0f / resolved.width,
                        1.0f / resolved.height,
                        tileCountX,
                        1.0f / tileCountX);
                }
                else
                {
                    outputParams[physicalGroup] = Vector4.zero;
                }
            }
        }

        private static void BindPhysicalCaches(CommandBuffer cmd, in VirtualTextureSpaceBinding binding)
        {
            Texture2D fallback = binding.PhysicalCache;
            var physicalCaches = binding.PhysicalCaches;
            int[] shaderIds = VirtualTextureShaderIDs.PhysicalCaches;
            for (int physicalGroup = 0; physicalGroup < shaderIds.Length; physicalGroup++)
            {
                Texture2D cache = physicalCaches != null && physicalGroup < physicalCaches.Count
                    ? physicalCaches[physicalGroup]
                    : null;
                cmd.SetGlobalTexture(shaderIds[physicalGroup], cache != null ? cache : fallback);
            }
            PopulatePhysicalCacheParams(in binding, s_PhysicalCacheParams);
            cmd.SetGlobalVectorArray(VirtualTextureShaderIDs._VTPhysicalCacheParams, s_PhysicalCacheParams);
        }

        private static void BindPhysicalCachesToCompute(
            CommandBuffer cmd,
            ComputeShader computeShader,
            int kernelIndex,
            in VirtualTextureSpaceBinding binding)
        {
            Texture2D fallback = binding.PhysicalCache;
            var physicalCaches = binding.PhysicalCaches;
            int[] shaderIds = VirtualTextureShaderIDs.PhysicalCaches;
            for (int physicalGroup = 0; physicalGroup < shaderIds.Length; physicalGroup++)
            {
                Texture2D cache = physicalCaches != null && physicalGroup < physicalCaches.Count
                    ? physicalCaches[physicalGroup]
                    : null;
                cmd.SetComputeTextureParam(
                    computeShader,
                    kernelIndex,
                    shaderIds[physicalGroup],
                    cache != null ? cache : fallback);
            }
            PopulatePhysicalCacheParams(in binding, s_PhysicalCacheParams);
            cmd.SetComputeVectorArrayParam(
                computeShader,
                VirtualTextureShaderIDs._VTPhysicalCacheParams,
                s_PhysicalCacheParams);
        }

        private static int PositiveModulo(int value, int divisor)
        {
            if (divisor <= 0)
                return 0;

            int result = value % divisor;
            return result < 0 ? result + divisor : result;
        }
    }
}
