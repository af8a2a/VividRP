using System;
using UnityEngine;
using UnityEngine.Rendering;
using VividRP.Runtime.PrimitiveScene;
using VividRP.Runtime.VirtualShadowMap;

namespace VividRP.Runtime.GPUDriven
{
    internal sealed class VividGPUDrivenCullingDispatcher : IDisposable
    {
        private ComputeShader m_GPUInstanceCullingCompute;
        private ComputeShader m_MeshletListBuildCompute;
        private ComputeShader m_GPUMeshletCullingCompute;
        private ComputeShader m_FixupVisibleMeshletIndirectDrawArgsCompute;
        private int m_GPUInstanceVSMCullingKernel = -1, m_MeshletListBuildVSMKernel = -1, m_GPUMeshletVSMCullingKernel = -1;
        private int m_GPUInstanceVSMCompactedKernel = -1, m_MeshletListBuildVSMCompactedKernel = -1;
        private int m_GPUMeshletVSMCompactedKernel = -1, m_FixupVSMCompactedKernel = -1, m_CompactVSMViewsKernel = -1;
        private int m_GPUInstanceVSMTraversalKernel = -1;
        private int m_GPUInstanceMainTraversalKernel = -1;
        private static readonly ProfilingSampler s_MainLODTraversal = new("GPUDriven.MainLODTraversal");
        private int m_GPUInstanceCullingKernel = -1;
        private int m_MeshletListBuildKernel = -1;
        private int m_GPUMeshletCullingKernel = -1;
        private int m_GPUMeshletOcclusionTestAllKernel = -1;
        private int m_FixupOccludedMeshletIndirectArgsKernel = -1;
        private int m_PrepareOcclusionRetestKernel = -1;
        private int m_OcclusionRetestKernel = -1;
        private int m_FixupVisibleMeshletIndirectDrawArgsKernel = -1;
        private readonly VividGPUCullingContext[] m_SingleCullingContext = new VividGPUCullingContext[1];
        private GraphicsBuffer m_DrawSetInstanceIndicesPlaceholder;
        private VividPrimitiveSceneBufferSet m_PlaceholderPrimitiveBuffers;
        private bool m_IsDisposed;

        public VividGPUDrivenCullingDispatcher(bool supportsOcclusion = true)
        {
            BufferSet = new VividGPUDrivenCullingBuffers(supportsOcclusion);
        }

        public VividGPUDrivenCullingBuffers BufferSet { get; }

        public void Dispatch(
            CommandBuffer cmd,
            Camera camera,
            VividGPUDrivenSceneData sceneData,
            VividGPUDrivenBufferSet sceneBuffers,
            ComputeShader gpuInstanceCullingCompute,
            ComputeShader meshletListBuildCompute,
            ComputeShader gpuMeshletCullingCompute,
            ComputeShader fixupVisibleMeshletIndirectDrawArgsCompute,
            VividInstancePassMask passMask,
            int forcedMeshLODNodeDepth,
            float meshLODErrorThreshold,
            VividGPUDrivenOcclusionCullingParameters occlusionParameters = default,
            GraphicsBuffer drawSetInstanceIndices = null,
            int drawSetInstanceCount = -1,
            VividPrimitiveScene primitiveScene = null,
            VividPrimitiveSceneBufferSet primitiveBuffers = null,
            bool usePrimitiveSceneDirect = false
        )
        {
            if (camera == null)
            {
                throw new ArgumentNullException(nameof(camera));
            }

            VividGPUCullingContext cullingContext;
            VividGPULODSelectionContext lodSelectionContext;
            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCullBuildContextMarker.Auto())
            {
                camera.Build(
                    passMask,
                    out cullingContext,
                    out lodSelectionContext
                );
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCullDispatchMarker.Auto())
            {
                Dispatch(
                    cmd,
                    cullingContext,
                    lodSelectionContext,
                    sceneData,
                    sceneBuffers,
                    gpuInstanceCullingCompute,
                    meshletListBuildCompute,
                    gpuMeshletCullingCompute,
                    fixupVisibleMeshletIndirectDrawArgsCompute,
                    forcedMeshLODNodeDepth,
                    meshLODErrorThreshold,
                    occlusionParameters,
                    drawSetInstanceIndices,
                    drawSetInstanceCount,
                    primitiveScene,
                    primitiveBuffers,
                    usePrimitiveSceneDirect
                );
            }
        }

        public void Dispatch(
            CommandBuffer cmd,
            in VividGPUCullingContext cullingContext,
            in VividGPULODSelectionContext lodSelectionContext,
            VividGPUDrivenSceneData sceneData,
            VividGPUDrivenBufferSet sceneBuffers,
            ComputeShader gpuInstanceCullingCompute,
            ComputeShader meshletListBuildCompute,
            ComputeShader gpuMeshletCullingCompute,
            ComputeShader fixupVisibleMeshletIndirectDrawArgsCompute,
            int forcedMeshLODNodeDepth,
            float meshLODErrorThreshold,
            VividGPUDrivenOcclusionCullingParameters occlusionParameters = default,
            GraphicsBuffer drawSetInstanceIndices = null,
            int drawSetInstanceCount = -1,
            VividPrimitiveScene primitiveScene = null,
            VividPrimitiveSceneBufferSet primitiveBuffers = null,
            bool usePrimitiveSceneDirect = false
        )
        {
            m_SingleCullingContext[0] = cullingContext;
            DispatchInternal(
                cmd,
                m_SingleCullingContext,
                1,
                lodSelectionContext,
                sceneData,
                sceneBuffers,
                gpuInstanceCullingCompute,
                meshletListBuildCompute,
                gpuMeshletCullingCompute,
                fixupVisibleMeshletIndirectDrawArgsCompute,
                forcedMeshLODNodeDepth,
                meshLODErrorThreshold,
                occlusionParameters,
                drawSetInstanceIndices,
                drawSetInstanceCount,
                default,
                primitiveScene,
                primitiveBuffers,
                usePrimitiveSceneDirect);
        }

        public void DispatchBatch(
            CommandBuffer cmd,
            VividGPUCullingContext[] cullingContexts,
            int cullingContextCount,
            in VividGPULODSelectionContext lodSelectionContext,
            VividGPUDrivenSceneData sceneData,
            VividGPUDrivenBufferSet sceneBuffers,
            ComputeShader gpuInstanceCullingCompute,
            ComputeShader meshletListBuildCompute,
            ComputeShader gpuMeshletCullingCompute,
            ComputeShader fixupVisibleMeshletIndirectDrawArgsCompute,
            int forcedMeshLODNodeDepth,
            float meshLODErrorThreshold,
            VividGPUDrivenOcclusionCullingParameters occlusionParameters = default,
            GraphicsBuffer drawSetInstanceIndices = null,
            int drawSetInstanceCount = -1,
            VirtualShadowMapCullingParameters vsmCulling = default,
            VividPrimitiveScene primitiveScene = null,
            VividPrimitiveSceneBufferSet primitiveBuffers = null,
            bool usePrimitiveSceneDirect = false
        )
        {
            DispatchInternal(
                cmd,
                cullingContexts,
                cullingContextCount,
                lodSelectionContext,
                sceneData,
                sceneBuffers,
                gpuInstanceCullingCompute,
                meshletListBuildCompute,
                gpuMeshletCullingCompute,
                fixupVisibleMeshletIndirectDrawArgsCompute,
                forcedMeshLODNodeDepth,
                meshLODErrorThreshold,
                occlusionParameters,
                drawSetInstanceIndices,
                drawSetInstanceCount,
                vsmCulling,
                primitiveScene,
                primitiveBuffers,
                usePrimitiveSceneDirect);
        }

