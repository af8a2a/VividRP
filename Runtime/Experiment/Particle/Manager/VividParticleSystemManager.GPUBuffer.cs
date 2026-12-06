using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using Unity.Mathematics;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.LowLevel;
using UnityEngine.PlayerLoop;
using UnityEngine.Rendering;
using VividRP.Runtime.ECS;
using VividRP.Runtime.Particle.ECS;
using VividRP.Runtime.Particle.Trail;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

namespace VividRP.Runtime.Particle
{
    public static partial class VividParticleSystemManager
    {
        private unsafe sealed class VividParticleGPUBuffer : IDisposable
        {
            private const int BufferCount = InstanceDataBufferCount;
            private const int MaxThreadGroupsPerDispatch = 65535;
            private const string CopyKernelName = "CopyParticleBufferRanges";

            private static readonly int s_CopySrcBufferId = Shader.PropertyToID("_VividParticleUploadSrc");
            private static readonly int s_CopyDstBufferId = Shader.PropertyToID("_VividParticleUploadDst");
            private static readonly int s_CopyOperationsId = Shader.PropertyToID("_VividParticleUploadOperations");
            private static readonly int s_CopyOperationCountId = Shader.PropertyToID("_VividParticleUploadOperationCount");
            private static readonly int s_CopyOperationBaseId = Shader.PropertyToID("_VividParticleUploadOperationBase");

            private readonly GraphicsBuffer[] m_StagingBuffers = new GraphicsBuffer[BufferCount];
            private NativeList<UploadOperation> m_CopyOperations;
            private ComputeBuffer m_CopyOperationBuffer;
            private ComputeShader m_CopyShader;
            private GraphicsBuffer m_PersistentBuffer;
            private NativeArray<int> m_MappedData;
            private int m_CopyKernel = -1;
            private int m_BufferSizeInBytes;
            private int m_BufferIndex = -1;
            private int m_LastLockCount;
            private int m_LastCopyOperationCount;
            private int m_LastCopyByteCount;
            private bool m_UsesComputeDelta;
            private bool m_HasPendingDeferredCopy;
            private int m_DeferredCopyBufferIndex = -1;

            public int bufferIndex => m_BufferIndex;

            public bool usesComputeDelta => m_UsesComputeDelta;

            public GraphicsBuffer renderBuffer => m_PersistentBuffer;

            public int lastLockCount => m_LastLockCount;

            public int lastCopyOperationCount => m_LastCopyOperationCount;

            public int lastCopyByteCount => m_LastCopyByteCount;

            public void ResetLastUploadStats()
            {
                m_LastLockCount = 0;
                m_LastCopyOperationCount = 0;
                m_LastCopyByteCount = 0;
            }

            public bool EnsureCapacity(int requiredByteSize)
            {
                requiredByteSize = Mathf.Max(sizeof(int), requiredByteSize);
                if (m_PersistentBuffer != null
                    && m_PersistentBuffer.IsValid()
                    && m_BufferSizeInBytes >= requiredByteSize)
                {
                    return false;
                }

                if (m_HasPendingDeferredCopy)
                    FlushPendingCopyCommands(null);

                ReleaseBuffers();
                m_BufferSizeInBytes = AlignTo16(requiredByteSize);
                EnsureCopyShader();

                if (m_UsesComputeDelta)
                {
                    for (int index = 0; index < m_StagingBuffers.Length; index++)
                    {
                        m_StagingBuffers[index] = new GraphicsBuffer(
                            GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.CopySource,
                            GraphicsBuffer.UsageFlags.LockBufferForWrite,
                            BufferCountForBytes(m_BufferSizeInBytes),
                            sizeof(int));
                    }

                    m_PersistentBuffer = new GraphicsBuffer(
                        GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.CopyDestination,
                        GraphicsBuffer.UsageFlags.None,
                        BufferCountForBytes(m_BufferSizeInBytes),
                        sizeof(int));
                }
                else
                {
                    m_PersistentBuffer = new GraphicsBuffer(
                        ResolveBufferTarget(),
                        GraphicsBuffer.UsageFlags.LockBufferForWrite,
                        BufferCountForBytes(m_BufferSizeInBytes),
                        sizeof(int));
                }

                m_BufferIndex = -1;
                return true;
            }

