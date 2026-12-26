using UnityEngine;
using UnityEngine.Rendering;

namespace VividRP.Runtime
{
    public class VividRenderingData : ContextItem
    {
        public CullingResults cullingResults;
        public ScriptableRenderContext context;

        public override void Reset()
        {
        }
    }

    public sealed class VividGPUDrivenFrameData : ContextItem
    {
        public GraphicsBuffer visibleMeshletRenderRequestsBuffer;
        public GraphicsBuffer visibleMeshletIndirectDrawArgsBuffer;
        public bool requiresDualSlabSidecar;
        public bool requiresSubstrateBuffer;
        public bool occlusionCullingEnabled;
        public bool occlusionHistoryValid;
        public bool occlusionObservationMode;
        public GraphicsBuffer occludedMeshletRenderRequestsBuffer;
        public GraphicsBuffer occludedMeshletRenderRequestCounterBuffer;
        public GraphicsBuffer occludedMeshletIndirectDispatchArgsBuffer;
        public GraphicsBuffer recoveredMeshletRenderRequestsBuffer;
        public GraphicsBuffer recoveredRendererListMeshletCountsBuffer;
        public GraphicsBuffer recoveredMeshletIndirectDrawArgsBuffer;
        public GraphicsBuffer occludedInstanceTasksBuffer;
        public GraphicsBuffer occludedInstanceArgsBuffer;
        public GraphicsBuffer occludedHierarchyNodeTasksBuffer;
        public GraphicsBuffer occludedHierarchyNodeArgsBuffer;
        public bool softwareRasterizationEnabled;
        public float softwareRasterMaxClusterPixels;
        public GraphicsBuffer swVisibleMeshletRenderRequestsBuffer;
        public GraphicsBuffer swVisibleMeshletCounterBuffer;
        public GraphicsBuffer swVisibleMeshletIndirectDispatchArgsBuffer;
        public GraphicsBuffer swMaskedVisibleMeshletRenderRequestsBuffer;
        public GraphicsBuffer swMaskedVisibleMeshletCounterBuffer;
        public GraphicsBuffer swMaskedVisibleMeshletIndirectDispatchArgsBuffer;
        public GraphicsBuffer swRecoveredMeshletRenderRequestsBuffer;
        public GraphicsBuffer swRecoveredMeshletCounterBuffer;
        public GraphicsBuffer swRecoveredMeshletIndirectDispatchArgsBuffer;
        public GraphicsBuffer swMaskedRecoveredMeshletRenderRequestsBuffer;
        public GraphicsBuffer swMaskedRecoveredMeshletCounterBuffer;
        public GraphicsBuffer swMaskedRecoveredMeshletIndirectDispatchArgsBuffer;
        public bool naniteTessellationEnabled;
        public float tessellationPixelsPerEdge;
        public int maxPatchSplitLevels;
        internal PrimitiveScene.VividPrimitiveDrawSet primitiveDrawSet;
        internal PrimitiveScene.VividPrimitiveDrawSet primitiveShadowDrawSet;
        internal PrimitiveScene.VividPrimitiveDrawSet staticPrimitiveShadowDrawSet;
        internal PrimitiveScene.VividPrimitiveDrawSet dynamicPrimitiveShadowDrawSet;
        internal GPUDriven.VividGPUDrivenOcclusionCullingParameters observationRetestParameters;

        public override void Reset()
        {
            visibleMeshletRenderRequestsBuffer = null;
            visibleMeshletIndirectDrawArgsBuffer = null;
            requiresDualSlabSidecar = false;
            requiresSubstrateBuffer = false;
            primitiveDrawSet = null;
            primitiveShadowDrawSet = null;
            staticPrimitiveShadowDrawSet = null;
            dynamicPrimitiveShadowDrawSet = null;
            ResetOcclusion();
        }

        internal void ResetOcclusion()
        {
            occlusionCullingEnabled = false;
            occlusionHistoryValid = false;
            occlusionObservationMode = false;
            occludedMeshletRenderRequestsBuffer = null;
            occludedMeshletRenderRequestCounterBuffer = null;
            occludedMeshletIndirectDispatchArgsBuffer = null;
            recoveredMeshletRenderRequestsBuffer = null;
            recoveredRendererListMeshletCountsBuffer = null;
            recoveredMeshletIndirectDrawArgsBuffer = null;
            occludedInstanceTasksBuffer = null;
            occludedInstanceArgsBuffer = null;
            occludedHierarchyNodeTasksBuffer = null;
            occludedHierarchyNodeArgsBuffer = null;
            softwareRasterizationEnabled = false;
            softwareRasterMaxClusterPixels = 0f;
            swVisibleMeshletRenderRequestsBuffer = null;
            swVisibleMeshletCounterBuffer = null;
            swVisibleMeshletIndirectDispatchArgsBuffer = null;
            swMaskedVisibleMeshletRenderRequestsBuffer = null;
            swMaskedVisibleMeshletCounterBuffer = null;
            swMaskedVisibleMeshletIndirectDispatchArgsBuffer = null;
            swRecoveredMeshletRenderRequestsBuffer = null;
            swRecoveredMeshletCounterBuffer = null;
            swRecoveredMeshletIndirectDispatchArgsBuffer = null;
            swMaskedRecoveredMeshletRenderRequestsBuffer = null;
            swMaskedRecoveredMeshletCounterBuffer = null;
            swMaskedRecoveredMeshletIndirectDispatchArgsBuffer = null;
            naniteTessellationEnabled = false;
            tessellationPixelsPerEdge = GPUDriven.VividGPUDrivenDefaults.TessellationPixelsPerEdge;
            maxPatchSplitLevels = GPUDriven.VividGPUDrivenDefaults.MaxPatchSplitLevels;
            observationRetestParameters = default;
        }
    }

    public sealed class VividGPUDrivenDecalData : ContextItem
    {
        public bool isEnabled;

        public override void Reset()
        {
            isEnabled = false;
        }
    }
}
