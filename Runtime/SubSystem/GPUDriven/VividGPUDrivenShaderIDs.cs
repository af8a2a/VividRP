using System.Diagnostics.CodeAnalysis;
using UnityEngine;

namespace VividRP.Runtime.GPUDriven
{
    [SuppressMessage("ReSharper", "InconsistentNaming")]
    internal static class VividGPUDrivenShaderIDs
    {
        public static readonly int _InstanceData = Shader.PropertyToID(nameof(_InstanceData));
        public static readonly int _MaterialData = Shader.PropertyToID(nameof(_MaterialData));
        public static readonly int _DualSlabMaterialData =
            Shader.PropertyToID(nameof(_DualSlabMaterialData));
        public static readonly int _MaterialParameterData =
            Shader.PropertyToID(nameof(_MaterialParameterData));
        public static readonly int _MaterialResourceData =
            Shader.PropertyToID(nameof(_MaterialResourceData));
        public static readonly int _MaterialRuntimeHeaders = Shader.PropertyToID(nameof(_MaterialRuntimeHeaders));
        public static readonly int _MaterialPrograms = Shader.PropertyToID(nameof(_MaterialPrograms));
        public static readonly int _MaterialRasterBinBase = Shader.PropertyToID(nameof(_MaterialRasterBinBase));
        public static readonly int _SurfaceBindingData = Shader.PropertyToID(nameof(_SurfaceBindingData));
        public static readonly int _TerrainMaterialData = Shader.PropertyToID(nameof(_TerrainMaterialData));
        public static readonly int _TerrainLayerData = Shader.PropertyToID(nameof(_TerrainLayerData));
        public static readonly int _MeshLODGroups = Shader.PropertyToID(nameof(_MeshLODGroups));
        public static readonly int _MeshLODGroupOverflow = Shader.PropertyToID(nameof(_MeshLODGroupOverflow));
        public static readonly int _MeshLODNodes = Shader.PropertyToID(nameof(_MeshLODNodes));
        public static readonly int _Meshlets = Shader.PropertyToID(nameof(_Meshlets));
        public static readonly int _SharedVertexBuffer = Shader.PropertyToID(nameof(_SharedVertexBuffer));
        public static readonly int _SharedVertexPositionBuffer = Shader.PropertyToID(nameof(_SharedVertexPositionBuffer));
        public static readonly int _SharedMeshletPositionQuantBuffer = Shader.PropertyToID(nameof(_SharedMeshletPositionQuantBuffer));
        public static readonly int _SharedVertexAuxBuffer = Shader.PropertyToID(nameof(_SharedVertexAuxBuffer));
        public static readonly int _SharedVertexAuxCount = Shader.PropertyToID(nameof(_SharedVertexAuxCount));
        public static readonly int _SharedIndexBuffer = Shader.PropertyToID(nameof(_SharedIndexBuffer));
        public static readonly int _VividWpoDisableCameraPos = Shader.PropertyToID(nameof(_VividWpoDisableCameraPos));
        public static readonly int _VividPrevWpoDisableCameraPos = Shader.PropertyToID(nameof(_VividPrevWpoDisableCameraPos));
        public static readonly int _VividGlobalWpoDisableDistance = Shader.PropertyToID(nameof(_VividGlobalWpoDisableDistance));
        public static readonly int _MeshLODStreamingFeedbackMap = Shader.PropertyToID(nameof(_MeshLODStreamingFeedbackMap));
        public static readonly int _GeometryStreamingFeedback = Shader.PropertyToID(nameof(_GeometryStreamingFeedback));
        public static readonly int _GeometryStreamingAssetCount = Shader.PropertyToID(nameof(_GeometryStreamingAssetCount));
        public static readonly int _VividPrimitiveData = Shader.PropertyToID(nameof(_VividPrimitiveData));
        public static readonly int _VividPrimitiveTransformData = Shader.PropertyToID(nameof(_VividPrimitiveTransformData));
        public static readonly int _VividPrimitivePreviousTransformData = Shader.PropertyToID(nameof(_VividPrimitivePreviousTransformData));
        public static readonly int _VividPrimitiveDrawSectionData = Shader.PropertyToID(nameof(_VividPrimitiveDrawSectionData));
        public static readonly int _VividPrimitiveGeometryData = Shader.PropertyToID(nameof(_VividPrimitiveGeometryData));
        public static readonly int _VividPrimitiveMaterialData = Shader.PropertyToID(nameof(_VividPrimitiveMaterialData));
        public static readonly int _VividLegacyInstanceMappingData = Shader.PropertyToID(nameof(_VividLegacyInstanceMappingData));
        public static readonly int _VividPrimitiveDrawSetInstanceIndices =
            Shader.PropertyToID(nameof(_VividPrimitiveDrawSetInstanceIndices));

