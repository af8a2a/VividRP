using System;
using System.Runtime.InteropServices;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.GPUDriven
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct VividWorkQueueState
    {
        public uint ReadOffset;
        public uint WriteOffset;
        public int TaskCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct VividVisiblePatch
    {
        public uint4 Encoded;
        public uint Pattern;
    }

    /// <summary>
    /// Lazily allocated GPU buffers for UE 5.7.4 Nanite Tessellation:
    /// precomputed <see cref="VividTessellationTable"/> Raw buffers plus per-frame
    /// PatchSplit ping-pong indirect args, SplitWorkQueue, and VisiblePatches buffers.
    /// Zero GPU allocation when no tessellated materials are active.
    /// </summary>
    internal sealed class VividTessellationBuffers : IDisposable
    {
        internal const int DefaultMaxCandidatePatches = 262144; // 4 MiB (16 B/patch)
        internal const int DefaultMaxVisiblePatches = 262144;   // 2 MiB (8 B/patch ref)
        private const int PatchSplitArgsLength =
            (VividTessellationTable.MaxPatchSplitLevels + 1) * (int)VividTessellationTable.PatchSplitArgCount;
        private const int VisiblePatchesArgsLength = 8;

        private GraphicsBuffer m_TableOffsetsBuffer;
        private GraphicsBuffer m_TableVertsAndIndexesBuffer;
        private GraphicsBuffer m_SplitWorkQueueDataBuffer;
        private GraphicsBuffer m_SplitWorkQueueData1Buffer;
        private GraphicsBuffer m_SplitWorkQueueStateBuffer;
        private GraphicsBuffer m_PatchSplitArgs0Buffer;
        private GraphicsBuffer m_PatchSplitArgs1Buffer;
        private GraphicsBuffer m_VisiblePatchesBuffer;
        private GraphicsBuffer m_VisiblePatchesArgsBuffer;
        private bool m_IsDisposed;

        public GraphicsBuffer TableOffsetsBuffer => m_TableOffsetsBuffer;
        public GraphicsBuffer TableVertsAndIndexesBuffer => m_TableVertsAndIndexesBuffer;
        public GraphicsBuffer SplitWorkQueueDataBuffer => m_SplitWorkQueueDataBuffer;
        public GraphicsBuffer SplitWorkQueueData0Buffer => m_SplitWorkQueueDataBuffer;
        public GraphicsBuffer SplitWorkQueueData1Buffer => m_SplitWorkQueueData1Buffer;
        public GraphicsBuffer SplitWorkQueueStateBuffer => m_SplitWorkQueueStateBuffer;
        public GraphicsBuffer PatchSplitArgs0Buffer => m_PatchSplitArgs0Buffer;
        public GraphicsBuffer PatchSplitArgs1Buffer => m_PatchSplitArgs1Buffer;
        public GraphicsBuffer VisiblePatchesBuffer => m_VisiblePatchesBuffer;
        public GraphicsBuffer VisiblePatchesArgsBuffer => m_VisiblePatchesArgsBuffer;

        public int MaxCandidatePatches => DefaultMaxCandidatePatches;
        public int MaxVisiblePatches => DefaultMaxVisiblePatches;

        public bool IsAllocated =>
            !m_IsDisposed
            && m_TableOffsetsBuffer != null && m_TableOffsetsBuffer.IsValid()
            && m_TableVertsAndIndexesBuffer != null && m_TableVertsAndIndexesBuffer.IsValid()
            && m_SplitWorkQueueDataBuffer != null && m_SplitWorkQueueDataBuffer.IsValid()
            && m_SplitWorkQueueData1Buffer != null && m_SplitWorkQueueData1Buffer.IsValid()
            && m_SplitWorkQueueStateBuffer != null && m_SplitWorkQueueStateBuffer.IsValid()
            && m_PatchSplitArgs0Buffer != null && m_PatchSplitArgs0Buffer.IsValid()
            && m_PatchSplitArgs1Buffer != null && m_PatchSplitArgs1Buffer.IsValid()
            && m_VisiblePatchesBuffer != null && m_VisiblePatchesBuffer.IsValid()
            && m_VisiblePatchesArgsBuffer != null && m_VisiblePatchesArgsBuffer.IsValid();

        public void EnsureAllocated()
        {
            if (m_IsDisposed)
                throw new ObjectDisposedException(nameof(VividTessellationBuffers));

            if (IsAllocated)
                return;

            VividTessellationTable table = VividTessellationTable.Shared;

            EnsureTableBuffers(table);

            m_SplitWorkQueueDataBuffer?.Dispose();
            m_SplitWorkQueueDataBuffer = new GraphicsBuffer(
                GraphicsBuffer.Target.Raw,
                DefaultMaxCandidatePatches * 4,
                sizeof(uint))
            {
                name = "VividNanite_SplitWorkQueueData0",
            };

            m_SplitWorkQueueData1Buffer?.Dispose();
            m_SplitWorkQueueData1Buffer = new GraphicsBuffer(
                GraphicsBuffer.Target.Raw,
                DefaultMaxCandidatePatches * 4,
                sizeof(uint))
            {
                name = "VividNanite_SplitWorkQueueData1",
            };

            m_SplitWorkQueueStateBuffer?.Dispose();
            m_SplitWorkQueueStateBuffer = new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                1,
                UnsafeUtility.SizeOf<VividWorkQueueState>())
            {
                name = "VividNanite_SplitWorkQueueState",
            };

            m_PatchSplitArgs0Buffer?.Dispose();
            m_PatchSplitArgs0Buffer = new GraphicsBuffer(
                GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Structured,
                PatchSplitArgsLength,
                sizeof(uint))
            {
                name = "VividNanite_PatchSplitArgs0",
            };

            m_PatchSplitArgs1Buffer?.Dispose();
            m_PatchSplitArgs1Buffer = new GraphicsBuffer(
                GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Structured,
                PatchSplitArgsLength,
                sizeof(uint))
            {
                name = "VividNanite_PatchSplitArgs1",
            };

            m_VisiblePatchesBuffer?.Dispose();
            m_VisiblePatchesBuffer = new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                DefaultMaxVisiblePatches,
                UnsafeUtility.SizeOf<VividVisiblePatch>())
            {
                name = "VividNanite_VisiblePatches",
            };

            m_VisiblePatchesArgsBuffer?.Dispose();
            m_VisiblePatchesArgsBuffer = new GraphicsBuffer(
                GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Structured,
                VisiblePatchesArgsLength,
                sizeof(uint))
            {
                name = "VividNanite_VisiblePatchesArgs",
            };
        }

        private void EnsureTableBuffers(VividTessellationTable table)
        {
            int offsetUintCount = table.OffsetTable.Length * 2;
            if (m_TableOffsetsBuffer == null || !m_TableOffsetsBuffer.IsValid() || m_TableOffsetsBuffer.count != offsetUintCount)
            {
                m_TableOffsetsBuffer?.Dispose();
                m_TableOffsetsBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Raw,
                    offsetUintCount,
                    sizeof(uint))
                {
                    name = "VividNanite_TessellationTableOffsets",
                };
                m_TableOffsetsBuffer.SetData(table.OffsetTable);
            }

            int dataUintCount = Mathf.Max(1, table.VertsAndIndexes.Length);
            if (m_TableVertsAndIndexesBuffer == null || !m_TableVertsAndIndexesBuffer.IsValid() || m_TableVertsAndIndexesBuffer.count != dataUintCount)
            {
                m_TableVertsAndIndexesBuffer?.Dispose();
                m_TableVertsAndIndexesBuffer = new GraphicsBuffer(
                    GraphicsBuffer.Target.Raw,
                    dataUintCount,
                    sizeof(uint))
                {
                    name = "VividNanite_TessellationTableVertsAndIndexes",
                };
                m_TableVertsAndIndexesBuffer.SetData(table.VertsAndIndexes);
            }
        }

        public void Dispose()
        {
            if (m_IsDisposed)
                return;

            m_TableOffsetsBuffer?.Dispose();
            m_TableVertsAndIndexesBuffer?.Dispose();
            m_SplitWorkQueueDataBuffer?.Dispose();
            m_SplitWorkQueueData1Buffer?.Dispose();
            m_SplitWorkQueueStateBuffer?.Dispose();
            m_PatchSplitArgs0Buffer?.Dispose();
            m_PatchSplitArgs1Buffer?.Dispose();
            m_VisiblePatchesBuffer?.Dispose();
            m_VisiblePatchesArgsBuffer?.Dispose();

            m_TableOffsetsBuffer = null;
            m_TableVertsAndIndexesBuffer = null;
            m_SplitWorkQueueDataBuffer = null;
            m_SplitWorkQueueData1Buffer = null;
            m_SplitWorkQueueStateBuffer = null;
            m_PatchSplitArgs0Buffer = null;
            m_PatchSplitArgs1Buffer = null;
            m_VisiblePatchesBuffer = null;
            m_VisiblePatchesArgsBuffer = null;
            m_IsDisposed = true;
        }
    }
}
