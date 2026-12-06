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
        private unsafe sealed class VividParticleRendererManager : IDisposable
        {
            private const int MaxThreadGroupsPerDispatch = 65535;
            private const int SharedDataWorkKindFloat4 = 0;
            private const int SharedDataWorkKindPerSharp = 1;
            private const int SharedDataWorkKindSpan = 2;

            private static readonly ProfilerMarker s_UpdateRecordsMarker = new("VividRP.Particle.Manager.BRGUpload.UpdateRecords");
            private static readonly ProfilerMarker s_UpdateRecordsAndBoundsMarker =
                new("VividRP.Particle.Manager.BRGUpload.UpdateRecordsAndBounds");
            private static readonly ProfilerMarker s_RemoveRecordsMarker = new("VividRP.Particle.Manager.BRGUpload.RemoveRecords");
            private static readonly ProfilerMarker s_CommitMarker = new("VividRP.Particle.Manager.Commit");
            private static readonly ProfilerMarker s_BoundsCollectMarker = new("VividRP.Particle.Manager.Bounds.Collect");
            private static readonly ProfilerMarker s_BoundsScheduleMarker = new("VividRP.Particle.Manager.Bounds.Schedule");
            private static readonly ProfilerMarker s_BoundsCompleteMarker = new("VividRP.Particle.Manager.Bounds.Complete");
            private static readonly ProfilerMarker s_RebuildCullingLayoutMarker = new("VividRP.Particle.Manager.BRGUpload.RebuildCullingLayout");
            private static readonly ProfilerMarker s_CullingLayoutCollectMarker = new("VividRP.Particle.Manager.BRGUpload.RebuildCullingLayout.Collect");
            private static readonly ProfilerMarker s_CullingLayoutCollectScheduleMarker = new("VividRP.Particle.Manager.BRGUpload.RebuildCullingLayout.Collect.Schedule");
            private static readonly ProfilerMarker s_CullingLayoutRecordBuildScheduleMarker = new("VividRP.Particle.Manager.BRGUpload.RebuildCullingLayout.RecordBuild.Schedule");
            private static readonly ProfilerMarker s_CullingLayoutRecordBuildCompleteMarker = new("VividRP.Particle.Manager.BRGUpload.RebuildCullingLayout.RecordBuild.Complete");
            private static readonly ProfilerMarker s_MeshVisibleCollectMarker = new("VividRP.Particle.Manager.MeshVisible.Collect");
            private static readonly ProfilerMarker s_MeshVisibleScheduleMarker = new("VividRP.Particle.Manager.MeshVisible.Schedule");
            private static readonly ProfilerMarker s_MeshVisibleCompleteMarker = new("VividRP.Particle.Manager.MeshVisible.Complete");
            private static readonly ProfilerMarker s_CullingLayoutCacheMarker = new("VividRP.Particle.Manager.BRGUpload.RebuildCullingLayout.Cache");
            private static readonly ProfilerMarker s_CullingLayoutDrawCommandsMarker = new("VividRP.Particle.Manager.BRGUpload.RebuildCullingLayout.DrawCommands");
            private static readonly ProfilerMarker s_CullingLayoutPickingCollectMarker = new("VividRP.Particle.Manager.BRGUpload.RebuildCullingLayout.Picking.Collect");
            private static readonly ProfilerMarker s_CullingLayoutPickingScheduleMarker = new("VividRP.Particle.Manager.BRGUpload.RebuildCullingLayout.Picking.Schedule");
            private static readonly ProfilerMarker s_CullingLayoutBatchDrawCollectMarker = new("VividRP.Particle.Manager.BRGUpload.RebuildCullingLayout.BatchDraw.Collect");
            private static readonly ProfilerMarker s_CullingLayoutBatchDrawScheduleMarker = new("VividRP.Particle.Manager.BRGUpload.RebuildCullingLayout.BatchDraw.Schedule");
            private static readonly ProfilerMarker s_CullingLayoutDrawBuildCompleteMarker = new("VividRP.Particle.Manager.BRGUpload.RebuildCullingLayout.DrawBuild.Complete");
            private static readonly ProfilerMarker s_CullingFilterCompactMarker = new("VividRP.Particle.Manager.Culling.FilterCompact");
            private static readonly ProfilerMarker s_ManagerJobGraphScheduleMarker = new("VividRP.Particle.Manager.JobGraph.Schedule");
            private static readonly ProfilerMarker s_UploadCollectDirtyMarker = new("VividRP.Particle.Manager.JobGraph.Upload.CollectDirty");
            private static readonly ProfilerMarker s_UploadLockBufferMarker = new("VividRP.Particle.Manager.JobGraph.Upload.LockBuffer");
            private static readonly ProfilerMarker s_UploadBuildWorksMarker = new("VividRP.Particle.Manager.JobGraph.Upload.BuildWorks");
            private static readonly ProfilerMarker s_UploadCopyWorkArraysMarker = new("VividRP.Particle.Manager.JobGraph.Upload.CopyWorkArrays");
            private static readonly ProfilerMarker s_UploadScheduleJobsMarker = new("VividRP.Particle.Manager.JobGraph.Upload.ScheduleJobs");
            private static readonly ProfilerMarker s_RebuildBatchesMarker = new("VividRP.Particle.Renderer.RebuildBatches");
            private static readonly ProfilerMarker s_UploadMarker = new("VividRP.Particle.Renderer.Upload");
            private static readonly ProfilerMarker s_CompleteUploadMarker = new("VividRP.Particle.Renderer.CompleteUpload");
            private static readonly int s_CopySrcBufferId = Shader.PropertyToID("_VividParticleUploadSrc");
            private static readonly int s_CopyDstBufferId = Shader.PropertyToID("_VividParticleUploadDst");
            private static readonly int s_CopyOperationsId = Shader.PropertyToID("_VividParticleUploadOperations");
            private static readonly int s_CopyOperationCountId = Shader.PropertyToID("_VividParticleUploadOperationCount");
            private static readonly int s_CopyOperationBaseId = Shader.PropertyToID("_VividParticleUploadOperationBase");
            private static readonly int s_SharedDataId = Shader.PropertyToID("_VividParticleSharedData");
            private static readonly int s_SpanSharedDataId = Shader.PropertyToID("_VividParticleSpanSharedData");
            private static readonly int s_PositionSizeId = Shader.PropertyToID("_VividParticlePositionSize");
            private static readonly int s_BaseColorId = Shader.PropertyToID("_BaseColor");
            private static readonly int s_RotationId = Shader.PropertyToID("_VividParticleRotation");
            private static readonly int s_VelocityStretchId = Shader.PropertyToID("_VividParticleVelocityStretch");
            private static readonly int s_ScaleId = Shader.PropertyToID("_VividParticleScale");
            private static readonly int s_UVId = Shader.PropertyToID("_VividParticleUV");
            private static readonly int s_CustomData1Id = Shader.PropertyToID("_VividParticleCustomData1");
            private static readonly int s_CustomData2Id = Shader.PropertyToID("_VividParticleCustomData2");
            private static readonly int s_MeshIndexId = Shader.PropertyToID("_VividParticleMeshIndex");

            private readonly List<ParticleDrawBatch> m_DrawBatches = new();
            private readonly Stack<ParticleDrawBatch> m_DrawBatchPool = new();
            private readonly List<ParticleCullingScratchSlot> m_CullingScratchSlots = new();
            private static readonly ParticleDrawBatchSortComparer s_DrawBatchSortComparer = new();
            private VividEcsQuery m_EcsRendererLineQuery;
            private VividEcsArchetypeLineGroupCache m_EcsRendererLineGroupCache;
            private VividEcsArchetypeLineGroupNativeSharedAttachmentCache<
                VividParticleRendererSharedKey,
                VividParticleRendererHandle>
                m_EcsRendererHandleGroupCache;
            private VividEcsTypeIndex m_EcsRendererLineQueryCommonTypeIndex = VividEcsTypeIndex.Invalid;
            private VividEcsTypeIndex m_EcsRendererLineQueryActiveTypeIndex = VividEcsTypeIndex.Invalid;
            private NativeList<MetadataValue> m_MetadataScratch;
            private readonly List<ParticleRenderRecord> m_RecordSlots = new();
            private readonly List<int> m_RecordSlotVersions = new();
            private readonly Stack<int> m_FreeRecordSlots = new();
            private readonly Stack<ParticleRenderRecord> m_RecordPool = new();
            private int m_ActiveRecordCount;
            private NativeList<ParticleRendererRecordRef> m_RemoveRecordRefs;
            private int m_PendingRemoveCount;
            private readonly Dictionary<ParticleMaterialVariantKey, Material> m_MaterialVariants = new();
            private Mesh m_BillboardPageMesh;
            private readonly VividParticleGPUBuffer m_GPUBuffer = new();
#if UNITY_EDITOR
            private static readonly BatchCullingViewType[] s_EnabledEditorViewTypes =
            {
                BatchCullingViewType.Camera,
                BatchCullingViewType.Light,
                BatchCullingViewType.Picking,
                BatchCullingViewType.SelectionOutline,
            };

            private Material m_PickingMaterial;
#endif
            private NativeList<ParticleUploadRecordRef> m_DirtyUploadRecords;
            private NativeList<int> m_DirtyUploadBatchIndices;
            private NativeList<ParticleNativeDrawBatchRecord> m_NativeDrawBatchRecords;
            private NativeList<VividParticleGpuDataCopyDescriptor> m_NativeRecordCopyDescriptors;
            private NativeList<VividParticleGpuBufferDataInfo> m_NativeSharedValueBufferInfos;
            private NativeList<VividParticleGpuBufferDataInfo> m_NativePerSharpValueBufferInfos;
            private NativeList<ParticleUploadRecordWork> m_UploadRecordWorks;
            private NativeList<ParticleUploadBatchWork> m_UploadBatchWorks;
            private NativeList<ParticleRenderUploadPageRangeWork> m_UploadPageRangeWorks;
            private NativeList<ParticleRenderUploadPageWork> m_TransformUploadPageWorks;
            private NativeList<ParticleRenderUploadPageWork> m_ColorUploadPageWorks;
            private NativeList<ParticleRenderUploadPageWork> m_VelocityStretchUploadPageWorks;
            private NativeList<ParticleRenderUploadPageWork> m_UVUploadPageWorks;
            private NativeList<ParticleRenderUploadPageWork> m_CustomDataUploadPageWorks;
            private NativeList<ParticleRenderUploadPageWork> m_MeshIndexUploadPageWorks;
            private NativeList<ParticleRenderSharedDataWork> m_SharedDataWorks;
            private NativeList<ParticleRenderSharedDataWork> m_GroupedSharedDataWorks;
            private NativeList<int2> m_SharedDataWorkGroups;
            private NativeList<int> m_SharedDataWorkBatchCursors;
            private NativeArray<int> m_SharedDataWorkGroupBuildResult;
            private NativeList<ParticleGpuDataCopyWork> m_UploadCopyWorks;
            private NativeList<ParticleGpuDataCopyCollectWork> m_UploadCopyCollectWorks;
            private NativeList<ParticleGpuDataCopyCollectResult> m_UploadCopyCollectResults;
            private NativeArray<ParticleGpuDataCopyCompactResult> m_UploadCopyCompactResult;
            private NativeList<ParticleCullingRecord> m_NativeCullingRecords;
            private int m_NativeCullingRecordLength;
            private NativeList<ParticleDrawCommandInput> m_NativeDrawCommandInputs;
            private NativeList<ParticleDrawRangeInput> m_NativeDrawRangeInputs;
            private NativeList<ParticleDrawCommandInput> m_NativeLightDrawCommandInputs;
            private NativeList<ParticleDrawRangeInput> m_NativeLightDrawRangeInputs;
            private NativeList<ParticleDrawCommandInput> m_NativePickingDrawCommandInputs;
            private NativeList<ParticleDrawRangeInput> m_NativePickingDrawRangeInputs;
            private NativeList<ParticleDrawCommandInput> m_NativeSelectionDrawCommandInputs;
            private NativeList<ParticleDrawRangeInput> m_NativeSelectionDrawRangeInputs;
            private NativeList<ParticleMeshVisibleCountWork> m_MeshVisibleCountWorks;
            private NativeList<ParticleMeshVisibleRecordCountRef> m_MeshVisibleRecordCountRefs;
            private NativeList<ParticleMeshVisibleBatchReduceWork> m_MeshVisibleBatchReduceWorks;
            private NativeList<ParticleCullingRecordBuildWork> m_CullingRecordBuildWorks;
            private NativeList<ParticleRendererRecordRef> m_EcsBatchRecordRefs;
            private NativeList<ParticleRendererRecordRef> m_RendererRecordRefs;
            private NativeList<ParticleRendererDynamicRecord> m_NativeRendererRecords;
            private NativeList<ParticlePendingUploadState> m_NativePendingUploadStates;
            private NativeList<ParticlePickingDrawBuildWork> m_PickingDrawBuildWorks;
            private NativeList<ParticleBatchDrawBuildWork> m_BatchDrawBuildWorks;
            private NativeList<BatchMeshID> m_CullingBatchMeshIds;
            private NativeArray<int> m_MeshVisibleCounts;
            private NativeArray<int> m_MeshBatchVisibleCounts;
            private NativeArray<ParticlePickingDrawBuildResult> m_PickingDrawBuildResult;
            private NativeArray<ParticleBatchDrawBuildResult> m_BatchDrawBuildResult;
            private NativeArray<ParticleCullingLayoutCollectResult> m_CullingLayoutCollectResult;
            private NativeArray<ParticleMeshVisibleCollectResult> m_MeshVisibleCollectResult;
            private NativeArray<ParticleRendererRecordRef> m_MeshVisibleRendererRecordRefsView;
            private NativeArray<ParticleRendererDynamicRecord> m_MeshVisibleRendererRecordsView;
            private NativeArray<ParticleNativeDrawBatchRecord> m_MeshVisibleDrawBatchesView;
            private NativeArray<ParticleMeshVisibleRecordCountRef> m_MeshVisibleRecordCountRefsView;
            private NativeList<ParticleBoundsPageWork> m_BoundsPageWorks;
            private NativeList<ParticleBoundsWorkBuildInput> m_BoundsWorkBuildInputs;
            private NativeList<ParticleBoundsRecordReduceWork> m_BoundsRecordWorks;
            private NativeArray<ParticleBoundsData> m_BoundsPageResults;
            private NativeArray<ParticleBoundsRecordResult> m_BoundsRecordResults;
            private NativeArray<int> m_BoundsNativeCollectResult;
            private NativeArray<ParticleRenderUploadPageWork> m_PendingTransformUploadPageWorks;
            private NativeArray<ParticleRenderUploadPageWork> m_PendingColorUploadPageWorks;
            private NativeArray<ParticleRenderUploadPageWork> m_PendingVelocityStretchUploadPageWorks;
            private NativeArray<ParticleRenderUploadPageWork> m_PendingUVUploadPageWorks;
            private NativeArray<ParticleRenderUploadPageWork> m_PendingCustomDataUploadPageWorks;
            private NativeArray<ParticleRenderUploadPageWork> m_PendingMeshIndexUploadPageWorks;
            private NativeArray<ParticleRenderSharedDataWork> m_PendingSharedDataWorks;
            private NativeSlice<VividEcsPageInfo> m_PendingSharedDataPages;
            private NativeArray<int2> m_PendingSharedDataWorkGroups;
            private JobHandle m_PendingCullingOutputHandle;
            private JobHandle m_PendingCullingRecordBuildHandle;
            private JobHandle m_PendingMeshVisibleCountHandle;
            private JobHandle m_PendingUploadHandle;
            private JobHandle m_PendingUploadPageBuildHandle;
            private JobHandle m_PendingBoundsHandle;
            private JobHandle m_PendingBoundsCollectHandle;
            private int m_PendingBoundsResultCount;
            private JobHandle m_ParticleDataDependency;
            private BatchRendererGroup m_BRG;
            private bool m_HasPendingCullingOutput;
            private bool m_HasPendingCullingRecordBuild;
            private bool m_HasPendingMeshVisibleCount;
            private bool m_PendingMeshVisibleUsesScheduledPath;
            private bool m_HasPendingUploadCopyCollect;
            private bool m_HasPendingUpload;
            private bool m_HasPendingUploadPageBuild;
            private bool m_HasPendingSharedDataWorkGroupBuild;
            private bool m_HasPendingBounds;
            private bool m_PendingBoundsUsesNativeCollect;
            private bool m_HasParticleDataDependency;
            private bool m_HasCollectedBoundsForManagerGraph;
            private bool m_LayoutDirty = true;
            private bool m_ForceFullUpload;
            private bool m_AnyShadowCastingBatch;
            private bool m_AnySelectedRecord;
            private int m_LastSharedDataWorkGroupCount;
            private int m_NativeVisibleInstanceCapacity;
            private int m_NativeSortingPositionCapacity;
            private int m_NativeLightVisibleInstanceCapacity;
            private int m_NativePickingVisibleInstanceCapacity;
            private int m_NativeSelectionVisibleInstanceCapacity;
            private uint m_NativeDrawCommandLayerMask;
            private uint m_NativeLightDrawCommandLayerMask;
            private uint m_NativePickingDrawCommandLayerMask;
            private uint m_NativeSelectionDrawCommandLayerMask;
            private ulong m_NativeDrawCommandSceneCullingMask;
            private ulong m_NativeLightDrawCommandSceneCullingMask;
            private ulong m_NativePickingDrawCommandSceneCullingMask;
            private ulong m_NativeSelectionDrawCommandSceneCullingMask;
            private int m_MeshVisibleCountLength;
            private int m_MeshBatchVisibleCountLength;
            private int m_PickingDrawBuildCommandCapacity;
            private int m_BatchDrawBuildCommandCapacity;
            private int m_MaxPickingDrawBuildCommandCapacity;
            private int m_MaxBatchDrawBuildCommandCapacity;
            private int m_MaxMeshVisibleCountOutputCapacity;
            private int m_MaxMeshBatchVisibleCountOutputCapacity;
            private int m_CullingPageBoundsCount;
            private int m_BoundsRequiredPageCapacity;
            private int m_BoundsRequiredPageWorkCount;
            private int m_TotalBufferByteSize;
            private int m_LastBoundsPageWorkCount;
            private int m_LastBoundsRecordWorkCount;
            private int m_LastCullingSingleMeshCacheRecordCount;
            private int m_LastCullingMultiMeshCacheRecordCount;
            private int m_LastCullingMeshFallbackRecordCount;
            private int m_LastCullingRecordVisibleCacheEntryCount;
            private int m_LastCullingBatchVisibleCacheEntryCount;
            private int m_LastCullingRecordBuildWorkCount;
            private int m_LastInvalidRendererRecordRefCount;
            private int m_LastVisibleInstanceCapacityCacheEntryCount;
            private int m_LastCullingSourceDrawCommandCount;
            private int m_LastCullingSourceDrawRangeCount;
            private int m_LastCullingSourceVisibleInstanceCount;
            private int m_LastCullingSourceSortingPositionCount;
            private int m_LastCullingFilteredDrawCommandCount;
            private int m_LastCullingFilteredDrawRangeCount;
            private int m_LastCullingFilteredVisibleInstanceCount;
            private int m_LastCullingFilteredSortingPositionCount;
            private int m_LastCullingUsedFilteredLayout;
            private int m_LastCullingUsedPickingFilter;
            private int m_LastCullingFilterPassCount;
            private int m_LastCullingFilterCommandCount;
            private int m_CullingScratchSlotCursor;
            private int m_LastCullingScratchSplitCount;
            private int m_LastCullingScratchPacketCount;
            private BatchCullingViewType m_LastCullingViewType;
            private int m_LastMeshVisibleCountInlineWorkCount;
            private int m_LastMeshVisibleCountScheduledWorkCount;
            private int m_LastMeshVisibleCountWorkCount;
            private int m_LastMeshVisibleBatchReduceWorkCount;
            private int m_LastPickingDrawBuildWorkCount;
            private int m_LastBatchDrawBuildWorkCount;
            private int m_LastEcsRendererLineGroupCount;
            private int m_LastEcsRendererLineCount;
            private int m_LastEcsRendererMatchedLineCount;
            private int m_LastEcsRendererSkippedLineCount;
            private int m_LastEcsRendererQueryCreatedCount;
            private int m_LastEcsRendererQueryReusedCount;
            private int m_LastEcsRendererQueryCacheBuildCount;
            private int m_LastEcsRendererQueryCacheHitCount;
            private int m_LastEcsRendererQuerySourceScanCount;
            private int m_LastEcsRendererQueryCachedLineCount;
            private int m_LastEcsRendererLineGroupCacheBuildCount;
            private int m_LastEcsRendererLineGroupCacheHitCount;
            private int m_LastEcsRendererLineGroupCacheSourceScanCount;
            private int m_LastBatchSeedAttachmentLookupCount;
            private int m_LastManagedBatchSeedFallbackCount;
            private int m_LastReusedRenderRecordCount;
            private int m_LastCreatedRenderRecordCount;
            private int m_LastReusedLineGroupCount;
            private int m_LastCreatedLineGroupCount;
            private int m_LastReusedDrawBatchCount;
            private int m_LastCreatedDrawBatchCount;
            private int m_LastDirtyUploadQueueCount;
            private int m_LastInvalidDirtyUploadQueueCount;
            private int m_LastDirtyUploadBatchQueueCount;
            private int m_LastInvalidDirtyUploadBatchQueueCount;
            private int m_LastUploadRecordWorkCount;
            private int m_LastUploadBatchWorkCount;
            private int m_LastNativeUploadRequestCollectCount;
            private int m_LastManagedUploadRequestCollectCount;
            private int m_LastUploadPageRangeWorkCount;
            private int m_LastTransformUploadPageWorkCount;
            private int m_LastColorUploadPageWorkCount;
            private int m_LastVelocityStretchUploadPageWorkCount;
            private int m_LastUVUploadPageWorkCount;
            private int m_LastCustomDataUploadPageWorkCount;
            private int m_LastMeshIndexUploadPageWorkCount;
            private int m_LastGpuBufferInfoCount;
            private int m_LastRecordCopyDescriptorCount;
            private int m_LastSharedValueBufferInfoCount;
            private int m_LastPerSharpValueBufferInfoCount;
            private int m_LastUploadPageWorkCount;
            private int m_LastMergedUploadCopyWorkCount;
            private int m_LastUploadCopySortCount;
            private int m_LastUploadCopyCollectWorkCount;
            private int m_LastUploadCopyWorkCount;
            private int m_UploadCopyCollectOutputCapacity;
            private int m_LastUploadColumnMask;
            private uint m_LastUploadDataBits;
            private uint m_LastSharedDataFloat4Mask;
            private int m_LastHandleRecordLookupCount;
            private int m_LastManagedRecordFallbackCount;
            private int m_LastRecordSlotFallbackScanCount;
            private int m_LastRemoveQueueEntryCount;
            private int m_LastProcessedRemoveCount;
            private int m_LastCanceledRemoveEntryCount;
            private int m_LastStaleRemoveEntryCount;
            private int m_LastHandleBindingWriteCount;
            private int m_LastCombinedUpdateBoundsLineCount;
            private int m_LastFallbackBoundsRecordScanCount;
            private int m_LastCullingCollectScheduledRecordCount;
            private int m_LastCullingCollectValidRecordCount;
            private uint m_LastRenderJobModuleFlags;
            private int m_LastRenderPageJobModuleCount;
            private uint m_LastRenderKernelFlags;
            private int m_LastAnimatedTransformPageWorkCount;
            private int m_LastAnimatedColorPageWorkCount;
            private int m_LastAnimatedVelocityPageWorkCount;
            private uint m_PendingRenderJobFlags;
            private bool m_UploadCopyWorksAreSorted = true;

            public bool hasPendingUpload => m_HasPendingUpload;

            public JobHandle pendingUpload => m_PendingUploadHandle;

            public bool hasPendingBounds => m_HasPendingBounds;

            public JobHandle pendingBounds => m_PendingBoundsHandle;

            public int nativeRecordCopyDescriptorCount =>
                m_NativeRecordCopyDescriptors.IsCreated
                    ? m_NativeRecordCopyDescriptors.Length
                    : 0;

            public int nativeSharedValueBufferInfoCount =>
                m_NativeSharedValueBufferInfos.IsCreated
                    ? m_NativeSharedValueBufferInfos.Length
                    : 0;

            public int nativePerSharpValueBufferInfoCount =>
                m_NativePerSharpValueBufferInfos.IsCreated
                    ? m_NativePerSharpValueBufferInfos.Length
                    : 0;

            public int lastUploadCopyCollectWorkCount => m_LastUploadCopyCollectWorkCount;

            public uint lastRenderKernelFlags => m_LastRenderKernelFlags;

            public int lastAnimatedTransformPageWorkCount => m_LastAnimatedTransformPageWorkCount;

            public int lastAnimatedColorPageWorkCount => m_LastAnimatedColorPageWorkCount;

            public int lastAnimatedVelocityPageWorkCount => m_LastAnimatedVelocityPageWorkCount;

            public int lastNativeUploadRequestCollectCount => m_LastNativeUploadRequestCollectCount;

            public int lastManagedUploadRequestCollectCount => m_LastManagedUploadRequestCollectCount;

            public int lastUploadPageRangeWorkCount =>
                m_LastUploadPageRangeWorkCount;

            public uint lastSharedDataFloat4Mask => m_LastSharedDataFloat4Mask;

            public int lastSharedDataWorkGroupCount => m_LastSharedDataWorkGroupCount;

            public int lastHandleRecordLookupCount => m_LastHandleRecordLookupCount;

            public int lastManagedRecordFallbackCount => m_LastManagedRecordFallbackCount;

            public int lastRecordSlotFallbackScanCount => m_LastRecordSlotFallbackScanCount;

            public int lastHandleBindingWriteCount => m_LastHandleBindingWriteCount;

            public int lastBatchSeedAttachmentLookupCount => m_LastBatchSeedAttachmentLookupCount;

            public int lastManagedBatchSeedFallbackCount => m_LastManagedBatchSeedFallbackCount;

            public int lastCombinedUpdateBoundsLineCount => m_LastCombinedUpdateBoundsLineCount;

            public int lastFallbackBoundsRecordScanCount => m_LastFallbackBoundsRecordScanCount;

            public int lastCullingCollectScheduledRecordCount =>
                m_LastCullingCollectScheduledRecordCount;

            public int lastCullingCollectValidRecordCount =>
                m_LastCullingCollectValidRecordCount;

            public bool hasPendingCullingRecordBuild => m_HasPendingCullingRecordBuild;

            public int GetNativeBatchRecordRefCountForTests()
            {
                int count = 0;
                for (int batchIndex = 0; batchIndex < m_DrawBatches.Count; batchIndex++)
                    count += m_DrawBatches[batchIndex].RecordRefCount;

                return count;
            }

            public bool hasPickingMaterial
            {
                get
                {
#if UNITY_EDITOR
                    return m_PickingMaterial != null;
#else
                    return false;
#endif
                }
            }

            public void ForceEcsGroupRebuildForTests()
            {
                m_EcsRendererHandleGroupCache?.Dispose();
                m_EcsRendererHandleGroupCache = null;
                m_EcsRendererLineGroupCache = null;
                m_LayoutDirty = true;
            }

            public int pendingRemoveCount => m_PendingRemoveCount;

            public int lastRemoveQueueEntryCount => m_LastRemoveQueueEntryCount;

            public int lastProcessedRemoveCount => m_LastProcessedRemoveCount;

            public int lastCanceledRemoveEntryCount => m_LastCanceledRemoveEntryCount;

            public int lastStaleRemoveEntryCount => m_LastStaleRemoveEntryCount;

            private int GetExtraDataUploadPageWorkCount()
            {
                return m_LastUVUploadPageWorkCount
                    + m_LastCustomDataUploadPageWorkCount
                    + m_LastMeshIndexUploadPageWorkCount;
            }

            public VividParticleRendererManagerStats stats => new(
                m_ActiveRecordCount,
                m_RecordPool.Count,
                m_LastReusedRenderRecordCount,
                m_LastCreatedRenderRecordCount,
                m_EcsRendererLineGroupCache?.groupCount ?? 0,
                0,
                m_LastReusedLineGroupCount,
                m_LastCreatedLineGroupCount,
                m_LastEcsRendererQueryCreatedCount,
                m_LastEcsRendererQueryReusedCount,
                m_LastEcsRendererQueryCacheBuildCount,
                m_LastEcsRendererQueryCacheHitCount,
                m_LastEcsRendererQuerySourceScanCount,
                m_LastEcsRendererQueryCachedLineCount,
                m_LastEcsRendererLineGroupCacheBuildCount,
                m_LastEcsRendererLineGroupCacheHitCount,
                m_LastEcsRendererLineGroupCacheSourceScanCount,
                m_LastEcsRendererLineGroupCount,
                m_LastEcsRendererLineCount,
                m_LastEcsRendererMatchedLineCount,
                m_LastEcsRendererSkippedLineCount,
                m_RendererRecordRefs.IsCreated ? m_RendererRecordRefs.Length : 0,
                m_LastInvalidRendererRecordRefCount,
                m_DrawBatches.Count,
                m_DrawBatchPool.Count,
                m_LastReusedDrawBatchCount,
                m_LastCreatedDrawBatchCount,
                m_GPUBuffer.lastLockCount,
                m_GPUBuffer.lastCopyOperationCount,
                m_GPUBuffer.lastCopyByteCount,
                m_GPUBuffer.usesComputeDelta,
                m_LastDirtyUploadQueueCount,
                m_LastInvalidDirtyUploadQueueCount,
                m_LastDirtyUploadBatchQueueCount,
                m_LastInvalidDirtyUploadBatchQueueCount,
                m_LastUploadRecordWorkCount,
                m_LastUploadBatchWorkCount,
                m_LastGpuBufferInfoCount,
                m_LastRecordCopyDescriptorCount,
                m_LastSharedValueBufferInfoCount,
                m_LastPerSharpValueBufferInfoCount,
                m_LastUploadPageWorkCount,
                m_LastTransformUploadPageWorkCount,
                m_LastColorUploadPageWorkCount,
                m_LastVelocityStretchUploadPageWorkCount,
                m_LastUVUploadPageWorkCount,
                m_LastCustomDataUploadPageWorkCount,
                m_LastMeshIndexUploadPageWorkCount,
                GetExtraDataUploadPageWorkCount(),
                m_SharedDataWorks.IsCreated ? m_SharedDataWorks.Length : 0,
                m_LastUploadCopyWorkCount,
                m_LastMergedUploadCopyWorkCount,
                m_LastUploadCopySortCount,
                m_LastUploadColumnMask,
                m_LastUploadDataBits,
                m_LastRenderJobModuleFlags,
                m_LastRenderPageJobModuleCount,
                m_NativeCullingRecordLength,
                m_CullingPageBoundsCount,
                m_LastCullingRecordBuildWorkCount,
                m_HasPendingCullingRecordBuild,
                m_NativeDrawCommandInputs.IsCreated ? m_NativeDrawCommandInputs.Length : 0,
                m_NativeDrawRangeInputs.IsCreated ? m_NativeDrawRangeInputs.Length : 0,
                m_NativeVisibleInstanceCapacity,
                m_NativeSortingPositionCapacity,
                m_NativeLightDrawCommandInputs.IsCreated ? m_NativeLightDrawCommandInputs.Length : 0,
                m_NativeLightDrawRangeInputs.IsCreated ? m_NativeLightDrawRangeInputs.Length : 0,
                m_NativeLightVisibleInstanceCapacity,
                m_NativePickingDrawCommandInputs.IsCreated ? m_NativePickingDrawCommandInputs.Length : 0,
                m_NativePickingDrawRangeInputs.IsCreated ? m_NativePickingDrawRangeInputs.Length : 0,
                m_NativePickingVisibleInstanceCapacity,
                m_NativeSelectionDrawCommandInputs.IsCreated ? m_NativeSelectionDrawCommandInputs.Length : 0,
                m_NativeSelectionDrawRangeInputs.IsCreated ? m_NativeSelectionDrawRangeInputs.Length : 0,
                m_NativeSelectionVisibleInstanceCapacity,
                m_LastCullingSourceDrawCommandCount,
                m_LastCullingSourceDrawRangeCount,
                m_LastCullingSourceVisibleInstanceCount,
                m_LastCullingSourceSortingPositionCount,
                m_LastCullingFilteredDrawCommandCount,
                m_LastCullingFilteredDrawRangeCount,
                m_LastCullingFilteredVisibleInstanceCount,
                m_LastCullingFilteredSortingPositionCount,
                m_LastCullingUsedFilteredLayout,
                m_LastCullingUsedPickingFilter,
                m_LastCullingFilterPassCount,
                m_LastCullingFilterCommandCount,
                m_CullingScratchSlots.Count,
                m_CullingScratchSlotCursor,
                m_LastCullingScratchSplitCount,
                m_LastCullingScratchPacketCount,
                GetCullingScratchFilteredCommandCapacity(),
                GetCullingScratchFilteredRangeCapacity(),
                m_LastCullingViewType,
                m_LastBoundsPageWorkCount,
                m_LastBoundsRecordWorkCount,
                m_LastCullingSingleMeshCacheRecordCount,
                m_LastCullingMultiMeshCacheRecordCount,
                m_LastCullingMeshFallbackRecordCount,
                m_LastCullingRecordVisibleCacheEntryCount,
                m_LastCullingBatchVisibleCacheEntryCount,
                m_LastVisibleInstanceCapacityCacheEntryCount,
                m_LastPickingDrawBuildWorkCount,
                m_LastBatchDrawBuildWorkCount,
                m_LastMeshVisibleCountWorkCount,
                m_MeshVisibleCountLength,
                m_MeshBatchVisibleCountLength,
                m_LastMeshVisibleBatchReduceWorkCount,
                m_LastMeshVisibleCountInlineWorkCount,
                m_LastMeshVisibleCountScheduledWorkCount);

            public Material GetOrCreateDefaultMaterial(VividParticleRenderMode renderMode, int renderQueueOffset)
            {
                ParticleMaterialVariantKey key = new(null, renderMode, renderQueueOffset);
                if (m_MaterialVariants.TryGetValue(key, out Material material) && material != null)
                    return material;

                Shader shader = VividParticleResources.ResolveParticleUnlitShader();
                if (shader == null)
                    return null;

                material = new Material(shader)
                {
                    name = $"Vivid Particle System Default Material ({renderMode})",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                ParticleSystemState.ConfigureDefaultParticleMaterial(material);
                ParticleSystemState.ApplyRenderQueueOffset(material, null, renderQueueOffset);
                ParticleSystemState.ConfigureParticleRenderMode(material, renderMode);
                m_MaterialVariants[key] = material;
                return material;
            }

            public Material GetOrCreateMaterialVariant(
                Material sourceMaterial,
                VividParticleRenderMode renderMode,
                int renderQueueOffset)
            {
                if (sourceMaterial == null)
                    return GetOrCreateDefaultMaterial(renderMode, renderQueueOffset);

                ParticleMaterialVariantKey key = new(sourceMaterial, renderMode, renderQueueOffset);
                if (m_MaterialVariants.TryGetValue(key, out Material material) && material != null)
                    return material;

                material = new Material(sourceMaterial)
                {
                    name = $"{sourceMaterial.name} (Vivid Particle Shared Variant)",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                ParticleSystemState.ApplyRenderQueueOffset(material, sourceMaterial, renderQueueOffset);
                ParticleSystemState.ConfigureParticleRenderMode(material, renderMode);
                m_MaterialVariants[key] = material;
                return material;
            }

            public Mesh GetOrCreateBillboardPageMesh()
            {
                if (m_BillboardPageMesh == null)
                    m_BillboardPageMesh = ParticleSystemState.CreateBillboardPageMesh();
                return m_BillboardPageMesh;
            }

            public void UpdateAll(
                NativeArray<VividEcsLineGroupSharedAttachmentRange<VividParticleRendererSharedKey>> groups,
                NativeArray<VividEcsLineGroupAttachment<VividParticleSystemHandle>> systemHandles,
                int matchingLineCount,
                bool forceUpload,
                JobHandle particleDataDependency = default,
                bool hasParticleDataDependency = false)
            {
                m_ParticleDataDependency = particleDataDependency;
                m_HasParticleDataDependency = hasParticleDataDependency;
                BeginBoundsCollection();
                m_HasCollectedBoundsForManagerGraph = false;
                m_LastFallbackBoundsRecordScanCount = 0;
                using (s_UpdateRecordsAndBoundsMarker.Auto())
                {
                    ResetRenderRecordPoolStats();
                    ResetRecordLookupStats();
                    m_LastCombinedUpdateBoundsLineCount = matchingLineCount;
                    s_LastActiveRendererQueryLineCount = matchingLineCount;
                    int handleCount = systemHandles.IsCreated ? systemHandles.Length : 0;
                    s_LastInvalidActiveRendererQueryLineCount = math.max(
                        0,
                        matchingLineCount - handleCount);
                    int groupCount = groups.IsCreated ? groups.Length : 0;
                    for (int groupIndex = 0; groupIndex < groupCount; groupIndex++)
                    {
                        VividEcsLineGroupSharedAttachmentRange<VividParticleRendererSharedKey> group =
                            groups[groupIndex];
                        int handleStart = math.clamp(group.Start, 0, handleCount);
                        int handleEnd = math.clamp(group.Start + group.Count, handleStart, handleCount);
                        if (group.HasSharedComponent == 0
                            || handleStart != group.Start
                            || handleEnd - handleStart != group.Count)
                        {
                            s_LastInvalidActiveRendererQueryLineCount += math.max(0, group.Count);
                            continue;
                        }

                        for (int handleIndex = handleStart; handleIndex < handleEnd; handleIndex++)
                        {
                            if (!TryResolveParticleState(
                                    systemHandles[handleIndex].Value,
                                    out ParticleSystemState state))
                            {
                                s_LastInvalidActiveRendererQueryLineCount++;
                                continue;
                            }

                            UpdateRecord(state, forceUpload);
                        }
                    }
                }

                ProcessQueuedRecordRemovals();
                if (m_LayoutDirty)
                {
                    m_BoundsWorkBuildInputs.Clear();
                    m_BoundsPageWorks.Clear();
                    m_BoundsRecordWorks.Clear();
                    m_BoundsRequiredPageWorkCount = 0;
                }
                else
                {
                    m_HasCollectedBoundsForManagerGraph = true;
                }
            }

            public void Update(ParticleSystemState state, bool forceUpload)
            {
                if (state == null)
                    return;

                CompletePendingRendererRecordReaders();
                m_ParticleDataDependency = default;
                m_HasParticleDataDependency = false;
                m_HasCollectedBoundsForManagerGraph = false;
                m_LastFallbackBoundsRecordScanCount = 0;
                using (s_UpdateRecordsMarker.Auto())
                {
                    ResetRenderRecordPoolStats();
                    ResetRecordLookupStats();
                    m_LastCombinedUpdateBoundsLineCount = 0;
                    UpdateRecord(state, forceUpload);
                }

                Commit();
            }

            private void ResetRenderRecordPoolStats()
            {
                m_LastReusedRenderRecordCount = 0;
                m_LastCreatedRenderRecordCount = 0;
            }

            private void ResetRecordLookupStats()
            {
                m_LastHandleRecordLookupCount = 0;
                m_LastManagedRecordFallbackCount = 0;
                m_LastRecordSlotFallbackScanCount = 0;
                m_LastHandleBindingWriteCount = 0;
            }

            private void AssignRendererHandle(
                ParticleSystemState state,
                VividParticleRendererHandle rendererHandle)
            {
                if (state != null && state.SetRendererHandle(rendererHandle))
                    m_LastHandleBindingWriteCount++;
            }

#if UNITY_EDITOR
            public bool SyncEditorSelectionState(ParticleSystemState state)
            {
                if (state == null
                    || !TryGetRecord(state, out ParticleRenderRecord record)
                    || !TryGetNativeRendererRecord(
                        record.RecordSlot,
                        record.RecordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord))
                {
                    return false;
                }

                bool isEditorSelected = state.isEditorSelected;
                if ((dynamicRecord.IsEditorSelected != 0) == isEditorSelected)
                    return false;

                dynamicRecord.IsEditorSelected = isEditorSelected ? 1 : 0;
                m_NativeRendererRecords[record.RecordSlot] = dynamicRecord;
                state.MarkEditorSelectionSharedDataDirty();
                return true;
            }

            public bool RebuildCullingLayoutForEditorSelection()
            {
                if (m_LayoutDirty)
                    return false;

                CompletePendingBoundsUpdates();
                RebuildNativeCullingLayout();
                return true;
            }
#endif

            public void Unregister(ParticleSystemState state)
            {
                CompletePendingUpload();
                RemoveRecord(state);
                Commit();
            }

            public void Dispose()
            {
                CompletePendingUpload();
                DrainCullingResults();
                m_BRG?.Dispose();
                m_BRG = null;
                m_GPUBuffer.Dispose();
                for (int slot = 0; slot < m_RecordSlots.Count; slot++)
                {
                    ParticleRenderRecord record = m_RecordSlots[slot];
                    if (record != null)
                        AssignRendererHandle(record.State, VividParticleRendererHandle.Invalid);
                }
                DisposeAllDrawBatches();
                m_EcsRendererLineQuery = null;
                m_EcsRendererHandleGroupCache?.Dispose();
                m_EcsRendererHandleGroupCache = null;
                m_EcsRendererLineGroupCache = null;
                m_EcsRendererLineQueryCommonTypeIndex = VividEcsTypeIndex.Invalid;
                m_EcsRendererLineQueryActiveTypeIndex = VividEcsTypeIndex.Invalid;
                m_RecordSlots.Clear();
                m_RecordSlotVersions.Clear();
                m_FreeRecordSlots.Clear();
                m_RecordPool.Clear();
                m_ActiveRecordCount = 0;
                if (m_RemoveRecordRefs.IsCreated)
                    m_RemoveRecordRefs.Dispose();
                m_RemoveRecordRefs = default;
                m_PendingRemoveCount = 0;
                if (m_MetadataScratch.IsCreated)
                    m_MetadataScratch.Dispose();
                m_MetadataScratch = default;
                DisposeNativeUploadQueues();
                DisposeNativeBoundsLayout();
                DisposeNativeCullingLayout();
                DisposeCullingScratchSlots();
                foreach (Material material in m_MaterialVariants.Values)
                    CoreUtils.Destroy(material);
                CoreUtils.Destroy(m_BillboardPageMesh);
                m_BillboardPageMesh = null;

#if UNITY_EDITOR
                CoreUtils.Destroy(m_PickingMaterial);
                m_PickingMaterial = null;
#endif
                m_MaterialVariants.Clear();
                m_LayoutDirty = true;
                m_ForceFullUpload = false;
                m_AnyShadowCastingBatch = false;
                m_AnySelectedRecord = false;
                m_NativeVisibleInstanceCapacity = 0;
                m_NativeSortingPositionCapacity = 0;
                m_NativeLightVisibleInstanceCapacity = 0;
                m_NativePickingVisibleInstanceCapacity = 0;
                m_NativeSelectionVisibleInstanceCapacity = 0;
                m_NativeDrawCommandLayerMask = 0u;
                m_NativeLightDrawCommandLayerMask = 0u;
                m_NativePickingDrawCommandLayerMask = 0u;
                m_NativeSelectionDrawCommandLayerMask = 0u;
                m_NativeDrawCommandSceneCullingMask = 0UL;
                m_NativeLightDrawCommandSceneCullingMask = 0UL;
                m_NativePickingDrawCommandSceneCullingMask = 0UL;
                m_NativeSelectionDrawCommandSceneCullingMask = 0UL;
                m_TotalBufferByteSize = 0;
                m_LastCullingSingleMeshCacheRecordCount = 0;
                m_LastCullingMultiMeshCacheRecordCount = 0;
                m_LastCullingMeshFallbackRecordCount = 0;
                m_LastCullingRecordVisibleCacheEntryCount = 0;
                m_LastCullingBatchVisibleCacheEntryCount = 0;
                m_LastCullingRecordBuildWorkCount = 0;
                m_LastInvalidRendererRecordRefCount = 0;
                m_LastVisibleInstanceCapacityCacheEntryCount = 0;
                m_LastMeshVisibleCountInlineWorkCount = 0;
                m_LastMeshVisibleCountScheduledWorkCount = 0;
                m_LastEcsRendererLineGroupCount = 0;
                m_LastEcsRendererLineCount = 0;
                m_LastEcsRendererMatchedLineCount = 0;
                m_LastEcsRendererSkippedLineCount = 0;
                m_LastEcsRendererQueryCreatedCount = 0;
                m_LastEcsRendererQueryReusedCount = 0;
                m_LastEcsRendererQueryCacheBuildCount = 0;
                m_LastEcsRendererQueryCacheHitCount = 0;
                m_LastEcsRendererQuerySourceScanCount = 0;
                m_LastEcsRendererQueryCachedLineCount = 0;
                m_LastEcsRendererLineGroupCacheBuildCount = 0;
                m_LastEcsRendererLineGroupCacheHitCount = 0;
                m_LastEcsRendererLineGroupCacheSourceScanCount = 0;
                m_LastBatchSeedAttachmentLookupCount = 0;
                m_LastManagedBatchSeedFallbackCount = 0;
                m_LastReusedRenderRecordCount = 0;
                m_LastCreatedRenderRecordCount = 0;
                m_LastReusedLineGroupCount = 0;
                m_LastCreatedLineGroupCount = 0;
                m_LastReusedDrawBatchCount = 0;
                m_LastCreatedDrawBatchCount = 0;
                m_HasCollectedBoundsForManagerGraph = false;
                m_LastRecordSlotFallbackScanCount = 0;
                m_LastHandleBindingWriteCount = 0;
                m_LastRemoveQueueEntryCount = 0;
                m_LastProcessedRemoveCount = 0;
                m_LastCanceledRemoveEntryCount = 0;
                m_LastStaleRemoveEntryCount = 0;
                m_LastCombinedUpdateBoundsLineCount = 0;
                m_LastFallbackBoundsRecordScanCount = 0;
                m_LastDirtyUploadQueueCount = 0;
                m_LastInvalidDirtyUploadQueueCount = 0;
                m_LastDirtyUploadBatchQueueCount = 0;
                m_LastInvalidDirtyUploadBatchQueueCount = 0;
                m_LastUploadRecordWorkCount = 0;
                m_LastUploadBatchWorkCount = 0;
                m_LastNativeUploadRequestCollectCount = 0;
                m_LastManagedUploadRequestCollectCount = 0;
                m_LastUploadPageWorkCount = 0;
                ResetCachedUploadPageWorkCounts();
                m_LastMergedUploadCopyWorkCount = 0;
                m_LastUploadCopySortCount = 0;
                m_LastRenderJobModuleFlags = 0u;
                m_LastRenderPageJobModuleCount = 0;
                m_LastRenderKernelFlags = 0u;
                m_LastAnimatedTransformPageWorkCount = 0;
                m_LastAnimatedColorPageWorkCount = 0;
                m_LastAnimatedVelocityPageWorkCount = 0;
                m_UploadCopyWorksAreSorted = true;
            }

            private void UpdateRecord(ParticleSystemState state, bool forceUpload)
            {
                bool foundByHandle = TryGetRecordFromHandle(state, out ParticleRenderRecord record);
                if (!foundByHandle)
                {
                    m_LastManagedRecordFallbackCount++;
                    if (TryFindRecordByState(state, out record))
                    {
                        AssignRendererHandle(
                            state,
                            new VividParticleRendererHandle(record.RecordSlot, record.RecordVersion));
                    }
                }
                else
                {
                    m_LastHandleRecordLookupCount++;
                }

                if (record != null
                    && TryGetNativeRendererRecord(
                        record.RecordSlot,
                        record.RecordVersion,
                        out ParticleRendererDynamicRecord cachedDynamicRecord)
                    && state.TryPrepareCachedRenderDynamicUpdate(
                        forceUpload,
                        out int activeCount,
                        out Matrix4x4 localToWorldMatrix))
                {
                    record.State = state;
                    state.RefreshRendererDynamicBoundsData(
                        ref cachedDynamicRecord,
                        activeCount,
                        localToWorldMatrix,
                        out VividParticleEcsColumnView columnView);
                    m_NativeRendererRecords[record.RecordSlot] = cachedDynamicRecord;
                    if (state.HasPendingUploadData())
                        QueueUploadDirty(record, columnView);
                    return;
                }

                if (!state.PrepareRenderEntry(forceUpload, out ParticleRenderEntry entry))
                {
                    RemoveRecord(state);
                    return;
                }

                if (record == null)
                {
                    record = AcquireRenderRecord();
                    record.State = state;
                    AllocateRecordSlot(record);
                    SyncNativeRendererRecord(
                        record,
                        entry,
                        out _);
                    state.SetRendererBatchSeed(new ParticleRendererBatchSeed(entry));
                    AssignRendererHandle(
                        state,
                        new VividParticleRendererHandle(record.RecordSlot, record.RecordVersion));
                    QueueUploadDirty(record);
                    m_LayoutDirty = true;
                    return;
                }

                bool hasDynamicRecord = TryGetNativeRendererRecord(
                    record.RecordSlot,
                    record.RecordVersion,
                    out ParticleRendererDynamicRecord previousDynamicRecord);
                bool identityChanged = !hasDynamicRecord
                    || previousDynamicRecord.IdentityVersion != entry.IdentityVersion;
                bool layoutChanged = !hasDynamicRecord
                    || (identityChanged
                        && !previousDynamicRecord.RendererSharedKey.Equals(entry.RendererSharedKey))
                    || previousDynamicRecord.RenderCapacity != entry.Capacity
                    || previousDynamicRecord.SceneCullingMask != entry.SceneCullingMask
                    || previousDynamicRecord.EcsLineId != entry.EcsLineId;
                if (identityChanged)
                    state.SetRendererBatchSeed(new ParticleRendererBatchSeed(entry));
                record.State = state;
                SyncNativeRendererRecord(
                    record,
                    entry,
                    out _);
                if (layoutChanged)
                    m_LayoutDirty = true;

                if (forceUpload || state.HasPendingUploadData())
                    QueueUploadDirty(record);
            }

            public void QueueUploadDirty(ParticleSystemState state)
            {
                if (state == null)
                    return;

                VividParticleRendererHandle handle = state.rendererHandle;
                if (!handle.IsValid
                    || !TryGetNativeRendererRecord(
                        handle.RecordSlot,
                        handle.RecordVersion,
                        out _))
                {
                    return;
                }

                QueueUploadDirtyCore(
                    state,
                    handle.RecordSlot,
                    handle.RecordVersion,
                    default,
                    usePreparedColumnView: false);
            }

            private void QueueUploadDirtyCore(
                ParticleSystemState state,
                int recordSlot,
                int recordVersion,
                VividParticleEcsColumnView columnView,
                bool usePreparedColumnView)
            {
                if (state == null
                    || !TryGetNativePendingUploadState(
                        recordSlot,
                        recordVersion,
                        out ParticlePendingUploadState pendingState))
                {
                    return;
                }

                ParticlePendingUploadRequest request;
                bool capturedRequest = usePreparedColumnView
                    ? state.TryCapturePendingUploadRequest(
                        forceFullUpload: false,
                        columnView,
                        out request)
                    : state.TryCapturePendingUploadRequest(
                        forceFullUpload: false,
                        out request);
                if (!capturedRequest)
                    return;

                if (!request.HasData)
                {
                    state.ClearUploadDirty();
                    pendingState.Request = default;
                    m_NativePendingUploadStates[recordSlot] = pendingState;
                    return;
                }

                pendingState.Request = request;
                pendingState.Revision = NextUploadRevision(pendingState.Revision);
                if (pendingState.IsQueued == 0)
                {
                    EnsureNativeUploadQueues();
                    m_DirtyUploadRecords.Add(new ParticleUploadRecordRef
                    {
                        RecordSlot = recordSlot,
                        RecordVersion = recordVersion,
                    });
                    pendingState.IsQueued = 1;
                }

                m_NativePendingUploadStates[recordSlot] = pendingState;
            }

            public bool MarkFirstBatchZeroBlockDirtyForTests()
            {
                if (m_DrawBatches.Count == 0)
                    return false;

                ParticleDrawBatch batch = m_DrawBatches[0];
                if (batch == null
                    || !TryGetNativeDrawBatchRecord(
                        batch.BatchIndex,
                        out ParticleNativeDrawBatchRecord nativeBatch))
                    return false;

                nativeBatch.ZeroBlockDirty = 1;
                m_NativeDrawBatchRecords[batch.BatchIndex] = nativeBatch;
                QueueUploadDirty(batch);
                return true;
            }

            public int GetNativeDrawBatchRecordCountForTests()
            {
                return m_NativeDrawBatchRecords.IsCreated
                    ? m_NativeDrawBatchRecords.Length
                    : 0;
            }

            public Vector3[] GetCullingRecordBoundsCentersSnapshot()
            {
                int recordCount = Mathf.Min(
                    m_NativeCullingRecordLength,
                    m_NativeCullingRecords.IsCreated ? m_NativeCullingRecords.Length : 0);
                if (recordCount <= 0)
                    return Array.Empty<Vector3>();

                var centers = new Vector3[recordCount];
                for (int index = 0; index < centers.Length; index++)
                {
                    float3 center = m_NativeCullingRecords[index].BoundsCenter;
                    centers[index] = new Vector3(center.x, center.y, center.z);
                }

                return centers;
            }

            public bool TryGetNativeRendererRecordSnapshot(
                ParticleSystemState state,
                out int activeCount,
                out float4x4 localToWorld,
                out ulong sceneCullingMask,
                out bool isEditorSelected)
            {
                activeCount = 0;
                localToWorld = float4x4.identity;
                sceneCullingMask = 0UL;
                isEditorSelected = false;
                if (state == null
                    || !TryGetRecord(state, out ParticleRenderRecord record)
                    || !TryGetNativeRendererRecord(
                        record.RecordSlot,
                        record.RecordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord))
                {
                    return false;
                }

                activeCount = dynamicRecord.ActiveCount;
                localToWorld = dynamicRecord.LocalToWorld;
                sceneCullingMask = dynamicRecord.SceneCullingMask;
                isEditorSelected = dynamicRecord.IsEditorSelected != 0;
                return true;
            }

            public bool TryGetNativeRendererStorageViewSnapshot(
                ParticleSystemState state,
                out int storageCapacity,
                out bool isRenderable,
                out bool hasPositions,
                out bool hasMeshIndices)
            {
                storageCapacity = 0;
                isRenderable = false;
                hasPositions = false;
                hasMeshIndices = false;
                if (state == null
                    || !TryGetRecord(state, out ParticleRenderRecord record)
                    || !TryGetNativeRendererRecord(
                        record.RecordSlot,
                        record.RecordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord))
                {
                    return false;
                }

                storageCapacity = dynamicRecord.StorageCapacity;
                isRenderable = dynamicRecord.IsRenderable != 0;
                hasPositions = dynamicRecord.Positions != null;
                hasMeshIndices = dynamicRecord.MeshIndices != null;
                return true;
            }

            public bool TryGetNativeRendererBoundsCacheSnapshot(
                ParticleSystemState state,
                out int boundsVersion,
                out int completedBoundsVersion,
                out int cachedActiveCount,
                out bool hasCachedBounds)
            {
                boundsVersion = 0;
                completedBoundsVersion = 0;
                cachedActiveCount = 0;
                hasCachedBounds = false;
                if (state == null
                    || !TryGetRecord(state, out ParticleRenderRecord record)
                    || !TryGetNativeRendererRecord(
                        record.RecordSlot,
                        record.RecordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord))
                {
                    return false;
                }

                boundsVersion = dynamicRecord.BoundsVersion;
                completedBoundsVersion = dynamicRecord.CompletedBoundsVersion;
                cachedActiveCount = dynamicRecord.CachedBoundsActiveCount;
                hasCachedBounds = dynamicRecord.HasCachedWorldBounds != 0;
                return true;
            }

            public bool TryGetPerSharpGpuDataValueSnapshot(
                ParticleSystemState state,
                VividParticleGpuDataId dataId,
                out float4 value)
            {
                value = default;
                return state != null
                    && TryGetRecord(state, out ParticleRenderRecord record)
                    && TryGetNativeRendererRecord(
                        record.RecordSlot,
                        record.RecordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord)
                    && TryGetPerSharpGpuDataValue(
                        dynamicRecord,
                        new VividParticleGpuDataInfo(
                            dataId,
                            VividParticleGpuDataFrequency.PerSharp,
                            SizeOfFloat4,
                            InstanceUploadSegment.ZeroBlock),
                        out value);
            }

            public bool SyncCachedBoundsToState(ParticleSystemState state)
            {
                if (state == null
                    || !TryGetRecord(state, out ParticleRenderRecord record)
                    || !TryGetNativeRendererRecord(
                        record.RecordSlot,
                        record.RecordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord))
                {
                    return false;
                }

                state.RefreshRendererDynamicBoundsData(ref dynamicRecord);
                m_NativeRendererRecords[record.RecordSlot] = dynamicRecord;
                if (dynamicRecord.HasCachedWorldBounds == 0
                    || dynamicRecord.CompletedBoundsVersion != dynamicRecord.BoundsVersion)
                {
                    return false;
                }

                state.ApplyCachedWorldBounds(
                    dynamicRecord.CachedWorldBounds,
                    dynamicRecord.CachedBoundsActiveCount);
                return true;
            }

            public void QueueRemove(ParticleSystemState state)
            {
                if (state == null)
                    return;

                VividParticleRendererHandle handle = state.rendererHandle;
                if (!handle.IsValid
                    || !TryGetNativeRendererRecord(
                        handle.RecordSlot,
                        handle.RecordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord)
                    || dynamicRecord.IsRemoveQueued != 0)
                {
                    return;
                }

                if (!m_RemoveRecordRefs.IsCreated)
                {
                    m_RemoveRecordRefs =
                        new NativeList<ParticleRendererRecordRef>(64, Allocator.Persistent);
                }

                dynamicRecord.IsRemoveQueued = 1;
                m_NativeRendererRecords[handle.RecordSlot] = dynamicRecord;
                m_RemoveRecordRefs.Add(new ParticleRendererRecordRef
                {
                    RecordSlot = handle.RecordSlot,
                    RecordVersion = handle.RecordVersion,
                });
                m_PendingRemoveCount++;
            }

            public void CancelQueuedRemove(ParticleSystemState state)
            {
                if (state == null)
                    return;

                VividParticleRendererHandle handle = state.rendererHandle;
                if (!handle.IsValid
                    || !TryGetNativeRendererRecord(
                        handle.RecordSlot,
                        handle.RecordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord)
                    || dynamicRecord.IsRemoveQueued == 0)
                {
                    return;
                }

                dynamicRecord.IsRemoveQueued = 0;
                m_NativeRendererRecords[handle.RecordSlot] = dynamicRecord;
                m_PendingRemoveCount = Mathf.Max(0, m_PendingRemoveCount - 1);
            }

            private void ProcessQueuedRecordRemovals()
            {
                m_LastRemoveQueueEntryCount = 0;
                m_LastProcessedRemoveCount = 0;
                m_LastCanceledRemoveEntryCount = 0;
                m_LastStaleRemoveEntryCount = 0;
                if (!m_RemoveRecordRefs.IsCreated || m_RemoveRecordRefs.Length == 0)
                    return;

                using (s_RemoveRecordsMarker.Auto())
                {
                    DrainCullingResults();
                    CompletePendingMeshVisibleCountGraph();
                    m_LastRemoveQueueEntryCount = m_RemoveRecordRefs.Length;
                    for (int index = 0; index < m_RemoveRecordRefs.Length; index++)
                    {
                        ParticleRendererRecordRef recordRef = m_RemoveRecordRefs[index];
                        if (!TryGetNativeRendererRecord(
                                recordRef.RecordSlot,
                                recordRef.RecordVersion,
                                out ParticleRendererDynamicRecord dynamicRecord))
                        {
                            m_LastStaleRemoveEntryCount++;
                            continue;
                        }

                        if (dynamicRecord.IsRemoveQueued == 0)
                        {
                            m_LastCanceledRemoveEntryCount++;
                            continue;
                        }

                        dynamicRecord.IsRemoveQueued = 0;
                        m_NativeRendererRecords[recordRef.RecordSlot] = dynamicRecord;
                        if (!TryGetRecord(
                                recordRef.RecordSlot,
                                recordRef.RecordVersion,
                                out ParticleRenderRecord record))
                        {
                            m_LastStaleRemoveEntryCount++;
                            continue;
                        }

                        RemoveRecordCore(record, cancelQueuedRemove: false);
                        m_LastProcessedRemoveCount++;
                    }

                    m_RemoveRecordRefs.Clear();
                    m_PendingRemoveCount = 0;
                }
            }

            private void QueueUploadDirty(ParticleRenderRecord record)
            {
                if (record?.State != null)
                {
                    QueueUploadDirtyCore(
                        record.State,
                        record.RecordSlot,
                        record.RecordVersion,
                        default,
                        usePreparedColumnView: false);
                }
            }

            private void QueueUploadDirty(
                ParticleRenderRecord record,
                VividParticleEcsColumnView columnView)
            {
                if (record?.State != null)
                {
                    QueueUploadDirtyCore(
                        record.State,
                        record.RecordSlot,
                        record.RecordVersion,
                        columnView,
                        columnView.IsValid);
                }
            }

            private static int NextUploadRevision(int revision)
            {
                unchecked
                {
                    revision++;
                    return revision == 0 ? 1 : revision;
                }
            }

            private void QueueUploadDirty(ParticleDrawBatch batch)
            {
                if (batch == null
                    || !TryGetNativeDrawBatchRecord(
                        batch.BatchIndex,
                        out ParticleNativeDrawBatchRecord nativeBatch)
                    || nativeBatch.UploadDirtyQueued != 0)
                    return;

                EnsureNativeUploadQueues();
                m_DirtyUploadBatchIndices.Add(batch.BatchIndex);
                nativeBatch.UploadDirtyQueued = 1;
                m_NativeDrawBatchRecords[batch.BatchIndex] = nativeBatch;
            }

            private void AllocateRecordSlot(ParticleRenderRecord record)
            {
                int slot;
                if (m_FreeRecordSlots.Count > 0)
                {
                    slot = m_FreeRecordSlots.Pop();
                    m_RecordSlots[slot] = record;
                }
                else
                {
                    slot = m_RecordSlots.Count;
                    m_RecordSlots.Add(record);
                    m_RecordSlotVersions.Add(0);
                }

                record.RecordSlot = slot;
                record.RecordVersion = m_RecordSlotVersions[slot];
                m_ActiveRecordCount++;
            }

            private void EnsureNativeRendererRecordSlotCapacity(int requiredLength)
            {
                requiredLength = Mathf.Max(0, requiredLength);
                if (!m_NativeRendererRecords.IsCreated)
                    m_NativeRendererRecords = new NativeList<ParticleRendererDynamicRecord>(64, Allocator.Persistent);

                if (m_NativeRendererRecords.Length >= requiredLength)
                    return;

                int previousLength = m_NativeRendererRecords.Length;
                m_NativeRendererRecords.ResizeUninitialized(requiredLength);
                for (int index = previousLength; index < requiredLength; index++)
                    m_NativeRendererRecords[index] = default;
            }

            private void EnsureNativePendingUploadStateSlotCapacity(int requiredLength)
            {
                requiredLength = Mathf.Max(0, requiredLength);
                if (!m_NativePendingUploadStates.IsCreated)
                {
                    m_NativePendingUploadStates =
                        new NativeList<ParticlePendingUploadState>(64, Allocator.Persistent);
                }

                if (m_NativePendingUploadStates.Length >= requiredLength)
                    return;

                int previousLength = m_NativePendingUploadStates.Length;
                m_NativePendingUploadStates.ResizeUninitialized(requiredLength);
                for (int index = previousLength; index < requiredLength; index++)
                    m_NativePendingUploadStates[index] = default;
            }

            private bool SyncNativeRendererRecord(
                ParticleRenderRecord record,
                ParticleRenderEntry entry,
                out ParticleRendererDynamicRecord dynamicRecord)
            {
                dynamicRecord = default;
                if (record == null || record.RecordSlot < 0)
                    return false;

                EnsureNativeRendererRecordSlotCapacity(record.RecordSlot + 1);
                EnsureNativePendingUploadStateSlotCapacity(record.RecordSlot + 1);
                if (!TryGetNativePendingUploadState(
                        record.RecordSlot,
                        record.RecordVersion,
                        out ParticlePendingUploadState pendingUploadState))
                {
                    m_NativePendingUploadStates[record.RecordSlot] = new ParticlePendingUploadState
                    {
                        RecordVersion = record.RecordVersion,
                        IsValid = 1,
                    };
                }
                TryGetNativeRendererRecord(
                    record.RecordSlot,
                    record.RecordVersion,
                    out dynamicRecord);
                dynamicRecord.RecordVersion = record.RecordVersion;
                dynamicRecord.IdentityVersion = entry.IdentityVersion;
                dynamicRecord.IsValid = 1;
                dynamicRecord.Layer = Mathf.Clamp(entry.Layer, 0, 31);
                dynamicRecord.IsEditorSelected = entry.IsEditorSelected ? 1 : 0;
                dynamicRecord.RenderMode = (int)entry.RenderMode;
                dynamicRecord.EcsLineId = entry.EcsLineId;
                dynamicRecord.RendererSharedKey = entry.RendererSharedKey;
                dynamicRecord.RenderCapacity = entry.Capacity;
                dynamicRecord.RendererPriority = ResolveRendererPriority(entry.SortingPriority);
                dynamicRecord.BatchLayer = ResolveBatchLayer(entry.BatchLayer);
                dynamicRecord.ShadowCastingMode = (int)entry.ShadowCastingMode;
                dynamicRecord.MotionMode = (int)entry.MotionMode;
                dynamicRecord.ReceiveShadows = entry.ReceiveShadows ? 1 : 0;
                dynamicRecord.StaticShadowCaster = entry.StaticShadowCaster ? 1 : 0;
                dynamicRecord.SortMode = (int)entry.SortMode;
                dynamicRecord.BatchIndex = record.Batch != null ? record.Batch.BatchIndex : -1;
                dynamicRecord.BatchBaseIndex = record.BatchBaseIndex;
                dynamicRecord.SharpIndex = record.SharpIndex;
                dynamicRecord.SpanBaseIndex = record.SpanBaseIndex;
                dynamicRecord.CullingPageBoundsOffset = record.CullingPageBoundsOffset;
                dynamicRecord.CullingPageBoundsCapacity = record.CullingPageBoundsCapacity;
                dynamicRecord.SceneCullingMask = ResolveParticleSceneCullingMask(entry.SceneCullingMask);
                dynamicRecord.PickingEntityId = EntityId.ToULong(entry.PickingEntityId);
                dynamicRecord.RenderingLayerMask = entry.RenderingLayerMask;
                dynamicRecord.SizeScale = entry.SizeScale;
                dynamicRecord.StretchLengthScale = entry.StretchLengthScale;
                dynamicRecord.StretchSpeedScale = entry.StretchSpeedScale;
                dynamicRecord.MinParticleSize = entry.MinParticleSize;
                dynamicRecord.MaxParticleSize = entry.MaxParticleSize;
                dynamicRecord.Pivot = ToFloat3(entry.Pivot);
                dynamicRecord.Flip = ToFloat3(entry.Flip);
                dynamicRecord.RendererColor = ToFloat4(entry.RendererColor);
                dynamicRecord.PerSharpBaseColor = entry.PerSharpBaseColor;
                dynamicRecord.PerSharpScale = entry.PerSharpScale;
                dynamicRecord.PerSharpRotation = entry.PerSharpRotation;
                dynamicRecord.PerSharpVelocityStretch = entry.PerSharpVelocityStretch;
                dynamicRecord.PerSharpCustomData1 = entry.PerSharpCustomData1;
                dynamicRecord.PerSharpCustomData2 = entry.PerSharpCustomData2;
                if (entry.State != null)
                {
                    entry.State.RefreshRendererDynamicBoundsData(ref dynamicRecord);
                }
                else
                {
                    dynamicRecord.ActiveCount = Mathf.Clamp(entry.ActiveCount, 0, entry.Capacity);
                    dynamicRecord.SimulationSpace = (int)entry.SimulationSpace;
                    dynamicRecord.LocalToWorld = ToFloat4x4(entry.LocalToWorldMatrix);
                }
                m_NativeRendererRecords[record.RecordSlot] = dynamicRecord;
                return true;
            }

            private void SyncNativeRendererLayout(ParticleRenderRecord record)
            {
                if (record == null
                    || !TryGetNativeRendererRecord(
                        record.RecordSlot,
                        record.RecordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord))
                {
                    return;
                }

                dynamicRecord.BatchIndex = record.Batch != null ? record.Batch.BatchIndex : -1;
                dynamicRecord.BatchBaseIndex = record.BatchBaseIndex;
                dynamicRecord.SharpIndex = record.SharpIndex;
                dynamicRecord.SpanBaseIndex = record.SpanBaseIndex;
                dynamicRecord.CullingRecordStart = -1;
                dynamicRecord.CullingRecordCount = 0;
                dynamicRecord.CullingPageBoundsOffset = record.CullingPageBoundsOffset;
                dynamicRecord.CullingPageBoundsCapacity = record.CullingPageBoundsCapacity;
                m_NativeRendererRecords[record.RecordSlot] = dynamicRecord;
            }

            private bool TryGetNativeRendererRecord(
                int recordSlot,
                int recordVersion,
                out ParticleRendererDynamicRecord dynamicRecord)
            {
                dynamicRecord = default;
                if (!m_NativeRendererRecords.IsCreated
                    || (uint)recordSlot >= (uint)m_NativeRendererRecords.Length)
                {
                    return false;
                }

                dynamicRecord = m_NativeRendererRecords[recordSlot];
                return dynamicRecord.IsValid != 0 && dynamicRecord.RecordVersion == recordVersion;
            }

            private bool TryGetNativePendingUploadState(
                int recordSlot,
                int recordVersion,
                out ParticlePendingUploadState pendingState)
            {
                pendingState = default;
                if (!m_NativePendingUploadStates.IsCreated
                    || (uint)recordSlot >= (uint)m_NativePendingUploadStates.Length)
                {
                    return false;
                }

                pendingState = m_NativePendingUploadStates[recordSlot];
                return pendingState.IsValid != 0 && pendingState.RecordVersion == recordVersion;
            }

            private ParticleRenderRecord AcquireRenderRecord()
            {
                if (m_RecordPool.Count > 0)
                {
                    m_LastReusedRenderRecordCount++;
                    return m_RecordPool.Pop();
                }

                m_LastCreatedRenderRecordCount++;
                return new ParticleRenderRecord();
            }

            private void ReleaseRecordSlot(ParticleRenderRecord record)
            {
                if (record == null)
                    return;

                int slot = record.RecordSlot;
                if ((uint)slot < (uint)m_RecordSlots.Count && m_RecordSlots[slot] == record)
                {
                    m_RecordSlots[slot] = null;
                    m_ActiveRecordCount = Mathf.Max(0, m_ActiveRecordCount - 1);
                    m_RecordSlotVersions[slot]++;
                    if (m_NativeRendererRecords.IsCreated
                        && (uint)slot < (uint)m_NativeRendererRecords.Length)
                    {
                        m_NativeRendererRecords[slot] = new ParticleRendererDynamicRecord
                        {
                            RecordVersion = m_RecordSlotVersions[slot],
                        };
                    }
                    if (m_NativePendingUploadStates.IsCreated
                        && (uint)slot < (uint)m_NativePendingUploadStates.Length)
                    {
                        m_NativePendingUploadStates[slot] = new ParticlePendingUploadState
                        {
                            RecordVersion = m_RecordSlotVersions[slot],
                        };
                    }
                    m_FreeRecordSlots.Push(slot);
                }

                record.RecordSlot = -1;
                record.RecordVersion = 0;
            }

            private void ReleaseRenderRecord(ParticleRenderRecord record)
            {
                if (record == null)
                    return;

                ResetRenderRecordForPool(record);
                m_RecordPool.Push(record);
            }

            private static void ResetRenderRecordForPool(ParticleRenderRecord record)
            {
                record.State = null;
                record.Batch = null;
                record.BatchBaseIndex = 0;
                record.SharpIndex = 0;
                record.SpanBaseIndex = 0;
                record.SpanCapacity = 0;
                record.RecordSlot = -1;
                record.RecordVersion = 0;
                record.CullingPageBoundsOffset = -1;
                record.CullingPageBoundsCapacity = 0;
            }

            private bool TryGetRecord(int recordSlot, int recordVersion, out ParticleRenderRecord record)
            {
                record = null;
                if ((uint)recordSlot >= (uint)m_RecordSlots.Count)
                    return false;

                if (m_RecordSlotVersions[recordSlot] != recordVersion)
                    return false;

                record = m_RecordSlots[recordSlot];
                return record != null;
            }

            private bool TryGetRecordFromHandle(
                ParticleSystemState state,
                out ParticleRenderRecord record)
            {
                record = null;
                if (state == null)
                    return false;

                VividParticleRendererHandle handle = state.rendererHandle;
                return handle.IsValid
                    && TryGetRecord(handle.RecordSlot, handle.RecordVersion, out record)
                    && ReferenceEquals(record.State, state);
            }

            private bool TryGetRecord(
                ParticleSystemState state,
                out ParticleRenderRecord record)
            {
                return TryGetRecordFromHandle(state, out record)
                    || TryFindRecordByState(state, out record);
            }

            private bool TryFindRecordByState(
                ParticleSystemState state,
                out ParticleRenderRecord record)
            {
                record = null;
                if (state == null)
                    return false;

                for (int slot = 0; slot < m_RecordSlots.Count; slot++)
                {
                    m_LastRecordSlotFallbackScanCount++;
                    ParticleRenderRecord candidate = m_RecordSlots[slot];
                    if (candidate != null && ReferenceEquals(candidate.State, state))
                    {
                        record = candidate;
                        return true;
                    }
                }

                return false;
            }

            private void RemoveRecord(ParticleSystemState state)
            {
                if (state == null || !TryGetRecord(state, out ParticleRenderRecord record))
                    return;

                DrainCullingResults();
                CompletePendingMeshVisibleCountGraph();
                RemoveRecordCore(record, cancelQueuedRemove: true);
            }

            private void RemoveRecordCore(
                ParticleRenderRecord record,
                bool cancelQueuedRemove)
            {
                if (record?.State == null)
                    return;

                if (cancelQueuedRemove)
                    CancelQueuedRemove(record.State);
                record.State.SetRendererUploadStats(false, 0, 0, 0, m_GPUBuffer.bufferIndex);
                record.State.ResetRendererCullingStats();
                AssignRendererHandle(record.State, VividParticleRendererHandle.Invalid);
                ReleaseRecordSlot(record);
                ReleaseRenderRecord(record);
                m_LayoutDirty = true;
            }

            private bool RebuildRendererLineGroupsFromEcsQuery()
            {
                m_LastEcsRendererLineGroupCount = 0;
                m_LastEcsRendererLineCount = 0;
                m_LastEcsRendererMatchedLineCount = 0;
                m_LastEcsRendererSkippedLineCount = 0;
                m_LastEcsRendererQueryCreatedCount = 0;
                m_LastEcsRendererQueryReusedCount = 0;
                m_LastEcsRendererQueryCacheBuildCount = 0;
                m_LastEcsRendererQueryCacheHitCount = 0;
                m_LastEcsRendererQuerySourceScanCount = 0;
                m_LastEcsRendererQueryCachedLineCount = 0;
                m_LastEcsRendererLineGroupCacheBuildCount = 0;
                m_LastEcsRendererLineGroupCacheHitCount = 0;
                m_LastEcsRendererLineGroupCacheSourceScanCount = 0;
                m_LastReusedLineGroupCount = 0;
                m_LastCreatedLineGroupCount = 0;

                VividParticleEcsBootstrap.RegisterTypes();
                VividEcsTypeIndex commonTypeIndex = VividEcsTypeManager.GetTypeIndex<VividParticleCommon>();
                VividEcsTypeIndex rendererSharedKeyTypeIndex =
                    VividEcsTypeManager.GetTypeIndex<VividParticleRendererSharedKey>();
                VividEcsTypeIndex rendererActiveTypeIndex =
                    VividEcsTypeManager.GetTypeIndex<VividParticleRendererActive>();
                if (!commonTypeIndex.IsValid
                    || !rendererSharedKeyTypeIndex.IsValid
                    || !rendererActiveTypeIndex.IsValid)
                {
                    return m_DrawBatches.Count > 0;
                }

                VividEcsQuery query = GetOrCreateEcsRendererLineQuery(
                    commonTypeIndex,
                    rendererActiveTypeIndex);
                int previousCacheBuildCount = query.cacheRebuildCount;
                int previousCacheHitCount = query.cacheHitCount;
                VividEcsArchetypeLineGroupCache lineGroupCache =
                    GetOrCreateEcsRendererLineGroupCache(query, rendererSharedKeyTypeIndex);
                int previousGroupCacheBuildCount = lineGroupCache.cacheRebuildCount;
                int previousGroupCacheHitCount = lineGroupCache.cacheHitCount;
                bool groupCacheRebuilt = lineGroupCache.Prepare();
                VividEcsArchetypeLineGroupNativeSharedAttachmentCache<
                    VividParticleRendererSharedKey,
                    VividParticleRendererHandle>
                    handleGroupCache = GetOrCreateEcsRendererHandleGroupCache(lineGroupCache);
                bool handleCacheRebuilt = handleGroupCache.Prepare(groupCacheRebuilt);
                m_LastEcsRendererQueryCacheBuildCount = query.cacheRebuildCount - previousCacheBuildCount;
                m_LastEcsRendererQueryCacheHitCount = query.cacheHitCount - previousCacheHitCount;
                m_LastEcsRendererQuerySourceScanCount = query.lastSourceScanCount;
                m_LastEcsRendererQueryCachedLineCount = query.cachedMatchingLineCount;
                m_LastEcsRendererLineGroupCacheBuildCount =
                    lineGroupCache.cacheRebuildCount - previousGroupCacheBuildCount;
                m_LastEcsRendererLineGroupCacheHitCount =
                    lineGroupCache.cacheHitCount - previousGroupCacheHitCount;
                m_LastEcsRendererLineGroupCacheSourceScanCount = lineGroupCache.lastSourceLineScanCount;
                m_LastEcsRendererLineGroupCount = lineGroupCache.groupCount;

                bool reuseDrawBatchMembership = !groupCacheRebuilt
                    && !handleCacheRebuilt
                    && m_DrawBatches.Count == lineGroupCache.groupCount;
                if (reuseDrawBatchMembership)
                {
                    for (int batchIndex = 0; batchIndex < m_DrawBatches.Count; batchIndex++)
                        m_LastEcsRendererLineCount += m_DrawBatches[batchIndex].RecordRefCount;
                    m_LastEcsRendererMatchedLineCount = m_LastEcsRendererLineCount;
                    m_LastReusedLineGroupCount = lineGroupCache.groupCount;
                    return false;
                }

                m_LastEcsRendererLineCount = handleGroupCache.attachmentCount;
                m_LastCreatedLineGroupCount = lineGroupCache.groupCount;
                return true;
            }

            private void BuildDrawBatchesFromEcsGroups()
            {
                NativeArray<VividEcsLineGroupSharedAttachmentRange<VividParticleRendererSharedKey>> groups =
                    m_EcsRendererHandleGroupCache?.groups ?? default;
                NativeArray<VividEcsLineGroupAttachment<VividParticleRendererHandle>> attachments =
                    m_EcsRendererHandleGroupCache?.attachments ?? default;
                if (!groups.IsCreated || !attachments.IsCreated)
                    return;

                EnsureNativeCullingLayout();
                m_EcsBatchRecordRefs.Clear();
                m_LastBatchSeedAttachmentLookupCount = 0;
                m_LastManagedBatchSeedFallbackCount = 0;

                for (int groupIndex = 0; groupIndex < groups.Length; groupIndex++)
                {
                    VividEcsLineGroupSharedAttachmentRange<VividParticleRendererSharedKey> group =
                        groups[groupIndex];
                    if (group.GroupIndex != groupIndex
                        || group.HasSharedComponent == 0
                        || group.Count == 0)
                    {
                        m_LastEcsRendererSkippedLineCount += group.Count;
                        continue;
                    }

                    VividParticleRendererSharedKey groupKey = group.SharedComponent;
                    if (groupKey.Equals(VividParticleRendererSharedKey.Invalid)
                        || group.Start < 0
                        || group.Start + group.Count > attachments.Length)
                    {
                        m_LastEcsRendererSkippedLineCount += group.Count;
                        continue;
                    }

                    ParticleDrawBatch batch = null;
                    int attachmentEnd = group.Start + group.Count;
                    for (int attachmentIndex = group.Start;
                         attachmentIndex < attachmentEnd;
                         attachmentIndex++)
                    {
                        VividEcsLineGroupAttachment<VividParticleRendererHandle> attachment =
                            attachments[attachmentIndex];
                        VividParticleRendererHandle rendererHandle = attachment.Value;
                        if (!rendererHandle.IsValid
                            || !TryGetNativeRendererRecord(
                                rendererHandle.RecordSlot,
                                rendererHandle.RecordVersion,
                                out ParticleRendererDynamicRecord dynamicRecord)
                            || !dynamicRecord.RendererSharedKey.Equals(groupKey))
                        {
                            m_LastEcsRendererSkippedLineCount++;
                            continue;
                        }

                        if (batch == null)
                        {
                            if (!TryResolveBatchSeed(
                                    attachment.LineId,
                                    rendererHandle,
                                    out ParticleRendererBatchSeed seed))
                            {
                                m_LastEcsRendererSkippedLineCount++;
                                continue;
                            }

                            batch = AcquireDrawBatch(seed, groupKey);
                            batch.RecordRefStart = m_EcsBatchRecordRefs.Length;
                        }

                        m_EcsBatchRecordRefs.Add(new ParticleRendererRecordRef
                        {
                            RecordSlot = rendererHandle.RecordSlot,
                            RecordVersion = rendererHandle.RecordVersion,
                        });
                        batch.RecordRefCount++;
                        m_LastEcsRendererMatchedLineCount++;
                    }

                    if (batch == null)
                        continue;

                    batch.BatchIndex = m_DrawBatches.Count;
                    m_DrawBatches.Add(batch);
                }
            }

            private bool TryResolveBatchSeed(
                int lineId,
                VividParticleRendererHandle rendererHandle,
                out ParticleRendererBatchSeed seed)
            {
                if (s_ParticleEcsWorld.TryGetLineAttachment(lineId, out seed))
                {
                    m_LastBatchSeedAttachmentLookupCount++;
                    return true;
                }

                m_LastManagedBatchSeedFallbackCount++;
                if (TryGetRecord(
                        rendererHandle.RecordSlot,
                        rendererHandle.RecordVersion,
                        out ParticleRenderRecord record)
                    && record.State != null
                    && record.State.PrepareRenderEntry(
                        forceUpload: false,
                        out ParticleRenderEntry entry))
                {
                    seed = new ParticleRendererBatchSeed(entry);
                    record.State.SetRendererBatchSeed(seed);
                    return true;
                }

                seed = default;
                return false;
            }

            private VividEcsQuery GetOrCreateEcsRendererLineQuery(
                VividEcsTypeIndex commonTypeIndex,
                VividEcsTypeIndex rendererActiveTypeIndex)
            {
                if (m_EcsRendererLineQuery == null
                    || m_EcsRendererLineQueryCommonTypeIndex != commonTypeIndex
                    || m_EcsRendererLineQueryActiveTypeIndex != rendererActiveTypeIndex)
                {
                    m_EcsRendererLineQuery = s_ParticleEcsWorld.CreateQuery()
                        .WithAll(commonTypeIndex, rendererActiveTypeIndex);
                    m_EcsRendererLineQueryCommonTypeIndex = commonTypeIndex;
                    m_EcsRendererLineQueryActiveTypeIndex = rendererActiveTypeIndex;
                    m_LastEcsRendererQueryCreatedCount++;
                    return m_EcsRendererLineQuery;
                }

                m_LastEcsRendererQueryReusedCount++;
                return m_EcsRendererLineQuery;
            }

            private void ClearDrawBatches()
            {
                for (int batchIndex = 0; batchIndex < m_DrawBatches.Count; batchIndex++)
                    ReleaseDrawBatch(m_DrawBatches[batchIndex]);

                m_DrawBatches.Clear();
            }

            private void DisposeAllDrawBatches()
            {
                for (int batchIndex = 0; batchIndex < m_DrawBatches.Count; batchIndex++)
                    DisposeDrawBatch(m_DrawBatches[batchIndex]);

                m_DrawBatches.Clear();

                while (m_DrawBatchPool.Count > 0)
                    DisposeDrawBatch(m_DrawBatchPool.Pop());
            }

            private void ReleaseDrawBatch(ParticleDrawBatch batch)
            {
                if (batch == null)
                    return;

                ResetDrawBatchForPool(batch);
                m_DrawBatchPool.Push(batch);
            }

            private void ResetDrawBatchForPool(ParticleDrawBatch batch)
            {
                if (batch == null)
                    return;

                for (int recordIndex = 0; recordIndex < batch.RecordRefCount; recordIndex++)
                {
                    ParticleRendererRecordRef recordRef =
                        m_EcsBatchRecordRefs[batch.RecordRefStart + recordIndex];
                    if (TryGetRecord(
                            recordRef.RecordSlot,
                            recordRef.RecordVersion,
                            out ParticleRenderRecord record)
                        && record.Batch == batch)
                    {
                        record.Batch = null;
                    }
                }

                batch.RecordRefStart = -1;
                batch.RecordRefCount = 0;
                batch.Key = default;
                batch.Material = null;
                batch.Mesh = null;
                batch.Meshes = Array.Empty<Mesh>();
                batch.MeshCount = 0;
                batch.BatchId = BatchID.Null;
                batch.MeshId = BatchMeshID.Null;
                batch.MaterialId = default;
                batch.ShadowCastingMode = ShadowCastingMode.Off;
                batch.MotionMode = MotionVectorGenerationMode.ForceNoMotion;
                batch.ReceiveShadows = false;
                batch.StaticShadowCaster = false;
                batch.SortingPriority = 0;
                batch.BatchLayer = 0;
                batch.UsesPageBillboard = false;
                batch.RequiresSortingPositions = false;
                batch.GpuLayout = default;
                if (batch.GpuBufferInfos.IsCreated)
                    batch.GpuBufferInfos.Clear();
                batch.SharedDataBufferInfo = default;
                batch.SpanSharedDataBufferInfo = default;
                batch.UploadColumnLayout = default;
                batch.HasSharedDataBufferInfo = false;
                batch.HasSpanSharedDataBufferInfo = false;
                batch.CullingMeshIdOffset = -1;
                batch.BatchIndex = -1;
                batch.Capacity = 0;
                batch.SharpCapacity = 0;
                batch.SpanCapacity = 0;
                batch.DataOffset = 0;
            }

            private static void DisposeDrawBatch(ParticleDrawBatch batch)
            {
                if (batch == null)
                    return;

                if (batch.GpuBufferInfos.IsCreated)
                    batch.GpuBufferInfos.Dispose();

            }

            public void Commit()
            {
                try
                {
                    using (s_CommitMarker.Auto())
                    {
                        if (m_LayoutDirty)
                        {
                            CompletePendingBoundsUpdates();
                            RebuildBatches();
                        }

                        ScheduleManagerJobGraph();
                        RebuildNativeCullingLayout();
                    }
                }
                finally
                {
                    m_ParticleDataDependency = default;
                    m_HasParticleDataDependency = false;
                }
            }

            private void ScheduleManagerJobGraph()
            {
                using (s_ManagerJobGraphScheduleMarker.Auto())
                {
                    ScheduleRenderUploadGraph();
                    if (m_HasCollectedBoundsForManagerGraph)
                        ScheduleCollectedBoundsFromNativeRecords();
                    else if (!m_HasPendingBounds)
                        ScheduleBoundsUpdatesFromRecords();
                    m_HasCollectedBoundsForManagerGraph = false;
                    ScheduleMeshVisibleCountGraph();
                }
            }

            private void BeginBoundsCollection()
            {
                CompletePendingRendererRecordReaders();
                EnsureNativeBoundsLayout();
                m_BoundsWorkBuildInputs.Clear();
                m_BoundsPageWorks.Clear();
                m_BoundsRecordWorks.Clear();
                m_BoundsRequiredPageCapacity = m_CullingPageBoundsCount;
                m_BoundsRequiredPageWorkCount = 0;
            }

            private void ScheduleBoundsUpdatesFromRecords()
            {
                BeginBoundsCollection();
                m_LastFallbackBoundsRecordScanCount = m_RendererRecordRefs.IsCreated
                    ? m_RendererRecordRefs.Length
                    : 0;

                using (s_BoundsCollectMarker.Auto())
                {
                    if (m_RendererRecordRefs.IsCreated)
                    {
                        for (int recordIndex = 0; recordIndex < m_RendererRecordRefs.Length; recordIndex++)
                        {
                            ParticleRendererRecordRef recordRef = m_RendererRecordRefs[recordIndex];
                            if (TryGetRecord(
                                    recordRef.RecordSlot,
                                    recordRef.RecordVersion,
                                    out ParticleRenderRecord record)
                                && TryGetNativeRendererRecord(
                                    recordRef.RecordSlot,
                                    recordRef.RecordVersion,
                                    out ParticleRendererDynamicRecord dynamicRecord))
                            {
                                CollectBoundsState(recordRef.RecordSlot, dynamicRecord);
                            }
                        }
                    }
                }

                ScheduleCollectedBounds();
            }

            private void CollectBoundsState(ParticleSystemState state)
            {
                if (state == null
                    || !TryGetRecord(state, out ParticleRenderRecord record)
                    || !TryGetNativeRendererRecord(
                        record.RecordSlot,
                        record.RecordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord))
                {
                    return;
                }

                state.RefreshRendererDynamicBoundsData(ref dynamicRecord);
                m_NativeRendererRecords[record.RecordSlot] = dynamicRecord;

                CollectBoundsState(record.RecordSlot, dynamicRecord);
            }

            private void CollectBoundsState(
                int recordSlot,
                ParticleRendererDynamicRecord dynamicRecord)
            {
                if (recordSlot < 0 || dynamicRecord.IsRenderable == 0)
                    return;

                int count = Mathf.Clamp(
                    dynamicRecord.ActiveCount,
                    0,
                    Mathf.Max(0, dynamicRecord.StorageCapacity));
                if (dynamicRecord.HasCachedWorldBounds != 0
                    && dynamicRecord.CompletedBoundsVersion == dynamicRecord.BoundsVersion
                    && dynamicRecord.CachedBoundsActiveCount == count)
                {
                    return;
                }

                ParticleBoundsSource source = dynamicRecord.BoundsSource;
                if (count <= 0 || source.Positions == null)
                {
                    dynamicRecord.CachedWorldBounds = default;
                    dynamicRecord.CachedBoundsActiveCount = count;
                    dynamicRecord.HasCachedWorldBounds = 1;
                    dynamicRecord.CompletedBoundsVersion = dynamicRecord.BoundsVersion;
                    m_NativeRendererRecords[recordSlot] = dynamicRecord;
                    return;
                }

                int pageCount = Mathf.Max(1, GetCullingRecordCount(count));
                int pageStart;
                if (dynamicRecord.CullingPageBoundsOffset >= 0
                    && dynamicRecord.CullingPageBoundsCapacity >= pageCount)
                {
                    pageStart = dynamicRecord.CullingPageBoundsOffset;
                }
                else
                {
                    pageStart = m_BoundsRequiredPageCapacity;
                }

                int workStart = m_BoundsRequiredPageWorkCount;
                m_BoundsRequiredPageCapacity = Mathf.Max(m_BoundsRequiredPageCapacity, pageStart + pageCount);
                m_BoundsRequiredPageWorkCount += pageCount;
                m_BoundsWorkBuildInputs.Add(new ParticleBoundsWorkBuildInput
                {
                    RecordSlot = recordSlot,
                    RecordVersion = dynamicRecord.RecordVersion,
                    BoundsVersion = dynamicRecord.BoundsVersion,
                    EcsLineId = dynamicRecord.EcsLineId,
                    Source = source,
                    WorkStart = workStart,
                    PageStart = pageStart,
                    PageCount = pageCount,
                    ActiveCount = count,
                    UsesPageBillboard = UsesPageBillboardRenderMode(
                        (VividParticleRenderMode)dynamicRecord.RenderMode) ? 1 : 0,
                });
            }

            private void ScheduleCollectedBoundsFromNativeRecords()
            {
                int recordRefCount = m_RendererRecordRefs.IsCreated
                    ? m_RendererRecordRefs.Length
                    : 0;
                if (recordRefCount <= 0 || !m_NativeRendererRecords.IsCreated)
                {
                    m_LastBoundsPageWorkCount = 0;
                    m_LastBoundsRecordWorkCount = 0;
                    return;
                }

                int pageCapacity = Mathf.Max(0, m_CullingPageBoundsCount);
                if (m_BoundsPageWorks.Capacity < pageCapacity)
                    m_BoundsPageWorks.Capacity = pageCapacity;
                m_BoundsPageWorks.Clear();
                m_BoundsRecordWorks.ResizeUninitialized(recordRefCount);
                EnsureBoundsResultCapacity(pageCapacity, recordRefCount);
                if (!m_BoundsNativeCollectResult.IsCreated)
                {
                    m_BoundsNativeCollectResult = new NativeArray<int>(
                        2,
                        Allocator.Persistent,
                        NativeArrayOptions.ClearMemory);
                }

                m_BoundsNativeCollectResult[0] = 0;
                m_BoundsNativeCollectResult[1] = 0;
                m_LastBoundsPageWorkCount = 0;
                m_LastBoundsRecordWorkCount = 0;

                using (s_BoundsScheduleMarker.Auto())
                {
                    var collectJob = new ParticleBoundsNativeCollectJob
                    {
                        RecordRefs = m_RendererRecordRefs.AsArray(),
                        RendererRecords = m_NativeRendererRecords.AsArray(),
                        PageWorks = m_BoundsPageWorks,
                        RecordWorks = m_BoundsRecordWorks.AsArray(),
                        Result = m_BoundsNativeCollectResult,
                    };
                    JobHandle collectHandle = collectJob.Schedule();
                    m_PendingBoundsCollectHandle = collectHandle;
                    JobHandle pageDependency = collectHandle;
                    if (m_HasPendingCullingRecordBuild)
                    {
                        pageDependency = JobHandle.CombineDependencies(
                            pageDependency,
                            m_PendingCullingRecordBuildHandle);
                    }
                    if (m_HasParticleDataDependency)
                    {
                        pageDependency = JobHandle.CombineDependencies(
                            pageDependency,
                            m_ParticleDataDependency);
                    }

                    var pageJob = new ParticleBoundsBatchPageDeferredJob
                    {
                        Works = m_BoundsPageWorks.AsDeferredJobArray(),
                        PageBounds = m_BoundsPageResults,
                    };
                    JobHandle pageHandle = pageJob.Schedule(
                        m_BoundsPageWorks,
                        innerloopBatchCount: 1,
                        dependsOn: pageDependency);
                    var reduceJob = new ParticleBoundsBatchReduceJob
                    {
                        Works = m_BoundsRecordWorks.AsArray(),
                        PageBounds = m_BoundsPageResults,
                        RecordResults = m_BoundsRecordResults,
                    };
                    m_PendingBoundsHandle = reduceJob.Schedule(
                        recordRefCount,
                        innerloopBatchCount: 1,
                        dependsOn: pageHandle);
                    m_PendingBoundsResultCount = recordRefCount;
                    m_PendingBoundsUsesNativeCollect = true;
                    m_HasPendingBounds = true;
                    JobHandle.ScheduleBatchedJobs();
                }
            }

            private void ScheduleCollectedBounds()
            {
                int recordWorkCount = m_BoundsWorkBuildInputs.IsCreated
                    ? m_BoundsWorkBuildInputs.Length
                    : 0;
                if (m_BoundsRequiredPageWorkCount <= 0 || recordWorkCount <= 0)
                {
                    m_LastBoundsPageWorkCount = 0;
                    m_LastBoundsRecordWorkCount = 0;
                    return;
                }

                m_BoundsPageWorks.ResizeUninitialized(m_BoundsRequiredPageWorkCount);
                m_BoundsRecordWorks.ResizeUninitialized(recordWorkCount);
                EnsureBoundsResultCapacity(m_BoundsRequiredPageCapacity, recordWorkCount);
                m_LastBoundsPageWorkCount = m_BoundsRequiredPageWorkCount;
                m_LastBoundsRecordWorkCount = recordWorkCount;

                using (s_BoundsScheduleMarker.Auto())
                {
                    var buildJob = new ParticleBoundsWorkBuildJob
                    {
                        Inputs = m_BoundsWorkBuildInputs.AsArray(),
                        PageWorks = m_BoundsPageWorks.AsArray(),
                        RecordWorks = m_BoundsRecordWorks.AsArray(),
                    };
                    JobHandle buildHandle = buildJob.Schedule(
                        recordWorkCount,
                        innerloopBatchCount: 16);
                    m_PendingBoundsHandle = buildHandle;
                    m_PendingBoundsResultCount = 0;
                    m_HasPendingBounds = true;
                    var pageJob = new ParticleBoundsBatchPageJob
                    {
                        Works = m_BoundsPageWorks.AsArray(),
                        PageBounds = m_BoundsPageResults,
                    };
                    JobHandle pageDependency = buildHandle;
                    if (m_HasPendingCullingRecordBuild)
                    {
                        pageDependency = JobHandle.CombineDependencies(
                            pageDependency,
                            m_PendingCullingRecordBuildHandle);
                    }
                    if (m_HasParticleDataDependency)
                    {
                        pageDependency = JobHandle.CombineDependencies(
                            pageDependency,
                            m_ParticleDataDependency);
                    }
                    JobHandle pageHandle = pageJob.Schedule(
                        m_BoundsRequiredPageWorkCount,
                        innerloopBatchCount: 1,
                        dependsOn: pageDependency);
                    m_PendingBoundsHandle = pageHandle;

                    var reduceJob = new ParticleBoundsBatchReduceJob
                    {
                        Works = m_BoundsRecordWorks.AsArray(),
                        PageBounds = m_BoundsPageResults,
                        RecordResults = m_BoundsRecordResults,
                    };

                    m_PendingBoundsHandle = reduceJob.Schedule(
                        recordWorkCount,
                        innerloopBatchCount: 1,
                        dependsOn: pageHandle);
                    m_PendingBoundsResultCount = recordWorkCount;
                    JobHandle.ScheduleBatchedJobs();
                }
            }

            public void CompletePendingBoundsUpdates()
            {
                if (!m_HasPendingBounds)
                    return;

                using (s_BoundsCompleteMarker.Auto())
                {
                    m_PendingBoundsHandle.Complete();
                    m_PendingBoundsHandle = default;
                    m_PendingBoundsCollectHandle = default;
                    m_HasPendingBounds = false;

                    if (m_PendingBoundsUsesNativeCollect
                        && m_BoundsNativeCollectResult.IsCreated)
                    {
                        m_LastBoundsPageWorkCount = m_BoundsNativeCollectResult[0];
                        m_LastBoundsRecordWorkCount = m_BoundsNativeCollectResult[1];
                    }
                    m_PendingBoundsUsesNativeCollect = false;

                    // The culling layout collect job reads the native renderer records while
                    // the record build job consumes the bounds results. Keep the bounds apply
                    // on the main thread until both readers have left those arrays.
                    CompletePendingCullingRecordBuild();

                    int resultCount = Mathf.Min(
                        m_PendingBoundsResultCount,
                        m_BoundsRecordResults.IsCreated ? m_BoundsRecordResults.Length : 0);
                    for (int recordIndex = 0; recordIndex < resultCount; recordIndex++)
                    {
                        ParticleBoundsRecordResult result = m_BoundsRecordResults[recordIndex];
                        if (!TryGetNativeRendererRecord(
                                result.RecordSlot,
                                result.RecordVersion,
                                out ParticleRendererDynamicRecord dynamicRecord)
                            || dynamicRecord.BoundsVersion != result.BoundsVersion)
                        {
                            continue;
                        }

                        dynamicRecord.CachedWorldBounds = result.WorldBounds;
                        dynamicRecord.CachedBoundsActiveCount = result.ActiveCount;
                        dynamicRecord.HasCachedWorldBounds = 1;
                        dynamicRecord.CompletedBoundsVersion = result.BoundsVersion;
                        m_NativeRendererRecords[result.RecordSlot] = dynamicRecord;
                    }

                    m_BoundsPageWorks.Clear();
                    m_BoundsRecordWorks.Clear();
                    m_BoundsWorkBuildInputs.Clear();
                    m_BoundsRequiredPageCapacity = m_CullingPageBoundsCount;
                    m_BoundsRequiredPageWorkCount = 0;
                    m_PendingBoundsResultCount = 0;
                }
            }

            private unsafe void RebuildNativeCullingLayout()
            {
                using (s_RebuildCullingLayoutMarker.Auto())
                {
                    DrainCullingResults();
                    EnsureNativeCullingLayout();
                    m_NativeCullingRecords.Clear();
                    m_NativeCullingRecordLength = 0;
                    m_NativeDrawCommandInputs.Clear();
                    m_NativeDrawRangeInputs.Clear();
                    m_NativeLightDrawCommandInputs.Clear();
                    m_NativeLightDrawRangeInputs.Clear();
                    m_NativePickingDrawCommandInputs.Clear();
                    m_NativePickingDrawRangeInputs.Clear();
                    m_NativeSelectionDrawCommandInputs.Clear();
                    m_NativeSelectionDrawRangeInputs.Clear();
                    m_CullingRecordBuildWorks.Clear();
                    m_PickingDrawBuildWorks.Clear();
                    m_BatchDrawBuildWorks.Clear();
                    m_PickingDrawBuildResult[0] = default;
                    m_BatchDrawBuildResult[0] = default;
                    m_PickingDrawBuildCommandCapacity = 0;
                    m_BatchDrawBuildCommandCapacity = 0;
                    m_NativeVisibleInstanceCapacity = 0;
                    m_NativeSortingPositionCapacity = 0;
                    m_NativeLightVisibleInstanceCapacity = 0;
                    m_NativePickingVisibleInstanceCapacity = 0;
                    m_NativeSelectionVisibleInstanceCapacity = 0;
                    m_AnyShadowCastingBatch = false;
                    m_AnySelectedRecord = false;
                    m_NativeDrawCommandLayerMask = 0u;
                    m_NativeLightDrawCommandLayerMask = 0u;
                    m_NativePickingDrawCommandLayerMask = 0u;
                    m_NativeSelectionDrawCommandLayerMask = 0u;
                    m_NativeDrawCommandSceneCullingMask = 0UL;
                    m_NativeLightDrawCommandSceneCullingMask = 0UL;
                    m_NativePickingDrawCommandSceneCullingMask = 0UL;
                    m_NativeSelectionDrawCommandSceneCullingMask = 0UL;
                    m_LastCullingSingleMeshCacheRecordCount = 0;
                    m_LastCullingMultiMeshCacheRecordCount = 0;
                    m_LastCullingMeshFallbackRecordCount = 0;
                    m_LastCullingRecordVisibleCacheEntryCount = 0;
                    m_LastCullingBatchVisibleCacheEntryCount = 0;
                    m_LastCullingRecordBuildWorkCount = 0;
                    m_LastVisibleInstanceCapacityCacheEntryCount = 0;
                    m_LastPickingDrawBuildWorkCount = 0;
                    m_LastBatchDrawBuildWorkCount = 0;
                    m_LastCullingCollectScheduledRecordCount = 0;
                    m_LastCullingCollectValidRecordCount = 0;

                    JobHandle cullingCollectHandle;
                    NativeArray<ParticlePickingDrawBuildWork> pickingDrawBuildWorks;
                    NativeArray<ParticleBatchDrawBuildWork> batchDrawBuildWorks;
                    using (s_CullingLayoutCollectMarker.Auto())
                    {
                        JobHandle collectDependency = m_HasPendingMeshVisibleCount
                            ? m_PendingMeshVisibleCountHandle
                            : default;
                        if (m_PendingBoundsUsesNativeCollect)
                        {
                            collectDependency = JobHandle.CombineDependencies(
                                collectDependency,
                                m_PendingBoundsCollectHandle);
                        }

                        cullingCollectHandle = CollectCullingRecordsAndMeshCountWorks(
                            collectDependency,
                            m_MeshVisibleRendererRecordRefsView,
                            m_MeshVisibleRendererRecordsView,
                            m_MeshVisibleDrawBatchesView,
                            m_MeshVisibleRecordCountRefsView,
                            out pickingDrawBuildWorks,
                            out batchDrawBuildWorks);
                    }

                    using (s_CullingLayoutDrawCommandsMarker.Auto())
                    {
                        BuildDrawCommandsFromCullingRecords(
                            cullingCollectHandle,
                            pickingDrawBuildWorks,
                            batchDrawBuildWorks);
                    }

                    using (s_CullingLayoutCacheMarker.Auto())
                    {
                        m_LastCullingMultiMeshCacheRecordCount =
                            m_LastMeshVisibleCountWorkCount;
                    }
                }
            }

            private VividEcsArchetypeLineGroupCache GetOrCreateEcsRendererLineGroupCache(
                VividEcsQuery query,
                VividEcsTypeIndex rendererSharedKeyTypeIndex)
            {
                if (m_EcsRendererLineGroupCache == null
                    || !m_EcsRendererLineGroupCache.Matches(query, rendererSharedKeyTypeIndex))
                {
                    m_EcsRendererLineGroupCache = new VividEcsArchetypeLineGroupCache(
                        query,
                        rendererSharedKeyTypeIndex);
                }

                return m_EcsRendererLineGroupCache;
            }

            private VividEcsArchetypeLineGroupNativeSharedAttachmentCache<
                VividParticleRendererSharedKey,
                VividParticleRendererHandle>
                GetOrCreateEcsRendererHandleGroupCache(
                    VividEcsArchetypeLineGroupCache lineGroupCache)
            {
                if (m_EcsRendererHandleGroupCache == null
                    || !m_EcsRendererHandleGroupCache.Matches(
                        s_ParticleEcsWorld,
                        lineGroupCache))
                {
                    m_EcsRendererHandleGroupCache?.Dispose();
                    m_EcsRendererHandleGroupCache =
                        new VividEcsArchetypeLineGroupNativeSharedAttachmentCache<
                            VividParticleRendererSharedKey,
                            VividParticleRendererHandle>(
                            s_ParticleEcsWorld,
                            lineGroupCache);
                }

                return m_EcsRendererHandleGroupCache;
            }

            private void RebuildCullingBatchMeshIds()
            {
                m_CullingBatchMeshIds.Clear();
                for (int batchIndex = 0; batchIndex < m_DrawBatches.Count; batchIndex++)
                {
                    ParticleDrawBatch batch = m_DrawBatches[batchIndex];
                    batch.CullingMeshIdOffset = m_CullingBatchMeshIds.Length;
                    int meshCommandCount = GetBatchDrawMeshCommandCount(batch);
                    for (int meshCommandIndex = 0; meshCommandIndex < meshCommandCount; meshCommandIndex++)
                    {
                        int meshIndexFilter = ResolveMeshIndexFilter(batch, meshCommandIndex);
                        m_CullingBatchMeshIds.Add(GetBatchMeshId(batch, meshIndexFilter));
                    }
                }
            }

            private unsafe JobHandle CollectCullingRecordsAndMeshCountWorks(
                JobHandle dependency,
                NativeArray<ParticleRendererRecordRef> rendererRecordRefs,
                NativeArray<ParticleRendererDynamicRecord> rendererRecords,
                NativeArray<ParticleNativeDrawBatchRecord> drawBatches,
                NativeArray<ParticleMeshVisibleRecordCountRef> meshVisibleRecordCountRefs,
                out NativeArray<ParticlePickingDrawBuildWork> pickingDrawBuildWorks,
                out NativeArray<ParticleBatchDrawBuildWork> batchDrawBuildWorks)
            {
                int rendererRecordRefCount = rendererRecordRefs.IsCreated
                    ? rendererRecordRefs.Length
                    : 0;
                m_LastCullingCollectScheduledRecordCount = rendererRecordRefCount;
                m_CullingRecordBuildWorks.ResizeUninitialized(rendererRecordRefCount);
                m_PickingDrawBuildWorks.ResizeUninitialized(rendererRecordRefCount);
                int drawBatchCount = drawBatches.IsCreated
                    ? drawBatches.Length
                    : 0;
                m_BatchDrawBuildWorks.ResizeUninitialized(drawBatchCount);
                NativeArray<ParticleCullingRecordBuildWork> cullingRecordBuildWorks =
                    m_CullingRecordBuildWorks.AsArray();
                pickingDrawBuildWorks = m_PickingDrawBuildWorks.AsArray();
                batchDrawBuildWorks = m_BatchDrawBuildWorks.AsArray();
                m_CullingLayoutCollectResult[0] = default;
                if (rendererRecordRefCount <= 0 && drawBatchCount <= 0)
                    return default;

                JobHandle collectHandle;
                using (s_CullingLayoutCollectScheduleMarker.Auto())
                {
                    collectHandle = new ParticleCullingLayoutCollectJob
                    {
                        RecordRefs = rendererRecordRefs,
                        RendererRecords = rendererRecords,
                        DrawBatches = drawBatches,
                        MeshVisibleRecordCountRefs = meshVisibleRecordCountRefs,
                        CullingWorks = cullingRecordBuildWorks,
                        PickingWorks = pickingDrawBuildWorks,
                        BatchWorks = batchDrawBuildWorks,
                        Result = m_CullingLayoutCollectResult,
                    }.Schedule(dependency);
                    JobHandle.ScheduleBatchedJobs();
                }

                int cullingRecordCapacity = Mathf.Max(0, m_CullingPageBoundsCount);
                m_NativeCullingRecords.ResizeUninitialized(cullingRecordCapacity);
                m_NativeCullingRecordLength = 0;
                if (rendererRecordRefCount > 0 && cullingRecordCapacity > 0)
                {
                    using (s_CullingLayoutRecordBuildScheduleMarker.Auto())
                    {
                        JobHandle recordBuildDependency = collectHandle;
                        if (m_HasPendingBounds)
                        {
                            recordBuildDependency = JobHandle.CombineDependencies(
                                recordBuildDependency,
                                m_PendingBoundsHandle);
                        }

                        m_PendingCullingRecordBuildHandle = new ParticleCullingRecordBuildJob
                        {
                            Works = cullingRecordBuildWorks,
                            PageBounds = m_BoundsPageResults,
                            Records = m_NativeCullingRecords.AsArray(),
                        }.Schedule(
                            rendererRecordRefCount,
                            innerloopBatchCount: 1,
                            recordBuildDependency);
                        m_HasPendingCullingRecordBuild = true;
                        JobHandle.ScheduleBatchedJobs();
                    }
                }

                return collectHandle;
            }

            internal static unsafe bool TryCreateCullingRecordBuildWork(
                ParticleRendererDynamicRecord dynamicRecord,
                int outputOffset,
                bool usesPageBillboard,
                out ParticleCullingRecordBuildWork work)
            {
                work = default;
                int count = Mathf.Clamp(
                    dynamicRecord.ActiveCount,
                    0,
                    Mathf.Max(0, dynamicRecord.StorageCapacity));
                int pageCount = Mathf.Min(
                    GetCullingRecordCount(count),
                    Mathf.Max(0, dynamicRecord.CullingPageBoundsCapacity));
                if (dynamicRecord.IsRenderable == 0
                    || count <= 0
                    || dynamicRecord.CullingPageBoundsOffset < 0
                    || pageCount <= 0)
                {
                    return false;
                }

                work = new ParticleCullingRecordBuildWork
                {
                    PageBoundsOffset = dynamicRecord.CullingPageBoundsOffset,
                    OutputOffset = Mathf.Max(0, outputOffset),
                    PageCount = pageCount,
                    BatchBaseIndex = Mathf.Max(0, dynamicRecord.BatchBaseIndex),
                    SpanBaseIndex = Mathf.Max(0, dynamicRecord.SpanBaseIndex),
                    ActiveCount = count,
                    UsesPageBillboard = usesPageBillboard ? 1 : 0,
                    IsEditorSelected = dynamicRecord.IsEditorSelected,
                    SceneCullingMask = ResolveParticleSceneCullingMask(dynamicRecord.SceneCullingMask),
                    MeshIndices = dynamicRecord.MeshIndices,
                    Positions = usesPageBillboard ? null : dynamicRecord.Positions,
                    PositionCapacity = usesPageBillboard ? 0 : dynamicRecord.StorageCapacity,
                    LocalToWorld = dynamicRecord.LocalToWorld,
                    SimulationSpace = dynamicRecord.SimulationSpace,
                    FallbackBoundsCenter = dynamicRecord.LocalToWorld.c3.xyz,
                };
                return true;
            }

            internal static unsafe bool TryCreateMeshVisibleCountWork(
                ParticleRendererDynamicRecord dynamicRecord,
                VividParticleRenderMode renderMode,
                int meshCount,
                int outputOffset,
                out ParticleMeshVisibleCountWork work)
            {
                work = default;
                int count = Mathf.Clamp(
                    dynamicRecord.ActiveCount,
                    0,
                    Mathf.Max(0, dynamicRecord.StorageCapacity));
                if (dynamicRecord.IsRenderable == 0
                    || renderMode != VividParticleRenderMode.Mesh
                    || meshCount <= 1
                    || count <= 0)
                {
                    return false;
                }

                work = new ParticleMeshVisibleCountWork
                {
                    IsValid = 1,
                    MeshIndices = dynamicRecord.MeshIndices,
                    ActiveCount = count,
                    MeshCount = Mathf.Max(1, meshCount),
                    OutputOffset = Mathf.Max(0, outputOffset),
                };
                return true;
            }

            internal static int ResetBatchCullingCache(
                ref ParticleNativeDrawBatchRecord nativeBatch,
                int meshCommandCount)
            {
                if (nativeBatch.IsValid == 0)
                    return 0;

                nativeBatch.CullingRecordStart = -1;
                nativeBatch.CullingRecordCount = 0;
                nativeBatch.SingleMeshVisibleCapacity = 0;
                return meshCommandCount <= 1 ? 1 : 0;
            }

            internal static void AddBatchCullingRecordRange(
                ref ParticleNativeDrawBatchRecord nativeBatch,
                int recordStart,
                int recordCount)
            {
                if (nativeBatch.IsValid == 0 || recordCount <= 0)
                    return;

                if (nativeBatch.CullingRecordStart < 0)
                {
                    nativeBatch.CullingRecordStart = recordStart;
                    nativeBatch.CullingRecordCount = recordCount;
                    return;
                }

                int currentEnd = nativeBatch.CullingRecordStart + nativeBatch.CullingRecordCount;
                int nextEnd = recordStart + recordCount;
                int mergedStart = Mathf.Min(nativeBatch.CullingRecordStart, recordStart);
                int mergedEnd = Mathf.Max(currentEnd, nextEnd);
                nativeBatch.CullingRecordStart = mergedStart;
                nativeBatch.CullingRecordCount = Mathf.Max(0, mergedEnd - mergedStart);
            }

            private void ScheduleMeshVisibleCountGraph()
            {
                CompletePendingMeshVisibleCountGraph();
                EnsureNativeCullingLayout();
                int rendererRecordRefCount = m_RendererRecordRefs.IsCreated
                    ? m_RendererRecordRefs.Length
                    : 0;
                int drawBatchCount = m_NativeDrawBatchRecords.IsCreated
                    ? m_NativeDrawBatchRecords.Length
                    : 0;
                m_MeshVisibleCountWorks.ResizeUninitialized(rendererRecordRefCount);
                m_MeshVisibleRecordCountRefs.ResizeUninitialized(rendererRecordRefCount);
                m_MeshVisibleBatchReduceWorks.ResizeUninitialized(drawBatchCount);
                m_MeshVisibleCountLength = 0;
                m_MeshBatchVisibleCountLength = 0;
                m_LastMeshVisibleCountWorkCount = 0;
                m_LastMeshVisibleCountInlineWorkCount = 0;
                m_LastMeshVisibleCountScheduledWorkCount = 0;
                m_LastMeshVisibleBatchReduceWorkCount = 0;
                m_MeshVisibleCollectResult[0] = default;
                m_MeshVisibleRendererRecordRefsView = m_RendererRecordRefs.AsArray();
                m_MeshVisibleRendererRecordsView = m_NativeRendererRecords.IsCreated
                    ? m_NativeRendererRecords.AsArray()
                    : default;
                m_MeshVisibleDrawBatchesView = m_NativeDrawBatchRecords.IsCreated
                    ? m_NativeDrawBatchRecords.AsArray()
                    : default;
                m_MeshVisibleRecordCountRefsView = m_MeshVisibleRecordCountRefs.AsArray();
                if (rendererRecordRefCount <= 0 && drawBatchCount <= 0)
                    return;

                EnsureMeshVisibleCountCapacity(
                    Mathf.Max(1, m_MaxMeshVisibleCountOutputCapacity));
                EnsureMeshBatchVisibleCountCapacity(
                    Mathf.Max(1, m_MaxMeshBatchVisibleCountOutputCapacity));
                NativeArray<ParticleMeshVisibleCountWork> countWorks =
                    m_MeshVisibleCountWorks.AsArray();
                NativeArray<ParticleMeshVisibleRecordCountRef> recordCountRefs =
                    m_MeshVisibleRecordCountRefs.AsArray();
                NativeArray<ParticleMeshVisibleBatchReduceWork> reduceWorks =
                    m_MeshVisibleBatchReduceWorks.AsArray();
                var collectJob = new ParticleMeshVisibleCollectJob
                {
                    RecordRefs = m_MeshVisibleRendererRecordRefsView,
                    RendererRecords = m_MeshVisibleRendererRecordsView,
                    DrawBatches = m_MeshVisibleDrawBatchesView,
                    CountWorks = countWorks,
                    RecordCountRefs = recordCountRefs,
                    ReduceWorks = reduceWorks,
                    Result = m_MeshVisibleCollectResult,
                };
                var countJob = new ParticleMeshVisibleCountJob
                {
                    Works = countWorks,
                    MeshVisibleCounts = m_MeshVisibleCounts,
                };
                var reduceJob = new ParticleMeshVisibleBatchReduceJob
                {
                    Works = reduceWorks,
                    RecordRefs = recordCountRefs,
                    RecordCounts = m_MeshVisibleCounts,
                    BatchCounts = m_MeshBatchVisibleCounts,
                };

                if (ShouldRunMeshVisibleCountInline(rendererRecordRefCount))
                {
                    using (s_MeshVisibleCollectMarker.Auto())
                    {
                        collectJob.Run();
                    }

                    for (int workIndex = 0; workIndex < rendererRecordRefCount; workIndex++)
                        countJob.Execute(workIndex);
                    for (int workIndex = 0; workIndex < drawBatchCount; workIndex++)
                        reduceJob.Execute(workIndex);
                    ApplyMeshVisibleCollectResult(scheduledPath: false);
                    return;
                }

                using (s_MeshVisibleScheduleMarker.Auto())
                {
                    JobHandle collectHandle = collectJob.Schedule();
                    JobHandle countHandle = countJob.Schedule(
                        rendererRecordRefCount,
                        innerloopBatchCount: 1,
                        collectHandle);
                    m_PendingMeshVisibleCountHandle = reduceJob.Schedule(
                        drawBatchCount,
                        innerloopBatchCount: 1,
                        countHandle);
                    m_HasPendingMeshVisibleCount = true;
                    m_PendingMeshVisibleUsesScheduledPath = true;
                    JobHandle.ScheduleBatchedJobs();
                }
            }

            private void ApplyMeshVisibleCollectResult(bool scheduledPath)
            {
                ParticleMeshVisibleCollectResult result = m_MeshVisibleCollectResult[0];
                m_MeshVisibleCountLength = result.CountOutputLength;
                m_MeshBatchVisibleCountLength = result.BatchOutputLength;
                m_LastMeshVisibleCountWorkCount = result.ValidCountWorkCount;
                m_LastMeshVisibleBatchReduceWorkCount = result.ValidReduceWorkCount;
                m_LastMeshVisibleCountInlineWorkCount = scheduledPath
                    ? 0
                    : result.ValidCountWorkCount;
                m_LastMeshVisibleCountScheduledWorkCount = scheduledPath
                    ? result.ValidCountWorkCount
                    : 0;
            }

            private void CompletePendingMeshVisibleCountGraph()
            {
                if (!m_HasPendingMeshVisibleCount)
                    return;

                using (s_MeshVisibleCompleteMarker.Auto())
                {
                    m_PendingMeshVisibleCountHandle.Complete();
                }

                ApplyCompletedMeshVisibleCountGraph();
            }

            private void CompletePendingRendererRecordReaders()
            {
                // RendererRecords is written directly by the main-thread update paths. Drain
                // every graph that can still read or write it before starting those updates.
                // In the normal Commit path the mesh-visible collect has already completed as
                // part of draw-command collection, so this is normally only a state cleanup.
                CompletePendingMeshVisibleCountGraph();
                CompletePendingBoundsUpdates();
                CompletePendingCullingRecordBuild();
            }

            private void ApplyCompletedMeshVisibleCountGraph()
            {
                if (!m_HasPendingMeshVisibleCount)
                    return;

                m_PendingMeshVisibleCountHandle = default;
                m_HasPendingMeshVisibleCount = false;
                ApplyMeshVisibleCollectResult(m_PendingMeshVisibleUsesScheduledPath);
                m_PendingMeshVisibleUsesScheduledPath = false;
            }

            private JobHandle SchedulePickingAndSelectionDrawCommands(
                NativeArray<ParticlePickingDrawBuildWork> works,
                JobHandle dependency)
            {
                int workCount = works.Length;
                if (workCount <= 0)
                    return default;

                int commandCapacity = Mathf.Max(
                    workCount,
                    m_MaxPickingDrawBuildCommandCapacity);
                using (s_CullingLayoutPickingCollectMarker.Auto())
                {
                    EnsureMeshVisibleCountCapacity(1);
                    EnsureNativeListCapacity(ref m_NativePickingDrawCommandInputs, commandCapacity);
                    EnsureNativeListCapacity(ref m_NativePickingDrawRangeInputs, commandCapacity);
                    EnsureNativeListCapacity(ref m_NativeSelectionDrawCommandInputs, commandCapacity);
                    EnsureNativeListCapacity(ref m_NativeSelectionDrawRangeInputs, commandCapacity);
                }

                using (s_CullingLayoutPickingScheduleMarker.Auto())
                {
                    return new ParticlePickingDrawCommandBuildJob
                    {
                        Works = works,
                        MeshIds = m_CullingBatchMeshIds.AsArray(),
                        MeshVisibleCounts = m_MeshVisibleCounts,
                        PickingCommands = m_NativePickingDrawCommandInputs,
                        PickingRanges = m_NativePickingDrawRangeInputs,
                        SelectionCommands = m_NativeSelectionDrawCommandInputs,
                        SelectionRanges = m_NativeSelectionDrawRangeInputs,
                        Result = m_PickingDrawBuildResult,
                    }.Schedule(dependency);
                }
            }

            private JobHandle ScheduleBatchDrawCommands(
                NativeArray<ParticleBatchDrawBuildWork> works,
                JobHandle dependency)
            {
                int workCount = works.Length;
                if (workCount <= 0)
                    return default;

                int commandCapacity = Mathf.Max(
                    workCount,
                    m_MaxBatchDrawBuildCommandCapacity);
                using (s_CullingLayoutBatchDrawCollectMarker.Auto())
                {
                    EnsureMeshBatchVisibleCountCapacity(1);
                    EnsureNativeListCapacity(ref m_NativeDrawCommandInputs, commandCapacity);
                    EnsureNativeListCapacity(ref m_NativeDrawRangeInputs, commandCapacity);
                    EnsureNativeListCapacity(ref m_NativeLightDrawCommandInputs, commandCapacity);
                    EnsureNativeListCapacity(ref m_NativeLightDrawRangeInputs, commandCapacity);
                }

                using (s_CullingLayoutBatchDrawScheduleMarker.Auto())
                {
                    return new ParticleBatchDrawCommandBuildJob
                    {
                        Works = works,
                        MeshIds = m_CullingBatchMeshIds.AsArray(),
                        MeshVisibleCounts = m_MeshBatchVisibleCounts,
                        CameraCommands = m_NativeDrawCommandInputs,
                        CameraRanges = m_NativeDrawRangeInputs,
                        LightCommands = m_NativeLightDrawCommandInputs,
                        LightRanges = m_NativeLightDrawRangeInputs,
                        Result = m_BatchDrawBuildResult,
                    }.Schedule(dependency);
                }
            }

            private void ApplyPickingAndSelectionDrawBuildResult()
            {
                ParticlePickingDrawBuildResult result = m_PickingDrawBuildResult[0];
                m_NativePickingVisibleInstanceCapacity = result.PickingVisibleInstanceCapacity;
                m_NativeSelectionVisibleInstanceCapacity = result.SelectionVisibleInstanceCapacity;
                m_NativePickingDrawCommandLayerMask = result.PickingLayerMask;
                m_NativeSelectionDrawCommandLayerMask = result.SelectionLayerMask;
                m_NativePickingDrawCommandSceneCullingMask = result.PickingSceneCullingMask;
                m_NativeSelectionDrawCommandSceneCullingMask = result.SelectionSceneCullingMask;
                m_AnySelectedRecord = result.AnySelectedRecord != 0;
                m_LastCullingRecordVisibleCacheEntryCount = m_NativePickingDrawCommandInputs.Length;
            }

            private void ApplyBatchDrawBuildResult()
            {
                ParticleBatchDrawBuildResult result = m_BatchDrawBuildResult[0];
                m_NativeVisibleInstanceCapacity = result.CameraVisibleInstanceCapacity;
                m_NativeSortingPositionCapacity = result.CameraSortingPositionCapacity;
                m_NativeLightVisibleInstanceCapacity = result.LightVisibleInstanceCapacity;
                m_NativeDrawCommandLayerMask = result.CameraLayerMask;
                m_NativeLightDrawCommandLayerMask = result.LightLayerMask;
                m_NativeDrawCommandSceneCullingMask = result.CameraSceneCullingMask;
                m_NativeLightDrawCommandSceneCullingMask = result.LightSceneCullingMask;
                m_LastCullingBatchVisibleCacheEntryCount = result.CameraCommandCount;
                m_AnyShadowCastingBatch = result.AnyShadowCastingBatch != 0;
            }

            private void ApplyCullingLayoutCollectResult()
            {
                ParticleCullingLayoutCollectResult result = m_CullingLayoutCollectResult[0];
                m_NativeCullingRecordLength = result.CullingRecordCount;
                m_LastInvalidRendererRecordRefCount = result.InvalidRecordRefCount;
                m_LastCullingSingleMeshCacheRecordCount = result.SingleMeshRecordCount;
                m_LastCullingMeshFallbackRecordCount = result.MultiMeshFallbackRecordCount;
                m_LastVisibleInstanceCapacityCacheEntryCount =
                    result.VisibleInstanceCapacityCacheEntryCount;
                m_LastCullingRecordBuildWorkCount = result.ValidCullingWorkCount;
                m_LastCullingCollectValidRecordCount = result.ValidCullingWorkCount;
                m_LastPickingDrawBuildWorkCount = result.ValidPickingWorkCount;
                m_PickingDrawBuildCommandCapacity = result.PickingDrawCommandCapacity;
                m_LastBatchDrawBuildWorkCount = result.ValidBatchWorkCount;
                m_BatchDrawBuildCommandCapacity = result.BatchDrawCommandCapacity;
            }

            private static void EnsureNativeListCapacity<T>(ref NativeList<T> list, int capacity)
                where T : unmanaged
            {
                if (list.Capacity < capacity)
                    list.Capacity = capacity;
            }

            private void BuildDrawCommandsFromCullingRecords(
                JobHandle collectHandle,
                NativeArray<ParticlePickingDrawBuildWork> pickingWorks,
                NativeArray<ParticleBatchDrawBuildWork> batchWorks)
            {
                bool hasPickingWork = pickingWorks.Length > 0;
                bool hasBatchWork = batchWorks.Length > 0;
                bool hasCollectWork = hasPickingWork || hasBatchWork;
                if (!hasCollectWork && !hasPickingWork && !hasBatchWork)
                    return;

                JobHandle combinedHandle = collectHandle;
                if (hasPickingWork)
                {
                    JobHandle pickingHandle =
                        SchedulePickingAndSelectionDrawCommands(pickingWorks, collectHandle);
                    combinedHandle = JobHandle.CombineDependencies(combinedHandle, pickingHandle);
                }

                if (hasBatchWork)
                {
                    JobHandle batchHandle = ScheduleBatchDrawCommands(batchWorks, collectHandle);
                    combinedHandle = JobHandle.CombineDependencies(combinedHandle, batchHandle);
                }

                JobHandle.ScheduleBatchedJobs();
                using (s_CullingLayoutDrawBuildCompleteMarker.Auto())
                {
                    combinedHandle.Complete();
                }

                ApplyCompletedMeshVisibleCountGraph();
                ApplyCullingLayoutCollectResult();
                if (hasPickingWork)
                    ApplyPickingAndSelectionDrawBuildResult();
                if (hasBatchWork)
                    ApplyBatchDrawBuildResult();
            }

            private void RebuildBatches()
            {
                using (s_RebuildBatchesMarker.Auto())
                {
                    DrainCullingResults();
                    CompletePendingMeshVisibleCountGraph();
                    EnsureNativeCullingLayout();
                    m_RendererRecordRefs.Clear();
                    m_TotalBufferByteSize = 0;
                    m_LastGpuBufferInfoCount = 0;
                    m_LastRecordCopyDescriptorCount = 0;
                    m_LastSharedValueBufferInfoCount = 0;
                    m_LastPerSharpValueBufferInfoCount = 0;
                    m_LastReusedDrawBatchCount = 0;
                    m_LastCreatedDrawBatchCount = 0;
                    int cullingPageBoundsOffset = 0;

                    bool groupMembershipChanged = RebuildRendererLineGroupsFromEcsQuery();
                    if (groupMembershipChanged)
                    {
                        ClearDrawBatches();
                        BuildDrawBatchesFromEcsGroups();
                        m_DrawBatches.Sort(s_DrawBatchSortComparer);
                    }

                    for (int batchIndex = 0; batchIndex < m_DrawBatches.Count; batchIndex++)
                    {
                        ParticleDrawBatch batch = m_DrawBatches[batchIndex];
                        batch.BatchIndex = batchIndex;
                        batch.Capacity = 0;
                        batch.SpanCapacity = 0;
                        batch.SceneCullingMask = 0UL;
                        batch.RequiresSortingPositions = false;
                        int batchRecordCount = batch.RecordRefCount;
                        for (int recordIndex = 0; recordIndex < batchRecordCount; recordIndex++)
                        {
                            ParticleRendererRecordRef recordRef =
                                m_EcsBatchRecordRefs[batch.RecordRefStart + recordIndex];
                            if (!TryGetRecord(
                                    recordRef.RecordSlot,
                                    recordRef.RecordVersion,
                                    out ParticleRenderRecord record)
                                || !TryGetNativeRendererRecord(
                                    recordRef.RecordSlot,
                                    recordRef.RecordVersion,
                                    out ParticleRendererDynamicRecord dynamicRecord))
                            {
                                m_LastInvalidRendererRecordRefCount++;
                                continue;
                            }

                            record.State?.InvalidateRendererBoundsCache();
                            if (record.State != null)
                                record.State.RefreshRendererDynamicBoundsData(ref dynamicRecord);
                            m_NativeRendererRecords[record.RecordSlot] = dynamicRecord;

                            int recordCapacity = Mathf.Max(1, dynamicRecord.RenderCapacity);
                            VividParticleRenderMode renderMode =
                                (VividParticleRenderMode)dynamicRecord.RenderMode;
                            record.Batch = batch;
                            record.BatchBaseIndex = batch.Capacity;
                            record.SharpIndex = recordIndex;
                            record.SpanBaseIndex = batch.SpanCapacity;
                            record.SpanCapacity = GetVisibleInstanceCount(renderMode, recordCapacity);
                            record.CullingPageBoundsOffset = cullingPageBoundsOffset;
                            record.CullingPageBoundsCapacity = Mathf.Max(
                                1,
                                GetCullingRecordCount(recordCapacity));
                            cullingPageBoundsOffset += record.CullingPageBoundsCapacity;
                            SyncNativeRendererLayout(record);
                            m_RendererRecordRefs.Add(new ParticleRendererRecordRef
                            {
                                RecordSlot = record.RecordSlot,
                                RecordVersion = record.RecordVersion,
                                BatchIndex = batchIndex,
                            });
                            batch.RequiresSortingPositions |= RequiresSortingPositions(
                                (VividParticleSortMode)dynamicRecord.SortMode);
                            batch.SceneCullingMask |= dynamicRecord.SceneCullingMask;
                            batch.Capacity += recordCapacity;
                            batch.SpanCapacity += Mathf.Max(1, record.SpanCapacity);
                        }

                        batch.SceneCullingMask = ResolveParticleSceneCullingMask(batch.SceneCullingMask);
                        batch.Capacity = Mathf.Max(1, batch.Capacity);
                        NormalizeBatchMeshes(batch);
                        batch.SharpCapacity = Mathf.Max(1, batchRecordCount);
                        batch.SpanCapacity = Mathf.Max(1, batch.SpanCapacity);
                        batch.DataOffset = AlignTo16(m_TotalBufferByteSize);
                        EnsureBatchBufferInfoList(ref batch.GpuBufferInfos, batch.GpuLayout.Count);
                        batch.GpuLayout.FillBufferInfos(
                            batch.GpuBufferInfos,
                            batch.Capacity,
                            batch.SharpCapacity,
                            batch.SpanCapacity);
                        BuildBatchGpuDataDerivedArrays(batch);
                        m_TotalBufferByteSize = batch.DataOffset + batch.GpuLayout.CalculateByteSize(
                            batch.Capacity,
                            batch.SharpCapacity,
                            batch.SpanCapacity);
                    }

                    m_CullingPageBoundsCount = cullingPageBoundsOffset;
                    EnsureBoundsResultCapacity(
                        Mathf.Max(1, m_CullingPageBoundsCount),
                        Mathf.Max(1, m_RecordSlots.Count));
                    m_BoundsRequiredPageCapacity = m_CullingPageBoundsCount;

                    bool bufferChanged = m_GPUBuffer.EnsureCapacity(Mathf.Max(ZeroBlockByteSize, m_TotalBufferByteSize));
                    RebuildBatchRendererGroup();
                    RebuildCullingBatchMeshIds();
                    RebuildNativeDrawBatchRecords();
                    m_ForceFullUpload = true;
                    m_LayoutDirty = false;
                }
            }

            private ParticleDrawBatch AcquireDrawBatch(
                ParticleRendererBatchSeed seed,
                VividParticleRendererSharedKey groupKey)
            {
                ParticleDrawBatch batch;
                if (m_DrawBatchPool.Count > 0)
                {
                    batch = m_DrawBatchPool.Pop();
                    m_LastReusedDrawBatchCount++;
                }
                else
                {
                    batch = new ParticleDrawBatch();
                    m_LastCreatedDrawBatchCount++;
                }

                batch.Key = groupKey;
                batch.Material = seed.Material;
                batch.Mesh = seed.Mesh;
                batch.Meshes = seed.Meshes ?? Array.Empty<Mesh>();
                batch.MeshCount = seed.MeshCount;
                batch.ShadowCastingMode = seed.ShadowCastingMode;
                batch.MotionMode = seed.MotionMode;
                batch.ReceiveShadows = seed.ReceiveShadows;
                batch.StaticShadowCaster = seed.StaticShadowCaster;
                batch.SortingPriority = seed.SortingPriority;
                batch.BatchLayer = seed.BatchLayer;
                batch.SceneCullingMask = 0UL;
                batch.UsesPageBillboard = UsesPageBillboardRenderMode(seed.RenderMode);
                batch.RequiresSortingPositions = false;
                batch.GpuLayout = seed.GpuLayout;
                batch.BatchId = BatchID.Null;
                batch.MeshId = BatchMeshID.Null;
                batch.MaterialId = default;
                batch.CullingMeshIdOffset = -1;
                batch.BatchIndex = -1;
                batch.Capacity = 0;
                batch.SharpCapacity = 0;
                batch.SpanCapacity = 0;
                batch.DataOffset = 0;
                return batch;
            }

            private static void NormalizeBatchMeshes(ParticleDrawBatch batch)
            {
                if (batch == null)
                    return;

                if (batch.UsesPageBillboard)
                {
                    batch.MeshCount = SetSingleBatchMesh(batch, batch.Mesh);
                    return;
                }

                Mesh[] meshes = batch.Meshes;
                int count = Mathf.Clamp(batch.MeshCount, 0, meshes?.Length ?? 0);
                if (count <= 0)
                {
                    batch.MeshCount = SetSingleBatchMesh(batch, batch.Mesh);
                    return;
                }

                int write = 0;
                for (int index = 0; index < count; index++)
                {
                    Mesh mesh = meshes[index];
                    if (mesh == null)
                        continue;

                    meshes[write++] = mesh;
                }

                if (write == count)
                {
                    batch.MeshCount = write;
                    return;
                }

                if (write <= 0)
                {
                    batch.MeshCount = SetSingleBatchMesh(batch, batch.Mesh);
                    return;
                }

                Array.Clear(meshes, write, count - write);
                batch.MeshCount = write;
            }

            private static int SetSingleBatchMesh(ParticleDrawBatch batch, Mesh mesh)
            {
                if (batch == null || mesh == null)
                {
                    if (batch != null)
                        batch.MeshCount = 0;

                    return 0;
                }

                if (batch.Meshes == null || batch.Meshes.Length == 0)
                    batch.Meshes = new Mesh[1];

                batch.Meshes[0] = mesh;
                return 1;
            }

            private void RebuildBatchRendererGroup()
            {
                m_BRG?.Dispose();
                m_BRG = null;

                if (m_DrawBatches.Count == 0 || m_GPUBuffer.renderBuffer == null)
                    return;

                m_BRG = new BatchRendererGroup(new BatchRendererGroupCreateInfo
                {
                    cullingCallback = OnPerformCulling,
                    userContext = IntPtr.Zero,
                });
#if UNITY_EDITOR
                m_BRG.SetEnabledViewTypes(s_EnabledEditorViewTypes);

                Material pickingMaterial = GetOrCreatePickingMaterial();
                if (pickingMaterial != null)
                    m_BRG.SetPickingMaterial(pickingMaterial);
#endif

                for (int index = 0; index < m_DrawBatches.Count; index++)
                {
                    ParticleDrawBatch batch = m_DrawBatches[index];
                    int meshCount = Mathf.Clamp(batch.MeshCount, 0, batch.Meshes?.Length ?? 0);
                    if (meshCount <= 0)
                        continue;

                    if (batch.MeshIds == null || batch.MeshIds.Length < meshCount)
                        batch.MeshIds = new BatchMeshID[meshCount];

                    for (int meshIndex = 0; meshIndex < meshCount; meshIndex++)
                        batch.MeshIds[meshIndex] = m_BRG.RegisterMesh(batch.Meshes[meshIndex]);

                    batch.MeshId = batch.MeshIds[0];
                    batch.MaterialId = m_BRG.RegisterMaterial(batch.Material);

                    if (!batch.GpuBufferInfos.IsCreated || batch.GpuBufferInfos.Length <= 0)
                        continue;

                    EnsureMetadataScratch(batch.GpuBufferInfos.Length);
                    m_MetadataScratch.Clear();
                    for (int metadataIndex = 0; metadataIndex < batch.GpuBufferInfos.Length; metadataIndex++)
                    {
                        VividParticleGpuBufferDataInfo bufferInfo = batch.GpuBufferInfos[metadataIndex];
                        m_MetadataScratch.Add(CreateMetadataValue(
                            bufferInfo.DataInfo,
                            batch.DataOffset + bufferInfo.ByteOffset));
                    }

                    batch.BatchId = m_BRG.AddBatch(
                        m_MetadataScratch.AsArray(),
                        m_GPUBuffer.renderBuffer.bufferHandle,
                        0u,
                        ResolveBufferWindowSize());

                    int batchRecordCount = batch.RecordRefCount;
                    for (int recordIndex = 0; recordIndex < batchRecordCount; recordIndex++)
                    {
                        ParticleRendererRecordRef recordRef =
                            m_EcsBatchRecordRefs[batch.RecordRefStart + recordIndex];
                        if (TryGetRecord(
                                recordRef.RecordSlot,
                                recordRef.RecordVersion,
                                out ParticleRenderRecord record))
                        {
                            record.State?.ResetRendererCullingStats();
                        }
                    }
                }
            }

            private void EnsureMetadataScratch(int capacity)
            {
                int clampedCapacity = Mathf.Max(1, capacity);
                if (!m_MetadataScratch.IsCreated)
                {
                    m_MetadataScratch = new NativeList<MetadataValue>(clampedCapacity, Allocator.Persistent);
                    return;
                }

                if (m_MetadataScratch.Capacity < clampedCapacity)
                    m_MetadataScratch.Capacity = clampedCapacity;
            }

            private static MetadataValue CreateMetadataValue(
                VividParticleGpuDataInfo dataInfo,
                int byteAddress)
            {
                int shaderPropertyId = GetGpuDataShaderPropertyId(dataInfo.DataId);
                return dataInfo.UsesInstanceMetadata
                    ? CreatePerInstanceMetadata(shaderPropertyId, byteAddress)
                    : CreateSharedMetadata(shaderPropertyId, byteAddress);
            }

#if UNITY_EDITOR
            private Material GetOrCreatePickingMaterial()
            {
                if (m_PickingMaterial != null)
                    return m_PickingMaterial;

                Shader shader = VividParticleResources.ResolveParticleUnlitShader();
                if (shader == null)
                    return null;

                m_PickingMaterial = new Material(shader)
                {
                    name = "Vivid Particle BRG Picking Material",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                ParticleSystemState.ConfigureDefaultParticleMaterial(m_PickingMaterial);
                return m_PickingMaterial;
            }
#endif

            private static int GetGpuDataShaderPropertyId(VividParticleGpuDataId dataId)
            {
                return dataId switch
                {
                    VividParticleGpuDataId.SharedData => s_SharedDataId,
                    VividParticleGpuDataId.SpanSharedData => s_SpanSharedDataId,
                    VividParticleGpuDataId.PositionSize => s_PositionSizeId,
                    VividParticleGpuDataId.BaseColor => s_BaseColorId,
                    VividParticleGpuDataId.Rotation => s_RotationId,
                    VividParticleGpuDataId.VelocityStretch => s_VelocityStretchId,
                    VividParticleGpuDataId.Scale => s_ScaleId,
                    VividParticleGpuDataId.UV => s_UVId,
                    VividParticleGpuDataId.CustomData1 => s_CustomData1Id,
                    VividParticleGpuDataId.CustomData2 => s_CustomData2Id,
                    VividParticleGpuDataId.MeshIndex => s_MeshIndexId,
                    _ => 0,
                };
            }

            private void BuildBatchGpuDataDerivedArrays(ParticleDrawBatch batch)
            {
                batch.HasSharedDataBufferInfo = false;
                batch.HasSpanSharedDataBufferInfo = false;
                batch.SharedDataBufferInfo = default;
                batch.SpanSharedDataBufferInfo = default;
                batch.UploadColumnLayout = CreateEmptyUploadColumnLayout();

                if (batch.GpuBufferInfos.IsCreated && batch.GpuBufferInfos.Length > 0)
                {
                    int bufferInfoCount = batch.GpuBufferInfos.Length;
                    for (int dataIndex = 0; dataIndex < bufferInfoCount; dataIndex++)
                    {
                        VividParticleGpuBufferDataInfo bufferInfo = batch.GpuBufferInfos[dataIndex];
                        VividParticleGpuDataInfo dataInfo = bufferInfo.DataInfo;
                        if (dataInfo.CreatesRecordCopyDescriptor)
                            m_LastRecordCopyDescriptorCount++;

                        switch (dataInfo.Role)
                        {
                            case VividParticleGpuDataRole.SharedValue:
                                m_LastSharedValueBufferInfoCount++;
                                break;

                            case VividParticleGpuDataRole.PerSharpValue:
                                m_LastPerSharpValueBufferInfoCount++;
                                break;

                            case VividParticleGpuDataRole.SharedDataBlock:
                                batch.SharedDataBufferInfo = bufferInfo;
                                batch.HasSharedDataBufferInfo = true;
                                break;

                            case VividParticleGpuDataRole.SpanSharedDataBlock:
                                batch.SpanSharedDataBufferInfo = bufferInfo;
                                batch.HasSpanSharedDataBufferInfo = true;
                                break;
                        }

                        if (dataInfo.IsPerInstance && dataInfo.HasUploadSegment)
                        {
                            SetUploadColumnLayoutOffset(
                                ref batch.UploadColumnLayout,
                                dataInfo,
                                bufferInfo.ByteOffset);
                        }
                    }
                }
                m_LastGpuBufferInfoCount += batch.GpuBufferInfos.IsCreated
                    ? batch.GpuBufferInfos.Length
                    : 0;
            }

            private static void EnsureBatchBufferInfoList(
                ref NativeList<VividParticleGpuBufferDataInfo> bufferInfos,
                int capacity)
            {
                int clampedCapacity = Mathf.Max(1, capacity);
                if (!bufferInfos.IsCreated)
                {
                    bufferInfos = new NativeList<VividParticleGpuBufferDataInfo>(
                        clampedCapacity,
                        Allocator.Persistent);
                    return;
                }

                if (bufferInfos.Capacity < clampedCapacity)
                    bufferInfos.Capacity = clampedCapacity;
            }

            private void ScheduleRenderUploadGraph()
            {
                using (s_UploadMarker.Auto())
                {
                    if (m_HasPendingUpload)
                        CompletePendingUpload();
                    else
                        CompletePendingUploadPageBuild();

                    EnsureNativeUploadQueues();
                    bool forceFullUpload = m_ForceFullUpload;
                    bool hasUpload = false;
                    using (s_UploadCollectDirtyMarker.Auto())
                    {
                        m_UploadRecordWorks.Clear();
                        m_UploadBatchWorks.Clear();
                        m_UploadPageRangeWorks.Clear();
                        m_TransformUploadPageWorks.Clear();
                        m_ColorUploadPageWorks.Clear();
                        m_VelocityStretchUploadPageWorks.Clear();
                        m_UVUploadPageWorks.Clear();
                        m_CustomDataUploadPageWorks.Clear();
                        m_MeshIndexUploadPageWorks.Clear();
                        m_SharedDataWorks.Clear();
                        m_GroupedSharedDataWorks.Clear();
                        m_SharedDataWorkGroups.Clear();
                        m_LastSharedDataWorkGroupCount = 0;
                        m_UploadCopyWorks.Clear();
                        m_UploadCopyCollectWorks.Clear();
                        m_UploadCopyCollectResults.Clear();
                        m_UploadCopyCompactResult[0] = default;
                        m_UploadCopyCollectOutputCapacity = 0;
                        m_UploadCopyWorksAreSorted = true;
                        m_PendingRenderJobFlags = 0u;
                        m_LastDirtyUploadQueueCount = forceFullUpload || !m_DirtyUploadRecords.IsCreated
                            ? 0
                            : m_DirtyUploadRecords.Length;
                        m_LastDirtyUploadBatchQueueCount = forceFullUpload || !m_DirtyUploadBatchIndices.IsCreated
                            ? 0
                            : m_DirtyUploadBatchIndices.Length;
                        m_LastInvalidDirtyUploadQueueCount = 0;
                        m_LastInvalidDirtyUploadBatchQueueCount = 0;
                        m_LastUploadRecordWorkCount = 0;
                        m_LastUploadBatchWorkCount = 0;
                        m_LastNativeUploadRequestCollectCount = 0;
                        m_LastManagedUploadRequestCollectCount = 0;
                        m_LastUploadPageWorkCount = 0;
                        ResetCachedUploadPageWorkCounts();
                        m_LastMergedUploadCopyWorkCount = 0;
                        m_LastUploadCopySortCount = 0;
                        m_LastUploadCopyCollectWorkCount = 0;
                        m_LastUploadCopyWorkCount = 0;
                        m_LastUploadColumnMask = 0;
                        m_LastUploadDataBits = 0u;
                        m_LastSharedDataFloat4Mask = 0u;
                        m_LastRenderJobModuleFlags = 0u;
                        m_LastRenderPageJobModuleCount = 0;
                        m_LastRenderKernelFlags = 0u;
                        m_LastAnimatedTransformPageWorkCount = 0;
                        m_LastAnimatedColorPageWorkCount = 0;
                        m_LastAnimatedVelocityPageWorkCount = 0;

                        if (forceFullUpload)
                        {
                            int nativeBatchCount = m_NativeDrawBatchRecords.IsCreated
                                ? m_NativeDrawBatchRecords.Length
                                : 0;
                            for (int batchIndex = 0; batchIndex < nativeBatchCount; batchIndex++)
                            {
                                if (!TryGetNativeDrawBatchRecord(
                                        batchIndex,
                                        out ParticleNativeDrawBatchRecord nativeBatch))
                                {
                                    continue;
                                }

                                nativeBatch.UploadDirtyQueued = 0;
                                m_NativeDrawBatchRecords[batchIndex] = nativeBatch;
                                hasUpload |= TryAddUploadBatchWork(
                                    batchIndex,
                                    nativeBatch,
                                    forceFullUpload: true);
                            }

                            if (m_DirtyUploadBatchIndices.IsCreated)
                                m_DirtyUploadBatchIndices.Clear();

                            for (int recordSlot = 0; recordSlot < m_RecordSlots.Count; recordSlot++)
                            {
                                ParticleRenderRecord record = m_RecordSlots[recordSlot];
                                bool added = TryAddUploadRecordWork(record, forceFullUpload);
                                hasUpload |= added;
                                if (added)
                                    m_LastManagedUploadRequestCollectCount++;
                            }

                            if (m_DirtyUploadRecords.IsCreated)
                                m_DirtyUploadRecords.Clear();
                        }
                        else if (m_DirtyUploadRecords.IsCreated)
                        {
                            hasUpload |= DrainDirtyUploadBatchQueue();
                            for (int dirtyIndex = 0; dirtyIndex < m_DirtyUploadRecords.Length; dirtyIndex++)
                            {
                                ParticleUploadRecordRef dirtyRecord = m_DirtyUploadRecords[dirtyIndex];
                                if (!TryAddNativeUploadRecordWork(dirtyRecord))
                                {
                                    m_LastInvalidDirtyUploadQueueCount++;
                                    continue;
                                }

                                m_LastNativeUploadRequestCollectCount++;
                                hasUpload = true;
                            }

                            m_DirtyUploadRecords.Clear();
                        }

                        m_LastUploadRecordWorkCount = m_UploadRecordWorks.Length;
                        m_LastUploadBatchWorkCount = m_UploadBatchWorks.Length;
                    }

                    if (!hasUpload)
                    {
                        m_GPUBuffer.ResetLastUploadStats();
                        m_LastUploadRecordWorkCount = 0;
                        m_LastUploadBatchWorkCount = 0;
                        m_LastUploadPageWorkCount = 0;
                        ResetCachedUploadPageWorkCounts();
                        m_LastUploadColumnMask = 0;
                        m_LastUploadDataBits = 0u;
                        m_LastUploadCopySortCount = 0;
                        m_LastUploadCopyCollectWorkCount = 0;
                        m_LastUploadCopyWorkCount = 0;
                        m_UploadCopyWorksAreSorted = true;
                        m_ForceFullUpload = false;
                        return;
                    }

                    byte* bufferBase;
                    using (s_UploadLockBufferMarker.Auto())
                    {
                        bufferBase = m_GPUBuffer.BeginWrite();
                    }

                    if (bufferBase == null)
                    {
                        return;
                    }

                    try
                    {
                        using (s_UploadBuildWorksMarker.Auto())
                        {
                            NativeArray<VividParticleGpuBufferDataInfo> nativeSharedValueBufferInfos =
                                m_NativeSharedValueBufferInfos.IsCreated
                                    ? m_NativeSharedValueBufferInfos.AsArray()
                                    : default;
                            NativeArray<VividParticleGpuBufferDataInfo> nativePerSharpValueBufferInfos =
                                m_NativePerSharpValueBufferInfos.IsCreated
                                    ? m_NativePerSharpValueBufferInfos.AsArray()
                                    : default;
                                AddBatchSharedDataWorks(
                                    bufferBase,
                                    forceFullUpload,
                                    nativeSharedValueBufferInfos);

                            for (int workIndex = 0; workIndex < m_UploadRecordWorks.Length; workIndex++)
                            {
                                ParticleUploadRecordWork work = m_UploadRecordWorks[workIndex];
                                if (!TryGetNativeDrawBatchRecord(
                                        work.BatchIndex,
                                        out ParticleNativeDrawBatchRecord nativeBatch)
                                    || !TryGetNativeRendererRecord(
                                        work.RecordSlot,
                                        work.RecordVersion,
                                        out ParticleRendererDynamicRecord dynamicRecord))
                                {
                                    continue;
                                }

                                int count = Mathf.Clamp(
                                    work.Count,
                                    0,
                                    Mathf.Max(0, dynamicRecord.ActiveCount - work.StartIndex));
                                bool hasInstanceRange = work.HasInstanceRange != 0 && count > 0;
                                bool hasSpanData = work.HasSpanData != 0;
                                int columnMask = work.ColumnMask;
                                uint sharedDataBits = work.SharedDataBits;
                                int sharedStartIndex = hasInstanceRange ? work.StartIndex : 0;
                                int sharedCount = hasInstanceRange
                                    ? count
                                    : dynamicRecord.ActiveCount;
                                if (!hasInstanceRange && sharedCount <= 0)
                                    continue;

                                if (hasInstanceRange && work.HasUploadSource != 0)
                                {
                                    ParticleRenderUploadSource source = work.UploadSource;
                                    source.ActiveCount = dynamicRecord.ActiveCount;
                                    source.BatchBaseIndex = dynamicRecord.BatchBaseIndex;
                                    source.BatchDataOffset = nativeBatch.DataOffset;
                                    source.BufferBase = bufferBase;
                                    AddUploadPageWorks(
                                        nativeBatch.UploadColumnLayout,
                                        source,
                                        work.StartIndex,
                                        count,
                                        columnMask);
                                }

                                AddRecordSharedDataWorks(
                                    bufferBase,
                                    work.BatchIndex,
                                    nativeBatch,
                                    dynamicRecord,
                                    sharedStartIndex,
                                    sharedCount,
                                    sharedDataBits,
                                    work.SharedDataFloat4Mask,
                                    hasSpanData,
                                    nativePerSharpValueBufferInfos);
                                AddGpuDataCopyCollectWork(
                                    nativeBatch,
                                    work,
                                    dynamicRecord,
                                    count,
                                    sharedStartIndex,
                                    sharedCount);
                            }
                        }

                        CaptureCachedUploadPageWorkCounts();
                        ClearPendingUploadViews();
                        JobHandle copyCollectHandle = ScheduleUploadCopyCollectGraph();
                        m_PendingUploadHandle = copyCollectHandle;
                        JobHandle renderUploadGraphHandle = default;
                        bool hasPageUploadWorks = HasUploadPageWorks();
                        bool hasPageRangeWorks = m_UploadPageRangeWorks.Length > 0;
                        if (hasPageUploadWorks || m_SharedDataWorks.Length > 0)
                        {
                            using (s_UploadCopyWorkArraysMarker.Auto())
                            {
                                CapturePendingUploadPageWorks();

                                if (m_SharedDataWorks.Length > 0)
                                    PreparePendingSharedDataWorkGroups();
                            }

                            var pageJobWorkSet = new ParticleRenderPageJobWorkSet(
                                m_PendingTransformUploadPageWorks,
                                m_PendingColorUploadPageWorks,
                                m_PendingVelocityStretchUploadPageWorks,
                                m_PendingUVUploadPageWorks,
                                m_PendingCustomDataUploadPageWorks,
                                m_PendingMeshIndexUploadPageWorks);
                            JobHandle pageWorkBuildHandle = JobHandle.CombineDependencies(
                                ScheduleUploadPageWorkBuild(),
                                ScheduleSharedDataWorkGroupBuild());
                            m_PendingUploadPageBuildHandle = pageWorkBuildHandle;
                            m_HasPendingUploadPageBuild = hasPageRangeWorks
                                || m_HasPendingSharedDataWorkGroupBuild;
                            JobHandle renderDependency = m_HasParticleDataDependency
                                ? JobHandle.CombineDependencies(
                                    pageWorkBuildHandle,
                                    m_ParticleDataDependency)
                                : pageWorkBuildHandle;
                            using (s_UploadScheduleJobsMarker.Auto())
                            {
                                m_LastRenderJobModuleFlags = m_PendingRenderJobFlags;
                                m_LastRenderPageJobModuleCount = CountRenderPageJobModules(m_PendingRenderJobFlags);
                                JobHandle renderUploadHandle = VividParticleRenderJobPipeline.Schedule(
                                    pageJobWorkSet,
                                    m_PendingSharedDataWorks,
                                    m_PendingSharedDataPages,
                                    m_PendingSharedDataWorkGroups,
                                    m_PendingRenderJobFlags,
                                    renderDependency);
                                renderUploadGraphHandle = JobHandle.CombineDependencies(
                                    pageWorkBuildHandle,
                                    renderUploadHandle);
                            }
                        }
                        else
                        {
                            m_LastRenderJobModuleFlags = 0u;
                            m_LastRenderPageJobModuleCount = 0;
                        }

                        m_PendingUploadHandle = JobHandle.CombineDependencies(
                            copyCollectHandle,
                            renderUploadGraphHandle);
                        JobHandle.ScheduleBatchedJobs();
                        m_HasPendingUpload = true;
                    }
                    catch
                    {
                        m_PendingUploadHandle.Complete();
                        CompletePendingUploadPageBuild();
                        ClearPendingUploadViews();
                        m_PendingUploadHandle = default;
                        m_HasPendingUpload = false;
                        m_HasPendingUploadCopyCollect = false;
                        m_GPUBuffer.EndWrite();
                        m_ForceFullUpload = true;
                        throw;
                    }
                }
            }

            public void CompletePendingUpload(bool deferComputeDispatch = false)
            {
                CompletePendingBoundsUpdates();

                if (!m_HasPendingUpload)
                {
                    CompletePendingUploadPageBuild();
                    if (!deferComputeDispatch)
                        m_GPUBuffer.FlushPendingCopyCommands(null);
                    return;
                }

                using (s_CompleteUploadMarker.Auto())
                {
                    m_PendingUploadHandle.Complete();
                    m_PendingUploadHandle = default;
                    CompletePendingUploadPageBuild();
                    ClearPendingUploadViews();

                    ApplyUploadCopyCollectResult();
                    AddPendingUploadCopyOperations();
                    m_GPUBuffer.EndWrite(deferComputeDispatch);

                    for (int workIndex = 0; workIndex < m_UploadRecordWorks.Length; workIndex++)
                    {
                        ParticleUploadRecordWork work = m_UploadRecordWorks[workIndex];
                        if (TryGetRecord(
                                work.RecordSlot,
                                work.RecordVersion,
                                out ParticleRenderRecord record)
                            && TryGetNativeRendererRecord(
                                work.RecordSlot,
                                work.RecordVersion,
                                out ParticleRendererDynamicRecord dynamicRecord)
                            && TryGetNativePendingUploadState(
                                work.RecordSlot,
                                work.RecordVersion,
                                out ParticlePendingUploadState pendingState))
                        {
                            bool requestCompleted = work.UploadRevision < 0
                                || pendingState.Revision == work.UploadRevision;
                            if (requestCompleted)
                            {
                                record.State.ClearUploadDirty();
                                pendingState.IsQueued = 0;
                                pendingState.Request = default;
                                m_NativePendingUploadStates[work.RecordSlot] = pendingState;
                            }

                            record.State.SetRendererUploadStats(
                                true,
                                dynamicRecord.ActiveCount,
                                dynamicRecord.LastUploadOperationCount,
                                dynamicRecord.LastUploadByteCount,
                                m_GPUBuffer.bufferIndex);
                        }
                    }

                    m_ForceFullUpload = false;
                    m_HasPendingUpload = false;
                }
            }

            public void FlushDeferredGpuUpload(CommandBuffer cmd)
            {
                m_GPUBuffer.FlushPendingCopyCommands(cmd);
            }

            private void CompletePendingUploadPageBuild()
            {
                if (!m_HasPendingUploadPageBuild)
                    return;

                m_PendingUploadPageBuildHandle.Complete();
                m_PendingUploadPageBuildHandle = default;
                m_HasPendingUploadPageBuild = false;
                if (m_HasPendingSharedDataWorkGroupBuild)
                {
                    m_LastSharedDataWorkGroupCount = m_SharedDataWorkGroupBuildResult.IsCreated
                        ? m_SharedDataWorkGroupBuildResult[0]
                        : 0;
                    m_HasPendingSharedDataWorkGroupBuild = false;
                }
            }

            private void ClearPendingUploadViews()
            {
                m_PendingTransformUploadPageWorks = default;
                m_PendingColorUploadPageWorks = default;
                m_PendingVelocityStretchUploadPageWorks = default;
                m_PendingUVUploadPageWorks = default;
                m_PendingCustomDataUploadPageWorks = default;
                m_PendingMeshIndexUploadPageWorks = default;
                m_PendingSharedDataWorks = default;
                m_PendingSharedDataPages = default;
                m_PendingSharedDataWorkGroups = default;
            }

            private void PreparePendingSharedDataWorkGroups()
            {
                int workCount = m_SharedDataWorks.IsCreated ? m_SharedDataWorks.Length : 0;
                int batchCount = m_NativeDrawBatchRecords.IsCreated
                    ? m_NativeDrawBatchRecords.Length
                    : 0;
                if (workCount <= 0 || batchCount <= 0)
                    return;

                m_GroupedSharedDataWorks.ResizeUninitialized(workCount);
                m_SharedDataWorkGroups.ResizeUninitialized(batchCount);
                m_SharedDataWorkBatchCursors.ResizeUninitialized(batchCount);
                m_SharedDataWorkGroupBuildResult[0] = 0;
                m_PendingSharedDataWorks = m_GroupedSharedDataWorks.AsArray();
                m_PendingSharedDataPages = VividEcsPageJobExtensions.CreateEmbeddedPageSlice(
                    m_PendingSharedDataWorks,
                    pageInfoByteOffset: 0);
                m_PendingSharedDataWorkGroups = m_SharedDataWorkGroups.AsArray();
            }

            private JobHandle ScheduleSharedDataWorkGroupBuild()
            {
                if (!m_PendingSharedDataWorks.IsCreated
                    || !m_PendingSharedDataWorkGroups.IsCreated
                    || m_PendingSharedDataWorks.Length == 0
                    || m_PendingSharedDataWorkGroups.Length == 0)
                {
                    m_HasPendingSharedDataWorkGroupBuild = false;
                    return default;
                }

                m_HasPendingSharedDataWorkGroupBuild = true;
                return new ParticleSharedDataWorkGroupBuildJob
                {
                    SourceWorks = m_SharedDataWorks.AsArray(),
                    GroupedWorks = m_PendingSharedDataWorks,
                    Groups = m_PendingSharedDataWorkGroups,
                    BatchCursors = m_SharedDataWorkBatchCursors.AsArray(),
                    Result = m_SharedDataWorkGroupBuildResult,
                }.Schedule();
            }

            private bool HasUploadPageWorks()
            {
                for (int descriptorIndex = 0;
                    descriptorIndex < VividParticleRenderJobPipeline.pageJobDescriptorCount;
                    descriptorIndex++)
                {
                    ParticleRenderPageJobDescriptor descriptor =
                        VividParticleRenderJobPipeline.GetPageJobDescriptor(descriptorIndex);
                    NativeList<ParticleRenderUploadPageWork> works = GetUploadPageWorks(descriptor.Module);
                    if (works.IsCreated && works.Length > 0)
                        return true;
                }

                return false;
            }

            private void CaptureCachedUploadPageWorkCounts()
            {
                m_LastUploadPageRangeWorkCount = m_UploadPageRangeWorks.Length;
                m_LastTransformUploadPageWorkCount = m_TransformUploadPageWorks.Length;
                m_LastColorUploadPageWorkCount = m_ColorUploadPageWorks.Length;
                m_LastVelocityStretchUploadPageWorkCount = m_VelocityStretchUploadPageWorks.Length;
                m_LastUVUploadPageWorkCount = m_UVUploadPageWorks.Length;
                m_LastCustomDataUploadPageWorkCount = m_CustomDataUploadPageWorks.Length;
                m_LastMeshIndexUploadPageWorkCount = m_MeshIndexUploadPageWorks.Length;
            }

            private void ResetCachedUploadPageWorkCounts()
            {
                m_LastUploadPageRangeWorkCount = 0;
                m_LastTransformUploadPageWorkCount = 0;
                m_LastColorUploadPageWorkCount = 0;
                m_LastVelocityStretchUploadPageWorkCount = 0;
                m_LastUVUploadPageWorkCount = 0;
                m_LastCustomDataUploadPageWorkCount = 0;
                m_LastMeshIndexUploadPageWorkCount = 0;
            }

            private JobHandle ScheduleUploadPageWorkBuild()
            {
                if (!m_UploadPageRangeWorks.IsCreated || m_UploadPageRangeWorks.Length <= 0)
                    return default;

                return new ParticleBuildRenderUploadPageWorksJob
                {
                    RangeWorks = m_UploadPageRangeWorks.AsArray(),
                    TransformWorks = m_TransformUploadPageWorks.AsArray(),
                    ColorWorks = m_ColorUploadPageWorks.AsArray(),
                    VelocityStretchWorks = m_VelocityStretchUploadPageWorks.AsArray(),
                    UVWorks = m_UVUploadPageWorks.AsArray(),
                    CustomDataWorks = m_CustomDataUploadPageWorks.AsArray(),
                    MeshIndexWorks = m_MeshIndexUploadPageWorks.AsArray(),
                }.Schedule(m_UploadPageRangeWorks.Length, innerloopBatchCount: 1);
            }

            private void CapturePendingUploadPageWorks()
            {
                for (int descriptorIndex = 0;
                    descriptorIndex < VividParticleRenderJobPipeline.pageJobDescriptorCount;
                    descriptorIndex++)
                {
                    ParticleRenderPageJobDescriptor descriptor =
                        VividParticleRenderJobPipeline.GetPageJobDescriptor(descriptorIndex);
                    NativeList<ParticleRenderUploadPageWork> works = GetUploadPageWorks(descriptor.Module);
                    if (!works.IsCreated || works.Length <= 0)
                        continue;

                    SetPendingUploadPageWorks(descriptor.Module, works.AsArray());
                }
            }

            private void SetPendingUploadPageWorks(
                ParticleRenderPageJobModule module,
                NativeArray<ParticleRenderUploadPageWork> works)
            {
                switch (module)
                {
                    case ParticleRenderPageJobModule.Transform:
                        m_PendingTransformUploadPageWorks = works;
                        break;
                    case ParticleRenderPageJobModule.Color:
                        m_PendingColorUploadPageWorks = works;
                        break;
                    case ParticleRenderPageJobModule.VelocityStretch:
                        m_PendingVelocityStretchUploadPageWorks = works;
                        break;
                    case ParticleRenderPageJobModule.UV:
                        m_PendingUVUploadPageWorks = works;
                        break;
                    case ParticleRenderPageJobModule.CustomData:
                        m_PendingCustomDataUploadPageWorks = works;
                        break;
                    case ParticleRenderPageJobModule.MeshIndex:
                        m_PendingMeshIndexUploadPageWorks = works;
                        break;
                }
            }

            private bool TryAddUploadRecordWork(ParticleRenderRecord record, bool forceFullUpload)
            {
                if (record == null || record.State == null || record.Batch == null)
                    return false;

                ResetNativeUploadStats(record.RecordSlot, record.RecordVersion);
                int uploadRevision = TryGetNativePendingUploadState(
                    record.RecordSlot,
                    record.RecordVersion,
                    out ParticlePendingUploadState pendingState)
                    ? pendingState.Revision
                    : 0;
                bool hasInstanceRange = record.State.TryGetUploadRange(
                    forceFullUpload,
                    out int startIndex,
                    out int count,
                    out int columnMask,
                    out bool spanDataDirty);
                VividParticleGpuDataLayout gpuLayout = record.Batch.GpuLayout;
                uint sharedDataBits = forceFullUpload
                    ? gpuLayout.DataPerSharpBits
                    : record.State.GetPendingSharedDataBits();
                uint sharedDataFloat4Mask = forceFullUpload
                    ? SharedDataAllFloat4Mask
                    : record.State.GetPendingSharedDataFloat4Mask();
                bool hasSharedData = sharedDataBits != 0u;
                bool hasSpanData = spanDataDirty && gpuLayout.SpanSharedDataBlockBits != 0u;
                if (!ShouldQueueUploadRecordWork(hasInstanceRange, hasSharedData, hasSpanData))
                {
                    record.State.ClearUploadDirty();
                    return false;
                }

                ParticleRenderUploadSource uploadSource = default;
                bool hasUploadSource = !hasInstanceRange || record.State.TryCreateRenderUploadSource(
                    batchBaseIndex: 0,
                    batchDataOffset: 0,
                    bufferBase: null,
                    out uploadSource);
                if (hasInstanceRange && !hasUploadSource)
                {
                    record.State.ClearUploadDirty();
                    return false;
                }

                m_UploadRecordWorks.Add(new ParticleUploadRecordWork
                {
                    RecordSlot = record.RecordSlot,
                    RecordVersion = record.RecordVersion,
                    BatchIndex = record.Batch.BatchIndex,
                    StartIndex = startIndex,
                    Count = count,
                    ColumnMask = columnMask,
                    HasInstanceRange = hasInstanceRange ? 1 : 0,
                    HasUploadSource = hasInstanceRange ? 1 : 0,
                    HasSharedData = hasSharedData ? 1 : 0,
                    HasSpanData = hasSpanData ? 1 : 0,
                    SharedDataBits = sharedDataBits,
                    SharedDataFloat4Mask = sharedDataFloat4Mask,
                    UploadRevision = uploadRevision,
                    UploadSource = uploadSource,
                });
                return true;
            }

            private bool TryAddNativeUploadRecordWork(ParticleUploadRecordRef recordRef)
            {
                if (!TryGetNativeRendererRecord(
                        recordRef.RecordSlot,
                        recordRef.RecordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord)
                    || !TryGetNativePendingUploadState(
                        recordRef.RecordSlot,
                        recordRef.RecordVersion,
                        out ParticlePendingUploadState pendingState))
                {
                    return false;
                }

                pendingState.IsQueued = 0;
                ParticlePendingUploadRequest request = pendingState.Request;
                if (!request.HasData || dynamicRecord.BatchIndex < 0)
                {
                    m_NativePendingUploadStates[recordRef.RecordSlot] = pendingState;
                    return false;
                }

                dynamicRecord.LastUploadOperationCount = 0;
                dynamicRecord.LastUploadByteCount = 0;
                m_NativeRendererRecords[recordRef.RecordSlot] = dynamicRecord;
                m_NativePendingUploadStates[recordRef.RecordSlot] = pendingState;
                m_UploadRecordWorks.Add(new ParticleUploadRecordWork
                {
                    RecordSlot = recordRef.RecordSlot,
                    RecordVersion = recordRef.RecordVersion,
                    BatchIndex = dynamicRecord.BatchIndex,
                    StartIndex = request.StartIndex,
                    Count = request.Count,
                    ColumnMask = request.ColumnMask,
                    HasInstanceRange = request.HasInstanceRange,
                    HasUploadSource = request.HasUploadSource,
                    HasSharedData = request.HasSharedData,
                    HasSpanData = request.HasSpanData,
                    SharedDataBits = request.SharedDataBits,
                    SharedDataFloat4Mask = request.SharedDataFloat4Mask,
                    UploadRevision = pendingState.Revision,
                    UploadSource = request.UploadSource,
                });
                return true;
            }

            private bool DrainDirtyUploadBatchQueue()
            {
                if (!m_DirtyUploadBatchIndices.IsCreated || m_DirtyUploadBatchIndices.Length == 0)
                    return false;

                bool hasUpload = false;
                for (int dirtyIndex = 0; dirtyIndex < m_DirtyUploadBatchIndices.Length; dirtyIndex++)
                {
                    int dirtyBatchIndex = m_DirtyUploadBatchIndices[dirtyIndex];
                    if (!TryGetNativeDrawBatchRecord(
                            dirtyBatchIndex,
                            out ParticleNativeDrawBatchRecord nativeBatch))
                    {
                        m_LastInvalidDirtyUploadBatchQueueCount++;
                        continue;
                    }

                    nativeBatch.UploadDirtyQueued = 0;
                    m_NativeDrawBatchRecords[dirtyBatchIndex] = nativeBatch;
                    hasUpload |= TryAddUploadBatchWork(
                        dirtyBatchIndex,
                        nativeBatch,
                        forceFullUpload: false);
                }

                m_DirtyUploadBatchIndices.Clear();
                return hasUpload;
            }

            private bool TryAddUploadBatchWork(
                int batchIndex,
                ParticleNativeDrawBatchRecord nativeBatch,
                bool forceFullUpload)
            {
                if (nativeBatch.IsValid == 0 || batchIndex < 0)
                    return false;

                bool hasSharedValues = nativeBatch.SharedValueBufferInfoCount > 0;
                bool hasDirtySharedValues = hasSharedValues
                    && (forceFullUpload || nativeBatch.SharedValuesDirty != 0);
                if (nativeBatch.ZeroBlockDirty == 0 && !hasDirtySharedValues)
                    return false;

                ResetNativeUploadStats(
                    nativeBatch.OwnerRecordSlot,
                    nativeBatch.OwnerRecordVersion);
                m_UploadBatchWorks.Add(new ParticleUploadBatchWork
                {
                    BatchIndex = batchIndex,
                });
                return true;
            }

            private void ResetNativeUploadStats(int recordSlot, int recordVersion)
            {
                if (!TryGetNativeRendererRecord(
                        recordSlot,
                        recordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord))
                {
                    return;
                }

                dynamicRecord.LastUploadOperationCount = 0;
                dynamicRecord.LastUploadByteCount = 0;
                m_NativeRendererRecords[recordSlot] = dynamicRecord;
            }

            private bool TryGetBatch(int batchIndex, out ParticleDrawBatch batch)
            {
                if ((uint)batchIndex < (uint)m_DrawBatches.Count)
                {
                    batch = m_DrawBatches[batchIndex];
                    return batch != null && batch.BatchIndex == batchIndex;
                }

                batch = null;
                return false;
            }

            private bool TryGetNativeDrawBatchRecord(
                int batchIndex,
                out ParticleNativeDrawBatchRecord nativeBatch)
            {
                if (m_NativeDrawBatchRecords.IsCreated
                    && (uint)batchIndex < (uint)m_NativeDrawBatchRecords.Length)
                {
                    nativeBatch = m_NativeDrawBatchRecords[batchIndex];
                    return nativeBatch.IsValid != 0;
                }

                nativeBatch = default;
                return false;
            }

            private void RebuildNativeDrawBatchRecords()
            {
                if (!m_NativeDrawBatchRecords.IsCreated)
                {
                    m_NativeDrawBatchRecords =
                        new NativeList<ParticleNativeDrawBatchRecord>(16, Allocator.Persistent);
                }

                if (!m_NativeRecordCopyDescriptors.IsCreated)
                {
                    m_NativeRecordCopyDescriptors =
                        new NativeList<VividParticleGpuDataCopyDescriptor>(64, Allocator.Persistent);
                }

                if (!m_NativeSharedValueBufferInfos.IsCreated)
                {
                    m_NativeSharedValueBufferInfos =
                        new NativeList<VividParticleGpuBufferDataInfo>(16, Allocator.Persistent);
                }

                if (!m_NativePerSharpValueBufferInfos.IsCreated)
                {
                    m_NativePerSharpValueBufferInfos =
                        new NativeList<VividParticleGpuBufferDataInfo>(32, Allocator.Persistent);
                }
                m_NativeDrawBatchRecords.Clear();
                m_NativeRecordCopyDescriptors.Clear();
                m_NativeSharedValueBufferInfos.Clear();
                m_NativePerSharpValueBufferInfos.Clear();
                if (m_NativeDrawBatchRecords.Capacity < m_DrawBatches.Count)
                    m_NativeDrawBatchRecords.Capacity = m_DrawBatches.Count;
                if (m_NativeRecordCopyDescriptors.Capacity < m_LastRecordCopyDescriptorCount)
                    m_NativeRecordCopyDescriptors.Capacity = m_LastRecordCopyDescriptorCount;
                if (m_NativeSharedValueBufferInfos.Capacity < m_LastSharedValueBufferInfoCount)
                    m_NativeSharedValueBufferInfos.Capacity = m_LastSharedValueBufferInfoCount;
                if (m_NativePerSharpValueBufferInfos.Capacity < m_LastPerSharpValueBufferInfoCount)
                    m_NativePerSharpValueBufferInfos.Capacity = m_LastPerSharpValueBufferInfoCount;

                m_MaxPickingDrawBuildCommandCapacity = 0;
                m_MaxBatchDrawBuildCommandCapacity = 0;
                m_MaxMeshVisibleCountOutputCapacity = 0;
                m_MaxMeshBatchVisibleCountOutputCapacity = 0;
                int rendererRecordRefCursor = 0;
                int rendererRecordRefLength = m_RendererRecordRefs.IsCreated
                    ? m_RendererRecordRefs.Length
                    : 0;

                for (int batchIndex = 0; batchIndex < m_DrawBatches.Count; batchIndex++)
                {
                    ParticleDrawBatch batch = m_DrawBatches[batchIndex];
                    int meshCommandCount = GetBatchDrawMeshCommandCount(batch);
                    int ownerRecordSlot = -1;
                    int ownerRecordVersion = 0;
                    if (batch != null
                        && batch.RecordRefCount > 0
                        && m_EcsBatchRecordRefs.IsCreated
                        && (uint)batch.RecordRefStart < (uint)m_EcsBatchRecordRefs.Length)
                    {
                        ParticleRendererRecordRef ownerRef =
                            m_EcsBatchRecordRefs[batch.RecordRefStart];
                        ownerRecordSlot = ownerRef.RecordSlot;
                        ownerRecordVersion = ownerRef.RecordVersion;
                    }

                    while (rendererRecordRefCursor < rendererRecordRefLength
                        && m_RendererRecordRefs[rendererRecordRefCursor].BatchIndex < batchIndex)
                    {
                        rendererRecordRefCursor++;
                    }

                    int rendererRecordRefStart = rendererRecordRefCursor;
                    while (rendererRecordRefCursor < rendererRecordRefLength
                        && m_RendererRecordRefs[rendererRecordRefCursor].BatchIndex == batchIndex)
                    {
                        rendererRecordRefCursor++;
                    }

                    int rendererRecordRefCount =
                        rendererRecordRefCursor - rendererRecordRefStart;
                    int copyDescriptorStart = m_NativeRecordCopyDescriptors.Length;
                    int sharedValueStart = m_NativeSharedValueBufferInfos.Length;
                    int perSharpValueStart = m_NativePerSharpValueBufferInfos.Length;
                    if (batch?.GpuBufferInfos.IsCreated == true)
                    {
                        for (int descriptorIndex = 0;
                            descriptorIndex < batch.GpuBufferInfos.Length;
                            descriptorIndex++)
                        {
                            VividParticleGpuBufferDataInfo bufferInfo =
                                batch.GpuBufferInfos[descriptorIndex];
                            if (bufferInfo.DataInfo.CreatesRecordCopyDescriptor)
                                m_NativeRecordCopyDescriptors.Add(bufferInfo.CopyDescriptor);
                            if (bufferInfo.DataInfo.Role == VividParticleGpuDataRole.SharedValue)
                                m_NativeSharedValueBufferInfos.Add(bufferInfo);
                            else if (bufferInfo.DataInfo.Role == VividParticleGpuDataRole.PerSharpValue)
                                m_NativePerSharpValueBufferInfos.Add(bufferInfo);
                        }
                    }

                    int copyDescriptorCount =
                        m_NativeRecordCopyDescriptors.Length - copyDescriptorStart;
                    int sharedValueCount = m_NativeSharedValueBufferInfos.Length - sharedValueStart;
                    int perSharpValueCount = m_NativePerSharpValueBufferInfos.Length - perSharpValueStart;

                    m_NativeDrawBatchRecords.Add(new ParticleNativeDrawBatchRecord
                    {
                        IsValid = batch != null ? 1 : 0,
                        OwnerRecordSlot = ownerRecordSlot,
                        OwnerRecordVersion = ownerRecordVersion,
                        Layer = batch?.Key.Layer ?? 0,
                        SortingPriority = batch?.SortingPriority ?? 0,
                        BatchLayer = batch?.BatchLayer ?? 0,
                        ShadowCastingMode = (int)(batch?.ShadowCastingMode ?? ShadowCastingMode.Off),
                        MotionMode = (int)(batch?.MotionMode ?? MotionVectorGenerationMode.ForceNoMotion),
                        ReceiveShadows = batch?.ReceiveShadows == true ? 1 : 0,
                        StaticShadowCaster = batch?.StaticShadowCaster == true ? 1 : 0,
                        UsesPageBillboard = batch?.UsesPageBillboard == true ? 1 : 0,
                        RequiresSortingPositions = batch?.RequiresSortingPositions == true ? 1 : 0,
                        MeshCommandCount = meshCommandCount,
                        DataOffset = batch?.DataOffset ?? 0,
                        UploadColumnLayout = batch?.UploadColumnLayout ?? CreateEmptyUploadColumnLayout(),
                        RecordCopyDescriptorStart = copyDescriptorStart,
                        RecordCopyDescriptorCount = copyDescriptorCount,
                        SharedValueBufferInfoStart = sharedValueStart,
                        SharedValueBufferInfoCount = sharedValueCount,
                        PerSharpValueBufferInfoStart = perSharpValueStart,
                        PerSharpValueBufferInfoCount = perSharpValueCount,
                        SharedDataBufferInfo = batch?.SharedDataBufferInfo ?? default,
                        SpanSharedDataBufferInfo = batch?.SpanSharedDataBufferInfo ?? default,
                        HasSharedDataBufferInfo = batch?.HasSharedDataBufferInfo == true ? 1 : 0,
                        HasSpanSharedDataBufferInfo = batch?.HasSpanSharedDataBufferInfo == true ? 1 : 0,
                        DataPerSharpBits = batch?.GpuLayout.DataPerSharpBits ?? 0u,
                        RendererRecordRefStart = rendererRecordRefStart,
                        RendererRecordRefCount = rendererRecordRefCount,
                        CullingRecordStart = -1,
                        CullingRecordCount = 0,
                        MeshVisibleCountOffset = -1,
                        MeshVisibleCountCount = 0,
                        CullingMeshIdOffset = batch?.CullingMeshIdOffset ?? -1,
                        SingleMeshVisibleCapacity = 0,
                        RenderingLayerMask = batch?.Key.RenderingLayerMask ?? 0u,
                        SceneCullingMask = batch?.SceneCullingMask ?? 0UL,
                        BatchId = batch?.BatchId ?? BatchID.Null,
                        MaterialId = batch?.MaterialId ?? default,
                        ZeroBlockDirty = 1,
                        SharedValuesDirty = 0,
                        UploadDirtyQueued = 0,
                    });
                    m_MaxBatchDrawBuildCommandCapacity += meshCommandCount;
                    m_MaxPickingDrawBuildCommandCapacity +=
                        Mathf.Max(0, batch?.RecordRefCount ?? 0) * meshCommandCount;
                    if (meshCommandCount > 1)
                    {
                        m_MaxMeshVisibleCountOutputCapacity +=
                            rendererRecordRefCount * meshCommandCount;
                        m_MaxMeshBatchVisibleCountOutputCapacity += meshCommandCount;
                    }
                }

                if (m_DirtyUploadBatchIndices.IsCreated)
                    m_DirtyUploadBatchIndices.Clear();
            }

            private void EnsureNativeUploadQueues()
            {
                if (!m_DirtyUploadRecords.IsCreated)
                    m_DirtyUploadRecords = new NativeList<ParticleUploadRecordRef>(64, Allocator.Persistent);

                if (!m_DirtyUploadBatchIndices.IsCreated)
                    m_DirtyUploadBatchIndices = new NativeList<int>(16, Allocator.Persistent);

                if (!m_NativeRecordCopyDescriptors.IsCreated)
                {
                    m_NativeRecordCopyDescriptors =
                        new NativeList<VividParticleGpuDataCopyDescriptor>(64, Allocator.Persistent);
                }

                if (!m_NativeSharedValueBufferInfos.IsCreated)
                {
                    m_NativeSharedValueBufferInfos =
                        new NativeList<VividParticleGpuBufferDataInfo>(16, Allocator.Persistent);
                }

                if (!m_NativePerSharpValueBufferInfos.IsCreated)
                {
                    m_NativePerSharpValueBufferInfos =
                        new NativeList<VividParticleGpuBufferDataInfo>(32, Allocator.Persistent);
                }

                if (!m_UploadRecordWorks.IsCreated)
                    m_UploadRecordWorks = new NativeList<ParticleUploadRecordWork>(64, Allocator.Persistent);

                if (!m_UploadBatchWorks.IsCreated)
                    m_UploadBatchWorks = new NativeList<ParticleUploadBatchWork>(16, Allocator.Persistent);

                if (!m_UploadPageRangeWorks.IsCreated)
                {
                    m_UploadPageRangeWorks =
                        new NativeList<ParticleRenderUploadPageRangeWork>(64, Allocator.Persistent);
                }

                if (!m_TransformUploadPageWorks.IsCreated)
                    m_TransformUploadPageWorks = new NativeList<ParticleRenderUploadPageWork>(128, Allocator.Persistent);

                if (!m_ColorUploadPageWorks.IsCreated)
                    m_ColorUploadPageWorks = new NativeList<ParticleRenderUploadPageWork>(32, Allocator.Persistent);

                if (!m_VelocityStretchUploadPageWorks.IsCreated)
                    m_VelocityStretchUploadPageWorks = new NativeList<ParticleRenderUploadPageWork>(32, Allocator.Persistent);

                if (!m_UVUploadPageWorks.IsCreated)
                    m_UVUploadPageWorks = new NativeList<ParticleRenderUploadPageWork>(32, Allocator.Persistent);

                if (!m_CustomDataUploadPageWorks.IsCreated)
                    m_CustomDataUploadPageWorks = new NativeList<ParticleRenderUploadPageWork>(32, Allocator.Persistent);

                if (!m_MeshIndexUploadPageWorks.IsCreated)
                    m_MeshIndexUploadPageWorks = new NativeList<ParticleRenderUploadPageWork>(32, Allocator.Persistent);

                if (!m_SharedDataWorks.IsCreated)
                    m_SharedDataWorks = new NativeList<ParticleRenderSharedDataWork>(64, Allocator.Persistent);

                if (!m_GroupedSharedDataWorks.IsCreated)
                {
                    m_GroupedSharedDataWorks =
                        new NativeList<ParticleRenderSharedDataWork>(64, Allocator.Persistent);
                }

                if (!m_SharedDataWorkGroups.IsCreated)
                    m_SharedDataWorkGroups = new NativeList<int2>(16, Allocator.Persistent);

                if (!m_SharedDataWorkBatchCursors.IsCreated)
                    m_SharedDataWorkBatchCursors = new NativeList<int>(16, Allocator.Persistent);

                if (!m_SharedDataWorkGroupBuildResult.IsCreated)
                {
                    m_SharedDataWorkGroupBuildResult = new NativeArray<int>(
                        1,
                        Allocator.Persistent,
                        NativeArrayOptions.ClearMemory);
                }

                if (!m_UploadCopyWorks.IsCreated)
                    m_UploadCopyWorks = new NativeList<ParticleGpuDataCopyWork>(128, Allocator.Persistent);

                if (!m_UploadCopyCollectWorks.IsCreated)
                {
                    m_UploadCopyCollectWorks =
                        new NativeList<ParticleGpuDataCopyCollectWork>(64, Allocator.Persistent);
                }

                if (!m_UploadCopyCollectResults.IsCreated)
                {
                    m_UploadCopyCollectResults =
                        new NativeList<ParticleGpuDataCopyCollectResult>(64, Allocator.Persistent);
                }

                if (!m_UploadCopyCompactResult.IsCreated)
                {
                    m_UploadCopyCompactResult =
                        new NativeArray<ParticleGpuDataCopyCompactResult>(
                            1,
                            Allocator.Persistent,
                            NativeArrayOptions.ClearMemory);
                }
            }

            private void DisposeNativeUploadQueues()
            {
                ClearPendingUploadViews();

                if (m_DirtyUploadRecords.IsCreated)
                    m_DirtyUploadRecords.Dispose();

                if (m_DirtyUploadBatchIndices.IsCreated)
                    m_DirtyUploadBatchIndices.Dispose();

                if (m_NativeDrawBatchRecords.IsCreated)
                    m_NativeDrawBatchRecords.Dispose();

                if (m_NativeRecordCopyDescriptors.IsCreated)
                    m_NativeRecordCopyDescriptors.Dispose();

                if (m_NativeSharedValueBufferInfos.IsCreated)
                    m_NativeSharedValueBufferInfos.Dispose();

                if (m_NativePerSharpValueBufferInfos.IsCreated)
                    m_NativePerSharpValueBufferInfos.Dispose();

                if (m_UploadRecordWorks.IsCreated)
                    m_UploadRecordWorks.Dispose();

                if (m_UploadBatchWorks.IsCreated)
                    m_UploadBatchWorks.Dispose();

                if (m_UploadPageRangeWorks.IsCreated)
                    m_UploadPageRangeWorks.Dispose();

                if (m_TransformUploadPageWorks.IsCreated)
                    m_TransformUploadPageWorks.Dispose();

                if (m_ColorUploadPageWorks.IsCreated)
                    m_ColorUploadPageWorks.Dispose();

                if (m_VelocityStretchUploadPageWorks.IsCreated)
                    m_VelocityStretchUploadPageWorks.Dispose();

                if (m_UVUploadPageWorks.IsCreated)
                    m_UVUploadPageWorks.Dispose();

                if (m_CustomDataUploadPageWorks.IsCreated)
                    m_CustomDataUploadPageWorks.Dispose();

                if (m_MeshIndexUploadPageWorks.IsCreated)
                    m_MeshIndexUploadPageWorks.Dispose();

                if (m_SharedDataWorks.IsCreated)
                    m_SharedDataWorks.Dispose();

                if (m_GroupedSharedDataWorks.IsCreated)
                    m_GroupedSharedDataWorks.Dispose();

                if (m_SharedDataWorkGroups.IsCreated)
                    m_SharedDataWorkGroups.Dispose();

                if (m_SharedDataWorkBatchCursors.IsCreated)
                    m_SharedDataWorkBatchCursors.Dispose();

                if (m_SharedDataWorkGroupBuildResult.IsCreated)
                    m_SharedDataWorkGroupBuildResult.Dispose();

                if (m_UploadCopyWorks.IsCreated)
                    m_UploadCopyWorks.Dispose();

                if (m_UploadCopyCollectWorks.IsCreated)
                    m_UploadCopyCollectWorks.Dispose();

                if (m_UploadCopyCollectResults.IsCreated)
                    m_UploadCopyCollectResults.Dispose();

                if (m_UploadCopyCompactResult.IsCreated)
                    m_UploadCopyCompactResult.Dispose();

                if (m_NativePendingUploadStates.IsCreated)
                    m_NativePendingUploadStates.Dispose();

                m_DirtyUploadRecords = default;
                m_DirtyUploadBatchIndices = default;
                m_NativeDrawBatchRecords = default;
                m_NativeRecordCopyDescriptors = default;
                m_NativeSharedValueBufferInfos = default;
                m_NativePerSharpValueBufferInfos = default;
                m_UploadRecordWorks = default;
                m_UploadBatchWorks = default;
                m_UploadPageRangeWorks = default;
                m_TransformUploadPageWorks = default;
                m_ColorUploadPageWorks = default;
                m_VelocityStretchUploadPageWorks = default;
                m_UVUploadPageWorks = default;
                m_CustomDataUploadPageWorks = default;
                m_MeshIndexUploadPageWorks = default;
                m_SharedDataWorks = default;
                m_GroupedSharedDataWorks = default;
                m_SharedDataWorkGroups = default;
                m_SharedDataWorkBatchCursors = default;
                m_SharedDataWorkGroupBuildResult = default;
                m_UploadCopyWorks = default;
                m_UploadCopyCollectWorks = default;
                m_UploadCopyCollectResults = default;
                m_UploadCopyCompactResult = default;
                m_NativePendingUploadStates = default;
                m_PendingRenderJobFlags = 0u;
                m_UploadCopyWorksAreSorted = true;
                m_HasPendingUploadCopyCollect = false;
            }

            private void EnsureNativeBoundsLayout()
            {
                if (!m_BoundsPageWorks.IsCreated)
                    m_BoundsPageWorks = new NativeList<ParticleBoundsPageWork>(64, Allocator.Persistent);

                if (!m_BoundsWorkBuildInputs.IsCreated)
                {
                    m_BoundsWorkBuildInputs =
                        new NativeList<ParticleBoundsWorkBuildInput>(16, Allocator.Persistent);
                }

                if (!m_BoundsRecordWorks.IsCreated)
                    m_BoundsRecordWorks = new NativeList<ParticleBoundsRecordReduceWork>(16, Allocator.Persistent);

                if (!m_BoundsNativeCollectResult.IsCreated)
                {
                    m_BoundsNativeCollectResult = new NativeArray<int>(
                        2,
                        Allocator.Persistent,
                        NativeArrayOptions.ClearMemory);
                }
            }

            private void EnsureBoundsResultCapacity(int pageCount, int recordCount)
            {
                pageCount = Mathf.Max(1, pageCount);
                recordCount = Mathf.Max(1, recordCount);

                if (!m_BoundsPageResults.IsCreated || m_BoundsPageResults.Length < pageCount)
                {
                    if (m_BoundsPageResults.IsCreated)
                        m_BoundsPageResults.Dispose();

                    m_BoundsPageResults = new NativeArray<ParticleBoundsData>(
                        pageCount,
                        Allocator.Persistent,
                        NativeArrayOptions.UninitializedMemory);
                }

                if (!m_BoundsRecordResults.IsCreated || m_BoundsRecordResults.Length < recordCount)
                {
                    if (m_BoundsRecordResults.IsCreated)
                        m_BoundsRecordResults.Dispose();

                    m_BoundsRecordResults = new NativeArray<ParticleBoundsRecordResult>(
                        recordCount,
                        Allocator.Persistent,
                        NativeArrayOptions.UninitializedMemory);
                }
            }

            private void DisposeNativeBoundsLayout()
            {
                CompletePendingBoundsUpdates();

                if (m_BoundsPageWorks.IsCreated)
                    m_BoundsPageWorks.Dispose();

                if (m_BoundsWorkBuildInputs.IsCreated)
                    m_BoundsWorkBuildInputs.Dispose();

                if (m_BoundsRecordWorks.IsCreated)
                    m_BoundsRecordWorks.Dispose();

                if (m_BoundsPageResults.IsCreated)
                    m_BoundsPageResults.Dispose();

                if (m_BoundsRecordResults.IsCreated)
                    m_BoundsRecordResults.Dispose();

                if (m_BoundsNativeCollectResult.IsCreated)
                    m_BoundsNativeCollectResult.Dispose();

                m_BoundsPageWorks = default;
                m_BoundsWorkBuildInputs = default;
                m_BoundsRecordWorks = default;
                m_BoundsPageResults = default;
                m_BoundsRecordResults = default;
                m_BoundsNativeCollectResult = default;
                m_PendingBoundsCollectHandle = default;
                m_PendingBoundsUsesNativeCollect = false;
            }

            private void EnsureNativeCullingLayout()
            {
                if (!m_NativeCullingRecords.IsCreated)
                    m_NativeCullingRecords = new NativeList<ParticleCullingRecord>(64, Allocator.Persistent);

                if (!m_NativeDrawCommandInputs.IsCreated)
                    m_NativeDrawCommandInputs = new NativeList<ParticleDrawCommandInput>(16, Allocator.Persistent);

                if (!m_NativeDrawRangeInputs.IsCreated)
                    m_NativeDrawRangeInputs = new NativeList<ParticleDrawRangeInput>(16, Allocator.Persistent);

                if (!m_NativeLightDrawCommandInputs.IsCreated)
                    m_NativeLightDrawCommandInputs = new NativeList<ParticleDrawCommandInput>(16, Allocator.Persistent);

                if (!m_NativeLightDrawRangeInputs.IsCreated)
                    m_NativeLightDrawRangeInputs = new NativeList<ParticleDrawRangeInput>(16, Allocator.Persistent);

                if (!m_NativePickingDrawCommandInputs.IsCreated)
                    m_NativePickingDrawCommandInputs = new NativeList<ParticleDrawCommandInput>(16, Allocator.Persistent);

                if (!m_NativePickingDrawRangeInputs.IsCreated)
                    m_NativePickingDrawRangeInputs = new NativeList<ParticleDrawRangeInput>(16, Allocator.Persistent);

                if (!m_NativeSelectionDrawCommandInputs.IsCreated)
                    m_NativeSelectionDrawCommandInputs = new NativeList<ParticleDrawCommandInput>(16, Allocator.Persistent);

                if (!m_NativeSelectionDrawRangeInputs.IsCreated)
                    m_NativeSelectionDrawRangeInputs = new NativeList<ParticleDrawRangeInput>(16, Allocator.Persistent);

                if (!m_MeshVisibleCountWorks.IsCreated)
                    m_MeshVisibleCountWorks = new NativeList<ParticleMeshVisibleCountWork>(16, Allocator.Persistent);

                if (!m_MeshVisibleRecordCountRefs.IsCreated)
                    m_MeshVisibleRecordCountRefs = new NativeList<ParticleMeshVisibleRecordCountRef>(64, Allocator.Persistent);

                if (!m_MeshVisibleBatchReduceWorks.IsCreated)
                    m_MeshVisibleBatchReduceWorks = new NativeList<ParticleMeshVisibleBatchReduceWork>(16, Allocator.Persistent);

                if (!m_CullingRecordBuildWorks.IsCreated)
                    m_CullingRecordBuildWorks = new NativeList<ParticleCullingRecordBuildWork>(64, Allocator.Persistent);

                if (!m_EcsBatchRecordRefs.IsCreated)
                    m_EcsBatchRecordRefs = new NativeList<ParticleRendererRecordRef>(64, Allocator.Persistent);

                if (!m_RendererRecordRefs.IsCreated)
                    m_RendererRecordRefs = new NativeList<ParticleRendererRecordRef>(64, Allocator.Persistent);

                if (!m_PickingDrawBuildWorks.IsCreated)
                    m_PickingDrawBuildWorks = new NativeList<ParticlePickingDrawBuildWork>(64, Allocator.Persistent);

                if (!m_BatchDrawBuildWorks.IsCreated)
                    m_BatchDrawBuildWorks = new NativeList<ParticleBatchDrawBuildWork>(16, Allocator.Persistent);

                if (!m_CullingBatchMeshIds.IsCreated)
                    m_CullingBatchMeshIds = new NativeList<BatchMeshID>(16, Allocator.Persistent);

                if (!m_PickingDrawBuildResult.IsCreated)
                {
                    m_PickingDrawBuildResult = new NativeArray<ParticlePickingDrawBuildResult>(
                        1,
                        Allocator.Persistent,
                        NativeArrayOptions.ClearMemory);
                }

                if (!m_BatchDrawBuildResult.IsCreated)
                {
                    m_BatchDrawBuildResult = new NativeArray<ParticleBatchDrawBuildResult>(
                        1,
                        Allocator.Persistent,
                        NativeArrayOptions.ClearMemory);
                }

                if (!m_CullingLayoutCollectResult.IsCreated)
                {
                    m_CullingLayoutCollectResult =
                        new NativeArray<ParticleCullingLayoutCollectResult>(
                            1,
                            Allocator.Persistent,
                            NativeArrayOptions.ClearMemory);
                }

                if (!m_MeshVisibleCollectResult.IsCreated)
                {
                    m_MeshVisibleCollectResult =
                        new NativeArray<ParticleMeshVisibleCollectResult>(
                            1,
                            Allocator.Persistent,
                            NativeArrayOptions.ClearMemory);
                }
            }

            private void EnsureMeshVisibleCountCapacity(int count)
            {
                count = Mathf.Max(1, count);
                if (m_MeshVisibleCounts.IsCreated && m_MeshVisibleCounts.Length >= count)
                    return;

                if (m_MeshVisibleCounts.IsCreated)
                    m_MeshVisibleCounts.Dispose();

                m_MeshVisibleCounts = new NativeArray<int>(
                    count,
                    Allocator.Persistent,
                    NativeArrayOptions.UninitializedMemory);
            }

            private void EnsureMeshBatchVisibleCountCapacity(int count)
            {
                count = Mathf.Max(1, count);
                if (m_MeshBatchVisibleCounts.IsCreated && m_MeshBatchVisibleCounts.Length >= count)
                    return;

                if (m_MeshBatchVisibleCounts.IsCreated)
                    m_MeshBatchVisibleCounts.Dispose();

                m_MeshBatchVisibleCounts = new NativeArray<int>(
                    count,
                    Allocator.Persistent,
                    NativeArrayOptions.UninitializedMemory);
            }

            private void DisposeNativeCullingLayout()
            {
                DrainCullingResults();
                CompletePendingMeshVisibleCountGraph();

                if (m_NativeCullingRecords.IsCreated)
                    m_NativeCullingRecords.Dispose();

                if (m_NativeDrawCommandInputs.IsCreated)
                    m_NativeDrawCommandInputs.Dispose();

                if (m_NativeDrawRangeInputs.IsCreated)
                    m_NativeDrawRangeInputs.Dispose();

                if (m_NativeLightDrawCommandInputs.IsCreated)
                    m_NativeLightDrawCommandInputs.Dispose();

                if (m_NativeLightDrawRangeInputs.IsCreated)
                    m_NativeLightDrawRangeInputs.Dispose();

                if (m_NativePickingDrawCommandInputs.IsCreated)
                    m_NativePickingDrawCommandInputs.Dispose();

                if (m_NativePickingDrawRangeInputs.IsCreated)
                    m_NativePickingDrawRangeInputs.Dispose();

                if (m_NativeSelectionDrawCommandInputs.IsCreated)
                    m_NativeSelectionDrawCommandInputs.Dispose();

                if (m_NativeSelectionDrawRangeInputs.IsCreated)
                    m_NativeSelectionDrawRangeInputs.Dispose();

                if (m_MeshVisibleCountWorks.IsCreated)
                    m_MeshVisibleCountWorks.Dispose();

                if (m_MeshVisibleRecordCountRefs.IsCreated)
                    m_MeshVisibleRecordCountRefs.Dispose();

                if (m_MeshVisibleBatchReduceWorks.IsCreated)
                    m_MeshVisibleBatchReduceWorks.Dispose();

                if (m_CullingRecordBuildWorks.IsCreated)
                    m_CullingRecordBuildWorks.Dispose();

                if (m_EcsBatchRecordRefs.IsCreated)
                    m_EcsBatchRecordRefs.Dispose();

                if (m_RendererRecordRefs.IsCreated)
                    m_RendererRecordRefs.Dispose();

                if (m_NativeRendererRecords.IsCreated)
                    m_NativeRendererRecords.Dispose();

                if (m_PickingDrawBuildWorks.IsCreated)
                    m_PickingDrawBuildWorks.Dispose();

                if (m_BatchDrawBuildWorks.IsCreated)
                    m_BatchDrawBuildWorks.Dispose();

                if (m_CullingBatchMeshIds.IsCreated)
                    m_CullingBatchMeshIds.Dispose();

                if (m_MeshVisibleCounts.IsCreated)
                    m_MeshVisibleCounts.Dispose();

                if (m_MeshBatchVisibleCounts.IsCreated)
                    m_MeshBatchVisibleCounts.Dispose();

                if (m_PickingDrawBuildResult.IsCreated)
                    m_PickingDrawBuildResult.Dispose();

                if (m_BatchDrawBuildResult.IsCreated)
                    m_BatchDrawBuildResult.Dispose();

                if (m_CullingLayoutCollectResult.IsCreated)
                    m_CullingLayoutCollectResult.Dispose();

                if (m_MeshVisibleCollectResult.IsCreated)
                    m_MeshVisibleCollectResult.Dispose();

                m_NativeCullingRecords = default;
                m_NativeCullingRecordLength = 0;
                m_NativeDrawCommandInputs = default;
                m_NativeDrawRangeInputs = default;
                m_NativeLightDrawCommandInputs = default;
                m_NativeLightDrawRangeInputs = default;
                m_NativePickingDrawCommandInputs = default;
                m_NativePickingDrawRangeInputs = default;
                m_NativeSelectionDrawCommandInputs = default;
                m_NativeSelectionDrawRangeInputs = default;
                m_MeshVisibleCountWorks = default;
                m_MeshVisibleRecordCountRefs = default;
                m_MeshVisibleBatchReduceWorks = default;
                m_CullingRecordBuildWorks = default;
                m_EcsBatchRecordRefs = default;
                m_RendererRecordRefs = default;
                m_NativeRendererRecords = default;
                m_PickingDrawBuildWorks = default;
                m_BatchDrawBuildWorks = default;
                m_CullingBatchMeshIds = default;
                m_MeshVisibleCounts = default;
                m_MeshBatchVisibleCounts = default;
                m_PickingDrawBuildResult = default;
                m_BatchDrawBuildResult = default;
                m_CullingLayoutCollectResult = default;
                m_MeshVisibleCollectResult = default;
                m_MeshVisibleRendererRecordRefsView = default;
                m_MeshVisibleRendererRecordsView = default;
                m_MeshVisibleDrawBatchesView = default;
                m_MeshVisibleRecordCountRefsView = default;
                m_NativeVisibleInstanceCapacity = 0;
                m_NativeSortingPositionCapacity = 0;
                m_NativeLightVisibleInstanceCapacity = 0;
                m_NativePickingVisibleInstanceCapacity = 0;
                m_NativeSelectionVisibleInstanceCapacity = 0;
                m_MeshVisibleCountLength = 0;
                m_MeshBatchVisibleCountLength = 0;
                m_PickingDrawBuildCommandCapacity = 0;
                m_BatchDrawBuildCommandCapacity = 0;
                m_CullingPageBoundsCount = 0;
                m_BoundsRequiredPageCapacity = 0;
                m_PendingCullingRecordBuildHandle = default;
                m_HasPendingCullingRecordBuild = false;
                m_PendingMeshVisibleCountHandle = default;
                m_HasPendingMeshVisibleCount = false;
            }

            private void AddPendingUploadCopyOperations()
            {
                m_LastMergedUploadCopyWorkCount = 0;
                if (m_UploadCopyWorks.Length > 1 && !m_UploadCopyWorksAreSorted)
                {
                    m_UploadCopyWorks.Sort();
                    m_LastUploadCopySortCount++;
                }

                bool hasPendingRange = false;
                int pendingByteOffset = 0;
                int pendingByteCount = 0;
                for (int workIndex = 0; workIndex < m_UploadCopyWorks.Length; workIndex++)
                {
                    ParticleGpuDataCopyWork work = m_UploadCopyWorks[workIndex];
                    if (work.ByteCount <= 0)
                        continue;

                    m_LastUploadDataBits |= work.DataBit;

                    int alignedByteCount = AlignTo4(work.ByteCount);
                    if (!hasPendingRange)
                    {
                        pendingByteOffset = work.ByteOffset;
                        pendingByteCount = alignedByteCount;
                        hasPendingRange = true;
                        continue;
                    }

                    if (CanMergeUploadCopyOperations(
                            pendingByteOffset,
                            pendingByteOffset,
                            pendingByteCount,
                            work.ByteOffset,
                            work.ByteOffset))
                    {
                        pendingByteCount += alignedByteCount;
                        continue;
                    }

                    AddMergedUploadCopyOperation(pendingByteOffset, pendingByteCount);
                    pendingByteOffset = work.ByteOffset;
                    pendingByteCount = alignedByteCount;
                }

                if (hasPendingRange)
                    AddMergedUploadCopyOperation(pendingByteOffset, pendingByteCount);
            }

            private void AddMergedUploadCopyOperation(int byteOffset, int byteCount)
            {
                if (byteCount <= 0)
                    return;

                m_GPUBuffer.AddCopyOperation(byteOffset, byteOffset, byteCount);
                m_LastMergedUploadCopyWorkCount++;
            }

            private void AddGpuDataCopyCollectWork(
                ParticleNativeDrawBatchRecord nativeBatch,
                ParticleUploadRecordWork uploadWork,
                ParticleRendererDynamicRecord dynamicRecord,
                int instanceCount,
                int sharedStartIndex,
                int sharedCount)
            {
                int descriptorCount = math.max(0, nativeBatch.RecordCopyDescriptorCount);
                if (descriptorCount <= 0)
                    return;

                int outputCapacity = descriptorCount * MaxSharedDataCopyRangeCount;
                m_UploadCopyCollectWorks.Add(new ParticleGpuDataCopyCollectWork
                {
                    UploadWork = uploadWork,
                    DynamicRecord = dynamicRecord,
                    BatchDataOffset = nativeBatch.DataOffset,
                    DescriptorStart = nativeBatch.RecordCopyDescriptorStart,
                    DescriptorCount = descriptorCount,
                    InstanceCount = instanceCount,
                    SharedStartIndex = sharedStartIndex,
                    SharedCount = sharedCount,
                    OutputStart = m_UploadCopyWorks.Length + m_UploadCopyCollectOutputCapacity,
                    OutputCapacity = outputCapacity,
                });
                m_UploadCopyCollectOutputCapacity += outputCapacity;
            }

            private JobHandle ScheduleUploadCopyCollectGraph()
            {
                int workCount = m_UploadCopyCollectWorks.Length;
                m_LastUploadCopyCollectWorkCount = workCount;
                if (workCount <= 0)
                {
                    m_LastUploadCopyWorkCount = m_UploadCopyWorks.Length;
                    m_HasPendingUploadCopyCollect = false;
                    return default;
                }

                m_UploadCopyCollectResults.ResizeUninitialized(workCount);
                int outputCapacity = m_UploadCopyWorks.Length + m_UploadCopyCollectOutputCapacity;
                m_UploadCopyWorks.ResizeUninitialized(outputCapacity);
                m_UploadCopyCompactResult[0] = default;
                JobHandle buildHandle = new ParticleGpuDataCopyCollectJob
                {
                    Works = m_UploadCopyCollectWorks.AsArray(),
                    CopyDescriptors = m_NativeRecordCopyDescriptors.AsArray(),
                    CopyWorks = m_UploadCopyWorks.AsArray(),
                    Results = m_UploadCopyCollectResults.AsArray(),
                }.Schedule(workCount, innerloopBatchCount: 1);
                JobHandle compactHandle = new ParticleGpuDataCopyCompactJob
                {
                    CopyWorks = m_UploadCopyWorks.AsArray(),
                    InitialIsSorted = m_UploadCopyWorksAreSorted ? 1 : 0,
                    Result = m_UploadCopyCompactResult,
                }.Schedule(buildHandle);
                m_HasPendingUploadCopyCollect = true;
                return compactHandle;
            }

            private void ApplyUploadCopyCollectResult()
            {
                if (!m_HasPendingUploadCopyCollect)
                    return;

                ParticleGpuDataCopyCompactResult compactResult = m_UploadCopyCompactResult[0];
                m_UploadCopyWorks.ResizeUninitialized(math.clamp(
                    compactResult.ValidCount,
                    0,
                    m_UploadCopyWorks.Length));
                m_UploadCopyWorksAreSorted = compactResult.IsSorted != 0;
                m_LastUploadCopyWorkCount = m_UploadCopyWorks.Length;
                for (int workIndex = 0; workIndex < m_UploadCopyCollectWorks.Length; workIndex++)
                {
                    ParticleGpuDataCopyCollectWork work = m_UploadCopyCollectWorks[workIndex];
                    ParticleGpuDataCopyCollectResult result = m_UploadCopyCollectResults[workIndex];
                    m_LastSharedDataFloat4Mask |= result.SharedDataFloat4Mask;
                    if (!TryGetNativeRendererRecord(
                            work.UploadWork.RecordSlot,
                            work.UploadWork.RecordVersion,
                            out ParticleRendererDynamicRecord dynamicRecord))
                    {
                        continue;
                    }

                    dynamicRecord.LastUploadOperationCount += result.OperationCount;
                    dynamicRecord.LastUploadByteCount += result.ByteCount;
                    m_NativeRendererRecords[work.UploadWork.RecordSlot] = dynamicRecord;
                }

                m_HasPendingUploadCopyCollect = false;
            }

            private void AddUploadPageWorks(
                ParticleRenderUploadColumnLayout layout,
                ParticleRenderUploadSource source,
                int startIndex,
                int count,
                int columnMask)
            {
                if (!layout.HasColumns)
                    return;

                columnMask &= layout.ColumnMask;
                if (columnMask == 0)
                    return;

                ParticleRenderJobFlags pageRenderJobFlags =
                    layout.GetRenderJobFlagsForColumnMask(columnMask);
                int endIndex = startIndex + count;
                int firstPageIndex = startIndex / BillboardPageSize;
                int lastPageIndex = (endIndex - 1) / BillboardPageSize;
                int pageCount = lastPageIndex - firstPageIndex + 1;
                if (pageCount <= 0)
                    return;

                var rangeWork = new ParticleRenderUploadPageRangeWork
                {
                    Source = source,
                    Layout = layout,
                    StartIndex = startIndex,
                    Count = count,
                    ColumnMask = columnMask,
                    PageCount = pageCount,
                    TransformOutputOffset = ReserveUploadPageWorkRange(
                        m_TransformUploadPageWorks,
                        pageRenderJobFlags,
                        ParticleRenderJobFlags.TransformUpload,
                        pageCount),
                    ColorOutputOffset = ReserveUploadPageWorkRange(
                        m_ColorUploadPageWorks,
                        pageRenderJobFlags,
                        ParticleRenderJobFlags.ColorUpload,
                        pageCount),
                    VelocityStretchOutputOffset = ReserveUploadPageWorkRange(
                        m_VelocityStretchUploadPageWorks,
                        pageRenderJobFlags,
                        ParticleRenderJobFlags.VelocityStretchUpload,
                        pageCount),
                    UVOutputOffset = ReserveUploadPageWorkRange(
                        m_UVUploadPageWorks,
                        pageRenderJobFlags,
                        ParticleRenderJobFlags.UVUpload,
                        pageCount),
                    CustomDataOutputOffset = ReserveUploadPageWorkRange(
                        m_CustomDataUploadPageWorks,
                        pageRenderJobFlags,
                        ParticleRenderJobFlags.CustomDataUpload,
                        pageCount),
                    MeshIndexOutputOffset = ReserveUploadPageWorkRange(
                        m_MeshIndexUploadPageWorks,
                        pageRenderJobFlags,
                        ParticleRenderJobFlags.MeshIndexUpload,
                        pageCount),
                };
                m_UploadPageRangeWorks.Add(rangeWork);
                m_LastUploadColumnMask |= columnMask;
                m_LastUploadPageWorkCount += pageCount;
                m_PendingRenderJobFlags |= (uint)pageRenderJobFlags;
                uint renderKernelFlags = source.RenderKernelFlags;
                m_LastRenderKernelFlags |= renderKernelFlags;
                if ((pageRenderJobFlags & ParticleRenderJobFlags.TransformUpload) != 0
                    && (renderKernelFlags & (uint)(
                        VividParticleModuleFlags.SizeOverLifetime
                        | VividParticleModuleFlags.RotationOverLifetime)) != 0u)
                {
                    m_LastAnimatedTransformPageWorkCount += pageCount;
                }

                if ((pageRenderJobFlags & ParticleRenderJobFlags.ColorUpload) != 0
                    && (renderKernelFlags & (uint)VividParticleModuleFlags.ColorOverLifetime) != 0u)
                {
                    m_LastAnimatedColorPageWorkCount += pageCount;
                }

                if ((pageRenderJobFlags & ParticleRenderJobFlags.VelocityStretchUpload) != 0
                    && (renderKernelFlags & (uint)VividParticleModuleFlags.VelocityOverLifetime) != 0u)
                {
                    m_LastAnimatedVelocityPageWorkCount += pageCount;
                }
            }

            private NativeList<ParticleRenderUploadPageWork> GetUploadPageWorks(
                ParticleRenderPageJobModule module)
            {
                return module switch
                {
                    ParticleRenderPageJobModule.Transform => m_TransformUploadPageWorks,
                    ParticleRenderPageJobModule.Color => m_ColorUploadPageWorks,
                    ParticleRenderPageJobModule.VelocityStretch => m_VelocityStretchUploadPageWorks,
                    ParticleRenderPageJobModule.UV => m_UVUploadPageWorks,
                    ParticleRenderPageJobModule.CustomData => m_CustomDataUploadPageWorks,
                    ParticleRenderPageJobModule.MeshIndex => m_MeshIndexUploadPageWorks,
                    _ => default,
                };
            }

            private static int ReserveUploadPageWorkRange(
                NativeList<ParticleRenderUploadPageWork> works,
                ParticleRenderJobFlags enabledFlags,
                ParticleRenderJobFlags requiredFlag,
                int count)
            {
                if (!works.IsCreated || count <= 0 || (enabledFlags & requiredFlag) == 0)
                    return -1;

                int offset = works.Length;
                works.ResizeUninitialized(offset + count);
                return offset;
            }

            private static ParticleRenderUploadColumnLayout CreateEmptyUploadColumnLayout()
            {
                return new ParticleRenderUploadColumnLayout
                {
                    ColumnMask = 0,
                    RenderJobFlags = ParticleRenderJobFlags.None,
                    TransformUploadColumnMask = 0,
                    ColorUploadColumnMask = 0,
                    VelocityStretchUploadColumnMask = 0,
                    ExtraDataUploadColumnMask = 0,
                    PositionSizeByteOffset = -1,
                    BaseColorByteOffset = -1,
                    RotationByteOffset = -1,
                    VelocityStretchByteOffset = -1,
                    ScaleByteOffset = -1,
                    UVByteOffset = -1,
                    CustomData1ByteOffset = -1,
                    CustomData2ByteOffset = -1,
                    MeshIndexByteOffset = -1,
                    UVUploadColumnMask = 0,
                    CustomDataUploadColumnMask = 0,
                    MeshIndexUploadColumnMask = 0,
                };
            }

            private static void SetUploadColumnLayoutOffset(
                ref ParticleRenderUploadColumnLayout layout,
                VividParticleGpuDataInfo dataInfo,
                int byteOffset)
            {
                int columnMask = dataInfo.UploadColumnMask;
                if (columnMask == 0)
                    return;

                switch (dataInfo.UploadSegment)
                {
                    case InstanceUploadSegment.PositionSize:
                        layout.PositionSizeByteOffset = byteOffset;
                        break;
                    case InstanceUploadSegment.BaseColor:
                        layout.BaseColorByteOffset = byteOffset;
                        break;
                    case InstanceUploadSegment.Rotation:
                        layout.RotationByteOffset = byteOffset;
                        break;
                    case InstanceUploadSegment.VelocityStretch:
                        layout.VelocityStretchByteOffset = byteOffset;
                        break;
                    case InstanceUploadSegment.Scale:
                        layout.ScaleByteOffset = byteOffset;
                        break;
                    case InstanceUploadSegment.UV:
                        layout.UVByteOffset = byteOffset;
                        break;
                    case InstanceUploadSegment.CustomData1:
                        layout.CustomData1ByteOffset = byteOffset;
                        break;
                    case InstanceUploadSegment.CustomData2:
                        layout.CustomData2ByteOffset = byteOffset;
                        break;
                    case InstanceUploadSegment.MeshIndex:
                        layout.MeshIndexByteOffset = byteOffset;
                        break;
                }

                layout.ColumnMask |= columnMask;
                layout.RenderJobFlags |= (ParticleRenderJobFlags)dataInfo.RenderJobFlagMask;
                if ((dataInfo.RenderJobFlagMask & RenderJobTransformUploadFlag) != 0u)
                    layout.TransformUploadColumnMask |= columnMask;

                if ((dataInfo.RenderJobFlagMask & RenderJobColorUploadFlag) != 0u)
                    layout.ColorUploadColumnMask |= columnMask;

                if ((dataInfo.RenderJobFlagMask & RenderJobVelocityStretchUploadFlag) != 0u)
                    layout.VelocityStretchUploadColumnMask |= columnMask;

                if ((dataInfo.RenderJobFlagMask & RenderJobExtraDataUploadFlag) != 0u)
                    layout.ExtraDataUploadColumnMask |= columnMask;

                if ((dataInfo.RenderJobFlagMask & RenderJobUVUploadFlag) != 0u)
                    layout.UVUploadColumnMask |= columnMask;

                if ((dataInfo.RenderJobFlagMask & RenderJobCustomDataUploadFlag) != 0u)
                    layout.CustomDataUploadColumnMask |= columnMask;

                if ((dataInfo.RenderJobFlagMask & RenderJobMeshIndexUploadFlag) != 0u)
                    layout.MeshIndexUploadColumnMask |= columnMask;
            }

            private void AddBatchSharedDataWorks(
                byte* bufferBase,
                bool forceSharedValueUpload,
                NativeArray<VividParticleGpuBufferDataInfo> sharedValueBufferInfos)
            {
                for (int workIndex = 0; workIndex < m_UploadBatchWorks.Length; workIndex++)
                {
                    int batchIndex = m_UploadBatchWorks[workIndex].BatchIndex;
                    if (!TryGetNativeDrawBatchRecord(
                            batchIndex,
                            out ParticleNativeDrawBatchRecord nativeBatch))
                    {
                        continue;
                    }

                    bool uploadBatchSharedValues = forceSharedValueUpload
                        || nativeBatch.ZeroBlockDirty != 0
                        || nativeBatch.SharedValuesDirty != 0;
                    if (nativeBatch.ZeroBlockDirty != 0)
                    {
                        UnsafeUtility.MemClear(bufferBase + nativeBatch.DataOffset, ZeroBlockByteSize);
                        nativeBatch.ZeroBlockDirty = 0;
                        AddGpuDataCopyWork(
                            nativeBatch.OwnerRecordSlot,
                            nativeBatch.OwnerRecordVersion,
                            nativeBatch.DataOffset,
                            ZeroBlockByteSize);
                    }

                    nativeBatch.SharedValuesDirty = 0;
                    nativeBatch.UploadDirtyQueued = 0;
                    m_NativeDrawBatchRecords[batchIndex] = nativeBatch;
                    if (!uploadBatchSharedValues)
                        continue;

                    if (!sharedValueBufferInfos.IsCreated
                        || nativeBatch.SharedValueBufferInfoStart < 0
                        || nativeBatch.SharedValueBufferInfoCount <= 0
                        || nativeBatch.SharedValueBufferInfoStart
                            + nativeBatch.SharedValueBufferInfoCount > sharedValueBufferInfos.Length)
                    {
                        continue;
                    }

                    for (int dataIndex = 0;
                        dataIndex < nativeBatch.SharedValueBufferInfoCount;
                        dataIndex++)
                    {
                        VividParticleGpuBufferDataInfo bufferInfo = sharedValueBufferInfos[
                            nativeBatch.SharedValueBufferInfoStart + dataIndex];
                        if (!TryGetSharedGpuDataValue(bufferInfo.DataInfo, out float4 value))
                            continue;

                        m_SharedDataWorks.Add(new ParticleRenderSharedDataWork
                        {
                            Page = new VividEcsPageInfo(0, m_SharedDataWorks.Length, 0, 1),
                            BatchIndex = batchIndex,
                            BufferBase = bufferBase,
                            Kind = SharedDataWorkKindFloat4,
                            DataId = bufferInfo.DataInfo.DataId,
                            ElementSize = bufferInfo.DataInfo.ElementSize,
                            BatchDataOffset = nativeBatch.DataOffset,
                            ColumnByteOffset = bufferInfo.ByteOffset,
                            ElementStart = 0,
                            ElementCount = 1,
                            Value = value,
                        });
                        m_PendingRenderJobFlags |= (uint)ParticleRenderJobFlags.SharedData;
                        AddGpuDataCopyOperation(
                            nativeBatch.OwnerRecordSlot,
                            nativeBatch.OwnerRecordVersion,
                            nativeBatch.DataOffset,
                            bufferInfo.CopyDescriptor,
                            elementStart: 0,
                            elementCount: 1);
                    }
                }
            }

            private void AddRecordSharedDataWorks(
                byte* bufferBase,
                int batchIndex,
                ParticleNativeDrawBatchRecord nativeBatch,
                ParticleRendererDynamicRecord dynamicRecord,
                int startIndex,
                int count,
                uint sharedDataBits,
                uint sharedDataFloat4Mask,
                bool includeSpanData,
                NativeArray<VividParticleGpuBufferDataInfo> perSharpValueBufferInfos)
            {
                if (sharedDataBits != 0u)
                {
                    if ((sharedDataBits & GetGpuDataBit(VividParticleGpuDataId.SharedData)) != 0u)
                    {
                        AddPerSharpSharedDataWork(
                            bufferBase,
                            batchIndex,
                            nativeBatch,
                            dynamicRecord,
                            sharedDataFloat4Mask);
                    }

                    AddPerSharpGpuDataWorks(
                        bufferBase,
                        batchIndex,
                        nativeBatch,
                        dynamicRecord,
                        sharedDataBits,
                        perSharpValueBufferInfos);
                }

                if (includeSpanData)
                    AddSpanSharedDataWork(
                        bufferBase,
                        batchIndex,
                        nativeBatch,
                        dynamicRecord,
                        startIndex,
                        count);
            }

            private void AddPerSharpSharedDataWork(
                byte* bufferBase,
                int batchIndex,
                ParticleNativeDrawBatchRecord nativeBatch,
                ParticleRendererDynamicRecord dynamicRecord,
                uint sharedDataFloat4Mask)
            {
                if (nativeBatch.HasSharedDataBufferInfo == 0)
                    return;

                m_SharedDataWorks.Add(new ParticleRenderSharedDataWork
                {
                    Page = new VividEcsPageInfo(0, m_SharedDataWorks.Length, 0, 1),
                    BatchIndex = batchIndex,
                    BufferBase = bufferBase,
                    Kind = SharedDataWorkKindPerSharp,
                    BatchDataOffset = nativeBatch.DataOffset,
                    ColumnByteOffset = nativeBatch.SharedDataBufferInfo.ByteOffset,
                    ElementStart = dynamicRecord.SharpIndex,
                    ElementCount = 1,
                    SharpIndex = dynamicRecord.SharpIndex,
                    ActiveCount = dynamicRecord.ActiveCount,
                    Capacity = dynamicRecord.StorageCapacity,
                    UsesPageBillboard = nativeBatch.UsesPageBillboard,
                    RenderMode = dynamicRecord.RenderMode,
                    SimulationSpace = dynamicRecord.SimulationSpace,
                    RendererPriority = dynamicRecord.RendererPriority,
                    BatchLayer = dynamicRecord.BatchLayer,
                    ShadowCastingMode = dynamicRecord.ShadowCastingMode,
                    MotionMode = dynamicRecord.MotionMode,
                    ReceiveShadows = dynamicRecord.ReceiveShadows,
                    StaticShadowCaster = dynamicRecord.StaticShadowCaster,
                    SortMode = dynamicRecord.SortMode,
                    DataPerSharpBits = nativeBatch.DataPerSharpBits,
                    SharedDataFloat4Mask = sharedDataFloat4Mask & SharedDataAllFloat4Mask,
                    Layer = dynamicRecord.Layer,
                    RenderingLayerMask = dynamicRecord.RenderingLayerMask,
                    SpanBaseIndex = dynamicRecord.SpanBaseIndex,
                    BatchBaseIndex = dynamicRecord.BatchBaseIndex,
                    IsEditorSelected = dynamicRecord.IsEditorSelected,
                    PickingEntityIdLow = (uint)(dynamicRecord.PickingEntityId & uint.MaxValue),
                    PickingEntityIdHigh = (uint)(dynamicRecord.PickingEntityId >> 32),
                    SizeScale = dynamicRecord.SizeScale,
                    StretchLengthScale = dynamicRecord.StretchLengthScale,
                    StretchSpeedScale = dynamicRecord.StretchSpeedScale,
                    Pivot = dynamicRecord.Pivot,
                    MinParticleSize = dynamicRecord.MinParticleSize,
                    MaxParticleSize = dynamicRecord.MaxParticleSize,
                    Flip = dynamicRecord.Flip,
                    LocalToWorld = dynamicRecord.LocalToWorld,
                    RendererColor = dynamicRecord.RendererColor,
                });
                m_PendingRenderJobFlags |= (uint)ParticleRenderJobFlags.SharedData;
            }

            private void AddPerSharpGpuDataWorks(
                byte* bufferBase,
                int batchIndex,
                ParticleNativeDrawBatchRecord nativeBatch,
                ParticleRendererDynamicRecord dynamicRecord,
                uint sharedDataBits,
                NativeArray<VividParticleGpuBufferDataInfo> perSharpValueBufferInfos)
            {
                if (!perSharpValueBufferInfos.IsCreated
                    || nativeBatch.PerSharpValueBufferInfoStart < 0
                    || nativeBatch.PerSharpValueBufferInfoCount <= 0
                    || nativeBatch.PerSharpValueBufferInfoStart
                        + nativeBatch.PerSharpValueBufferInfoCount > perSharpValueBufferInfos.Length)
                {
                    return;
                }

                for (int dataIndex = 0;
                    dataIndex < nativeBatch.PerSharpValueBufferInfoCount;
                    dataIndex++)
                {
                    VividParticleGpuBufferDataInfo bufferInfo = perSharpValueBufferInfos[
                        nativeBatch.PerSharpValueBufferInfoStart + dataIndex];
                    if ((sharedDataBits & bufferInfo.DataInfo.DataBit) == 0u)
                        continue;

                    if (!TryGetPerSharpGpuDataValue(dynamicRecord, bufferInfo.DataInfo, out float4 value))
                        continue;

                    m_SharedDataWorks.Add(new ParticleRenderSharedDataWork
                    {
                        Page = new VividEcsPageInfo(0, m_SharedDataWorks.Length, 0, 1),
                        BatchIndex = batchIndex,
                        BufferBase = bufferBase,
                        Kind = SharedDataWorkKindFloat4,
                        DataId = bufferInfo.DataInfo.DataId,
                        ElementSize = bufferInfo.DataInfo.ElementSize,
                        BatchDataOffset = nativeBatch.DataOffset,
                        ColumnByteOffset = bufferInfo.ByteOffset,
                        ElementStart = dynamicRecord.SharpIndex,
                        ElementCount = 1,
                        Value = value,
                    });
                    m_PendingRenderJobFlags |= (uint)ParticleRenderJobFlags.SharedData;
                }
            }

            private void AddSpanSharedDataWork(
                byte* bufferBase,
                int batchIndex,
                ParticleNativeDrawBatchRecord nativeBatch,
                ParticleRendererDynamicRecord dynamicRecord,
                int startIndex,
                int count)
            {
                if (nativeBatch.HasSpanSharedDataBufferInfo == 0)
                    return;

                if (!TryGetRecordElementCopyRange(
                    nativeBatch.SpanSharedDataBufferInfo.CopyDescriptor,
                    dynamicRecord,
                    startIndex,
                    count,
                    out int spanElementStart,
                    out int spanElementCount))
                    return;

                m_SharedDataWorks.Add(new ParticleRenderSharedDataWork
                {
                    Page = new VividEcsPageInfo(0, m_SharedDataWorks.Length, 0, 1),
                    BatchIndex = batchIndex,
                    BufferBase = bufferBase,
                    Kind = SharedDataWorkKindSpan,
                    BatchDataOffset = nativeBatch.DataOffset,
                    ColumnByteOffset = nativeBatch.SpanSharedDataBufferInfo.ByteOffset,
                    ElementStart = spanElementStart,
                    ElementCount = spanElementCount,
                    SharpIndex = dynamicRecord.SharpIndex,
                    SpanBaseIndex = dynamicRecord.SpanBaseIndex,
                    BatchBaseIndex = dynamicRecord.BatchBaseIndex,
                    ActiveCount = dynamicRecord.ActiveCount,
                    UsesPageBillboard = nativeBatch.UsesPageBillboard,
                });
                m_PendingRenderJobFlags |= (uint)ParticleRenderJobFlags.SharedData;
            }

            private static bool TryGetSharedGpuDataValue(
                VividParticleGpuDataInfo dataInfo,
                out float4 value)
            {
                value = dataInfo.UploadSegment switch
                {
                    InstanceUploadSegment.Rotation => new float4(0.0f, 0.0f, 0.0f, 1.0f),
                    InstanceUploadSegment.VelocityStretch => new float4(0.0f, 1.0f, 0.0f, 1.0f),
                    _ => default,
                };

                return dataInfo.UploadSegment is InstanceUploadSegment.Rotation
                    or InstanceUploadSegment.VelocityStretch;
            }

            private static bool TryGetPerSharpGpuDataValue(
                ParticleRendererDynamicRecord record,
                VividParticleGpuDataInfo dataInfo,
                out float4 value)
            {
                value = default;
                switch (dataInfo.DataId)
                {
                    case VividParticleGpuDataId.BaseColor:
                        value = record.PerSharpBaseColor;
                        return true;
                    case VividParticleGpuDataId.Scale:
                        value = record.PerSharpScale;
                        return true;
                    case VividParticleGpuDataId.Rotation:
                        value = record.PerSharpRotation;
                        return true;
                    case VividParticleGpuDataId.VelocityStretch:
                        value = record.PerSharpVelocityStretch;
                        return true;
                    case VividParticleGpuDataId.UV:
                        value = new float4(0.0f, 0.0f, 1.0f, 1.0f);
                        return true;
                    case VividParticleGpuDataId.CustomData1:
                        value = record.PerSharpCustomData1;
                        return true;
                    case VividParticleGpuDataId.CustomData2:
                        value = record.PerSharpCustomData2;
                        return true;
                    case VividParticleGpuDataId.MeshIndex:
                        value = float4.zero;
                        return true;
                    default:
                        return false;
                }
            }

            private static uint GetEntityIdLow(EntityId entityId)
            {
                ulong value = EntityId.ToULong(entityId);
                return (uint)(value & uint.MaxValue);
            }

            private static uint GetEntityIdHigh(EntityId entityId)
            {
                ulong value = EntityId.ToULong(entityId);
                return (uint)(value >> 32);
            }

            internal static bool ShouldCopyGpuDataForUploadWork(
                VividParticleGpuDataCopyDescriptor copyDescriptor,
                bool hasInstanceRange,
                bool hasSpanData,
                bool hasSharedData,
                int columnMask,
                uint sharedDataBits)
            {
                return copyDescriptor.ShouldCopyForUploadWork(
                    hasInstanceRange,
                    hasSpanData,
                    hasSharedData,
                    columnMask,
                    sharedDataBits);
            }

            internal static bool ShouldQueueUploadRecordWorkForTests(
                bool hasInstanceRange,
                bool hasSharedData,
                bool hasSpanData)
            {
                return ShouldQueueUploadRecordWork(hasInstanceRange, hasSharedData, hasSpanData);
            }

            private static bool ShouldQueueUploadRecordWork(
                bool hasInstanceRange,
                bool hasSharedData,
                bool hasSpanData)
            {
                return hasInstanceRange || hasSharedData || hasSpanData;
            }

            private static bool TryGetRecordElementCopyRange(
                VividParticleGpuDataCopyDescriptor copyDescriptor,
                ParticleRendererDynamicRecord dynamicRecord,
                int startIndex,
                int count,
                out int elementStart,
                out int elementCount)
            {
                elementStart = 0;
                elementCount = 0;
                if (dynamicRecord.IsValid == 0 || count <= 0)
                    return false;

                return copyDescriptor.TryResolveElementCopyRange(
                    dynamicRecord.ActiveCount,
                    dynamicRecord.BatchBaseIndex,
                    dynamicRecord.SharpIndex,
                    dynamicRecord.SpanBaseIndex,
                    (VividParticleRenderMode)dynamicRecord.RenderMode,
                    startIndex,
                    count,
                    out elementStart,
                    out elementCount);
            }

            private void AddGpuDataCopyOperation(
                int ownerRecordSlot,
                int ownerRecordVersion,
                int batchDataOffset,
                VividParticleGpuDataCopyDescriptor copyDescriptor,
                int elementStart,
                int elementCount)
            {
                if (elementCount <= 0)
                    return;

                int byteCount = elementCount * copyDescriptor.ElementSize;
                int byteOffset = batchDataOffset
                    + copyDescriptor.ByteOffset
                    + elementStart * copyDescriptor.ElementSize;
                AddGpuDataCopyWork(
                    ownerRecordSlot,
                    ownerRecordVersion,
                    byteOffset,
                    byteCount,
                    copyDescriptor.DataBit);
            }

            private void AddGpuDataCopyWork(
                int ownerRecordSlot,
                int ownerRecordVersion,
                int byteOffset,
                int byteCount,
                uint dataBit = 0u)
            {
                if (byteCount <= 0)
                    return;

                var copyWork = new ParticleGpuDataCopyWork
                {
                    OwnerRecordSlot = ownerRecordSlot,
                    OwnerRecordVersion = ownerRecordVersion,
                    ByteOffset = byteOffset,
                    ByteCount = byteCount,
                    DataBit = dataBit,
                };

                if (TryGetNativeRendererRecord(
                        ownerRecordSlot,
                        ownerRecordVersion,
                        out ParticleRendererDynamicRecord dynamicRecord))
                {
                    dynamicRecord.LastUploadOperationCount++;
                    dynamicRecord.LastUploadByteCount += byteCount;
                    m_NativeRendererRecords[ownerRecordSlot] = dynamicRecord;
                }

                if (m_UploadCopyWorksAreSorted && m_UploadCopyWorks.Length > 0)
                {
                    ParticleGpuDataCopyWork previous = m_UploadCopyWorks[m_UploadCopyWorks.Length - 1];
                    if (previous.CompareTo(copyWork) > 0)
                        m_UploadCopyWorksAreSorted = false;
                }

                m_UploadCopyWorks.Add(copyWork);
            }

            public void DrainCullingResults()
            {
                DrainCullingOutputResults();
                CompletePendingCullingRecordBuild();
            }

            public void DrainCullingOutputResults()
            {
                bool completedOutput = false;
                if (m_HasPendingCullingOutput)
                {
                    m_PendingCullingOutputHandle.Complete();
                    m_PendingCullingOutputHandle = default;
                    m_HasPendingCullingOutput = false;
                    completedOutput = true;
                }

                if (completedOutput)
                {
                    m_CullingScratchSlotCursor = 0;
                    CompletePendingCullingRecordBuild();
                }
            }

            private void DisposeCullingScratchSlots()
            {
                for (int slotIndex = 0; slotIndex < m_CullingScratchSlots.Count; slotIndex++)
                    m_CullingScratchSlots[slotIndex]?.Dispose();
                m_CullingScratchSlots.Clear();
                m_CullingScratchSlotCursor = 0;
                m_LastCullingScratchSplitCount = 0;
                m_LastCullingScratchPacketCount = 0;
            }

            private int GetCullingScratchFilteredCommandCapacity()
            {
                int capacity = 0;
                for (int slotIndex = 0; slotIndex < m_CullingScratchSlots.Count; slotIndex++)
                    capacity += m_CullingScratchSlots[slotIndex]?.filteredCommandCapacity ?? 0;
                return capacity;
            }

            private int GetCullingScratchFilteredRangeCapacity()
            {
                int capacity = 0;
                for (int slotIndex = 0; slotIndex < m_CullingScratchSlots.Count; slotIndex++)
                    capacity += m_CullingScratchSlots[slotIndex]?.filteredRangeCapacity ?? 0;
                return capacity;
            }

            private void CompletePendingCullingRecordBuild()
            {
                if (!m_HasPendingCullingRecordBuild)
                    return;

                using (s_CullingLayoutRecordBuildCompleteMarker.Auto())
                {
                    m_PendingCullingRecordBuildHandle.Complete();
                }

                m_PendingCullingRecordBuildHandle = default;
                m_HasPendingCullingRecordBuild = false;
            }

            public int[] GetMeshVisibleCountsSnapshot()
            {
                if (!m_MeshVisibleCounts.IsCreated || m_MeshVisibleCountLength <= 0)
                    return Array.Empty<int>();

                int count = Mathf.Min(m_MeshVisibleCountLength, m_MeshVisibleCounts.Length);
                int[] snapshot = new int[count];
                for (int index = 0; index < count; index++)
                    snapshot[index] = m_MeshVisibleCounts[index];

                return snapshot;
            }

            public int[] GetMeshBatchVisibleCountsSnapshot()
            {
                CompletePendingMeshVisibleCountGraph();
                if (!m_MeshBatchVisibleCounts.IsCreated || m_MeshBatchVisibleCountLength <= 0)
                    return Array.Empty<int>();

                int count = Mathf.Min(m_MeshBatchVisibleCountLength, m_MeshBatchVisibleCounts.Length);
                int[] snapshot = new int[count];
                for (int index = 0; index < count; index++)
                    snapshot[index] = m_MeshBatchVisibleCounts[index];

                return snapshot;
            }

            public ulong GetDrawCommandSceneCullingMask(BatchCullingViewType viewType)
            {
                return viewType switch
                {
                    BatchCullingViewType.Light => m_NativeLightDrawCommandSceneCullingMask,
                    BatchCullingViewType.Picking => m_NativePickingDrawCommandSceneCullingMask,
                    BatchCullingViewType.SelectionOutline => m_NativeSelectionDrawCommandSceneCullingMask,
                    _ => m_NativeDrawCommandSceneCullingMask,
                };
            }

            public int[] GetDrawRangeRendererPriorities(BatchCullingViewType viewType)
            {
                NativeArray<ParticleDrawRangeInput> ranges = viewType switch
                {
                    BatchCullingViewType.Light => m_NativeLightDrawRangeInputs.IsCreated
                        ? m_NativeLightDrawRangeInputs.AsArray()
                        : default,
                    BatchCullingViewType.Picking => m_NativePickingDrawRangeInputs.IsCreated
                        ? m_NativePickingDrawRangeInputs.AsArray()
                        : default,
                    BatchCullingViewType.SelectionOutline => m_NativeSelectionDrawRangeInputs.IsCreated
                        ? m_NativeSelectionDrawRangeInputs.AsArray()
                        : default,
                    _ => m_NativeDrawRangeInputs.IsCreated ? m_NativeDrawRangeInputs.AsArray() : default,
                };

                if (!ranges.IsCreated || ranges.Length <= 0)
                    return Array.Empty<int>();

                var priorities = new int[ranges.Length];
                for (int index = 0; index < ranges.Length; index++)
                    priorities[index] = ranges[index].RendererPriority;

                return priorities;
            }

            public int[] GetDrawRangeLayers(BatchCullingViewType viewType)
            {
                NativeArray<ParticleDrawRangeInput> ranges = viewType switch
                {
                    BatchCullingViewType.Light => m_NativeLightDrawRangeInputs.IsCreated
                        ? m_NativeLightDrawRangeInputs.AsArray()
                        : default,
                    BatchCullingViewType.Picking => m_NativePickingDrawRangeInputs.IsCreated
                        ? m_NativePickingDrawRangeInputs.AsArray()
                        : default,
                    BatchCullingViewType.SelectionOutline => m_NativeSelectionDrawRangeInputs.IsCreated
                        ? m_NativeSelectionDrawRangeInputs.AsArray()
                        : default,
                    _ => m_NativeDrawRangeInputs.IsCreated ? m_NativeDrawRangeInputs.AsArray() : default,
                };

                if (!ranges.IsCreated || ranges.Length <= 0)
                    return Array.Empty<int>();

                var layers = new int[ranges.Length];
                for (int index = 0; index < ranges.Length; index++)
                    layers[index] = ranges[index].Layer;

                return layers;
            }
            
            [BurstCompile]
            private unsafe JobHandle OnPerformCulling(
                BatchRendererGroup rendererGroup,
                BatchCullingContext cullingContext,
                BatchCullingOutput cullingOutput,
                IntPtr userContext)
            {
                RecordCullingLayoutStats(cullingContext.viewType, 0, 0, 0, 0, 0, 0, 0, 0, false, false);
                m_LastCullingFilterPassCount = 0;
                m_LastCullingFilterCommandCount = 0;
                if (cullingContext.viewType == BatchCullingViewType.Light && !m_AnyShadowCastingBatch)
                {
                    WriteEmptyDrawCommands(cullingOutput);
                    return default;
                }

                if (cullingContext.viewType == BatchCullingViewType.SelectionOutline && !m_AnySelectedRecord)
                {
                    WriteEmptyDrawCommands(cullingOutput);
                    return default;
                }

                SelectCullingDrawLayout(
                    cullingContext.viewType,
                    out NativeArray<ParticleDrawCommandInput> commands,
                    out NativeArray<ParticleDrawRangeInput> ranges,
                    out int visibleInstanceCount,
                    out int sortingPositionCount,
                    out uint commandLayerMask,
                    out ulong commandSceneCullingMask);
                NativeArray<ParticleCullingRecord> cullingRecords = m_NativeCullingRecords.IsCreated
                    ? m_NativeCullingRecords.AsArray()
                    : default;
                int sourceDrawCommandCount = commands.IsCreated ? commands.Length : 0;
                int sourceDrawRangeCount = ranges.IsCreated ? ranges.Length : 0;
                bool writesPickingEntityIds = ShouldWritePickingEntityIdsForView(cullingContext.viewType);
                if (sourceDrawCommandCount <= 0
                    || sourceDrawRangeCount <= 0
                    || visibleInstanceCount <= 0
                    || !cullingRecords.IsCreated
                    || cullingRecords.Length <= 0)
                {
                    RecordCullingLayoutStats(
                        cullingContext.viewType,
                        sourceDrawCommandCount,
                        sourceDrawRangeCount,
                        visibleInstanceCount,
                        sortingPositionCount,
                        0,
                        0,
                        0,
                        0,
                        false,
                        false);
                    WriteEmptyDrawCommands(cullingOutput);
                    return default;
                }

                int drawCommandCount;
                int drawRangeCount;
                int filteredVisibleInstanceCount;
                int filteredSortingPositionCount;
                if (!HasAnyVisibleCommandLayer(cullingContext.cullingLayerMask, commandLayerMask))
                {
                    RecordCullingLayoutStats(
                        cullingContext.viewType,
                        sourceDrawCommandCount,
                        sourceDrawRangeCount,
                        visibleInstanceCount,
                        sortingPositionCount,
                        0,
                        0,
                        0,
                        0,
                        false,
                        false);
                    WriteEmptyDrawCommands(cullingOutput);
                    return default;
                }

                if (!HasAnyVisibleCommandScene(cullingContext.sceneCullingMask, commandSceneCullingMask))
                {
                    RecordCullingLayoutStats(
                        cullingContext.viewType,
                        sourceDrawCommandCount,
                        sourceDrawRangeCount,
                        visibleInstanceCount,
                        sortingPositionCount,
                        0,
                        0,
                        0,
                        0,
                        false,
                        false);
                    WriteEmptyDrawCommands(cullingOutput);
                    return default;
                }

                ParticleCullingScratchSlot cullingScratch = AcquireCullingScratchSlot();
                cullingScratch.Begin();
                ParticlePickingIncludeExcludeFilterScope pickingFilterScope =
                    CreatePickingIncludeExcludeFilter(cullingContext);
                ParticlePickingIncludeExcludeFilter pickingFilter = pickingFilterScope.Filter;
                bool hasPickingFilter = pickingFilter.FilterEnabled != 0
                    && ShouldWritePickingEntityIdsForView(cullingContext.viewType);
                bool canUseSourceDrawLayout = !hasPickingFilter
                    && CanUseUnfilteredDrawLayout(
                        cullingContext.cullingLayerMask,
                        commandLayerMask)
                    && CanUseUnfilteredSceneCullingLayout(
                        cullingContext.sceneCullingMask,
                        commandSceneCullingMask);
                NativeArray<ParticleDrawCommandInput> filteredCommandStorage = default;
                NativeArray<ParticleDrawRangeInput> filteredRangeStorage = default;
                if (canUseSourceDrawLayout)
                {
                    drawCommandCount = sourceDrawCommandCount;
                    drawRangeCount = sourceDrawRangeCount;
                    filteredVisibleInstanceCount = visibleInstanceCount;
                    filteredSortingPositionCount = sortingPositionCount;
                }
                else
                {
                    m_LastCullingFilterPassCount = 1;
                    m_LastCullingFilterCommandCount = sourceDrawCommandCount;
                    cullingScratch.EnsureFilteredLayoutCapacity(sourceDrawCommandCount);
                    filteredCommandStorage = cullingScratch.FilteredCommands.GetSubArray(
                        0,
                        sourceDrawCommandCount);
                    filteredRangeStorage = cullingScratch.FilteredRanges.GetSubArray(
                        0,
                        sourceDrawCommandCount);
                    using (s_CullingFilterCompactMarker.Auto())
                    {
                        FillFilteredDrawLayout(
                            commands,
                            cullingContext.cullingLayerMask,
                            cullingContext.sceneCullingMask,
                            cullingContext.viewType,
                            pickingFilter,
                            filteredCommandStorage,
                            filteredRangeStorage,
                            out drawCommandCount,
                            out drawRangeCount,
                            out filteredVisibleInstanceCount,
                            out filteredSortingPositionCount);
                    }
                }

                if (drawCommandCount <= 0 || drawRangeCount <= 0 || filteredVisibleInstanceCount <= 0)
                {
                    RecordCullingLayoutStats(
                        cullingContext.viewType,
                        sourceDrawCommandCount,
                        sourceDrawRangeCount,
                        visibleInstanceCount,
                        sortingPositionCount,
                        drawCommandCount,
                        drawRangeCount,
                        filteredVisibleInstanceCount,
                        filteredSortingPositionCount,
                        false,
                        hasPickingFilter);
                    pickingFilterScope.Dispose();
                    ReleaseUnusedCullingScratchSlot();
                    WriteEmptyDrawCommands(cullingOutput);
                    return default;
                }

                NativeArray<ParticleDrawCommandInput> outputCommands = commands;
                NativeArray<ParticleDrawRangeInput> outputRanges = ranges;
                bool ownsFilteredDrawLayout = !canUseSourceDrawLayout
                    && ShouldBuildFilteredDrawLayout(
                        sourceDrawCommandCount,
                        sourceDrawRangeCount,
                        visibleInstanceCount,
                        sortingPositionCount,
                        drawCommandCount,
                        drawRangeCount,
                        filteredVisibleInstanceCount,
                        filteredSortingPositionCount);
                if (ownsFilteredDrawLayout)
                {
                    outputCommands = filteredCommandStorage.GetSubArray(0, drawCommandCount);
                    outputRanges = filteredRangeStorage.GetSubArray(0, drawRangeCount);
                }
                else
                {
                    filteredCommandStorage = default;
                    filteredRangeStorage = default;
                }

                RecordCullingLayoutStats(
                    cullingContext.viewType,
                    sourceDrawCommandCount,
                    sourceDrawRangeCount,
                    visibleInstanceCount,
                    sortingPositionCount,
                    drawCommandCount,
                    drawRangeCount,
                    filteredVisibleInstanceCount,
                    filteredSortingPositionCount,
                    ownsFilteredDrawLayout,
                    hasPickingFilter);

                // Picking include/exclude has already been consumed by the count/fill phase.
                // Keeping it alive for the output job would linearly rescan the same ids per command.
                pickingFilterScope.Dispose();

                bool hasSortingPositions = ShouldWriteSortingPositionsForView(cullingContext.viewType)
                    && filteredSortingPositionCount > 0;
                var draws = new BatchCullingOutputDrawCommands
                {
                    drawCommandCount = drawCommandCount,
                    drawRangeCount = drawRangeCount,
                    visibleInstanceCount = filteredVisibleInstanceCount,
                    drawCommands = (BatchDrawCommand*)UnsafeUtility.Malloc(
                        UnsafeUtility.SizeOf<BatchDrawCommand>() * drawCommandCount,
                        UnsafeUtility.AlignOf<long>(),
                        Allocator.TempJob),
                    drawRanges = (BatchDrawRange*)UnsafeUtility.Malloc(
                        UnsafeUtility.SizeOf<BatchDrawRange>() * drawRangeCount,
                        UnsafeUtility.AlignOf<long>(),
                        Allocator.TempJob),
                    visibleInstances = (int*)UnsafeUtility.Malloc(
                        sizeof(int) * filteredVisibleInstanceCount,
                        UnsafeUtility.AlignOf<long>(),
                        Allocator.TempJob),
                    drawCommandPickingEntityIds = writesPickingEntityIds
                        ? (EntityId*)UnsafeUtility.Malloc(
                            UnsafeUtility.SizeOf<EntityId>() * drawCommandCount,
                            UnsafeUtility.AlignOf<long>(),
                            Allocator.TempJob)
                        : null,
                    instanceSortingPositions = hasSortingPositions
                        ? (float*)UnsafeUtility.Malloc(
                            sizeof(float) * GetSortingPositionFloatCount(filteredSortingPositionCount),
                            UnsafeUtility.AlignOf<long>(),
                            Allocator.TempJob)
                        : null,
                    instanceSortingPositionFloatCount = hasSortingPositions
                        ? GetSortingPositionFloatCount(filteredSortingPositionCount)
                        : 0,
                };

                cullingOutput.drawCommands[0] = draws;

                NativeArray<ParticleCullingSplit> cullingSplits = CreatePackedCullingData(
                    cullingContext,
                    cullingScratch,
                    out NativeArray<ParticleCullingPlanePacket4> cullingPlanePackets);

                var job = new ParticleDrawCommandOutputJob
                {
                    Commands = outputCommands,
                    Ranges = outputRanges,
                    CullingRecords = cullingRecords,
                    CullingPlanePackets = cullingPlanePackets,
                    CullingSplits = cullingSplits,
                    CullingLayerMask = cullingContext.cullingLayerMask,
                    SceneCullingMask = cullingContext.sceneCullingMask,
                    SplitExclusionMask = cullingContext.splitExclusionMask,
                    ViewType = (int)cullingContext.viewType,
                    DrawCommands = draws.drawCommands,
                    DrawRanges = draws.drawRanges,
                    VisibleInstances = draws.visibleInstances,
                    InstanceSortingPositions = draws.instanceSortingPositions,
                    DrawCommandPickingEntityIds = draws.drawCommandPickingEntityIds,
                };
                JobHandle outputDependency = m_HasPendingCullingRecordBuild
                    ? m_PendingCullingRecordBuildHandle
                    : default;
                JobHandle outputHandle = job.Schedule(drawCommandCount, 4, outputDependency);
                m_PendingCullingOutputHandle = m_HasPendingCullingOutput
                    ? JobHandle.CombineDependencies(m_PendingCullingOutputHandle, outputHandle)
                    : outputHandle;
                m_HasPendingCullingOutput = true;
                return outputHandle;
            }

            private static unsafe ParticlePickingIncludeExcludeFilterScope CreatePickingIncludeExcludeFilter(
                BatchCullingContext cullingContext)
            {
#if UNITY_EDITOR
                if (!ShouldWritePickingEntityIdsForView(cullingContext.viewType))
                    return default;

                var includeExcludeList = cullingContext.viewType == BatchCullingViewType.Picking
                    ? HandleUtility.GetPickingIncludeExcludeEntityIdList(Allocator.Temp)
                    : HandleUtility.GetSelectionOutlineIncludeExcludeEntityIdList(Allocator.Temp);
                NativeArray<EntityId> includeRenderers = includeExcludeList.IncludeRenderers;
                NativeArray<EntityId> includeEntities = includeExcludeList.IncludeEntities;
                NativeArray<EntityId> excludeRenderers = includeExcludeList.ExcludeRenderers;
                NativeArray<EntityId> excludeEntities = includeExcludeList.ExcludeEntities;
                int includeEnabled =
                    cullingContext.viewType == BatchCullingViewType.SelectionOutline
                    || includeRenderers.Length > 0
                    || includeEntities.Length > 0
                        ? 1
                        : 0;
                return new ParticlePickingIncludeExcludeFilterScope
                {
                    Source = includeExcludeList,
                    OwnsSource = 1,
                    Filter = CreatePickingIncludeExcludeFilterView(
                        includeRenderers,
                        includeEntities,
                        excludeRenderers,
                        excludeEntities,
                        includeEnabled),
                };
#else
                return default;
#endif
            }

            private void RecordCullingLayoutStats(
                BatchCullingViewType viewType,
                int sourceDrawCommandCount,
                int sourceDrawRangeCount,
                int sourceVisibleInstanceCount,
                int sourceSortingPositionCount,
                int filteredDrawCommandCount,
                int filteredDrawRangeCount,
                int filteredVisibleInstanceCount,
                int filteredSortingPositionCount,
                bool usedFilteredLayout,
                bool usedPickingFilter)
            {
                m_LastCullingViewType = viewType;
                m_LastCullingSourceDrawCommandCount = Mathf.Max(0, sourceDrawCommandCount);
                m_LastCullingSourceDrawRangeCount = Mathf.Max(0, sourceDrawRangeCount);
                m_LastCullingSourceVisibleInstanceCount = Mathf.Max(0, sourceVisibleInstanceCount);
                m_LastCullingSourceSortingPositionCount = Mathf.Max(0, sourceSortingPositionCount);
                m_LastCullingFilteredDrawCommandCount = Mathf.Max(0, filteredDrawCommandCount);
                m_LastCullingFilteredDrawRangeCount = Mathf.Max(0, filteredDrawRangeCount);
                m_LastCullingFilteredVisibleInstanceCount = Mathf.Max(0, filteredVisibleInstanceCount);
                m_LastCullingFilteredSortingPositionCount = Mathf.Max(0, filteredSortingPositionCount);
                m_LastCullingUsedFilteredLayout = usedFilteredLayout ? 1 : 0;
                m_LastCullingUsedPickingFilter = usedPickingFilter ? 1 : 0;
            }

            private static bool ShouldBuildFilteredDrawLayout(
                int sourceDrawCommandCount,
                int sourceDrawRangeCount,
                int sourceVisibleInstanceCount,
                int sourceSortingPositionCount,
                int filteredDrawCommandCount,
                int filteredDrawRangeCount,
                int filteredVisibleInstanceCount,
                int filteredSortingPositionCount)
            {
                return sourceDrawCommandCount != filteredDrawCommandCount
                    || sourceDrawRangeCount != filteredDrawRangeCount
                    || sourceVisibleInstanceCount != filteredVisibleInstanceCount
                    || sourceSortingPositionCount != filteredSortingPositionCount;
            }

            private void SelectCullingDrawLayout(
                BatchCullingViewType viewType,
                out NativeArray<ParticleDrawCommandInput> commands,
                out NativeArray<ParticleDrawRangeInput> ranges,
                out int visibleInstanceCount,
                out int sortingPositionCount,
                out uint commandLayerMask,
                out ulong commandSceneCullingMask)
            {
                sortingPositionCount = 0;
                commandLayerMask = 0u;
                commandSceneCullingMask = 0UL;
                if (viewType == BatchCullingViewType.Picking)
                {
                    commands = m_NativePickingDrawCommandInputs.IsCreated
                        ? m_NativePickingDrawCommandInputs.AsArray()
                        : default;
                    ranges = m_NativePickingDrawRangeInputs.IsCreated
                        ? m_NativePickingDrawRangeInputs.AsArray()
                        : default;
                    visibleInstanceCount = m_NativePickingVisibleInstanceCapacity;
                    commandLayerMask = m_NativePickingDrawCommandLayerMask;
                    commandSceneCullingMask = m_NativePickingDrawCommandSceneCullingMask;
                    return;
                }

                if (viewType == BatchCullingViewType.Light)
                {
                    commands = m_NativeLightDrawCommandInputs.IsCreated
                        ? m_NativeLightDrawCommandInputs.AsArray()
                        : default;
                    ranges = m_NativeLightDrawRangeInputs.IsCreated
                        ? m_NativeLightDrawRangeInputs.AsArray()
                        : default;
                    visibleInstanceCount = m_NativeLightVisibleInstanceCapacity;
                    commandLayerMask = m_NativeLightDrawCommandLayerMask;
                    commandSceneCullingMask = m_NativeLightDrawCommandSceneCullingMask;
                    return;
                }

                if (viewType == BatchCullingViewType.SelectionOutline)
                {
                    commands = m_NativeSelectionDrawCommandInputs.IsCreated
                        ? m_NativeSelectionDrawCommandInputs.AsArray()
                        : default;
                    ranges = m_NativeSelectionDrawRangeInputs.IsCreated
                        ? m_NativeSelectionDrawRangeInputs.AsArray()
                        : default;
                    visibleInstanceCount = m_NativeSelectionVisibleInstanceCapacity;
                    commandLayerMask = m_NativeSelectionDrawCommandLayerMask;
                    commandSceneCullingMask = m_NativeSelectionDrawCommandSceneCullingMask;
                    return;
                }

                commands = m_NativeDrawCommandInputs.IsCreated ? m_NativeDrawCommandInputs.AsArray() : default;
                ranges = m_NativeDrawRangeInputs.IsCreated ? m_NativeDrawRangeInputs.AsArray() : default;
                visibleInstanceCount = m_NativeVisibleInstanceCapacity;
                sortingPositionCount = m_NativeSortingPositionCapacity;
                commandLayerMask = m_NativeDrawCommandLayerMask;
                commandSceneCullingMask = m_NativeDrawCommandSceneCullingMask;
            }

            internal static ParticleDrawCommandInput CreateDrawCommandInput(
                ParticleNativeDrawBatchRecord nativeBatch,
                int recordStart,
                int recordCount,
                int visibleOffset,
                int maxVisibleCount,
                int sortingPositionOffset,
                int layer,
                ulong sceneCullingMask,
                EntityId pickingEntityId,
                bool requiresSortingPositions,
                int meshIndexFilter = -1)
            {
                return new ParticleDrawCommandInput
                {
                    RecordStart = recordStart,
                    RecordCount = Mathf.Max(0, recordCount),
                    VisibleOffset = Mathf.Max(0, visibleOffset),
                    MaxVisibleCount = Mathf.Max(0, maxVisibleCount),
                    SortingPositionOffset = Mathf.Max(0, sortingPositionOffset),
                    Layer = layer,
                    SubmeshIndex = 0,
                    ActiveMeshLod = 0,
                    RendererPriority = ResolveRendererPriority(nativeBatch.SortingPriority),
                    BatchLayer = ResolveBatchLayer(nativeBatch.BatchLayer),
                    RenderingLayerMask = nativeBatch.RenderingLayerMask,
                    SceneCullingMask = ResolveParticleSceneCullingMask(sceneCullingMask),
                    DrawFlags = ResolveParticleDrawCommandFlags(
                        requiresSortingPositions,
                        UsesParticleMotionVectorPass()),
                    HasSortingPositions = requiresSortingPositions ? 1 : 0,
                    ShadowCastingMode = (ShadowCastingMode)nativeBatch.ShadowCastingMode,
                    MotionMode = (MotionVectorGenerationMode)nativeBatch.MotionMode,
                    ReceiveShadows = nativeBatch.ReceiveShadows,
                    StaticShadowCaster = nativeBatch.StaticShadowCaster,
                    AllDepthSorted = ResolveAllDepthSortedFlag(requiresSortingPositions),
                    BatchId = nativeBatch.BatchId,
                    MeshId = BatchMeshID.Null,
                    MaterialId = nativeBatch.MaterialId,
                    PickingEntityId = pickingEntityId,
                    PickingEntityIdLow = GetEntityIdLow(pickingEntityId),
                    PickingEntityIdHigh = GetEntityIdHigh(pickingEntityId),
                    MeshIndexFilter = meshIndexFilter,
                    MeshCount = Mathf.Max(1, nativeBatch.MeshCommandCount),
                };
            }

            private static BatchMeshID GetBatchMeshId(ParticleDrawBatch batch, int meshIndex)
            {
                if (batch == null)
                    return BatchMeshID.Null;

                BatchMeshID[] meshIds = batch.MeshIds;
                int meshCount = Mathf.Clamp(batch.MeshCount, 0, meshIds?.Length ?? 0);
                if (meshCount <= 0)
                    return batch.MeshId;

                int resolvedMeshIndex = ResolveMeshIndexSlot(meshIndex, meshCount);
                return meshIds[resolvedMeshIndex];
            }

            private static int GetBatchDrawMeshCommandCount(ParticleDrawBatch batch)
            {
                if (batch == null || batch.UsesPageBillboard)
                    return 1;

                return Mathf.Max(1, batch.MeshCount);
            }

            private static int ResolveMeshIndexFilter(ParticleDrawBatch batch, int meshCommandIndex)
            {
                return batch == null || batch.UsesPageBillboard
                    ? -1
                    : Mathf.Max(0, meshCommandIndex);
            }

            private ParticleCullingScratchSlot AcquireCullingScratchSlot()
            {
                int slotIndex = m_CullingScratchSlotCursor++;
                if (slotIndex >= m_CullingScratchSlots.Count)
                    m_CullingScratchSlots.Add(new ParticleCullingScratchSlot());
                return m_CullingScratchSlots[slotIndex];
            }

            private void ReleaseUnusedCullingScratchSlot()
            {
                if (m_CullingScratchSlotCursor > 0)
                    m_CullingScratchSlotCursor--;
            }

            private NativeArray<ParticleCullingSplit> CreatePackedCullingData(
                BatchCullingContext cullingContext,
                ParticleCullingScratchSlot scratch,
                out NativeArray<ParticleCullingPlanePacket4> planePackets)
            {
                NativeArray<Plane> sourcePlanes = cullingContext.cullingPlanes;
                int sourcePlaneCount = sourcePlanes.IsCreated ? sourcePlanes.Length : 0;
                var sourceSplits = cullingContext.cullingSplits;
                int splitCount = sourceSplits.IsCreated ? sourceSplits.Length : 0;
                NativeList<float4> receiverPlanes = scratch.ReceiverPlanes;
                AddBackfacingReceiverPlanes(cullingContext, sourcePlanes, receiverPlanes);

                if (splitCount <= 0 && (sourcePlaneCount > 0 || receiverPlanes.Length > 0))
                    splitCount = 1;

                if (splitCount <= 0)
                {
                    scratch.EnsureOutputCapacity(0, 0);
                    m_LastCullingScratchSplitCount = 0;
                    m_LastCullingScratchPacketCount = 0;
                    planePackets = scratch.PlanePackets.GetSubArray(0, 0);
                    return scratch.Splits.GetSubArray(0, 0);
                }

                NativeList<int> splitPlaneCounts = scratch.SplitPlaneCounts;
                int packetCount = 0;
                for (int splitIndex = 0; splitIndex < splitCount; splitIndex++)
                {
                    int basePlaneCount = sourceSplits.IsCreated && splitIndex < sourceSplits.Length
                        ? sourceSplits[splitIndex].cullingPlaneCount
                        : sourcePlaneCount;
                    int totalPlaneCount = basePlaneCount + receiverPlanes.Length;
                    splitPlaneCounts.Add(totalPlaneCount);
                    packetCount += (totalPlaneCount + 3) / 4;
                }

                scratch.EnsureOutputCapacity(splitCount, packetCount);
                NativeArray<ParticleCullingSplit> splits = scratch.Splits;
                planePackets = scratch.PlanePackets.GetSubArray(0, packetCount);
                int packetOffset = 0;
                for (int splitIndex = 0; splitIndex < splitCount; splitIndex++)
                {
                    int basePlaneOffset = sourceSplits.IsCreated && splitIndex < sourceSplits.Length
                        ? sourceSplits[splitIndex].cullingPlaneOffset
                        : 0;
                    int basePlaneCount = sourceSplits.IsCreated && splitIndex < sourceSplits.Length
                        ? sourceSplits[splitIndex].cullingPlaneCount
                        : sourcePlaneCount;
                    int splitPacketCount = (splitPlaneCounts[splitIndex] + 3) / 4;
                    splits[splitIndex] = new ParticleCullingSplit
                    {
                        PacketOffset = packetOffset,
                        PacketCount = splitPacketCount,
                    };

                    for (int packetIndex = 0; packetIndex < splitPacketCount; packetIndex++)
                    {
                        planePackets[packetOffset + packetIndex] = CreatePlanePacket4(
                            sourcePlanes,
                            basePlaneOffset,
                            basePlaneCount,
                            receiverPlanes,
                            packetIndex * 4);
                    }

                    packetOffset += splitPacketCount;
                }

                m_LastCullingScratchSplitCount = splitCount;
                m_LastCullingScratchPacketCount = packetCount;
                return splits.GetSubArray(0, splitCount);
            }

            private static void AddBackfacingReceiverPlanes(
                BatchCullingContext cullingContext,
                NativeArray<Plane> sourcePlanes,
                NativeList<float4> receiverPlanes)
            {
                if (cullingContext.viewType != BatchCullingViewType.Light
                    || cullingContext.receiverPlaneCount <= 0
                    || !sourcePlanes.IsCreated)
                {
                    return;
                }

                bool isOrthographic = cullingContext.projectionType == BatchCullingProjectionType.Orthographic;
                Vector4 lightForwardColumn = cullingContext.localToWorldMatrix.GetColumn(2);
                float3 lightDirection = new(lightForwardColumn.x, lightForwardColumn.y, lightForwardColumn.z);
                Vector4 lightPositionColumn = cullingContext.localToWorldMatrix.GetColumn(3);
                float3 lightPosition = new(lightPositionColumn.x, lightPositionColumn.y, lightPositionColumn.z);
                int receiverEnd = math.min(
                    sourcePlanes.Length,
                    cullingContext.receiverPlaneOffset + cullingContext.receiverPlaneCount);
                for (int planeIndex = math.max(0, cullingContext.receiverPlaneOffset); planeIndex < receiverEnd; planeIndex++)
                {
                    float4 plane = PlaneToFloat4(sourcePlanes[planeIndex]);
                    if (IsBackfacingReceiverPlaneForLight(
                            plane,
                            isOrthographic,
                            lightDirection,
                            lightPosition))
                    {
                        receiverPlanes.Add(plane);
                    }
                }
            }

            private static ParticleCullingPlanePacket4 CreatePlanePacket4(
                NativeArray<Plane> sourcePlanes,
                int basePlaneOffset,
                int basePlaneCount,
                NativeList<float4> receiverPlanes,
                int firstPlaneIndex)
            {
                float4 normalX = default;
                float4 normalY = default;
                float4 normalZ = default;
                float4 distance = default;
                for (int lane = 0; lane < 4; lane++)
                {
                    float4 plane = GetCombinedPlane(
                        sourcePlanes,
                        basePlaneOffset,
                        basePlaneCount,
                        receiverPlanes,
                        firstPlaneIndex + lane);
                    normalX[lane] = plane.x;
                    normalY[lane] = plane.y;
                    normalZ[lane] = plane.z;
                    distance[lane] = plane.w;
                }

                return new ParticleCullingPlanePacket4
                {
                    NormalX = normalX,
                    NormalY = normalY,
                    NormalZ = normalZ,
                    Distance = distance,
                };
            }

            private static float4 GetCombinedPlane(
                NativeArray<Plane> sourcePlanes,
                int basePlaneOffset,
                int basePlaneCount,
                NativeList<float4> receiverPlanes,
                int planeIndex)
            {
                if (planeIndex < basePlaneCount)
                    return PlaneToFloat4(sourcePlanes[basePlaneOffset + planeIndex]);

                int receiverIndex = planeIndex - basePlaneCount;
                if (receiverIndex < receiverPlanes.Length)
                    return receiverPlanes[receiverIndex];

                return new float4(0.0f, 0.0f, 0.0f, 1.0e20f);
            }

            private static float4 PlaneToFloat4(Plane plane)
            {
                Vector3 normal = plane.normal;
                return new float4(normal.x, normal.y, normal.z, plane.distance);
            }

            private static int AlignTo16(int value)
            {
                return (value + 15) & ~15;
            }

            private static void WriteEmptyDrawCommands(BatchCullingOutput cullingOutput)
            {
                cullingOutput.drawCommands[0] = new BatchCullingOutputDrawCommands();
            }
        }
    }
}
