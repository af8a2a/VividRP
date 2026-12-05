using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.Lighting
{
    /// <summary>
    /// Persistent GPU buffer set for VividLightScene:
    /// - _VividLocalLightCullData    (64 B / slot, World-Space)
    /// - _VividLocalLightShadingData (128 B / slot, World-Space)
    /// Uses 3-buffered staging + PrimitiveSceneScatterUpload (Scatter64 & Scatter128) for dirty-only Zone A updates
    /// (0 B uploaded on steady-state frames) and contiguous single-range SetData for Zone B dynamic lights.
    /// </summary>
    internal sealed class VividLightSceneBufferSet : IDisposable
    {
        private const int StagingBufferCount = 3;
        private const int RawBufferStride = sizeof(uint);
        private const int ScatterThreadGroupSize = 64;
        private const int MaxThreadGroupsPerDispatch = 65535;
        private const int MaxScatterUpdatesPerDispatch = ScatterThreadGroupSize * MaxThreadGroupsPerDispatch;

        private static readonly ProfilerMarker s_UploadMarker = new("VividRP.LightScene.GpuUpload");

        private static readonly int s_ScatterSourceId = Shader.PropertyToID("_VividPrimitiveScatterSource");
        private static readonly int s_ScatterDstIndicesId = Shader.PropertyToID("_VividPrimitiveScatterDstIndices");
        private static readonly int s_ScatterSourceByteOffsetId = Shader.PropertyToID("_VividPrimitiveScatterSourceByteOffset");
        private static readonly int s_ScatterIndexBaseId = Shader.PropertyToID("_VividPrimitiveScatterIndexBase");
        private static readonly int s_ScatterCountId = Shader.PropertyToID("_VividPrimitiveScatterCount");
        private static readonly int s_ScatterDst64Id = Shader.PropertyToID("_VividPrimitiveScatterDst64");
        private static readonly int s_ScatterDst128Id = Shader.PropertyToID("_VividPrimitiveScatterDst128");

        internal static readonly int LocalLightCullDataId = Shader.PropertyToID("_VividLocalLightCullData");
        internal static readonly int LocalLightShadingDataId = Shader.PropertyToID("_VividLocalLightShadingData");
        internal static readonly int LocalLightTotalCapacityId = Shader.PropertyToID("_VividLocalLightTotalCapacity");
        internal static readonly int LocalLightDynamicBaseSlotId = Shader.PropertyToID("_VividLocalLightDynamicBaseSlot");

        private readonly GraphicsBuffer[] m_StagingDataBuffers = new GraphicsBuffer[StagingBufferCount];
        private readonly GraphicsBuffer[] m_StagingIndexBuffers = new GraphicsBuffer[StagingBufferCount];

        private GraphicsBuffer m_LocalLightCullBuffer;
        private GraphicsBuffer m_LocalLightShadingBuffer;
        private CommandBuffer m_ImmediateCommandBuffer;
        private ComputeShader m_ScatterShader;
        private int m_ScatterKernel64 = -1;
        private int m_ScatterKernel128 = -1;
        private int m_StagingBufferIndex = -1;
        private bool m_BuffersInitialized;
        private bool m_LastUploadUsedComputeScatter;
        private bool m_IsDisposed;

#if UNITY_INCLUDE_TESTS
        internal bool ForceFallbackUploadForTests { get; set; }
#endif

        public GraphicsBuffer LocalLightCullBuffer => m_LocalLightCullBuffer;
        public GraphicsBuffer LocalLightShadingBuffer => m_LocalLightShadingBuffer;
        public bool LastUploadUsedComputeScatter => m_LastUploadUsedComputeScatter;

        public bool HasPendingUploads(VividLightScene scene)
        {
            ThrowIfDisposed();
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));

            if (!m_BuffersInitialized
                || m_LocalLightCullBuffer == null || !m_LocalLightCullBuffer.IsValid() || m_LocalLightCullBuffer.count < scene.TotalCapacity
                || m_LocalLightShadingBuffer == null || !m_LocalLightShadingBuffer.IsValid() || m_LocalLightShadingBuffer.count < scene.TotalCapacity)
            {
                return true;
            }

            return scene.ForceFullPersistentUpload
                || scene.DirtyPersistentSlotCount > 0
                || scene.DynamicZoneDirty;
        }

        public void UploadIfNeeded(VividLightScene scene, CommandBuffer cmd = null)
        {
            if (HasPendingUploads(scene))
                Upload(scene, cmd);
            else
                scene.SetLastUploadStats(0, 0L, false);
        }

        public unsafe void Upload(VividLightScene scene, CommandBuffer cmd = null)
        {
            ThrowIfDisposed();
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));

            using (s_UploadMarker.Auto())
            {
                bool buffersRecreated = EnsurePersistentBuffers(scene.TotalCapacity);
                int uploadRangeCount = 0;
                long uploadByteCount = 0L;
                m_LastUploadUsedComputeScatter = false;

                bool forceFullPersistent = buffersRecreated || scene.ForceFullPersistentUpload;
                int dirtyCount = scene.DirtyPersistentSlotCount;

                // 1. Zone A: Persistent local lights
                if (forceFullPersistent)
                {
                    int uploadCount = scene.HighestActivePersistentSlot >= 0
                        ? scene.HighestActivePersistentSlot + 1
                        : 1;
                    uploadCount = Mathf.Min(uploadCount, scene.PersistentCapacity);
                    m_LocalLightCullBuffer.SetData(scene.CullGpuMirror, 0, 0, uploadCount);
                    m_LocalLightShadingBuffer.SetData(scene.ShadingGpuMirror, 0, 0, uploadCount);
                    uploadRangeCount += 2;
                    uploadByteCount += (long) uploadCount * (VividLocalLightCullGpuData.Stride + VividLocalLightShadingGpuData.Stride);
                }
                else if (dirtyCount > 0)
                {
                    bool preferScatter = dirtyCount <= (scene.PersistentCapacity >> 2);
                    if (preferScatter && TryUploadDirtySlotsWithScatter(scene, cmd, dirtyCount, ref uploadRangeCount, ref uploadByteCount))
                    {
                        m_LastUploadUsedComputeScatter = true;
                    }
                    else
                    {
                        int uploadCount = scene.HighestActivePersistentSlot >= 0
                            ? scene.HighestActivePersistentSlot + 1
                            : 1;
                        uploadCount = Mathf.Min(uploadCount, scene.PersistentCapacity);
                        m_LocalLightCullBuffer.SetData(scene.CullGpuMirror, 0, 0, uploadCount);
                        m_LocalLightShadingBuffer.SetData(scene.ShadingGpuMirror, 0, 0, uploadCount);
                        uploadRangeCount += 2;
                        uploadByteCount += (long) uploadCount * (VividLocalLightCullGpuData.Stride + VividLocalLightShadingGpuData.Stride);
                    }
                }

                // 2. Zone B: Dynamic / transient local lights
                int activeDynamicCount = scene.ActiveDynamicLocalCount;
                if ((scene.DynamicZoneDirty || buffersRecreated) && activeDynamicCount > 0)
                {
                    int dynamicBase = scene.DynamicBaseSlot;
                    int uploadCount = Mathf.Min(activeDynamicCount, scene.DynamicCapacity);
                    m_LocalLightCullBuffer.SetData(scene.CullGpuMirror, dynamicBase, dynamicBase, uploadCount);
                    m_LocalLightShadingBuffer.SetData(scene.ShadingGpuMirror, dynamicBase, dynamicBase, uploadCount);
                    uploadRangeCount += 2;
                    uploadByteCount += (long) uploadCount * (VividLocalLightCullGpuData.Stride + VividLocalLightShadingGpuData.Stride);
                }

                scene.SetLastUploadStats(uploadRangeCount, uploadByteCount, m_LastUploadUsedComputeScatter);
                scene.ClearDirtyUploadState();
            }
        }

        public void BindGlobals(CommandBuffer cmd, VividLightScene scene)
        {
            ThrowIfDisposed();
            if (cmd == null)
                throw new ArgumentNullException(nameof(cmd));
            if (scene == null)
                throw new ArgumentNullException(nameof(scene));

            EnsurePersistentBuffers(scene.TotalCapacity);
            cmd.SetGlobalBuffer(LocalLightCullDataId, m_LocalLightCullBuffer);
            cmd.SetGlobalBuffer(LocalLightShadingDataId, m_LocalLightShadingBuffer);
            cmd.SetGlobalInt(LocalLightTotalCapacityId, scene.TotalCapacity);
            cmd.SetGlobalInt(LocalLightDynamicBaseSlotId, scene.DynamicBaseSlot);
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            m_LocalLightCullBuffer?.Dispose();
            m_LocalLightCullBuffer = null;
            m_LocalLightShadingBuffer?.Dispose();
            m_LocalLightShadingBuffer = null;

            for (int i = 0; i < StagingBufferCount; i++)
            {
                m_StagingDataBuffers[i]?.Dispose();
                m_StagingDataBuffers[i] = null;
                m_StagingIndexBuffers[i]?.Dispose();
                m_StagingIndexBuffers[i] = null;
            }

            m_ImmediateCommandBuffer?.Release();
            m_ImmediateCommandBuffer = null;

            m_ScatterShader = null;
            m_ScatterKernel64 = -1;
            m_ScatterKernel128 = -1;
            m_StagingBufferIndex = -1;
            m_BuffersInitialized = false;
            m_IsDisposed = true;
        }

        private bool EnsurePersistentBuffers(int requiredTotalCapacity)
        {
            requiredTotalCapacity = Mathf.Max(1, requiredTotalCapacity);
            bool recreated = false;

            if (m_LocalLightCullBuffer == null
                || !m_LocalLightCullBuffer.IsValid()
                || m_LocalLightCullBuffer.count < requiredTotalCapacity)
            {
                m_LocalLightCullBuffer?.Dispose();
                m_LocalLightCullBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    requiredTotalCapacity,
                    VividLocalLightCullGpuData.Stride)
                {
                    name = "VividLightScene_LocalCull",
                };
                recreated = true;
            }

            if (m_LocalLightShadingBuffer == null
                || !m_LocalLightShadingBuffer.IsValid()
                || m_LocalLightShadingBuffer.count < requiredTotalCapacity)
            {
                m_LocalLightShadingBuffer?.Dispose();
                m_LocalLightShadingBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Structured,
                    requiredTotalCapacity,
                    VividLocalLightShadingGpuData.Stride)
                {
                    name = "VividLightScene_LocalShading",
                };
                recreated = true;
            }

            m_BuffersInitialized = true;
            return recreated;
        }

        private unsafe bool TryUploadDirtySlotsWithScatter(
            VividLightScene scene,
            CommandBuffer cmd,
            int dirtyCount,
            ref int uploadRangeCount,
            ref long uploadByteCount)
        {
#if UNITY_INCLUDE_TESTS
            if (ForceFallbackUploadForTests)
                return false;
#endif
            if (!SystemInfo.supportsComputeShaders || !TryResolveScatterShader())
                return false;

            long cullBytes = (long) dirtyCount * VividLocalLightCullGpuData.Stride;
            long shadingBytes = (long) dirtyCount * VividLocalLightShadingGpuData.Stride;
            long totalBytes = cullBytes + shadingBytes;
            if (totalBytes <= 0L || totalBytes > int.MaxValue || (totalBytes & 15L) != 0L)
                return false;

            long maxBufferBytes = SystemInfo.maxGraphicsBufferSize;
            if (maxBufferBytes > 0L && (totalBytes > maxBufferBytes || (long) dirtyCount * sizeof(uint) > maxBufferBytes))
                return false;

            int totalDwords = (int) (totalBytes / RawBufferStride);
            m_StagingBufferIndex = (m_StagingBufferIndex + 1) % StagingBufferCount;
            GraphicsBuffer stagingDataBuffer = EnsureStagingDataBuffer(m_StagingBufferIndex, totalDwords);
            GraphicsBuffer stagingIndexBuffer = EnsureStagingIndexBuffer(m_StagingBufferIndex, dirtyCount);

            NativeArray<int> mappedData = stagingDataBuffer.LockBufferForWrite<int>(0, totalDwords);
            bool indexLocked = false;
            try
            {
                NativeArray<uint> mappedIndices = stagingIndexBuffer.LockBufferForWrite<uint>(0, dirtyCount);
                indexLocked = true;

                byte* dataBase = (byte*) mappedData.GetUnsafePtr();
                byte* cullDstBase = dataBase;
                byte* shadingDstBase = dataBase + cullBytes;
                uint* indexDst = (uint*) mappedIndices.GetUnsafePtr();

                NativeList<int> dirtySlots = scene.DirtyPersistentSlots;
                VividLocalLightCullGpuData* cullSrc = (VividLocalLightCullGpuData*) scene.CullGpuMirror.GetUnsafeReadOnlyPtr();
                VividLocalLightShadingGpuData* shadingSrc = (VividLocalLightShadingGpuData*) scene.ShadingGpuMirror.GetUnsafeReadOnlyPtr();

                for (int i = 0; i < dirtyCount; i++)
                {
                    int slot = dirtySlots[i];
                    indexDst[i] = (uint) slot;
                    UnsafeUtility.MemCpy(
                        cullDstBase + (long) i * VividLocalLightCullGpuData.Stride,
                        cullSrc + slot,
                        VividLocalLightCullGpuData.Stride);
                    UnsafeUtility.MemCpy(
                        shadingDstBase + (long) i * VividLocalLightShadingGpuData.Stride,
                        shadingSrc + slot,
                        VividLocalLightShadingGpuData.Stride);
                }
            }
            finally
            {
                if (indexLocked)
                    stagingIndexBuffer.UnlockBufferAfterWrite<uint>(dirtyCount);
                stagingDataBuffer.UnlockBufferAfterWrite<int>(totalDwords);
            }

            bool executeImmediately = cmd == null;
            CommandBuffer targetCmd = cmd ?? GetOrCreateImmediateCommandBuffer();
            if (executeImmediately)
                targetCmd.Clear();

            DispatchScatterBatch(
                targetCmd,
                m_ScatterKernel64,
                s_ScatterDst64Id,
                m_LocalLightCullBuffer,
                stagingDataBuffer,
                stagingIndexBuffer,
                sourceByteOffset: 0,
                stride: VividLocalLightCullGpuData.Stride,
                count: dirtyCount);

            DispatchScatterBatch(
                targetCmd,
                m_ScatterKernel128,
                s_ScatterDst128Id,
                m_LocalLightShadingBuffer,
                stagingDataBuffer,
                stagingIndexBuffer,
                sourceByteOffset: (int) cullBytes,
                stride: VividLocalLightShadingGpuData.Stride,
                count: dirtyCount);

            if (executeImmediately)
            {
                Graphics.ExecuteCommandBuffer(targetCmd);
                targetCmd.Clear();
            }

            uploadRangeCount += 2;
            uploadByteCount += totalBytes;
            return true;
        }

        private void DispatchScatterBatch(
            CommandBuffer cmd,
            int kernel,
            int destinationId,
            GraphicsBuffer destination,
            GraphicsBuffer stagingDataBuffer,
            GraphicsBuffer stagingIndexBuffer,
            int sourceByteOffset,
            int stride,
            int count)
        {
            cmd.SetComputeBufferParam(m_ScatterShader, kernel, s_ScatterSourceId, stagingDataBuffer);
            cmd.SetComputeBufferParam(m_ScatterShader, kernel, s_ScatterDstIndicesId, stagingIndexBuffer);
            cmd.SetComputeBufferParam(m_ScatterShader, kernel, destinationId, destination);

            int dispatched = 0;
            while (dispatched < count)
            {
                int chunk = Math.Min(MaxScatterUpdatesPerDispatch, count - dispatched);
                cmd.SetComputeIntParam(m_ScatterShader, s_ScatterSourceByteOffsetId, sourceByteOffset + dispatched * stride);
                cmd.SetComputeIntParam(m_ScatterShader, s_ScatterIndexBaseId, dispatched);
                cmd.SetComputeIntParam(m_ScatterShader, s_ScatterCountId, chunk);
                int groups = (chunk + ScatterThreadGroupSize - 1) / ScatterThreadGroupSize;
                cmd.DispatchCompute(m_ScatterShader, kernel, groups, 1, 1);
                dispatched += chunk;
            }
        }

        private bool TryResolveScatterShader()
        {
            ComputeShader resolved = PipelineResourceManager.Get<VividRPCoreResources>()?.PrimitiveSceneScatterUploadCompute;
            if (ReferenceEquals(resolved, m_ScatterShader)
                && m_ScatterKernel64 >= 0
                && m_ScatterKernel128 >= 0)
            {
                return true;
            }

            m_ScatterShader = resolved;
            m_ScatterKernel64 = -1;
            m_ScatterKernel128 = -1;
            if (m_ScatterShader == null)
                return false;

            try
            {
                m_ScatterKernel64 = m_ScatterShader.FindKernel("Scatter64");
                m_ScatterKernel128 = m_ScatterShader.FindKernel("Scatter128");
            }
            catch (ArgumentException)
            {
                m_ScatterShader = null;
                m_ScatterKernel64 = -1;
                m_ScatterKernel128 = -1;
                return false;
            }

            return m_ScatterKernel64 >= 0 && m_ScatterKernel128 >= 0;
        }

        private GraphicsBuffer EnsureStagingDataBuffer(int ringIndex, int requiredDwords)
        {
            int capacity = NextPowerOfTwoOrExact(Math.Max(1, requiredDwords));
            GraphicsBuffer buffer = m_StagingDataBuffers[ringIndex];
            if (buffer != null && buffer.IsValid() && buffer.count >= capacity)
                return buffer;

            buffer?.Dispose();
            buffer = new GraphicsBuffer(
                GraphicsBuffer.Target.Raw,
                GraphicsBuffer.UsageFlags.LockBufferForWrite,
                capacity,
                RawBufferStride)
            {
                name = $"VividLightScene_ScatterStagingData_{ringIndex}",
            };
            m_StagingDataBuffers[ringIndex] = buffer;
            return buffer;
        }

        private GraphicsBuffer EnsureStagingIndexBuffer(int ringIndex, int requiredIndices)
        {
            int capacity = NextPowerOfTwoOrExact(Math.Max(1, requiredIndices));
            GraphicsBuffer buffer = m_StagingIndexBuffers[ringIndex];
            if (buffer != null && buffer.IsValid() && buffer.count >= capacity)
                return buffer;

            buffer?.Dispose();
            buffer = new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                GraphicsBuffer.UsageFlags.LockBufferForWrite,
                capacity,
                sizeof(uint))
            {
                name = $"VividLightScene_ScatterStagingIndices_{ringIndex}",
            };
            m_StagingIndexBuffers[ringIndex] = buffer;
            return buffer;
        }

        private CommandBuffer GetOrCreateImmediateCommandBuffer()
        {
            m_ImmediateCommandBuffer ??= new CommandBuffer { name = "VividLightScene.ScatterUpload" };
            return m_ImmediateCommandBuffer;
        }

        private static int NextPowerOfTwoOrExact(int value)
        {
            if (value <= 1)
                return 1;

            int pot = Mathf.NextPowerOfTwo(value);
            return pot > 0 ? pot : value;
        }

        private void ThrowIfDisposed()
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividLightSceneBufferSet));
        }
    }
}
