using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime.GPUDriven
{
    internal sealed class VividGPUDrivenCullingBuffers : IDisposable
    {
        internal const int IndirectDrawArgsWordCount = 4;
        internal const int IndirectDrawArgsByteStride = sizeof(uint) * IndirectDrawArgsWordCount;

        private const int RendererListCount = (int)VividRendererListID.Count;

        private NativeArray<VividGPUCullingContext> m_CullingContextUpload;
        private NativeArray<VividGPULODSelectionContext> m_LodSelectionContextUpload;
        private NativeArray<IndirectDispatchArgs> m_InitialIndirectDispatchArgsUpload;
        private NativeArray<uint> m_ZeroUintUpload;
        private NativeArray<uint> m_ZeroRendererListCountsUpload;
        private NativeArray<uint> m_ZeroIndirectDrawArgsWordsUpload;

        private NativeArray<uint> m_InitialVSMLodTraversalArgs;
        private GraphicsBuffer m_VSMLodTraversalTasks;
        private GraphicsBuffer m_VSMLodTraversalArgs;

        private GraphicsBuffer m_CullingContextBuffer;
        private GraphicsBuffer m_LodSelectionContextBuffer;
        private GraphicsBuffer m_MeshletListBuildJobsBuffer;
        private GraphicsBuffer m_MeshletListBuildJobCounterBuffer;
        private GraphicsBuffer m_MeshletListBuildIndirectArgsBuffer;
        private GraphicsBuffer m_CandidateMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_GPUMeshletCullingIndirectDispatchArgsBuffer;
        private GraphicsBuffer m_VisibleMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_VisibleMeshletRenderRequestCounterBuffer;
        private GraphicsBuffer m_VisibleRendererListMeshletCountsBuffer;
        private GraphicsBuffer m_VisibleMeshletIndirectDrawArgsBuffer;
        private GraphicsBuffer m_OccludedMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_OccludedMeshletRenderRequestCounterBuffer;
        private GraphicsBuffer m_OccludedMeshletIndirectDispatchArgsBuffer;
        private GraphicsBuffer m_RecoveredMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_RecoveredRendererListMeshletCountsBuffer;
        private GraphicsBuffer m_RecoveredMeshletIndirectDrawArgsBuffer;
        private GraphicsBuffer m_OccludedInstanceTasksBuffer;
        private GraphicsBuffer m_OccludedInstanceArgsBuffer;
        private GraphicsBuffer m_OccludedHierarchyNodeTasksBuffer;
        private GraphicsBuffer m_OccludedHierarchyNodeArgsBuffer;
        private GraphicsBuffer m_SwVisibleMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_SwVisibleMeshletCounterBuffer;
        private GraphicsBuffer m_SwVisibleMeshletIndirectDispatchArgsBuffer;
        private GraphicsBuffer m_SwMaskedVisibleMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_SwMaskedVisibleMeshletCounterBuffer;
        private GraphicsBuffer m_SwMaskedVisibleMeshletIndirectDispatchArgsBuffer;
        private GraphicsBuffer m_SwRecoveredMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_SwRecoveredMeshletCounterBuffer;
        private GraphicsBuffer m_SwRecoveredMeshletIndirectDispatchArgsBuffer;
        private GraphicsBuffer m_SwMaskedRecoveredMeshletRenderRequestsBuffer;
        private GraphicsBuffer m_SwMaskedRecoveredMeshletCounterBuffer;
        private GraphicsBuffer m_SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer;
        private bool m_IsDisposed;

        public VividGPUDrivenCullingBuffers(bool supportsOcclusion = true)
        {
            SupportsOcclusion = supportsOcclusion;
            m_CullingContextUpload = new NativeArray<VividGPUCullingContext>(1, Allocator.Persistent);
            m_LodSelectionContextUpload = new NativeArray<VividGPULODSelectionContext>(1, Allocator.Persistent);
            m_InitialIndirectDispatchArgsUpload = new NativeArray<IndirectDispatchArgs>(1, Allocator.Persistent);
            m_InitialIndirectDispatchArgsUpload[0] = new IndirectDispatchArgs
            {
                ThreadGroupsX = 0,
                ThreadGroupsY = 1,
                ThreadGroupsZ = 1,
            };
            m_ZeroUintUpload = new NativeArray<uint>(1, Allocator.Persistent, NativeArrayOptions.ClearMemory);
            m_ZeroRendererListCountsUpload = new NativeArray<uint>(
                Mathf.Max(1, RendererListCount),
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory);
            m_ZeroIndirectDrawArgsWordsUpload = new NativeArray<uint>(
                Mathf.Max(IndirectDrawArgsWordCount, RendererListCount * IndirectDrawArgsWordCount),
                Allocator.Persistent,
                NativeArrayOptions.ClearMemory);
            CullingContextCount = 1;
        }

        public GraphicsBuffer CullingContextBuffer => m_CullingContextBuffer;

        public GraphicsBuffer LodSelectionContextBuffer => m_LodSelectionContextBuffer;

        public GraphicsBuffer MeshletListBuildJobsBuffer => m_MeshletListBuildJobsBuffer;

        public GraphicsBuffer MeshletListBuildJobCounterBuffer => m_MeshletListBuildJobCounterBuffer;

        public GraphicsBuffer MeshletListBuildIndirectArgsBuffer => m_MeshletListBuildIndirectArgsBuffer;

        public GraphicsBuffer CandidateMeshletRenderRequestsBuffer => m_CandidateMeshletRenderRequestsBuffer;

        public GraphicsBuffer GPUMeshletCullingIndirectDispatchArgsBuffer => m_GPUMeshletCullingIndirectDispatchArgsBuffer;

        public GraphicsBuffer VisibleMeshletRenderRequestsBuffer => m_VisibleMeshletRenderRequestsBuffer;

        public GraphicsBuffer VisibleMeshletRenderRequestCounterBuffer => m_VisibleMeshletRenderRequestCounterBuffer;

        public GraphicsBuffer VisibleRendererListMeshletCountsBuffer => m_VisibleRendererListMeshletCountsBuffer;

        public GraphicsBuffer VisibleMeshletIndirectDrawArgsBuffer => m_VisibleMeshletIndirectDrawArgsBuffer;

        public GraphicsBuffer OccludedMeshletRenderRequestsBuffer => m_OccludedMeshletRenderRequestsBuffer;

        public GraphicsBuffer OccludedMeshletRenderRequestCounterBuffer => m_OccludedMeshletRenderRequestCounterBuffer;

        public GraphicsBuffer OccludedMeshletIndirectDispatchArgsBuffer => m_OccludedMeshletIndirectDispatchArgsBuffer;

        public GraphicsBuffer RecoveredMeshletRenderRequestsBuffer => m_RecoveredMeshletRenderRequestsBuffer;

        public GraphicsBuffer RecoveredRendererListMeshletCountsBuffer => m_RecoveredRendererListMeshletCountsBuffer;

        public GraphicsBuffer RecoveredMeshletIndirectDrawArgsBuffer => m_RecoveredMeshletIndirectDrawArgsBuffer;

        public GraphicsBuffer OccludedInstanceTasksBuffer => m_OccludedInstanceTasksBuffer;

        public GraphicsBuffer OccludedInstanceArgsBuffer => m_OccludedInstanceArgsBuffer;

        public GraphicsBuffer OccludedHierarchyNodeTasksBuffer => m_OccludedHierarchyNodeTasksBuffer;

        public GraphicsBuffer OccludedHierarchyNodeArgsBuffer => m_OccludedHierarchyNodeArgsBuffer;

        public GraphicsBuffer SwVisibleMeshletRenderRequestsBuffer => m_SwVisibleMeshletRenderRequestsBuffer;

        public GraphicsBuffer SwVisibleMeshletCounterBuffer => m_SwVisibleMeshletCounterBuffer;

        public GraphicsBuffer SwVisibleMeshletIndirectDispatchArgsBuffer => m_SwVisibleMeshletIndirectDispatchArgsBuffer;

        public GraphicsBuffer SwMaskedVisibleMeshletRenderRequestsBuffer => m_SwMaskedVisibleMeshletRenderRequestsBuffer;

        public GraphicsBuffer SwMaskedVisibleMeshletCounterBuffer => m_SwMaskedVisibleMeshletCounterBuffer;

        public GraphicsBuffer SwMaskedVisibleMeshletIndirectDispatchArgsBuffer => m_SwMaskedVisibleMeshletIndirectDispatchArgsBuffer;

        public GraphicsBuffer SwRecoveredMeshletRenderRequestsBuffer => m_SwRecoveredMeshletRenderRequestsBuffer;

        public GraphicsBuffer SwRecoveredMeshletCounterBuffer => m_SwRecoveredMeshletCounterBuffer;

        public GraphicsBuffer SwRecoveredMeshletIndirectDispatchArgsBuffer => m_SwRecoveredMeshletIndirectDispatchArgsBuffer;

        public GraphicsBuffer SwMaskedRecoveredMeshletRenderRequestsBuffer => m_SwMaskedRecoveredMeshletRenderRequestsBuffer;

        public GraphicsBuffer SwMaskedRecoveredMeshletCounterBuffer => m_SwMaskedRecoveredMeshletCounterBuffer;

        public GraphicsBuffer SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer => m_SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer;

        public int MaxOccludedInstanceCount => m_OccludedInstanceTasksBuffer?.count ?? 0;

        public int MaxOccludedHierarchyNodeCount => m_OccludedHierarchyNodeTasksBuffer?.count ?? 0;

        public GraphicsBuffer VSMLodTraversalTasks => m_VSMLodTraversalTasks;

        public GraphicsBuffer VSMLodTraversalArgs => m_VSMLodTraversalArgs;

        public bool SupportsOcclusion { get; }

        public int MaxMeshletListBuildJobCount { get; private set; }

        public int MaxVisibleMeshletRenderRequestCount { get; private set; }

        public int CullingContextCount { get; private set; }

        public int RasterBinCount { get; private set; } = RendererListCount;

        public void EnsureCapacity(VividGPUDrivenSceneData sceneData)
        {
            EnsureCapacity(sceneData, 1);
        }

        public void EnsureCapacity(VividGPUDrivenSceneData sceneData, int cullingContextCount)
        {
            ThrowIfDisposed();

            if (sceneData == null)
            {
                throw new ArgumentNullException(nameof(sceneData));
            }

            if (cullingContextCount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(cullingContextCount));
            }

            if (SupportsOcclusion && cullingContextCount != 1)
            {
                throw new ArgumentException(
                    "Batched culling contexts do not support occlusion buffers.",
                    nameof(cullingContextCount));
            }

            MaxMeshletListBuildJobCount = VividGPUDrivenCullingCapacityUtility.GetMaxMeshletListBuildJobCount(sceneData);
            MaxVisibleMeshletRenderRequestCount = VividGPUDrivenCullingCapacityUtility.GetMaxVisibleMeshletRenderRequestCount(sceneData);
            CullingContextCount = cullingContextCount;
            RasterBinCount = cullingContextCount == 1 && SupportsOcclusion
                ? Mathf.Max(RendererListCount, sceneData.MainViewRasterBinCount)
                : RendererListCount;

            int totalMeshletListBuildJobCount = MultiplyCapacity(
                MaxMeshletListBuildJobCount,
                cullingContextCount);
            int totalVisibleMeshletRenderRequestCount = MultiplyCapacity(
                MaxVisibleMeshletRenderRequestCount,
                cullingContextCount);
            int totalRendererListCount = MultiplyCapacity(RasterBinCount, cullingContextCount);

            EnsureUploadCapacity(cullingContextCount, totalRendererListCount);
            UpdateInitialIndirectDispatchArgs(cullingContextCount);

            EnsureStructuredBuffer(
                ref m_CullingContextBuffer,
                cullingContextCount,
                UnsafeUtility.SizeOf<VividGPUCullingContext>(),
                "VividGPUDriven_CullingContext"
            );
            EnsureStructuredBuffer(
                ref m_LodSelectionContextBuffer,
                1,
                UnsafeUtility.SizeOf<VividGPULODSelectionContext>(),
                "VividGPUDriven_LODSelectionContext"
            );
            EnsureStructuredBuffer(
                ref m_MeshletListBuildJobsBuffer,
                totalMeshletListBuildJobCount,
                UnsafeUtility.SizeOf<Meshlets.VividMeshletListBuildJob>(),
                "VividGPUDriven_MeshletListBuildJobs"
            );
            EnsureStructuredBuffer(
                ref m_MeshletListBuildJobCounterBuffer,
                cullingContextCount,
                sizeof(uint),
                "VividGPUDriven_MeshletListBuildJobCounter"
            );
            EnsureIndirectArgsBuffer(
                ref m_MeshletListBuildIndirectArgsBuffer,
                "VividGPUDriven_MeshletListBuildIndirectArgs"
            );
            EnsureStructuredBuffer(
                ref m_CandidateMeshletRenderRequestsBuffer,
                totalVisibleMeshletRenderRequestCount,
                UnsafeUtility.SizeOf<VividMeshletRenderRequestPacked>(),
                "VividGPUDriven_CandidateMeshletRenderRequests"
            );
            EnsureIndirectArgsBuffer(
                ref m_GPUMeshletCullingIndirectDispatchArgsBuffer,
                "VividGPUDriven_GPUMeshletCullingIndirectDispatchArgs"
            );
            EnsureStructuredBuffer(
                ref m_VisibleMeshletRenderRequestsBuffer,
                totalVisibleMeshletRenderRequestCount,
                UnsafeUtility.SizeOf<VividMeshletRenderRequestPacked>(),
                "VividGPUDriven_VisibleMeshletRenderRequests"
            );
            EnsureStructuredBuffer(
                ref m_VisibleMeshletRenderRequestCounterBuffer,
                cullingContextCount,
                sizeof(uint),
                "VividGPUDriven_VisibleMeshletRenderRequestCounter"
            );
            EnsureStructuredBuffer(
                ref m_VisibleRendererListMeshletCountsBuffer,
                totalRendererListCount,
                sizeof(uint),
                "VividGPUDriven_VisibleRendererListMeshletCounts"
            );
            EnsureIndirectDrawArgsBuffer(
                ref m_VisibleMeshletIndirectDrawArgsBuffer,
                totalRendererListCount,
                "VividGPUDriven_VisibleMeshletIndirectDrawArgs"
            );
            if (SupportsOcclusion)
            {
                EnsureStructuredBuffer(
                    ref m_OccludedMeshletRenderRequestsBuffer,
                    MaxVisibleMeshletRenderRequestCount,
                    UnsafeUtility.SizeOf<VividMeshletRenderRequestPacked>(),
                    "VividGPUDriven_OccludedMeshletRenderRequests"
                );
                EnsureStructuredBuffer(
                    ref m_OccludedMeshletRenderRequestCounterBuffer,
                    1,
                    sizeof(uint),
                    "VividGPUDriven_OccludedMeshletRenderRequestCounter"
                );
                EnsureIndirectArgsBuffer(
                    ref m_OccludedMeshletIndirectDispatchArgsBuffer,
                    "VividGPUDriven_OccludedMeshletIndirectDispatchArgs"
                );
                EnsureStructuredBuffer(
                    ref m_RecoveredMeshletRenderRequestsBuffer,
                    MaxVisibleMeshletRenderRequestCount,
                    UnsafeUtility.SizeOf<VividMeshletRenderRequestPacked>(),
                    "VividGPUDriven_RecoveredMeshletRenderRequests"
                );
                EnsureStructuredBuffer(
                    ref m_RecoveredRendererListMeshletCountsBuffer,
                    Mathf.Max(1, RasterBinCount),
                    sizeof(uint),
                    "VividGPUDriven_RecoveredRendererListMeshletCounts"
                );
                EnsureIndirectDrawArgsBuffer(
                    ref m_RecoveredMeshletIndirectDrawArgsBuffer,
                    Mathf.Max(1, RasterBinCount),
                    "VividGPUDriven_RecoveredMeshletIndirectDrawArgs"
                );
                EnsureStructuredBuffer(
                    ref m_OccludedInstanceTasksBuffer,
                    Mathf.Max(1, sceneData.InstanceCount),
                    sizeof(uint) * 2,
                    "VividGPUDriven_OccludedInstanceTasks"
                );
                EnsureStructuredBuffer(
                    ref m_OccludedInstanceArgsBuffer,
                    4,
                    sizeof(uint),
                    GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.IndirectArguments,
                    "VividGPUDriven_OccludedInstanceArgs"
                );
                EnsureStructuredBuffer(
                    ref m_OccludedHierarchyNodeTasksBuffer,
                    Mathf.Max(1, MultiplyCapacity(MaxMeshletListBuildJobCount, 2)),
                    sizeof(uint) * 2,
                    "VividGPUDriven_OccludedHierarchyNodeTasks"
                );
                EnsureStructuredBuffer(
                    ref m_OccludedHierarchyNodeArgsBuffer,
                    4,
                    sizeof(uint),
                    GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.IndirectArguments,
                    "VividGPUDriven_OccludedHierarchyNodeArgs"
                );
                EnsureStructuredBuffer(
                    ref m_SwVisibleMeshletRenderRequestsBuffer,
                    MaxVisibleMeshletRenderRequestCount,
                    UnsafeUtility.SizeOf<VividMeshletRenderRequestPacked>(),
                    "VividGPUDriven_SwVisibleMeshletRenderRequests"
                );
                EnsureStructuredBuffer(
                    ref m_SwVisibleMeshletCounterBuffer,
                    1,
                    sizeof(uint),
                    "VividGPUDriven_SwVisibleMeshletCounter"
                );
                EnsureIndirectArgsBuffer(
                    ref m_SwVisibleMeshletIndirectDispatchArgsBuffer,
                    "VividGPUDriven_SwVisibleMeshletIndirectDispatchArgs"
                );
                EnsureStructuredBuffer(
                    ref m_SwMaskedVisibleMeshletRenderRequestsBuffer,
                    MaxVisibleMeshletRenderRequestCount,
                    UnsafeUtility.SizeOf<VividMeshletRenderRequestPacked>(),
                    "VividGPUDriven_SwMaskedVisibleMeshletRenderRequests"
                );
                EnsureStructuredBuffer(
                    ref m_SwMaskedVisibleMeshletCounterBuffer,
                    1,
                    sizeof(uint),
                    "VividGPUDriven_SwMaskedVisibleMeshletCounter"
                );
                EnsureIndirectArgsBuffer(
                    ref m_SwMaskedVisibleMeshletIndirectDispatchArgsBuffer,
                    "VividGPUDriven_SwMaskedVisibleMeshletIndirectDispatchArgs"
                );
                EnsureStructuredBuffer(
                    ref m_SwRecoveredMeshletRenderRequestsBuffer,
                    MaxVisibleMeshletRenderRequestCount,
                    UnsafeUtility.SizeOf<VividMeshletRenderRequestPacked>(),
                    "VividGPUDriven_SwRecoveredMeshletRenderRequests"
                );
                EnsureStructuredBuffer(
                    ref m_SwRecoveredMeshletCounterBuffer,
                    1,
                    sizeof(uint),
                    "VividGPUDriven_SwRecoveredMeshletCounter"
                );
                EnsureIndirectArgsBuffer(
                    ref m_SwRecoveredMeshletIndirectDispatchArgsBuffer,
                    "VividGPUDriven_SwRecoveredMeshletIndirectDispatchArgs"
                );
                EnsureStructuredBuffer(
                    ref m_SwMaskedRecoveredMeshletRenderRequestsBuffer,
                    MaxVisibleMeshletRenderRequestCount,
                    UnsafeUtility.SizeOf<VividMeshletRenderRequestPacked>(),
                    "VividGPUDriven_SwMaskedRecoveredMeshletRenderRequests"
                );
                EnsureStructuredBuffer(
                    ref m_SwMaskedRecoveredMeshletCounterBuffer,
                    1,
                    sizeof(uint),
                    "VividGPUDriven_SwMaskedRecoveredMeshletCounter"
                );
                EnsureIndirectArgsBuffer(
                    ref m_SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer,
                    "VividGPUDriven_SwMaskedRecoveredMeshletIndirectDispatchArgs"
                );
                if (!m_InitialVSMLodTraversalArgs.IsCreated)
                {
                    m_InitialVSMLodTraversalArgs = new NativeArray<uint>(4, Allocator.Persistent, NativeArrayOptions.ClearMemory);
                    m_InitialVSMLodTraversalArgs[1] = m_InitialVSMLodTraversalArgs[2] = 1u;
                }
            }
        }

        public void UploadContexts(
            CommandBuffer cmd,
            in VividGPUCullingContext cullingContext,
            in VividGPULODSelectionContext lodSelectionContext
        )
        {
            ThrowIfDisposed();

            if (cmd == null)
            {
                throw new ArgumentNullException(nameof(cmd));
            }

            VividGPUCullingContext uploadContext = cullingContext;
            SetContextOffsets(ref uploadContext, 0);
            m_CullingContextUpload[0] = uploadContext;
            m_LodSelectionContextUpload[0] = lodSelectionContext;

            cmd.SetBufferData(CullingContextBuffer, m_CullingContextUpload);
            cmd.SetBufferData(LodSelectionContextBuffer, m_LodSelectionContextUpload);
        }

        public void UploadContexts(
            CommandBuffer cmd,
            VividGPUCullingContext[] cullingContexts,
            int cullingContextCount,
            in VividGPULODSelectionContext lodSelectionContext
        )
        {
            ThrowIfDisposed();

            if (cmd == null)
            {
                throw new ArgumentNullException(nameof(cmd));
            }

            if (cullingContexts == null)
            {
                throw new ArgumentNullException(nameof(cullingContexts));
            }

            if (cullingContextCount <= 0 || cullingContextCount > cullingContexts.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(cullingContextCount));
            }

            if (cullingContextCount != CullingContextCount)
            {
                throw new InvalidOperationException(
                    "EnsureCapacity must be called with the same culling context count before uploading contexts.");
            }

            for (int contextIndex = 0; contextIndex < cullingContextCount; contextIndex++)
            {
                VividGPUCullingContext uploadContext = cullingContexts[contextIndex];
                SetContextOffsets(ref uploadContext, contextIndex);
                m_CullingContextUpload[contextIndex] = uploadContext;
            }

            m_LodSelectionContextUpload[0] = lodSelectionContext;
            cmd.SetBufferData(CullingContextBuffer, m_CullingContextUpload);
            cmd.SetBufferData(LodSelectionContextBuffer, m_LodSelectionContextUpload);
        }

        internal static int GetContextOffset(int contextIndex, int perContextCapacity)
        {
            if (contextIndex < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(contextIndex));
            }

            if (perContextCapacity < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(perContextCapacity));
            }

            return MultiplyCapacity(perContextCapacity, contextIndex);
        }

        internal static int GetIndirectDrawArgsCommandIndex(int contextIndex, int rendererListIndex)
        {
            if (contextIndex < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(contextIndex));
            }

            if (rendererListIndex < 0 || rendererListIndex >= RendererListCount)
            {
                throw new ArgumentOutOfRangeException(nameof(rendererListIndex));
            }

            return checked(contextIndex * RendererListCount + rendererListIndex);
        }

        internal static int GetIndirectDrawArgsByteOffset(int contextIndex, int rendererListIndex)
        {
            return checked(GetIndirectDrawArgsCommandIndex(contextIndex, rendererListIndex)
                           * IndirectDrawArgsByteStride);
        }

        // One task per surviving main-view instance/view (or long VSM range).
        // The two dispatchers own separate queues; stable capacities are reused.
        public void EnsureVSMTraversalCapacity(int instanceDispatchCount, int cullingContextCount)
        {
            ThrowIfDisposed();
            if (instanceDispatchCount < 0)
                throw new ArgumentOutOfRangeException(nameof(instanceDispatchCount));
            if (cullingContextCount <= 0)
                throw new ArgumentOutOfRangeException(nameof(cullingContextCount));
            EnsureStructuredBuffer(ref m_VSMLodTraversalTasks,
                MultiplyCapacity(instanceDispatchCount, cullingContextCount), sizeof(uint) * 2,
                "VividVSM_LODTraversalTasks");
            EnsureStructuredBuffer(ref m_VSMLodTraversalArgs, 4, sizeof(uint),
                GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.IndirectArguments,
                "VividVSM_LODTraversalArgs");
            if (SupportsOcclusion)
            {
                EnsureStructuredBuffer(ref m_OccludedInstanceTasksBuffer,
                    Mathf.Max(1, MultiplyCapacity(instanceDispatchCount, cullingContextCount)), sizeof(uint) * 2,
                    "VividGPUDriven_OccludedInstanceTasks");
            }
            if (!m_InitialVSMLodTraversalArgs.IsCreated)
            {
                m_InitialVSMLodTraversalArgs = new NativeArray<uint>(4, Allocator.Persistent, NativeArrayOptions.ClearMemory);
                m_InitialVSMLodTraversalArgs[1] = m_InitialVSMLodTraversalArgs[2] = 1u;
            }
        }

        public void Reset(CommandBuffer cmd)
        {
            ThrowIfDisposed();

            if (cmd == null)
            {
                throw new ArgumentNullException(nameof(cmd));
            }

            if (m_VSMLodTraversalArgs != null)
                cmd.SetBufferData(m_VSMLodTraversalArgs, m_InitialVSMLodTraversalArgs);
            cmd.SetBufferData(MeshletListBuildJobCounterBuffer, m_ZeroUintUpload);
            cmd.SetBufferData(MeshletListBuildIndirectArgsBuffer, m_InitialIndirectDispatchArgsUpload);
            cmd.SetBufferData(GPUMeshletCullingIndirectDispatchArgsBuffer, m_InitialIndirectDispatchArgsUpload);
            cmd.SetBufferData(VisibleMeshletRenderRequestCounterBuffer, m_ZeroUintUpload);
            cmd.SetBufferData(VisibleRendererListMeshletCountsBuffer, m_ZeroRendererListCountsUpload);
            cmd.SetBufferData(VisibleMeshletIndirectDrawArgsBuffer, m_ZeroIndirectDrawArgsWordsUpload);
            if (SupportsOcclusion)
            {
                cmd.SetBufferData(OccludedMeshletRenderRequestCounterBuffer, m_ZeroUintUpload);
                cmd.SetBufferData(OccludedMeshletIndirectDispatchArgsBuffer, m_InitialIndirectDispatchArgsUpload);
                cmd.SetBufferData(RecoveredRendererListMeshletCountsBuffer, m_ZeroRendererListCountsUpload);
                cmd.SetBufferData(RecoveredMeshletIndirectDrawArgsBuffer, m_ZeroIndirectDrawArgsWordsUpload);
                cmd.SetBufferData(OccludedInstanceArgsBuffer, m_InitialVSMLodTraversalArgs);
                cmd.SetBufferData(OccludedHierarchyNodeArgsBuffer, m_InitialVSMLodTraversalArgs);
                cmd.SetBufferData(SwVisibleMeshletCounterBuffer, m_ZeroUintUpload);
                cmd.SetBufferData(SwVisibleMeshletIndirectDispatchArgsBuffer, m_InitialIndirectDispatchArgsUpload);
                cmd.SetBufferData(SwMaskedVisibleMeshletCounterBuffer, m_ZeroUintUpload);
                cmd.SetBufferData(SwMaskedVisibleMeshletIndirectDispatchArgsBuffer, m_InitialIndirectDispatchArgsUpload);
                cmd.SetBufferData(SwRecoveredMeshletCounterBuffer, m_ZeroUintUpload);
                cmd.SetBufferData(SwRecoveredMeshletIndirectDispatchArgsBuffer, m_InitialIndirectDispatchArgsUpload);
                cmd.SetBufferData(SwMaskedRecoveredMeshletCounterBuffer, m_ZeroUintUpload);
                cmd.SetBufferData(SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer, m_InitialIndirectDispatchArgsUpload);
            }
        }

        public void ResetForOcclusionRecovery(CommandBuffer cmd)
        {
            ThrowIfDisposed();

            if (cmd == null)
            {
                throw new ArgumentNullException(nameof(cmd));
            }

            if (m_VSMLodTraversalArgs != null)
                cmd.SetBufferData(m_VSMLodTraversalArgs, m_InitialVSMLodTraversalArgs);
            cmd.SetBufferData(MeshletListBuildJobCounterBuffer, m_ZeroUintUpload);
            cmd.SetBufferData(MeshletListBuildIndirectArgsBuffer, m_InitialIndirectDispatchArgsUpload);
            cmd.SetBufferData(GPUMeshletCullingIndirectDispatchArgsBuffer, m_InitialIndirectDispatchArgsUpload);
            cmd.SetBufferData(VisibleMeshletRenderRequestCounterBuffer, m_ZeroUintUpload);
            cmd.SetBufferData(VisibleRendererListMeshletCountsBuffer, m_ZeroRendererListCountsUpload);
            if (SupportsOcclusion)
            {
                cmd.SetBufferData(RecoveredRendererListMeshletCountsBuffer, m_ZeroRendererListCountsUpload);
                cmd.SetBufferData(RecoveredMeshletIndirectDrawArgsBuffer, m_ZeroIndirectDrawArgsWordsUpload);
                cmd.SetBufferData(SwRecoveredMeshletCounterBuffer, m_ZeroUintUpload);
                cmd.SetBufferData(SwRecoveredMeshletIndirectDispatchArgsBuffer, m_InitialIndirectDispatchArgsUpload);
                cmd.SetBufferData(SwMaskedRecoveredMeshletCounterBuffer, m_ZeroUintUpload);
                cmd.SetBufferData(SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer, m_InitialIndirectDispatchArgsUpload);
            }
        }

        public void BindGlobals(CommandBuffer cmd)
        {
            ThrowIfDisposed();

            if (cmd == null)
            {
                throw new ArgumentNullException(nameof(cmd));
            }

            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._CullingContexts, CullingContextBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._LODSelectionContexts, LodSelectionContextBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._MeshletListBuildJobs, MeshletListBuildJobsBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._MeshletListBuildJobCounter, MeshletListBuildJobCounterBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._MeshletListBuildIndirectArgs, MeshletListBuildIndirectArgsBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._VisibleMeshletRenderRequests, VisibleMeshletRenderRequestsBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._VisibleMeshletRenderRequestCounter, VisibleMeshletRenderRequestCounterBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._VisibleRendererListMeshletCounts, VisibleRendererListMeshletCountsBuffer);
            cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._VisibleMeshletIndirectDrawArgs, VisibleMeshletIndirectDrawArgsBuffer);
            if (SupportsOcclusion)
            {
                cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._OccludedMeshletRenderRequests, OccludedMeshletRenderRequestsBuffer);
                cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._OccludedMeshletRenderRequestCounter, OccludedMeshletRenderRequestCounterBuffer);
                cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._OccludedMeshletIndirectDispatchArgs, OccludedMeshletIndirectDispatchArgsBuffer);
                cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._RecoveredMeshletRenderRequests, RecoveredMeshletRenderRequestsBuffer);
                cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._RecoveredRendererListMeshletCounts, RecoveredRendererListMeshletCountsBuffer);
                cmd.SetGlobalBuffer(VividGPUDrivenShaderIDs._RecoveredMeshletIndirectDrawArgs, RecoveredMeshletIndirectDrawArgsBuffer);
            }
        }

        public void Dispose()
        {
            if (m_IsDisposed)
            {
                return;
            }

            m_VSMLodTraversalTasks?.Dispose();
            m_VSMLodTraversalArgs?.Dispose();
            m_VSMLodTraversalTasks = null;
            m_VSMLodTraversalArgs = null;
            DisposeNativeArray(ref m_InitialVSMLodTraversalArgs);
            m_CullingContextBuffer?.Dispose();
            m_LodSelectionContextBuffer?.Dispose();
            m_MeshletListBuildJobsBuffer?.Dispose();
            m_MeshletListBuildJobCounterBuffer?.Dispose();
            m_MeshletListBuildIndirectArgsBuffer?.Dispose();
            m_CandidateMeshletRenderRequestsBuffer?.Dispose();
            m_GPUMeshletCullingIndirectDispatchArgsBuffer?.Dispose();
            m_VisibleMeshletRenderRequestsBuffer?.Dispose();
            m_VisibleMeshletRenderRequestCounterBuffer?.Dispose();
            m_VisibleRendererListMeshletCountsBuffer?.Dispose();
            m_VisibleMeshletIndirectDrawArgsBuffer?.Dispose();
            m_OccludedMeshletRenderRequestsBuffer?.Dispose();
            m_OccludedMeshletRenderRequestCounterBuffer?.Dispose();
            m_OccludedMeshletIndirectDispatchArgsBuffer?.Dispose();
            m_RecoveredMeshletRenderRequestsBuffer?.Dispose();
            m_RecoveredRendererListMeshletCountsBuffer?.Dispose();
            m_RecoveredMeshletIndirectDrawArgsBuffer?.Dispose();
            m_OccludedInstanceTasksBuffer?.Dispose();
            m_OccludedInstanceArgsBuffer?.Dispose();
            m_OccludedHierarchyNodeTasksBuffer?.Dispose();
            m_OccludedHierarchyNodeArgsBuffer?.Dispose();
            m_SwVisibleMeshletRenderRequestsBuffer?.Dispose();
            m_SwVisibleMeshletCounterBuffer?.Dispose();
            m_SwVisibleMeshletIndirectDispatchArgsBuffer?.Dispose();
            m_SwMaskedVisibleMeshletRenderRequestsBuffer?.Dispose();
            m_SwMaskedVisibleMeshletCounterBuffer?.Dispose();
            m_SwMaskedVisibleMeshletIndirectDispatchArgsBuffer?.Dispose();
            m_SwRecoveredMeshletRenderRequestsBuffer?.Dispose();
            m_SwRecoveredMeshletCounterBuffer?.Dispose();
            m_SwRecoveredMeshletIndirectDispatchArgsBuffer?.Dispose();
            m_SwMaskedRecoveredMeshletRenderRequestsBuffer?.Dispose();
            m_SwMaskedRecoveredMeshletCounterBuffer?.Dispose();
            m_SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer?.Dispose();
            DisposeNativeArray(ref m_CullingContextUpload);
            DisposeNativeArray(ref m_LodSelectionContextUpload);
            DisposeNativeArray(ref m_InitialIndirectDispatchArgsUpload);
            DisposeNativeArray(ref m_ZeroUintUpload);
            DisposeNativeArray(ref m_ZeroRendererListCountsUpload);
            DisposeNativeArray(ref m_ZeroIndirectDrawArgsWordsUpload);

            m_CullingContextBuffer = null;
            m_LodSelectionContextBuffer = null;
            m_MeshletListBuildJobsBuffer = null;
            m_MeshletListBuildJobCounterBuffer = null;
            m_MeshletListBuildIndirectArgsBuffer = null;
            m_CandidateMeshletRenderRequestsBuffer = null;
            m_GPUMeshletCullingIndirectDispatchArgsBuffer = null;
            m_VisibleMeshletRenderRequestsBuffer = null;
            m_VisibleMeshletRenderRequestCounterBuffer = null;
            m_VisibleRendererListMeshletCountsBuffer = null;
            m_VisibleMeshletIndirectDrawArgsBuffer = null;
            m_OccludedMeshletRenderRequestsBuffer = null;
            m_OccludedMeshletRenderRequestCounterBuffer = null;
            m_OccludedMeshletIndirectDispatchArgsBuffer = null;
            m_RecoveredMeshletRenderRequestsBuffer = null;
            m_RecoveredRendererListMeshletCountsBuffer = null;
            m_RecoveredMeshletIndirectDrawArgsBuffer = null;
            m_OccludedInstanceTasksBuffer = null;
            m_OccludedInstanceArgsBuffer = null;
            m_OccludedHierarchyNodeTasksBuffer = null;
            m_OccludedHierarchyNodeArgsBuffer = null;
            m_SwVisibleMeshletRenderRequestsBuffer = null;
            m_SwVisibleMeshletCounterBuffer = null;
            m_SwVisibleMeshletIndirectDispatchArgsBuffer = null;
            m_SwMaskedVisibleMeshletRenderRequestsBuffer = null;
            m_SwMaskedVisibleMeshletCounterBuffer = null;
            m_SwMaskedVisibleMeshletIndirectDispatchArgsBuffer = null;
            m_SwRecoveredMeshletRenderRequestsBuffer = null;
            m_SwRecoveredMeshletCounterBuffer = null;
            m_SwRecoveredMeshletIndirectDispatchArgsBuffer = null;
            m_SwMaskedRecoveredMeshletRenderRequestsBuffer = null;
            m_SwMaskedRecoveredMeshletCounterBuffer = null;
            m_SwMaskedRecoveredMeshletIndirectDispatchArgsBuffer = null;
            MaxMeshletListBuildJobCount = 0;
            MaxVisibleMeshletRenderRequestCount = 0;
            CullingContextCount = 0;
            RasterBinCount = RendererListCount;
            m_IsDisposed = true;
        }

        private void SetContextOffsets(ref VividGPUCullingContext cullingContext, int contextIndex)
        {
            int meshletListBuildJobsOffset = GetContextOffset(
                contextIndex,
                MaxMeshletListBuildJobCount);
            int meshletRenderRequestsOffset = GetContextOffset(
                contextIndex,
                MaxVisibleMeshletRenderRequestCount);

            cullingContext.BaseStartInstance = (uint)meshletRenderRequestsOffset;
            cullingContext.MeshletListBuildJobsOffset = (uint)meshletListBuildJobsOffset;
            cullingContext.MeshletRenderRequestsOffset = (uint)meshletRenderRequestsOffset;
        }

        private void EnsureUploadCapacity(int cullingContextCount, int totalRendererListCount)
        {
            ResizeNativeArray(
                ref m_CullingContextUpload,
                cullingContextCount,
                NativeArrayOptions.UninitializedMemory);
            ResizeNativeArray(
                ref m_ZeroUintUpload,
                cullingContextCount,
                NativeArrayOptions.ClearMemory);
            ResizeNativeArray(
                ref m_ZeroRendererListCountsUpload,
                totalRendererListCount,
                NativeArrayOptions.ClearMemory);
            ResizeNativeArray(
                ref m_ZeroIndirectDrawArgsWordsUpload,
                MultiplyCapacity(totalRendererListCount, IndirectDrawArgsWordCount),
                NativeArrayOptions.ClearMemory);
        }

        private void UpdateInitialIndirectDispatchArgs(int cullingContextCount)
        {
            m_InitialIndirectDispatchArgsUpload[0] = new IndirectDispatchArgs
            {
                ThreadGroupsX = 0,
                ThreadGroupsY = (uint)cullingContextCount,
                ThreadGroupsZ = 1,
            };
        }

        private static void EnsureStructuredBuffer(
            ref GraphicsBuffer buffer,
            int count,
            int stride,
            string bufferName
        )
        {
            EnsureStructuredBuffer(ref buffer, count, stride, GraphicsBuffer.Target.Structured, bufferName);
        }

        private static void EnsureStructuredBuffer(
            ref GraphicsBuffer buffer,
            int count,
            int stride,
            GraphicsBuffer.Target target,
            string bufferName
        )
        {
            int clampedCount = Mathf.Max(1, count);
            int clampedStride = Mathf.Max(1, stride);

            if (buffer != null && buffer.count == clampedCount && buffer.stride == clampedStride && buffer.target == target)
            {
                return;
            }

            buffer?.Dispose();
            buffer = new GraphicsBuffer(target, clampedCount, clampedStride)
            {
                name = bufferName,
            };
        }

        private static void EnsureIndirectArgsBuffer(ref GraphicsBuffer buffer, string bufferName)
        {
            const int elementCount = 3;
            const int stride = sizeof(uint);
            GraphicsBuffer.Target target = GraphicsBuffer.Target.Structured | GraphicsBuffer.Target.IndirectArguments;

            if (buffer != null && buffer.count == elementCount && buffer.stride == stride)
            {
                return;
            }

            buffer?.Dispose();
            buffer = new GraphicsBuffer(target, elementCount, stride)
            {
                name = bufferName,
            };
        }

        private static void EnsureIndirectDrawArgsBuffer(ref GraphicsBuffer buffer, int commandCount, string bufferName)
        {
            int elementCount = Mathf.Max(
                IndirectDrawArgsWordCount,
                MultiplyCapacity(commandCount, IndirectDrawArgsWordCount));
            const int stride = sizeof(uint);
            GraphicsBuffer.Target target = GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.IndirectArguments;

            if (buffer != null && buffer.count == elementCount && buffer.stride == stride && buffer.target == target)
            {
                return;
            }

            buffer?.Dispose();
            buffer = new GraphicsBuffer(target, elementCount, stride)
            {
                name = bufferName,
            };
        }

        private void ThrowIfDisposed()
        {
            if (m_IsDisposed)
            {
                throw new ObjectDisposedException(nameof(VividGPUDrivenCullingBuffers));
            }
        }

        private static int MultiplyCapacity(int count, int multiplier)
        {
            long result = (long)count * multiplier;
            if (result < 0 || result > int.MaxValue)
            {
                throw new InvalidOperationException("GPU-driven culling buffer capacity exceeds the supported range.");
            }

            return (int)result;
        }

        private static void DisposeNativeArray<T>(ref NativeArray<T> array)
            where T : struct
        {
            if (!array.IsCreated)
            {
                return;
            }

            array.Dispose();
            array = default;
        }

        private static void ResizeNativeArray<T>(
            ref NativeArray<T> array,
            int length,
            NativeArrayOptions options)
            where T : struct
        {
            if (array.IsCreated && array.Length == length)
            {
                return;
            }

            DisposeNativeArray(ref array);
            array = new NativeArray<T>(length, Allocator.Persistent, options);
        }
    }
}