        public static readonly int _InstanceDataCount = Shader.PropertyToID(nameof(_InstanceDataCount));
        public static readonly int _MaterialDataCount = Shader.PropertyToID(nameof(_MaterialDataCount));
        public static readonly int _DualSlabMaterialDataCount =
            Shader.PropertyToID(nameof(_DualSlabMaterialDataCount));
        public static readonly int _MaterialParameterDataCount =
            Shader.PropertyToID(nameof(_MaterialParameterDataCount));
        public static readonly int _MaterialResourceDataCount =
            Shader.PropertyToID(nameof(_MaterialResourceDataCount));
        public static readonly int _MaterialRuntimeHeaderCount = Shader.PropertyToID(nameof(_MaterialRuntimeHeaderCount));
        public static readonly int _MaterialProgramCount = Shader.PropertyToID(nameof(_MaterialProgramCount));
        public static readonly int _MaterialRasterBinBaseCount = Shader.PropertyToID(nameof(_MaterialRasterBinBaseCount));
        public static readonly int _RasterBinCount = Shader.PropertyToID(nameof(_RasterBinCount));
        public static readonly int _SurfaceBindingDataCount = Shader.PropertyToID(nameof(_SurfaceBindingDataCount));
        public static readonly int _TerrainMaterialDataCount = Shader.PropertyToID(nameof(_TerrainMaterialDataCount));
        public static readonly int _TerrainLayerDataCount = Shader.PropertyToID(nameof(_TerrainLayerDataCount));
        public static readonly int _MeshLODNodeCount = Shader.PropertyToID(nameof(_MeshLODNodeCount));
        public static readonly int _MeshletCount = Shader.PropertyToID(nameof(_MeshletCount));
        public static readonly int _SharedVertexCount = Shader.PropertyToID(nameof(_SharedVertexCount));
        public static readonly int _SharedIndexCount = Shader.PropertyToID(nameof(_SharedIndexCount));
        public static readonly int _VividPrimitiveCount = Shader.PropertyToID(nameof(_VividPrimitiveCount));
        public static readonly int _VividPrimitiveDrawSectionCount = Shader.PropertyToID(nameof(_VividPrimitiveDrawSectionCount));
        public static readonly int _VividPrimitiveGeometryCount = Shader.PropertyToID(nameof(_VividPrimitiveGeometryCount));
        public static readonly int _VividPrimitiveMaterialCount = Shader.PropertyToID(nameof(_VividPrimitiveMaterialCount));
        public static readonly int _VividLegacyInstanceMappingCount = Shader.PropertyToID(nameof(_VividLegacyInstanceMappingCount));
        public static readonly int _VividPrimitiveSceneRevision = Shader.PropertyToID(nameof(_VividPrimitiveSceneRevision));
        public static readonly int _VividPrimitiveSceneDirectEnabled = Shader.PropertyToID(nameof(_VividPrimitiveSceneDirectEnabled));
        public static readonly int _VividPrimitiveDrawSetInstanceCount =
            Shader.PropertyToID(nameof(_VividPrimitiveDrawSetInstanceCount));
        public static readonly int _VividPrimitiveDrawSetEnabled =
            Shader.PropertyToID(nameof(_VividPrimitiveDrawSetEnabled));