        private void DispatchInternal(
            CommandBuffer cmd,
            VividGPUCullingContext[] cullingContexts,
            int cullingContextCount,
            in VividGPULODSelectionContext lodSelectionContext,
            VividGPUDrivenSceneData sceneData,
            VividGPUDrivenBufferSet sceneBuffers,
            ComputeShader gpuInstanceCullingCompute,
            ComputeShader meshletListBuildCompute,
            ComputeShader gpuMeshletCullingCompute,
            ComputeShader fixupVisibleMeshletIndirectDrawArgsCompute,
            int forcedMeshLODNodeDepth,
            float meshLODErrorThreshold,
            in VividGPUDrivenOcclusionCullingParameters occlusionParameters,
            GraphicsBuffer drawSetInstanceIndices,
            int drawSetInstanceCount,
            VirtualShadowMapCullingParameters vsmCulling = default,
            VividPrimitiveScene primitiveScene = null,
            VividPrimitiveSceneBufferSet primitiveBuffers = null,
            bool usePrimitiveSceneDirect = false)
        {
            ThrowIfDisposed();

            if (cmd == null)
            {
                throw new ArgumentNullException(nameof(cmd));
            }

            if (sceneData == null)
            {
                throw new ArgumentNullException(nameof(sceneData));
            }

            if (sceneBuffers == null)
            {
                throw new ArgumentNullException(nameof(sceneBuffers));
            }

            if (cullingContexts == null)
            {
                throw new ArgumentNullException(nameof(cullingContexts));
            }

            if (cullingContextCount <= 0 || cullingContextCount > cullingContexts.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(cullingContextCount));
            }