            public byte* BeginWrite()
            {
                if (m_PersistentBuffer == null || !m_PersistentBuffer.IsValid())
                    return null;

                if (m_HasPendingDeferredCopy)
                    FlushPendingCopyCommands(null);

                m_CopyOperations.Clear();
                ResetLastUploadStats();
                m_LastLockCount = 1;
                GraphicsBuffer writeBuffer = m_PersistentBuffer;
                if (m_UsesComputeDelta)
                {
                    m_BufferIndex = (m_BufferIndex + 1) % BufferCount;
                    writeBuffer = m_StagingBuffers[m_BufferIndex];
                }
                else if (m_BufferIndex < 0)
                {
                    m_BufferIndex = 0;
                }

                m_MappedData = writeBuffer.LockBufferForWrite<int>(0, BufferCountForBytes(m_BufferSizeInBytes));
                return (byte*)m_MappedData.GetUnsafePtr();
            }

            public void AddCopyOperation(int srcOffset, int dstOffset, int size)
            {
                if (size <= 0)
                    return;

                int alignedSize = AlignTo4(size);
                if (TryMergeLastCopyOperation(srcOffset, dstOffset, alignedSize))
                {
                    m_LastCopyByteCount += alignedSize;
                    return;
                }

                m_CopyOperations.Add(new UploadOperation
                {
                    SrcOffset = (uint)srcOffset,
                    DstOffset = (uint)dstOffset,
                    Size = (uint)alignedSize,
                });
                m_LastCopyOperationCount++;
                m_LastCopyByteCount += alignedSize;
            }

            private bool TryMergeLastCopyOperation(int srcOffset, int dstOffset, int size)
            {
                if (!m_CopyOperations.IsCreated || m_CopyOperations.Length <= 0)
                    return false;

                int lastIndex = m_CopyOperations.Length - 1;
                UploadOperation last = m_CopyOperations[lastIndex];
                uint src = (uint)srcOffset;
                uint dst = (uint)dstOffset;
                if (!CanMergeUploadCopyOperations(
                        (int)last.SrcOffset,
                        (int)last.DstOffset,
                        (int)last.Size,
                        (int)src,
                        (int)dst))
                {
                    return false;
                }

                last.Size += (uint)size;
                m_CopyOperations[lastIndex] = last;
                return true;
            }

            public void EndWrite(bool deferComputeDispatch = false)
            {
                if (m_MappedData.IsCreated)
                {
                    GraphicsBuffer writeBuffer = m_UsesComputeDelta
                        ? m_StagingBuffers[m_BufferIndex]
                        : m_PersistentBuffer;
                    writeBuffer.UnlockBufferAfterWrite<int>(BufferCountForBytes(m_BufferSizeInBytes));
                    m_MappedData = default;
                }

                if (m_UsesComputeDelta && m_CopyOperations.IsCreated && m_CopyOperations.Length > 0)
                {
                    if (deferComputeDispatch)
                    {
                        m_HasPendingDeferredCopy = true;
                        m_DeferredCopyBufferIndex = m_BufferIndex;
                    }
                    else
                    {
                        m_HasPendingDeferredCopy = false;
                        m_DeferredCopyBufferIndex = -1;
                        CopyDirtyRanges(m_BufferIndex, null);
                    }
                }
            }

            public void FlushPendingCopyCommands(CommandBuffer cmd)
            {
                if (!m_HasPendingDeferredCopy)
                    return;

                int sourceBufferIndex = m_DeferredCopyBufferIndex;
                m_HasPendingDeferredCopy = false;
                m_DeferredCopyBufferIndex = -1;
                if (m_UsesComputeDelta && m_CopyOperations.IsCreated && m_CopyOperations.Length > 0)
                    CopyDirtyRanges(sourceBufferIndex, cmd);
            }

            public void Dispose()
            {
                if (m_MappedData.IsCreated)
                {
                    GraphicsBuffer writeBuffer = m_UsesComputeDelta && m_BufferIndex >= 0
                        ? m_StagingBuffers[m_BufferIndex]
                        : m_PersistentBuffer;
                    writeBuffer?.UnlockBufferAfterWrite<int>(BufferCountForBytes(m_BufferSizeInBytes));
                    m_MappedData = default;
                }

                if (m_HasPendingDeferredCopy)
                    FlushPendingCopyCommands(null);

                ReleaseBuffers();
                if (m_CopyOperations.IsCreated)
                    m_CopyOperations.Dispose();

                m_CopyOperationBuffer?.Release();
                m_CopyOperationBuffer = null;
                m_CopyShader = null;
                m_CopyKernel = -1;
                m_BufferSizeInBytes = 0;
                m_BufferIndex = -1;
                m_HasPendingDeferredCopy = false;
                m_DeferredCopyBufferIndex = -1;
                ResetLastUploadStats();
                m_UsesComputeDelta = false;
            }