        public static readonly int _VSMLodTraversalTasks = Shader.PropertyToID(nameof(_VSMLodTraversalTasks));
        public static readonly int _VSMLodTraversalArgs = Shader.PropertyToID(nameof(_VSMLodTraversalArgs));

        public static readonly int _CullingContexts = Shader.PropertyToID(nameof(_CullingContexts));
        public static readonly int _CullingContextCount = Shader.PropertyToID(nameof(_CullingContextCount));
        public static readonly int _LODSelectionContexts = Shader.PropertyToID(nameof(_LODSelectionContexts));
        public static readonly int _MeshletListBuildJobs = Shader.PropertyToID(nameof(_MeshletListBuildJobs));
        public static readonly int _MeshletListBuildJobCounter = Shader.PropertyToID(nameof(_MeshletListBuildJobCounter));
        public static readonly int _MeshletListBuildIndirectArgs = Shader.PropertyToID(nameof(_MeshletListBuildIndirectArgs));
        public static readonly int _CandidateMeshletRenderRequests = Shader.PropertyToID(nameof(_CandidateMeshletRenderRequests));
        public static readonly int _GPUMeshletCullingIndirectDispatchArgs =
            Shader.PropertyToID(nameof(_GPUMeshletCullingIndirectDispatchArgs));
        public static readonly int _VisibleMeshletRenderRequests = Shader.PropertyToID(nameof(_VisibleMeshletRenderRequests));
        public static readonly int _VisibleMeshletRenderRequestCounter = Shader.PropertyToID(nameof(_VisibleMeshletRenderRequestCounter));
        public static readonly int _VisibleRendererListMeshletCounts = Shader.PropertyToID(nameof(_VisibleRendererListMeshletCounts));
        public static readonly int _VisibleMeshletIndirectDrawArgs = Shader.PropertyToID(nameof(_VisibleMeshletIndirectDrawArgs));
        public static readonly int _OccludedMeshletRenderRequests = Shader.PropertyToID(nameof(_OccludedMeshletRenderRequests));
        public static readonly int _OccludedMeshletRenderRequestCounter = Shader.PropertyToID(nameof(_OccludedMeshletRenderRequestCounter));
        public static readonly int _OccludedMeshletIndirectDispatchArgs = Shader.PropertyToID(nameof(_OccludedMeshletIndirectDispatchArgs));
        public static readonly int _RecoveredMeshletRenderRequests = Shader.PropertyToID(nameof(_RecoveredMeshletRenderRequests));
        public static readonly int _RecoveredRendererListMeshletCounts = Shader.PropertyToID(nameof(_RecoveredRendererListMeshletCounts));
        public static readonly int _RecoveredMeshletIndirectDrawArgs = Shader.PropertyToID(nameof(_RecoveredMeshletIndirectDrawArgs));
        public static readonly int _OccluderDepthPyramid = Shader.PropertyToID(nameof(_OccluderDepthPyramid));
        public static readonly int _OccluderDepthPyramidDestination = Shader.PropertyToID(nameof(_OccluderDepthPyramidDestination));
        public static readonly int _InputDepth = Shader.PropertyToID(nameof(_InputDepth));
        public static readonly int _OccluderViewProjectionMatrix = Shader.PropertyToID(nameof(_OccluderViewProjectionMatrix));
        public static readonly int _OccluderDepthPyramidSize = Shader.PropertyToID(nameof(_OccluderDepthPyramidSize));
        public static readonly int _OccluderDepthPyramidTextureSize = Shader.PropertyToID(nameof(_OccluderDepthPyramidTextureSize));
        public static readonly int _OccluderDepthPyramidMipCount = Shader.PropertyToID(nameof(_OccluderDepthPyramidMipCount));
        public static readonly int _OccluderSourceSize = Shader.PropertyToID(nameof(_OccluderSourceSize));
        public static readonly int _OccluderDestinationSize = Shader.PropertyToID(nameof(_OccluderDestinationSize));
        public static readonly int _OcclusionTestMode = Shader.PropertyToID(nameof(_OcclusionTestMode));
        public static readonly int _OcclusionDepthBias = Shader.PropertyToID(nameof(_OcclusionDepthBias));
        public static readonly int _OccludedMeshletCapacity = Shader.PropertyToID(nameof(_OccludedMeshletCapacity));
        public static readonly int _OccludedInstanceTasks = Shader.PropertyToID(nameof(_OccludedInstanceTasks));
        public static readonly int _OccludedInstanceArgs = Shader.PropertyToID(nameof(_OccludedInstanceArgs));
        public static readonly int _OccludedInstanceCapacity = Shader.PropertyToID(nameof(_OccludedInstanceCapacity));
        public static readonly int _OccludedHierarchyNodeTasks = Shader.PropertyToID(nameof(_OccludedHierarchyNodeTasks));
        public static readonly int _OccludedHierarchyNodeArgs = Shader.PropertyToID(nameof(_OccludedHierarchyNodeArgs));
        public static readonly int _OccludedHierarchyNodeCapacity = Shader.PropertyToID(nameof(_OccludedHierarchyNodeCapacity));
        public static readonly int _SwRasterEnabled = Shader.PropertyToID(nameof(_SwRasterEnabled));
        public static readonly int _SwMaskedRasterEnabled = Shader.PropertyToID(nameof(_SwMaskedRasterEnabled));
        public static readonly int _SwRasterMaxClusterPixels = Shader.PropertyToID(nameof(_SwRasterMaxClusterPixels));
        public static readonly int _SwRasterViewportSize = Shader.PropertyToID(nameof(_SwRasterViewportSize));
        public static readonly int _SwRasterViewProjectionMatrix = Shader.PropertyToID(nameof(_SwRasterViewProjectionMatrix));
        public static readonly int _SwProjectionFlipSign = Shader.PropertyToID(nameof(_SwProjectionFlipSign));
        public static readonly int _SwVisibleMeshletRenderRequests = Shader.PropertyToID(nameof(_SwVisibleMeshletRenderRequests));
        public static readonly int _SwVisibleMeshletCounter = Shader.PropertyToID(nameof(_SwVisibleMeshletCounter));
        public static readonly int _SwVisibleMeshletIndirectDispatchArgs = Shader.PropertyToID(nameof(_SwVisibleMeshletIndirectDispatchArgs));
        public static readonly int _SwMaskedVisibleMeshletRenderRequests = Shader.PropertyToID(nameof(_SwMaskedVisibleMeshletRenderRequests));
        public static readonly int _SwMaskedVisibleMeshletCounter = Shader.PropertyToID(nameof(_SwMaskedVisibleMeshletCounter));
        public static readonly int _SwMaskedVisibleMeshletIndirectDispatchArgs = Shader.PropertyToID(nameof(_SwMaskedVisibleMeshletIndirectDispatchArgs));
        public static readonly int _SwVisibleMeshletCapacity = Shader.PropertyToID(nameof(_SwVisibleMeshletCapacity));
        public static readonly int _SwDepthBuffer = Shader.PropertyToID(nameof(_SwDepthBuffer));
        public static readonly int _SwDepthBufferSRV = Shader.PropertyToID(nameof(_SwDepthBufferSRV));
        public static readonly int _SwVisPackedBuffer = Shader.PropertyToID(nameof(_SwVisPackedBuffer));
        public static readonly int _SwVisDepth64Buffer = Shader.PropertyToID(nameof(_SwVisDepth64Buffer));
        public static readonly int _ForcedMeshLODNodeDepth = Shader.PropertyToID(nameof(_ForcedMeshLODNodeDepth));
        public static readonly int _MeshLODErrorThreshold = Shader.PropertyToID(nameof(_MeshLODErrorThreshold));