            bool directPrimitiveMode = usePrimitiveSceneDirect
                && primitiveScene != null
                && primitiveBuffers != null;
            int effectiveInstanceCount = directPrimitiveMode
                ? primitiveScene.DrawSectionTable.Count
                : sceneData.InstanceCount;
            bool drawSetEnabled = ValidateDrawSetInput(drawSetInstanceIndices, drawSetInstanceCount);
            int instanceDispatchCount = drawSetEnabled
                ? drawSetInstanceCount
                : effectiveInstanceCount;

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCullDispatchEnsureCapacityMarker.Auto())
            {
                BufferSet.EnsureCapacity(sceneData, cullingContextCount);
                if (!vsmCulling.IsEnabled || vsmCulling.UsesCompactedViews)
                    BufferSet.EnsureVSMTraversalCapacity(Mathf.Max(effectiveInstanceCount, instanceDispatchCount), cullingContextCount);
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCullDispatchResetBuffersMarker.Auto())
            {
                BufferSet.Reset(cmd);
            }

            if (instanceDispatchCount == 0 ||
                effectiveInstanceCount == 0 ||
                sceneBuffers.InstanceDataBuffer == null ||
                sceneBuffers.MaterialDataBuffer == null ||
                sceneBuffers.MeshLODNodesBuffer == null ||
                sceneBuffers.MeshLODGroupsBuffer == null ||
                sceneBuffers.MeshLODGroupOverflowBuffer == null ||
                sceneBuffers.MeshletsBuffer == null ||
                gpuInstanceCullingCompute == null ||
                meshletListBuildCompute == null ||
                gpuMeshletCullingCompute == null ||
                fixupVisibleMeshletIndirectDrawArgsCompute == null)
            {
                return;
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCullDispatchEnsureKernelsMarker.Auto())
            {
                EnsureKernels(
                    gpuInstanceCullingCompute,
                    meshletListBuildCompute,
                    gpuMeshletCullingCompute,
                    fixupVisibleMeshletIndirectDrawArgsCompute
                );
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCullDispatchUploadContextsMarker.Auto())
            {
                BufferSet.UploadContexts(cmd, cullingContexts, cullingContextCount, lodSelectionContext);
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCullDispatchInstanceCullingMarker.Auto())
            {
                DispatchGPUInstanceCulling(
                    cmd,
                    effectiveInstanceCount,
                    instanceDispatchCount,
                    cullingContextCount,
                    sceneBuffers,
                    drawSetEnabled,
                    drawSetInstanceIndices,
                    forcedMeshLODNodeDepth,
                    meshLODErrorThreshold,
                    in vsmCulling,
                    primitiveScene,
                    primitiveBuffers,
                    directPrimitiveMode);
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCullDispatchMeshletListBuildMarker.Auto())
            {
                DispatchMeshletListBuild(
                    cmd,
                    effectiveInstanceCount,
                    sceneBuffers,
                    cullingContextCount,
                    forcedMeshLODNodeDepth,
                    meshLODErrorThreshold,
                    in vsmCulling,
                    primitiveScene,
                    primitiveBuffers,
                    directPrimitiveMode);
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCullDispatchFixupDrawArgsMarker.Auto())
            {
                DispatchFixupVisibleMeshletIndirectDrawArgs(cmd, cullingContextCount, in vsmCulling);
            }

            using (RenderPassProfilingUtility.PrepareFrameSubsystemGPUDrivenCullDispatchMeshletCullingMarker.Auto())
            {
                DispatchGPUMeshletCulling(
                    cmd,
                    sceneBuffers,
                    cullingContextCount,
                    occlusionParameters,
                    in vsmCulling,
                    primitiveScene,
                    primitiveBuffers,
                    directPrimitiveMode);
            }
        }

        public void BindGlobals(CommandBuffer cmd)
        {
            ThrowIfDisposed();
            BufferSet.BindGlobals(cmd);
        }

        public void Dispose()
        {
            if (m_IsDisposed)
            {
                return;
            }

            BufferSet.Dispose();
            m_DrawSetInstanceIndicesPlaceholder?.Dispose();
            m_DrawSetInstanceIndicesPlaceholder = null;
            m_PlaceholderPrimitiveBuffers?.Dispose();
            m_PlaceholderPrimitiveBuffers = null;
            m_GPUInstanceCullingCompute = null;
            m_MeshletListBuildCompute = null;
            m_GPUMeshletCullingCompute = null;
            m_FixupVisibleMeshletIndirectDrawArgsCompute = null;
            m_GPUInstanceVSMCullingKernel = m_MeshletListBuildVSMKernel = m_GPUMeshletVSMCullingKernel = -1;
            m_GPUInstanceVSMCompactedKernel = m_MeshletListBuildVSMCompactedKernel = m_GPUMeshletVSMCompactedKernel = -1;
            m_FixupVSMCompactedKernel = m_CompactVSMViewsKernel = m_GPUInstanceVSMTraversalKernel = -1;
            m_GPUInstanceCullingKernel = -1;
            m_GPUInstanceMainTraversalKernel = -1;
            m_MeshletListBuildKernel = -1;
            m_GPUMeshletCullingKernel = -1;
            m_GPUMeshletOcclusionTestAllKernel = -1;
            m_FixupOccludedMeshletIndirectArgsKernel = -1;
            m_PrepareOcclusionRetestKernel = -1;
            m_OcclusionRetestKernel = -1;
            m_FixupVisibleMeshletIndirectDrawArgsKernel = -1;
            m_IsDisposed = true;
        }

        private void DispatchGPUInstanceCulling(
            CommandBuffer cmd,
            int instanceCount,
            int instanceDispatchCount,
            int cullingContextCount,
            VividGPUDrivenBufferSet sceneBuffers,
            bool drawSetEnabled,
            GraphicsBuffer drawSetInstanceIndices,
            int forcedMeshLODNodeDepth,
            float meshLODErrorThreshold,
            in VirtualShadowMapCullingParameters vsmCulling,
            VividPrimitiveScene primitiveScene,
            VividPrimitiveSceneBufferSet primitiveBuffers,
            bool directPrimitiveMode
        )
        {
            int kernel = m_GPUInstanceCullingKernel;
            if (vsmCulling.IsEnabled)
            {
                if (m_GPUInstanceVSMCullingKernel < 0) m_GPUInstanceVSMCullingKernel = m_GPUInstanceCullingCompute.FindKernel("CSVSMHierarchyDirect");
                kernel = m_GPUInstanceVSMCullingKernel;
                if (vsmCulling.UsesCompactedViews)
                {
                    if (m_GPUInstanceVSMCompactedKernel < 0) m_GPUInstanceVSMCompactedKernel = m_GPUInstanceCullingCompute.FindKernel("CSVSMHierarchyEnqueue");
                    kernel = m_GPUInstanceVSMCompactedKernel;
                    BindLODTraversalQueue(cmd, kernel);
                }
                vsmCulling.Bind(cmd, m_GPUInstanceCullingCompute, kernel);
            }
            else
            {
                BindLODTraversalQueue(cmd, kernel);
            }
            // Both view paths use the same cached topology and resident-leaf masks.
            sceneBuffers.VSMLODHierarchy.Bind(cmd, m_GPUInstanceCullingCompute, kernel, forcedMeshLODNodeDepth);
            cmd.SetComputeBufferParam(m_GPUInstanceCullingCompute, kernel,
                VividGPUDrivenShaderIDs._LODSelectionContexts, BufferSet.LodSelectionContextBuffer);
            cmd.SetComputeFloatParam(m_GPUInstanceCullingCompute,
                VividGPUDrivenShaderIDs._MeshLODErrorThreshold, Mathf.Max(0.0f, meshLODErrorThreshold));

            cmd.SetComputeBufferParam(
                m_GPUInstanceCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._CullingContexts,
                BufferSet.CullingContextBuffer
            );
            cmd.SetComputeIntParam(
                m_GPUInstanceCullingCompute,
                VividGPUDrivenShaderIDs._CullingContextCount,
                cullingContextCount
            );
            cmd.SetComputeBufferParam(
                m_GPUInstanceCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._InstanceData,
                sceneBuffers.InstanceDataBuffer
            );
            cmd.SetComputeIntParam(
                m_GPUInstanceCullingCompute,
                VividGPUDrivenShaderIDs._InstanceDataCount,
                instanceCount
            );
            BindPrimitiveSceneToCompute(
                cmd,
                m_GPUInstanceCullingCompute,
                kernel,
                primitiveScene,
                primitiveBuffers,
                directPrimitiveMode);
            cmd.SetComputeBufferParam(
                m_GPUInstanceCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._VividPrimitiveDrawSetInstanceIndices,
                drawSetEnabled && drawSetInstanceIndices != null
                    ? drawSetInstanceIndices
                    : GetDrawSetInstanceIndicesPlaceholder()
            );
            cmd.SetComputeIntParam(
                m_GPUInstanceCullingCompute,
                VividGPUDrivenShaderIDs._VividPrimitiveDrawSetInstanceCount,
                drawSetEnabled ? instanceDispatchCount : 0
            );
            cmd.SetComputeIntParam(
                m_GPUInstanceCullingCompute,
                VividGPUDrivenShaderIDs._VividPrimitiveDrawSetEnabled,
                drawSetEnabled ? 1 : 0
            );
            cmd.SetComputeBufferParam(
                m_GPUInstanceCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._MeshletListBuildJobs,
                BufferSet.MeshletListBuildJobsBuffer
            );
            cmd.SetComputeBufferParam(
                m_GPUInstanceCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._MeshletListBuildJobCounter,
                BufferSet.MeshletListBuildJobCounterBuffer
            );
            cmd.SetComputeBufferParam(
                m_GPUInstanceCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._MeshletListBuildIndirectArgs,
                BufferSet.MeshletListBuildIndirectArgsBuffer
            );

            int threadGroupCountX =
                (instanceDispatchCount + (int) Meshlets.VividMeshletComputeShaders.GPUInstanceCullingThreadGroupSize - 1) /
                (int) Meshlets.VividMeshletComputeShaders.GPUInstanceCullingThreadGroupSize;
            if (vsmCulling.UsesCompactedViews)
            {
                if (m_CompactVSMViewsKernel < 0) m_CompactVSMViewsKernel = m_GPUInstanceCullingCompute.FindKernel("CSCompactVSMViews");
                vsmCulling.CompactViews(cmd, m_GPUInstanceCullingCompute, m_CompactVSMViewsKernel,
                    instanceDispatchCount, cullingContextCount, BufferSet.MeshletListBuildIndirectArgsBuffer);
                cmd.DispatchCompute(m_GPUInstanceCullingCompute, kernel, vsmCulling.InstanceDispatchArgs,
                    vsmCulling.InstanceDispatchArgsByteOffset);
                DispatchLODTraversal(cmd, sceneBuffers, forcedMeshLODNodeDepth, in vsmCulling, primitiveScene, primitiveBuffers, directPrimitiveMode);
            }
            else
            {
                cmd.DispatchCompute(
                    m_GPUInstanceCullingCompute,
                    kernel,
                    threadGroupCountX,
                    cullingContextCount,
                    1);
                if (!vsmCulling.IsEnabled)
                    DispatchLODTraversal(cmd, sceneBuffers, forcedMeshLODNodeDepth, in vsmCulling, primitiveScene, primitiveBuffers, directPrimitiveMode);
            }
        }

        private void BindLODTraversalQueue(CommandBuffer cmd, int kernel)
        {
            cmd.SetComputeBufferParam(m_GPUInstanceCullingCompute, kernel,
                VividGPUDrivenShaderIDs._VSMLodTraversalTasks, BufferSet.VSMLodTraversalTasks);
            cmd.SetComputeBufferParam(m_GPUInstanceCullingCompute, kernel,
                VividGPUDrivenShaderIDs._VSMLodTraversalArgs, BufferSet.VSMLodTraversalArgs);
        }

        private void DispatchLODTraversal(
            CommandBuffer cmd,
            VividGPUDrivenBufferSet sceneBuffers,
            int forcedMeshLODNodeDepth,
            in VirtualShadowMapCullingParameters vsmCulling,
            VividPrimitiveScene primitiveScene,
            VividPrimitiveSceneBufferSet primitiveBuffers,
            bool directPrimitiveMode)
        {
            int kernel;
            if (vsmCulling.IsEnabled)
            {
                if (m_GPUInstanceVSMTraversalKernel < 0)
                    m_GPUInstanceVSMTraversalKernel = m_GPUInstanceCullingCompute.FindKernel("CSVSMHierarchyTraverseBalanced");
                kernel = m_GPUInstanceVSMTraversalKernel;
            }
            else
            {
                if (m_GPUInstanceMainTraversalKernel < 0)
                    m_GPUInstanceMainTraversalKernel = m_GPUInstanceCullingCompute.FindKernel("CSMainHierarchyTraverse");
                kernel = m_GPUInstanceMainTraversalKernel;
            }
            using var scope = new ProfilingScope(cmd, vsmCulling.IsEnabled ? VSMProfiling.LODTraversal : s_MainLODTraversal);
            BindLODTraversalQueue(cmd, kernel);
            sceneBuffers.VSMLODHierarchy.Bind(cmd, m_GPUInstanceCullingCompute, kernel, forcedMeshLODNodeDepth);
            if (vsmCulling.IsEnabled) vsmCulling.Bind(cmd, m_GPUInstanceCullingCompute, kernel);
            // Counts, LOD threshold and view parameters are shader-wide values set
            // by the enqueue dispatch. Buffer bindings are specific to each kernel.
            cmd.SetComputeBufferParam(m_GPUInstanceCullingCompute, kernel,
                VividGPUDrivenShaderIDs._LODSelectionContexts, BufferSet.LodSelectionContextBuffer);
            cmd.SetComputeBufferParam(m_GPUInstanceCullingCompute, kernel,
                VividGPUDrivenShaderIDs._CullingContexts, BufferSet.CullingContextBuffer);
            cmd.SetComputeBufferParam(m_GPUInstanceCullingCompute, kernel,
                VividGPUDrivenShaderIDs._InstanceData, sceneBuffers.InstanceDataBuffer);
            BindPrimitiveSceneToCompute(
                cmd,
                m_GPUInstanceCullingCompute,
                kernel,
                primitiveScene,
                primitiveBuffers,
                directPrimitiveMode);
            cmd.SetComputeBufferParam(m_GPUInstanceCullingCompute, kernel,
                VividGPUDrivenShaderIDs._MeshletListBuildJobs, BufferSet.MeshletListBuildJobsBuffer);
            cmd.SetComputeBufferParam(m_GPUInstanceCullingCompute, kernel,
                VividGPUDrivenShaderIDs._MeshletListBuildJobCounter, BufferSet.MeshletListBuildJobCounterBuffer);
            cmd.SetComputeBufferParam(m_GPUInstanceCullingCompute, kernel,
                VividGPUDrivenShaderIDs._MeshletListBuildIndirectArgs, BufferSet.MeshletListBuildIndirectArgsBuffer);
            cmd.DispatchCompute(m_GPUInstanceCullingCompute, kernel, BufferSet.VSMLodTraversalArgs, 0);
        }

        private bool ValidateDrawSetInput(
            GraphicsBuffer drawSetInstanceIndices,
            int drawSetInstanceCount)
        {
            if (drawSetInstanceCount < -1)
                throw new ArgumentOutOfRangeException(nameof(drawSetInstanceCount));

            bool drawSetEnabled = drawSetInstanceCount >= 0;
            if (!drawSetEnabled)
            {
                if (drawSetInstanceIndices != null)
                {
                    throw new ArgumentException(
                        "A DrawSet instance count is required when a DrawSet index buffer is provided.",
                        nameof(drawSetInstanceIndices));
                }
                return false;
            }

            if (drawSetInstanceCount == 0)
                return true;

            if (drawSetInstanceIndices == null)
                throw new ArgumentNullException(nameof(drawSetInstanceIndices));
            if ((drawSetInstanceIndices.target & GraphicsBuffer.Target.Structured) == 0
                || drawSetInstanceIndices.stride != sizeof(uint))
            {
                throw new ArgumentException(
                    "The DrawSet instance index buffer must be a structured uint buffer.",
                    nameof(drawSetInstanceIndices));
            }
            if (drawSetInstanceCount > drawSetInstanceIndices.count)
                throw new ArgumentOutOfRangeException(nameof(drawSetInstanceCount));
            return true;
        }

        private GraphicsBuffer GetDrawSetInstanceIndicesPlaceholder()
        {
            if (m_DrawSetInstanceIndicesPlaceholder != null)
                return m_DrawSetInstanceIndicesPlaceholder;

            m_DrawSetInstanceIndicesPlaceholder = new GraphicsBuffer(
                GraphicsBuffer.Target.Structured,
                1,
                sizeof(uint))
            {
                name = "VividPrimitiveDrawSet_InstanceIndicesPlaceholder",
            };
            m_DrawSetInstanceIndicesPlaceholder.SetData(new[] { 0u });
            return m_DrawSetInstanceIndicesPlaceholder;
        }

        private void BindPrimitiveSceneToCompute(
            CommandBuffer cmd,
            ComputeShader compute,
            int kernel,
            VividPrimitiveScene primitiveScene,
            VividPrimitiveSceneBufferSet primitiveBuffers,
            bool directPrimitiveMode)
        {
            VividPrimitiveSceneBufferSet targetBuffers = primitiveBuffers ?? GetPlaceholderPrimitiveBuffers();
            targetBuffers.BindToCompute(
                cmd,
                compute,
                kernel,
                primitiveScene,
                directPrimitiveMode && primitiveBuffers != null && primitiveScene != null);
        }

        private VividPrimitiveSceneBufferSet GetPlaceholderPrimitiveBuffers()
        {
            m_PlaceholderPrimitiveBuffers ??= new VividPrimitiveSceneBufferSet();
            return m_PlaceholderPrimitiveBuffers;
        }

        private void DispatchMeshletListBuild(
            CommandBuffer cmd,
            int instanceCount,
            VividGPUDrivenBufferSet sceneBuffers,
            int cullingContextCount,
            int forcedMeshLODNodeDepth,
            float meshLODErrorThreshold,
            in VirtualShadowMapCullingParameters vsmCulling,
            VividPrimitiveScene primitiveScene,
            VividPrimitiveSceneBufferSet primitiveBuffers,
            bool directPrimitiveMode
        )
        {
            int kernel = m_MeshletListBuildKernel;
            if (vsmCulling.IsEnabled)
            {
                if (m_MeshletListBuildVSMKernel < 0) m_MeshletListBuildVSMKernel = m_MeshletListBuildCompute.FindKernel("CSVSM");
                kernel = m_MeshletListBuildVSMKernel;
                if (vsmCulling.UsesCompactedViews)
                {
                    if (m_MeshletListBuildVSMCompactedKernel < 0) m_MeshletListBuildVSMCompactedKernel = m_MeshletListBuildCompute.FindKernel("CSVSMGeometryBoundsBatched");
                    kernel = m_MeshletListBuildVSMCompactedKernel;
                    sceneBuffers.VSMGeometryBounds.BindLod(cmd, m_MeshletListBuildCompute, kernel);
                }
                vsmCulling.Bind(cmd, m_MeshletListBuildCompute, kernel);
            }

            cmd.SetComputeBufferParam(
                m_MeshletListBuildCompute,
                kernel,
                VividGPUDrivenShaderIDs._CullingContexts,
                BufferSet.CullingContextBuffer
            );
            cmd.SetComputeIntParam(
                m_MeshletListBuildCompute,
                VividGPUDrivenShaderIDs._CullingContextCount,
                cullingContextCount
            );
            cmd.SetComputeBufferParam(
                m_MeshletListBuildCompute,
                kernel,
                VividGPUDrivenShaderIDs._LODSelectionContexts,
                BufferSet.LodSelectionContextBuffer
            );
            cmd.SetComputeBufferParam(
                m_MeshletListBuildCompute,
                kernel,
                VividGPUDrivenShaderIDs._InstanceData,
                sceneBuffers.InstanceDataBuffer
            );
            cmd.SetComputeIntParam(
                m_MeshletListBuildCompute,
                VividGPUDrivenShaderIDs._InstanceDataCount,
                instanceCount
            );
            BindPrimitiveSceneToCompute(
                cmd,
                m_MeshletListBuildCompute,
                kernel,
                primitiveScene,
                primitiveBuffers,
                directPrimitiveMode);
            cmd.SetComputeBufferParam(
                m_MeshletListBuildCompute,
                kernel,
                VividGPUDrivenShaderIDs._MaterialData,
                sceneBuffers.MaterialDataBuffer
            );
            cmd.SetComputeBufferParam(
                m_MeshletListBuildCompute,
                kernel,
                VividGPUDrivenShaderIDs._MeshLODNodes,
                sceneBuffers.MeshLODNodesBuffer
            );
            cmd.SetComputeBufferParam(
                m_MeshletListBuildCompute,
                kernel,
                VividGPUDrivenShaderIDs._MeshLODGroups,
                sceneBuffers.MeshLODGroupsBuffer
            );
            cmd.SetComputeBufferParam(
                m_MeshletListBuildCompute,
                kernel,
                VividGPUDrivenShaderIDs._MeshLODGroupOverflow,
                sceneBuffers.MeshLODGroupOverflowBuffer
            );
            cmd.SetComputeIntParam(
                m_MeshletListBuildCompute,
                VividGPUDrivenShaderIDs._MeshLODNodeCount,
                sceneBuffers.MeshLODNodeCount
            );
            cmd.SetComputeBufferParam(
                m_MeshletListBuildCompute,
                kernel,
                VividGPUDrivenShaderIDs._MeshletListBuildJobs,
                BufferSet.MeshletListBuildJobsBuffer
            );
            cmd.SetComputeBufferParam(
                m_MeshletListBuildCompute,
                kernel,
                VividGPUDrivenShaderIDs._MeshletListBuildJobCounter,
                BufferSet.MeshletListBuildJobCounterBuffer
            );
            cmd.SetComputeBufferParam(
                m_MeshletListBuildCompute,
                kernel,
                VividGPUDrivenShaderIDs._CandidateMeshletRenderRequests,
                BufferSet.CandidateMeshletRenderRequestsBuffer
            );
            cmd.SetComputeBufferParam(
                m_MeshletListBuildCompute,
                kernel,
                VividGPUDrivenShaderIDs._VisibleMeshletRenderRequestCounter,
                BufferSet.VisibleMeshletRenderRequestCounterBuffer
            );
            cmd.SetComputeBufferParam(
                m_MeshletListBuildCompute,
                kernel,
                VividGPUDrivenShaderIDs._VisibleRendererListMeshletCounts,
                BufferSet.VisibleRendererListMeshletCountsBuffer
            );
            int meshletListRasterBinCount = vsmCulling.IsEnabled
                ? (int)VividRendererListID.Count
                : BufferSet.RasterBinCount;
            cmd.SetComputeIntParam(
                m_MeshletListBuildCompute,
                VividGPUDrivenShaderIDs._RasterBinCount,
                meshletListRasterBinCount
            );
            if (!vsmCulling.IsEnabled && sceneBuffers.MaterialRasterBinBaseBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    m_MeshletListBuildCompute,
                    kernel,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBase,
                    sceneBuffers.MaterialRasterBinBaseBuffer
                );
                cmd.SetComputeIntParam(
                    m_MeshletListBuildCompute,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBaseCount,
                    sceneBuffers.MaterialRasterBinBaseCount
                );
            }
            else
            {
                cmd.SetComputeIntParam(
                    m_MeshletListBuildCompute,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBaseCount,
                    0
                );
            }
            cmd.SetComputeIntParam(
                m_MeshletListBuildCompute,
                VividGPUDrivenShaderIDs._ForcedMeshLODNodeDepth,
                forcedMeshLODNodeDepth < 0 ? VividGPUDrivenDefaults.ForcedMeshLODNodeDepth : forcedMeshLODNodeDepth
            );
            cmd.SetComputeFloatParam(
                m_MeshletListBuildCompute,
                VividGPUDrivenShaderIDs._MeshLODErrorThreshold,
                Mathf.Max(0.0f, meshLODErrorThreshold)
            );

            cmd.DispatchCompute(
                m_MeshletListBuildCompute,
                kernel,
                BufferSet.MeshletListBuildIndirectArgsBuffer,
                0
            );
        }

        private void DispatchFixupVisibleMeshletIndirectDrawArgs(
            CommandBuffer cmd,
            int cullingContextCount, in VirtualShadowMapCullingParameters vsmCulling)
        {
            int kernel = m_FixupVisibleMeshletIndirectDrawArgsKernel;
            if (vsmCulling.UsesCompactedViews)
            {
                if (m_FixupVSMCompactedKernel < 0) m_FixupVSMCompactedKernel = m_FixupVisibleMeshletIndirectDrawArgsCompute.FindKernel("CSVSMCompacted");
                kernel = m_FixupVSMCompactedKernel;
                vsmCulling.BindViews(cmd, m_FixupVisibleMeshletIndirectDrawArgsCompute, kernel);
            }
            cmd.SetComputeBufferParam(
                m_FixupVisibleMeshletIndirectDrawArgsCompute,
                kernel,
                VividGPUDrivenShaderIDs._CullingContexts,
                BufferSet.CullingContextBuffer
            );
            cmd.SetComputeIntParam(
                m_FixupVisibleMeshletIndirectDrawArgsCompute,
                VividGPUDrivenShaderIDs._CullingContextCount,
                cullingContextCount
            );
            cmd.SetComputeBufferParam(
                m_FixupVisibleMeshletIndirectDrawArgsCompute,
                kernel,
                VividGPUDrivenShaderIDs._VisibleMeshletRenderRequestCounter,
                BufferSet.VisibleMeshletRenderRequestCounterBuffer
            );
            cmd.SetComputeBufferParam(
                m_FixupVisibleMeshletIndirectDrawArgsCompute,
                kernel,
                VividGPUDrivenShaderIDs._VisibleRendererListMeshletCounts,
                BufferSet.VisibleRendererListMeshletCountsBuffer
            );
            cmd.SetComputeBufferParam(
                m_FixupVisibleMeshletIndirectDrawArgsCompute,
                kernel,
                VividGPUDrivenShaderIDs._VisibleMeshletIndirectDrawArgs,
                BufferSet.VisibleMeshletIndirectDrawArgsBuffer
            );
            cmd.SetComputeBufferParam(
                m_FixupVisibleMeshletIndirectDrawArgsCompute,
                kernel,
                VividGPUDrivenShaderIDs._GPUMeshletCullingIndirectDispatchArgs,
                BufferSet.GPUMeshletCullingIndirectDispatchArgsBuffer
            );
            cmd.SetComputeIntParam(
                m_FixupVisibleMeshletIndirectDrawArgsCompute,
                VividGPUDrivenShaderIDs._RasterBinCount,
                vsmCulling.IsEnabled ? (int)VividRendererListID.Count : BufferSet.RasterBinCount
            );
            cmd.DispatchCompute(
                m_FixupVisibleMeshletIndirectDrawArgsCompute,
                kernel,
                cullingContextCount,
                1,
                1);
        }

        private void DispatchGPUMeshletCulling(
            CommandBuffer cmd,
            VividGPUDrivenBufferSet sceneBuffers,
            int cullingContextCount,
            in VividGPUDrivenOcclusionCullingParameters occlusionParameters,
            in VirtualShadowMapCullingParameters vsmCulling,
            VividPrimitiveScene primitiveScene,
            VividPrimitiveSceneBufferSet primitiveBuffers,
            bool directPrimitiveMode)
        {
            bool testOcclusion = !vsmCulling.IsEnabled && occlusionParameters.IsEnabled
                && BufferSet.SupportsOcclusion
                && m_GPUMeshletOcclusionTestAllKernel >= 0;
            int kernel = testOcclusion
                ? m_GPUMeshletOcclusionTestAllKernel
                : m_GPUMeshletCullingKernel;
            if (vsmCulling.IsEnabled)
            {
                if (m_GPUMeshletVSMCullingKernel < 0) m_GPUMeshletVSMCullingKernel = m_GPUMeshletCullingCompute.FindKernel("CSVSM");
                kernel = m_GPUMeshletVSMCullingKernel;
                if (vsmCulling.UsesCompactedViews)
                {
                    if (m_GPUMeshletVSMCompactedKernel < 0) m_GPUMeshletVSMCompactedKernel = m_GPUMeshletCullingCompute.FindKernel("CSVSMGeometryBounds");
                    kernel = m_GPUMeshletVSMCompactedKernel;
                    sceneBuffers.VSMGeometryBounds.BindMeshlets(cmd, m_GPUMeshletCullingCompute, kernel);
                }
                vsmCulling.Bind(cmd, m_GPUMeshletCullingCompute, kernel);
            }

            cmd.SetComputeBufferParam(
                m_GPUMeshletCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._CullingContexts,
                BufferSet.CullingContextBuffer
            );
            cmd.SetComputeIntParam(
                m_GPUMeshletCullingCompute,
                VividGPUDrivenShaderIDs._CullingContextCount,
                cullingContextCount
            );
            cmd.SetComputeBufferParam(
                m_GPUMeshletCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._InstanceData,
                sceneBuffers.InstanceDataBuffer
            );
            BindPrimitiveSceneToCompute(
                cmd,
                m_GPUMeshletCullingCompute,
                kernel,
                primitiveScene,
                primitiveBuffers,
                directPrimitiveMode);
            cmd.SetComputeBufferParam(
                m_GPUMeshletCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._MaterialData,
                sceneBuffers.MaterialDataBuffer
            );
            cmd.SetComputeBufferParam(
                m_GPUMeshletCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._Meshlets,
                sceneBuffers.MeshletsBuffer
            );
            cmd.SetComputeIntParam(
                m_GPUMeshletCullingCompute,
                VividGPUDrivenShaderIDs._MeshletCount,
                sceneBuffers.MeshletCount
            );
            cmd.SetComputeBufferParam(
                m_GPUMeshletCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._VisibleMeshletRenderRequestCounter,
                BufferSet.VisibleMeshletRenderRequestCounterBuffer
            );
            cmd.SetComputeBufferParam(
                m_GPUMeshletCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._CandidateMeshletRenderRequests,
                BufferSet.CandidateMeshletRenderRequestsBuffer
            );
            cmd.SetComputeBufferParam(
                m_GPUMeshletCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._VisibleMeshletRenderRequests,
                BufferSet.VisibleMeshletRenderRequestsBuffer
            );
            cmd.SetComputeBufferParam(
                m_GPUMeshletCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._VisibleRendererListMeshletCounts,
                BufferSet.VisibleRendererListMeshletCountsBuffer
            );
            cmd.SetComputeBufferParam(
                m_GPUMeshletCullingCompute,
                kernel,
                VividGPUDrivenShaderIDs._VisibleMeshletIndirectDrawArgs,
                BufferSet.VisibleMeshletIndirectDrawArgsBuffer
            );
            int meshletCullRasterBinCount = vsmCulling.IsEnabled
                ? (int)VividRendererListID.Count
                : BufferSet.RasterBinCount;
            cmd.SetComputeIntParam(
                m_GPUMeshletCullingCompute,
                VividGPUDrivenShaderIDs._RasterBinCount,
                meshletCullRasterBinCount
            );
            if (!vsmCulling.IsEnabled && sceneBuffers.MaterialRasterBinBaseBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    m_GPUMeshletCullingCompute,
                    kernel,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBase,
                    sceneBuffers.MaterialRasterBinBaseBuffer
                );
                cmd.SetComputeIntParam(
                    m_GPUMeshletCullingCompute,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBaseCount,
                    sceneBuffers.MaterialRasterBinBaseCount
                );
            }
            else
            {
                cmd.SetComputeIntParam(
                    m_GPUMeshletCullingCompute,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBaseCount,
                    0
                );
            }

            if (testOcclusion)
            {
                BindOcclusionTestParameters(
                    cmd,
                    m_GPUMeshletCullingCompute,
                    kernel,
                    occlusionParameters,
                    testMode: 1);
                cmd.SetComputeBufferParam(
                    m_GPUMeshletCullingCompute,
                    kernel,
                    VividGPUDrivenShaderIDs._OccludedMeshletRenderRequests,
                    BufferSet.OccludedMeshletRenderRequestsBuffer);
                cmd.SetComputeBufferParam(
                    m_GPUMeshletCullingCompute,
                    kernel,
                    VividGPUDrivenShaderIDs._OccludedMeshletRenderRequestCounter,
                    BufferSet.OccludedMeshletRenderRequestCounterBuffer);
                cmd.SetComputeIntParam(
                    m_GPUMeshletCullingCompute,
                    VividGPUDrivenShaderIDs._OccludedMeshletCapacity,
                    BufferSet.MaxVisibleMeshletRenderRequestCount);
            }

            cmd.DispatchCompute(
                m_GPUMeshletCullingCompute,
                kernel,
                BufferSet.GPUMeshletCullingIndirectDispatchArgsBuffer,
                0
            );

            if (!testOcclusion)
                return;

            cmd.SetComputeBufferParam(
                m_GPUMeshletCullingCompute,
                m_FixupOccludedMeshletIndirectArgsKernel,
                VividGPUDrivenShaderIDs._OccludedMeshletRenderRequestCounter,
                BufferSet.OccludedMeshletRenderRequestCounterBuffer);
            cmd.SetComputeBufferParam(
                m_GPUMeshletCullingCompute,
                m_FixupOccludedMeshletIndirectArgsKernel,
                VividGPUDrivenShaderIDs._OccludedMeshletIndirectDispatchArgs,
                BufferSet.OccludedMeshletIndirectDispatchArgsBuffer);
            cmd.SetComputeIntParam(
                m_GPUMeshletCullingCompute,
                VividGPUDrivenShaderIDs._OccludedMeshletCapacity,
                BufferSet.MaxVisibleMeshletRenderRequestCount);
            cmd.DispatchCompute(
                m_GPUMeshletCullingCompute,
                m_FixupOccludedMeshletIndirectArgsKernel,
                1,
                1,
                1);
        }

        internal bool DispatchOcclusionRetest(
            CommandBuffer cmd,
            VividGPUDrivenBufferSet sceneBuffers,
            ComputeShader gpuMeshletCullingCompute,
            RTHandle currentOccluderDepthPyramid,
            Matrix4x4 currentViewProjectionMatrix,
            int width,
            int height,
            int textureWidth,
            int textureHeight,
            int mipCount,
            VividPrimitiveScene primitiveScene = null,
            VividPrimitiveSceneBufferSet primitiveBuffers = null,
            bool usePrimitiveSceneDirect = false)
        {
            ThrowIfDisposed();
            if (cmd == null
                || sceneBuffers == null
                || gpuMeshletCullingCompute == null
                || currentOccluderDepthPyramid == null
                || !BufferSet.SupportsOcclusion)
            {
                return false;
            }

            EnsureMeshletCullingKernels(gpuMeshletCullingCompute);
            if (m_PrepareOcclusionRetestKernel < 0 || m_OcclusionRetestKernel < 0)
                return false;

            cmd.SetComputeIntParam(
                gpuMeshletCullingCompute,
                VividGPUDrivenShaderIDs._RasterBinCount,
                BufferSet.RasterBinCount);
            cmd.SetComputeBufferParam(
                gpuMeshletCullingCompute,
                m_PrepareOcclusionRetestKernel,
                VividGPUDrivenShaderIDs._VisibleMeshletIndirectDrawArgs,
                BufferSet.VisibleMeshletIndirectDrawArgsBuffer);
            cmd.SetComputeBufferParam(
                gpuMeshletCullingCompute,
                m_PrepareOcclusionRetestKernel,
                VividGPUDrivenShaderIDs._RecoveredMeshletIndirectDrawArgs,
                BufferSet.RecoveredMeshletIndirectDrawArgsBuffer);
            cmd.SetComputeBufferParam(
                gpuMeshletCullingCompute,
                m_PrepareOcclusionRetestKernel,
                VividGPUDrivenShaderIDs._RecoveredRendererListMeshletCounts,
                BufferSet.RecoveredRendererListMeshletCountsBuffer);
            int prepareRetestGroups = CoreUtils.DivRoundUp(Mathf.Max(1, BufferSet.RasterBinCount), 64);
            cmd.DispatchCompute(gpuMeshletCullingCompute, m_PrepareOcclusionRetestKernel, prepareRetestGroups, 1, 1);

            var parameters = new VividGPUDrivenOcclusionCullingParameters(
                currentOccluderDepthPyramid,
                currentViewProjectionMatrix,
                width,
                height,
                textureWidth,
                textureHeight,
                mipCount,
                VividGPUDrivenOcclusionHistorySystem.ConservativeDepthBias);
            BindOcclusionTestParameters(
                cmd,
                gpuMeshletCullingCompute,
                m_OcclusionRetestKernel,
                parameters,
                testMode: 2);
            cmd.SetComputeBufferParam(
                gpuMeshletCullingCompute,
                m_OcclusionRetestKernel,
                VividGPUDrivenShaderIDs._InstanceData,
                sceneBuffers.InstanceDataBuffer);
            BindPrimitiveSceneToCompute(
                cmd,
                gpuMeshletCullingCompute,
                m_OcclusionRetestKernel,
                primitiveScene,
                primitiveBuffers,
                usePrimitiveSceneDirect);
            cmd.SetComputeBufferParam(
                gpuMeshletCullingCompute,
                m_OcclusionRetestKernel,
                VividGPUDrivenShaderIDs._MaterialData,
                sceneBuffers.MaterialDataBuffer);
            if (sceneBuffers.MaterialRasterBinBaseBuffer != null)
            {
                cmd.SetComputeBufferParam(
                    gpuMeshletCullingCompute,
                    m_OcclusionRetestKernel,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBase,
                    sceneBuffers.MaterialRasterBinBaseBuffer);
                cmd.SetComputeIntParam(
                    gpuMeshletCullingCompute,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBaseCount,
                    sceneBuffers.MaterialRasterBinBaseCount);
            }
            else
            {
                cmd.SetComputeIntParam(
                    gpuMeshletCullingCompute,
                    VividGPUDrivenShaderIDs._MaterialRasterBinBaseCount,
                    0);
            }
            cmd.SetComputeIntParam(
                gpuMeshletCullingCompute,
                VividGPUDrivenShaderIDs._RasterBinCount,
                BufferSet.RasterBinCount);
            cmd.SetComputeBufferParam(
                gpuMeshletCullingCompute,
                m_OcclusionRetestKernel,
                VividGPUDrivenShaderIDs._Meshlets,
                sceneBuffers.MeshletsBuffer);
            cmd.SetComputeIntParam(
                gpuMeshletCullingCompute,
                VividGPUDrivenShaderIDs._MeshletCount,
                sceneBuffers.MeshletCount);
            cmd.SetComputeBufferParam(
                gpuMeshletCullingCompute,
                m_OcclusionRetestKernel,
                VividGPUDrivenShaderIDs._OccludedMeshletRenderRequests,
                BufferSet.OccludedMeshletRenderRequestsBuffer);
            cmd.SetComputeBufferParam(
                gpuMeshletCullingCompute,
                m_OcclusionRetestKernel,
                VividGPUDrivenShaderIDs._OccludedMeshletRenderRequestCounter,
                BufferSet.OccludedMeshletRenderRequestCounterBuffer);
            cmd.SetComputeBufferParam(
                gpuMeshletCullingCompute,
                m_OcclusionRetestKernel,
                VividGPUDrivenShaderIDs._RecoveredMeshletRenderRequests,
                BufferSet.RecoveredMeshletRenderRequestsBuffer);
            cmd.SetComputeBufferParam(
                gpuMeshletCullingCompute,
                m_OcclusionRetestKernel,
                VividGPUDrivenShaderIDs._RecoveredRendererListMeshletCounts,
                BufferSet.RecoveredRendererListMeshletCountsBuffer);
            cmd.SetComputeBufferParam(
                gpuMeshletCullingCompute,
                m_OcclusionRetestKernel,
                VividGPUDrivenShaderIDs._RecoveredMeshletIndirectDrawArgs,
                BufferSet.RecoveredMeshletIndirectDrawArgsBuffer);
            cmd.SetComputeIntParam(
                gpuMeshletCullingCompute,
                VividGPUDrivenShaderIDs._OccludedMeshletCapacity,
                BufferSet.MaxVisibleMeshletRenderRequestCount);
            cmd.DispatchCompute(
                gpuMeshletCullingCompute,
                m_OcclusionRetestKernel,
                BufferSet.OccludedMeshletIndirectDispatchArgsBuffer,
                0);
            return true;
        }

        private static void BindOcclusionTestParameters(
            CommandBuffer cmd,
            ComputeShader computeShader,
            int kernel,
            in VividGPUDrivenOcclusionCullingParameters parameters,
            int testMode)
        {
            cmd.SetComputeTextureParam(
                computeShader,
                kernel,
                VividGPUDrivenShaderIDs._OccluderDepthPyramid,
                parameters.DepthPyramid);
            cmd.SetComputeMatrixParam(
                computeShader,
                VividGPUDrivenShaderIDs._OccluderViewProjectionMatrix,
                parameters.ViewProjectionMatrix);
            cmd.SetComputeVectorParam(
                computeShader,
                VividGPUDrivenShaderIDs._OccluderDepthPyramidSize,
                new Vector4(
                    parameters.Width,
                    parameters.Height,
                    1.0f / Mathf.Max(1, parameters.Width),
                    1.0f / Mathf.Max(1, parameters.Height)));
            cmd.SetComputeVectorParam(
                computeShader,
                VividGPUDrivenShaderIDs._OccluderDepthPyramidTextureSize,
                new Vector4(
                    parameters.TextureWidth,
                    parameters.TextureHeight,
                    1.0f / Mathf.Max(1, parameters.TextureWidth),
                    1.0f / Mathf.Max(1, parameters.TextureHeight)));
            cmd.SetComputeIntParam(
                computeShader,
                VividGPUDrivenShaderIDs._OccluderDepthPyramidMipCount,
                parameters.MipCount);
            cmd.SetComputeIntParam(
                computeShader,
                VividGPUDrivenShaderIDs._OcclusionTestMode,
                testMode);
            cmd.SetComputeFloatParam(
                computeShader,
                VividGPUDrivenShaderIDs._OcclusionDepthBias,
                parameters.DepthBias);
        }

        private void EnsureKernels(
            ComputeShader gpuInstanceCullingCompute,
            ComputeShader meshletListBuildCompute,
            ComputeShader gpuMeshletCullingCompute,
            ComputeShader fixupVisibleMeshletIndirectDrawArgsCompute
        )
        {
            if (!ReferenceEquals(m_GPUInstanceCullingCompute, gpuInstanceCullingCompute))
            {
                m_GPUInstanceVSMCullingKernel = -1;
                m_GPUInstanceVSMCompactedKernel = m_CompactVSMViewsKernel = m_GPUInstanceVSMTraversalKernel = -1;
                m_GPUInstanceMainTraversalKernel = -1;
                m_GPUInstanceCullingCompute = gpuInstanceCullingCompute;
                m_GPUInstanceCullingKernel = m_GPUInstanceCullingCompute.FindKernel("CSMainHierarchyEnqueue");
            }

            if (!ReferenceEquals(m_MeshletListBuildCompute, meshletListBuildCompute))
            {
                m_MeshletListBuildVSMKernel = -1;
                m_MeshletListBuildVSMCompactedKernel = -1;
                m_MeshletListBuildCompute = meshletListBuildCompute;
                m_MeshletListBuildKernel = m_MeshletListBuildCompute.FindKernel("CS");
            }

            if (!ReferenceEquals(m_GPUMeshletCullingCompute, gpuMeshletCullingCompute))
            {
                EnsureMeshletCullingKernels(gpuMeshletCullingCompute);
            }

            if (!ReferenceEquals(m_FixupVisibleMeshletIndirectDrawArgsCompute, fixupVisibleMeshletIndirectDrawArgsCompute))
            {
                m_FixupVSMCompactedKernel = -1;
                m_FixupVisibleMeshletIndirectDrawArgsCompute = fixupVisibleMeshletIndirectDrawArgsCompute;
                m_FixupVisibleMeshletIndirectDrawArgsKernel = m_FixupVisibleMeshletIndirectDrawArgsCompute != null
                    ? m_FixupVisibleMeshletIndirectDrawArgsCompute.FindKernel("CS")
                    : -1;
            }
        }

        private void EnsureMeshletCullingKernels(ComputeShader gpuMeshletCullingCompute)
        {
            if (ReferenceEquals(m_GPUMeshletCullingCompute, gpuMeshletCullingCompute)
                && m_GPUMeshletCullingKernel >= 0)
            {
                return;
            }

            m_GPUMeshletVSMCullingKernel = -1;
            m_GPUMeshletVSMCompactedKernel = -1;
            m_GPUMeshletCullingCompute = gpuMeshletCullingCompute;
            if (m_GPUMeshletCullingCompute == null)
            {
                m_GPUMeshletCullingKernel = -1;
                m_GPUMeshletOcclusionTestAllKernel = -1;
                m_FixupOccludedMeshletIndirectArgsKernel = -1;
                m_PrepareOcclusionRetestKernel = -1;
                m_OcclusionRetestKernel = -1;
                return;
            }

            m_GPUMeshletCullingKernel = m_GPUMeshletCullingCompute.FindKernel("CS");
            m_GPUMeshletOcclusionTestAllKernel = m_GPUMeshletCullingCompute.FindKernel("CSOcclusionTestAll");
            m_FixupOccludedMeshletIndirectArgsKernel = m_GPUMeshletCullingCompute.FindKernel("CSFixupOccludedMeshletIndirectArgs");
            m_PrepareOcclusionRetestKernel = m_GPUMeshletCullingCompute.FindKernel("CSPrepareOcclusionRetest");
            m_OcclusionRetestKernel = m_GPUMeshletCullingCompute.FindKernel("CSOcclusionTestCulled");
        }

        private void ThrowIfDisposed()
        {
            if (m_IsDisposed)
            {
                throw new ObjectDisposedException(nameof(VividGPUDrivenCullingDispatcher));
            }
        }
    }
}