            private void EnsureCopyShader()
            {
                if (!m_CopyOperations.IsCreated)
                    m_CopyOperations = new NativeList<UploadOperation>(16, Allocator.Persistent);

                m_CopyShader = VividParticleResources.ResolveBufferCopyShader();
                m_CopyKernel = -1;
                m_UsesComputeDelta = false;
                if (m_CopyShader == null || !SystemInfo.supportsComputeShaders)
                    return;

                if (!m_CopyShader.HasKernel(CopyKernelName))
                    return;

                m_CopyKernel = m_CopyShader.FindKernel(CopyKernelName);
                m_UsesComputeDelta = m_CopyKernel >= 0;
            }

            private void CopyDirtyRanges(int sourceBufferIndex, CommandBuffer cmd)
            {
                if (m_CopyShader == null || m_CopyKernel < 0 || m_CopyOperations.Length <= 0)
                    return;

                if ((uint)sourceBufferIndex >= (uint)m_StagingBuffers.Length)
                    return;

                GraphicsBuffer srcBuffer = m_StagingBuffers[sourceBufferIndex];
                if (srcBuffer == null || !srcBuffer.IsValid() || m_PersistentBuffer == null || !m_PersistentBuffer.IsValid())
                    return;

                EnsureCopyOperationBuffer(m_CopyOperations.Length);

                int remaining = m_CopyOperations.Length;
                int operationBase = 0;
                if (cmd != null)
                {
                    cmd.SetBufferData(m_CopyOperationBuffer, m_CopyOperations.AsArray());
                    cmd.SetComputeBufferParam(m_CopyShader, m_CopyKernel, s_CopySrcBufferId, srcBuffer);
                    cmd.SetComputeBufferParam(m_CopyShader, m_CopyKernel, s_CopyDstBufferId, m_PersistentBuffer);
                    cmd.SetComputeBufferParam(m_CopyShader, m_CopyKernel, s_CopyOperationsId, m_CopyOperationBuffer);
                    cmd.SetComputeIntParam(m_CopyShader, s_CopyOperationCountId, m_CopyOperations.Length);
                    while (remaining > 0)
                    {
                        int groupCount = Mathf.Min(MaxThreadGroupsPerDispatch, remaining);
                        cmd.SetComputeIntParam(m_CopyShader, s_CopyOperationBaseId, operationBase);
                        cmd.DispatchCompute(m_CopyShader, m_CopyKernel, groupCount, 1, 1);
                        operationBase += groupCount;
                        remaining -= groupCount;
                    }
                    return;
                }

                m_CopyOperationBuffer.SetData(m_CopyOperations.AsArray());

                m_CopyShader.SetBuffer(m_CopyKernel, s_CopySrcBufferId, srcBuffer);
                m_CopyShader.SetBuffer(m_CopyKernel, s_CopyDstBufferId, m_PersistentBuffer);
                m_CopyShader.SetBuffer(m_CopyKernel, s_CopyOperationsId, m_CopyOperationBuffer);
                m_CopyShader.SetInt(s_CopyOperationCountId, m_CopyOperations.Length);

                while (remaining > 0)
                {
                    int groupCount = Mathf.Min(MaxThreadGroupsPerDispatch, remaining);
                    m_CopyShader.SetInt(s_CopyOperationBaseId, operationBase);
                    m_CopyShader.Dispatch(m_CopyKernel, groupCount, 1, 1);
                    operationBase += groupCount;
                    remaining -= groupCount;
                }
            }

            private void EnsureCopyOperationBuffer(int requiredCount)
            {
                if (m_CopyOperationBuffer != null && m_CopyOperationBuffer.count >= requiredCount)
                    return;

                int capacity = 1;
                while (capacity < requiredCount)
                    capacity <<= 1;

                m_CopyOperationBuffer?.Release();
                m_CopyOperationBuffer = new ComputeBuffer(capacity, UnsafeUtility.SizeOf<UploadOperation>());
            }

            private void ReleaseBuffers()
            {
                for (int index = 0; index < m_StagingBuffers.Length; index++)
                {
                    m_StagingBuffers[index]?.Dispose();
                    m_StagingBuffers[index] = null;
                }

                m_PersistentBuffer?.Dispose();
                m_PersistentBuffer = null;
            }

            private static int AlignTo16(int value)
            {
                return (value + 15) & ~15;
            }

            private static int AlignTo4(int value)
            {
                return (value + 3) & ~3;
            }
        }
    }
}