        public static readonly int _TessellationTable_Offsets = Shader.PropertyToID(nameof(_TessellationTable_Offsets));
        public static readonly int _TessellationTable_VertsAndIndexes = Shader.PropertyToID(nameof(_TessellationTable_VertsAndIndexes));
        public static readonly int _SplitWorkQueueData = Shader.PropertyToID(nameof(_SplitWorkQueueData));
        public static readonly int _CurrentSplitWorkQueueData = Shader.PropertyToID(nameof(_CurrentSplitWorkQueueData));
        public static readonly int _NextSplitWorkQueueData = Shader.PropertyToID(nameof(_NextSplitWorkQueueData));
        public static readonly int _SplitWorkQueueState = Shader.PropertyToID(nameof(_SplitWorkQueueState));
        public static readonly int _SplitWorkQueueStateSRV = Shader.PropertyToID(nameof(_SplitWorkQueueStateSRV));
        public static readonly int _PatchSplitArgs0 = Shader.PropertyToID(nameof(_PatchSplitArgs0));
        public static readonly int _PatchSplitArgs1 = Shader.PropertyToID(nameof(_PatchSplitArgs1));
        public static readonly int _CurrentPatchSplitArgs = Shader.PropertyToID(nameof(_CurrentPatchSplitArgs));
        public static readonly int _NextPatchSplitArgs = Shader.PropertyToID(nameof(_NextPatchSplitArgs));
        public static readonly int _RWVisiblePatches = Shader.PropertyToID(nameof(_RWVisiblePatches));
        public static readonly int _RWVisiblePatchesArgs = Shader.PropertyToID(nameof(_RWVisiblePatchesArgs));
        public static readonly int _VisiblePatches = Shader.PropertyToID(nameof(_VisiblePatches));
        public static readonly int _VisiblePatchesArgs = Shader.PropertyToID(nameof(_VisiblePatchesArgs));
        public static readonly int _TessSourceMeshletRequests = Shader.PropertyToID(nameof(_TessSourceMeshletRequests));
        public static readonly int _TessSourceIndirectDrawArgs = Shader.PropertyToID(nameof(_TessSourceIndirectDrawArgs));
        public static readonly int _TessViewMatrix = Shader.PropertyToID(nameof(_TessViewMatrix));
        public static readonly int _TessFrustumPlanes = Shader.PropertyToID(nameof(_TessFrustumPlanes));
        public static readonly int _TessParams = Shader.PropertyToID(nameof(_TessParams));
        public static readonly int _TessMaxCandidatePatches = Shader.PropertyToID(nameof(_TessMaxCandidatePatches));
        public static readonly int _TessMaxVisiblePatches = Shader.PropertyToID(nameof(_TessMaxVisiblePatches));
        public static readonly int _TessSplitLevel = Shader.PropertyToID(nameof(_TessSplitLevel));
        public static readonly int _TessMaxSplitLevels = Shader.PropertyToID(nameof(_TessMaxSplitLevels));
        public static readonly int _TessSourceRasterBinBase = Shader.PropertyToID(nameof(_TessSourceRasterBinBase));
        public static readonly int _TessSourceRasterBinCount = Shader.PropertyToID(nameof(_TessSourceRasterBinCount));
        public static readonly int _VisibilityDepthTexture = Shader.PropertyToID(nameof(_VisibilityDepthTexture));
        public static readonly int _VividResolveInvViewProjMatrix = Shader.PropertyToID(nameof(_VividResolveInvViewProjMatrix));
        public static readonly int _VividResolveUseDisplacedBarycentrics = Shader.PropertyToID(nameof(_VividResolveUseDisplacedBarycentrics));
        public static readonly int _TessDebugMicroTri64Buffer = Shader.PropertyToID(nameof(_TessDebugMicroTri64Buffer));
        public static readonly int _GPUDrivenDebugTessMicroTriEnabled = Shader.PropertyToID(nameof(_GPUDrivenDebugTessMicroTriEnabled));
    }
}
