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
        internal readonly struct VividParticleRendererManagerStats
        {
            public readonly int RenderRecordCount;
            public readonly int RenderRecordPoolCount;
            public readonly int LastReusedRenderRecordCount;
            public readonly int LastCreatedRenderRecordCount;
            public readonly int LineGroupCount;
            public readonly int LineGroupPoolCount;
            public readonly int LastReusedLineGroupCount;
            public readonly int LastCreatedLineGroupCount;
            public readonly int LastEcsRendererQueryCreatedCount;
            public readonly int LastEcsRendererQueryReusedCount;
            public readonly int LastEcsRendererQueryCacheBuildCount;
            public readonly int LastEcsRendererQueryCacheHitCount;
            public readonly int LastEcsRendererQuerySourceScanCount;
            public readonly int LastEcsRendererQueryCachedLineCount;
            public readonly int LastEcsRendererLineGroupCacheBuildCount;
            public readonly int LastEcsRendererLineGroupCacheHitCount;
            public readonly int LastEcsRendererLineGroupCacheSourceScanCount;
            public readonly int EcsLineGroupCount;
            public readonly int EcsLineCount;
            public readonly int EcsMatchedLineCount;
            public readonly int EcsSkippedLineCount;
            public readonly int RendererRecordRefCount;
            public readonly int LastInvalidRendererRecordRefCount;
            public readonly int DrawBatchCount;
            public readonly int DrawBatchPoolCount;
            public readonly int LastReusedDrawBatchCount;
            public readonly int LastCreatedDrawBatchCount;
            public readonly int LastLockCount;
            public readonly int LastCopyOperationCount;
            public readonly int LastCopyByteCount;
            public readonly bool UsesComputeDelta;
            public readonly int LastDirtyUploadQueueCount;
            public readonly int LastInvalidDirtyUploadQueueCount;
            public readonly int LastDirtyUploadBatchQueueCount;
            public readonly int LastInvalidDirtyUploadBatchQueueCount;
            public readonly int LastUploadRecordWorkCount;
            public readonly int LastUploadBatchWorkCount;
            public readonly int LastGpuBufferInfoCount;
            public readonly int LastRecordCopyDescriptorCount;
            public readonly int LastSharedValueBufferInfoCount;
            public readonly int LastPerSharpValueBufferInfoCount;
            public readonly int LastUploadPageWorkCount;
            public readonly int LastTransformUploadPageWorkCount;
            public readonly int LastColorUploadPageWorkCount;
            public readonly int LastVelocityStretchUploadPageWorkCount;
            public readonly int LastUVUploadPageWorkCount;
            public readonly int LastCustomDataUploadPageWorkCount;
            public readonly int LastMeshIndexUploadPageWorkCount;
            public readonly int LastExtraDataUploadPageWorkCount;
            public readonly int LastSharedDataWorkCount;
            public readonly int LastUploadCopyWorkCount;
            public readonly int LastMergedUploadCopyWorkCount;
            public readonly int LastUploadCopySortCount;
            public readonly int LastUploadColumnMask;
            public readonly uint LastUploadDataBits;
            public readonly uint LastRenderJobModuleFlags;
            public readonly int LastRenderPageJobModuleCount;
            public readonly int CullingRecordCount;
            public readonly int CullingPageBoundsCapacity;
            public readonly int LastCullingRecordBuildWorkCount;
            public readonly bool HasPendingCullingRecordBuild;
            public readonly int DrawCommandCount;
            public readonly int DrawRangeCount;
            public readonly int VisibleInstanceCapacity;
            public readonly int SortingPositionCapacity;
            public readonly int LightDrawCommandCount;
            public readonly int LightDrawRangeCount;
            public readonly int LightVisibleInstanceCapacity;
            public readonly int PickingDrawCommandCount;
            public readonly int PickingDrawRangeCount;
            public readonly int PickingVisibleInstanceCapacity;
            public readonly int SelectionDrawCommandCount;
            public readonly int SelectionDrawRangeCount;
            public readonly int SelectionVisibleInstanceCapacity;
            public readonly int LastCullingSourceDrawCommandCount;
            public readonly int LastCullingSourceDrawRangeCount;
            public readonly int LastCullingSourceVisibleInstanceCount;
            public readonly int LastCullingSourceSortingPositionCount;
            public readonly int LastCullingFilteredDrawCommandCount;
            public readonly int LastCullingFilteredDrawRangeCount;
            public readonly int LastCullingFilteredVisibleInstanceCount;
            public readonly int LastCullingFilteredSortingPositionCount;
            public readonly bool LastCullingUsedFilteredLayout;
            public readonly bool LastCullingUsedPickingFilter;
            public readonly int LastCullingFilterPassCount;
            public readonly int LastCullingFilterCommandCount;
            public readonly int CullingScratchSlotCount;
            public readonly int ActiveCullingScratchSlotCount;
            public readonly int LastCullingScratchSplitCount;
            public readonly int LastCullingScratchPacketCount;
            public readonly int CullingScratchFilteredCommandCapacity;
            public readonly int CullingScratchFilteredRangeCapacity;
            public readonly BatchCullingViewType LastCullingViewType;
            public readonly int LastBoundsPageWorkCount;
            public readonly int LastBoundsRecordWorkCount;
            public readonly int LastCullingSingleMeshCacheRecordCount;
            public readonly int LastCullingMultiMeshCacheRecordCount;
            public readonly int LastCullingMeshFallbackRecordCount;
            public readonly int LastCullingRecordVisibleCacheEntryCount;
            public readonly int LastCullingBatchVisibleCacheEntryCount;
            public readonly int LastVisibleInstanceCapacityCacheEntryCount;
            public readonly int LastPickingDrawBuildWorkCount;
            public readonly int LastBatchDrawBuildWorkCount;
            public readonly int MeshVisibleCountWorkCount;
            public readonly int MeshVisibleCountOutputCount;
            public readonly int MeshBatchVisibleCountOutputCount;
            public readonly int LastMeshVisibleBatchReduceWorkCount;
            public readonly int LastMeshVisibleCountInlineWorkCount;
            public readonly int LastMeshVisibleCountScheduledWorkCount;

            public VividParticleRendererManagerStats(
                int renderRecordCount,
                int renderRecordPoolCount,
                int lastReusedRenderRecordCount,
                int lastCreatedRenderRecordCount,
                int lineGroupCount,
                int lineGroupPoolCount,
                int lastReusedLineGroupCount,
                int lastCreatedLineGroupCount,
                int lastEcsRendererQueryCreatedCount,
                int lastEcsRendererQueryReusedCount,
                int lastEcsRendererQueryCacheBuildCount,
                int lastEcsRendererQueryCacheHitCount,
                int lastEcsRendererQuerySourceScanCount,
                int lastEcsRendererQueryCachedLineCount,
                int lastEcsRendererLineGroupCacheBuildCount,
                int lastEcsRendererLineGroupCacheHitCount,
                int lastEcsRendererLineGroupCacheSourceScanCount,
                int ecsLineGroupCount,
                int ecsLineCount,
                int ecsMatchedLineCount,
                int ecsSkippedLineCount,
                int rendererRecordRefCount,
                int lastInvalidRendererRecordRefCount,
                int drawBatchCount,
                int drawBatchPoolCount,
                int lastReusedDrawBatchCount,
                int lastCreatedDrawBatchCount,
                int lastLockCount,
                int lastCopyOperationCount,
                int lastCopyByteCount,
                bool usesComputeDelta,
                int lastDirtyUploadQueueCount,
                int lastInvalidDirtyUploadQueueCount,
                int lastDirtyUploadBatchQueueCount,
                int lastInvalidDirtyUploadBatchQueueCount,
                int lastUploadRecordWorkCount,
                int lastUploadBatchWorkCount,
                int lastGpuBufferInfoCount,
                int lastRecordCopyDescriptorCount,
                int lastSharedValueBufferInfoCount,
                int lastPerSharpValueBufferInfoCount,
                int lastUploadPageWorkCount,
                int lastTransformUploadPageWorkCount,
                int lastColorUploadPageWorkCount,
                int lastVelocityStretchUploadPageWorkCount,
                int lastUVUploadPageWorkCount,
                int lastCustomDataUploadPageWorkCount,
                int lastMeshIndexUploadPageWorkCount,
                int lastExtraDataUploadPageWorkCount,
                int lastSharedDataWorkCount,
                int lastUploadCopyWorkCount,
                int lastMergedUploadCopyWorkCount,
                int lastUploadCopySortCount,
                int lastUploadColumnMask,
                uint lastUploadDataBits,
                uint lastRenderJobModuleFlags,
                int lastRenderPageJobModuleCount,
                int cullingRecordCount,
                int cullingPageBoundsCapacity,
                int lastCullingRecordBuildWorkCount,
                bool hasPendingCullingRecordBuild,
                int drawCommandCount,
                int drawRangeCount,
                int visibleInstanceCapacity,
                int sortingPositionCapacity,
                int lightDrawCommandCount,
                int lightDrawRangeCount,
                int lightVisibleInstanceCapacity,
                int pickingDrawCommandCount,
                int pickingDrawRangeCount,
                int pickingVisibleInstanceCapacity,
                int selectionDrawCommandCount,
                int selectionDrawRangeCount,
                int selectionVisibleInstanceCapacity,
                int lastCullingSourceDrawCommandCount,
                int lastCullingSourceDrawRangeCount,
                int lastCullingSourceVisibleInstanceCount,
                int lastCullingSourceSortingPositionCount,
                int lastCullingFilteredDrawCommandCount,
                int lastCullingFilteredDrawRangeCount,
                int lastCullingFilteredVisibleInstanceCount,
                int lastCullingFilteredSortingPositionCount,
                int lastCullingUsedFilteredLayout,
                int lastCullingUsedPickingFilter,
                int lastCullingFilterPassCount,
                int lastCullingFilterCommandCount,
                int cullingScratchSlotCount,
                int activeCullingScratchSlotCount,
                int lastCullingScratchSplitCount,
                int lastCullingScratchPacketCount,
                int cullingScratchFilteredCommandCapacity,
                int cullingScratchFilteredRangeCapacity,
                BatchCullingViewType lastCullingViewType,
                int lastBoundsPageWorkCount,
                int lastBoundsRecordWorkCount,
                int lastCullingSingleMeshCacheRecordCount,
                int lastCullingMultiMeshCacheRecordCount,
                int lastCullingMeshFallbackRecordCount,
                int lastCullingRecordVisibleCacheEntryCount,
                int lastCullingBatchVisibleCacheEntryCount,
                int lastVisibleInstanceCapacityCacheEntryCount,
                int lastPickingDrawBuildWorkCount,
                int lastBatchDrawBuildWorkCount,
                int meshVisibleCountWorkCount,
                int meshVisibleCountOutputCount,
                int meshBatchVisibleCountOutputCount,
                int lastMeshVisibleBatchReduceWorkCount,
                int lastMeshVisibleCountInlineWorkCount,
                int lastMeshVisibleCountScheduledWorkCount)
            {
                RenderRecordCount = renderRecordCount;
                RenderRecordPoolCount = renderRecordPoolCount;
                LastReusedRenderRecordCount = lastReusedRenderRecordCount;
                LastCreatedRenderRecordCount = lastCreatedRenderRecordCount;
                LineGroupCount = lineGroupCount;
                LineGroupPoolCount = lineGroupPoolCount;
                LastReusedLineGroupCount = lastReusedLineGroupCount;
                LastCreatedLineGroupCount = lastCreatedLineGroupCount;
                LastEcsRendererQueryCreatedCount = lastEcsRendererQueryCreatedCount;
                LastEcsRendererQueryReusedCount = lastEcsRendererQueryReusedCount;
                LastEcsRendererQueryCacheBuildCount = lastEcsRendererQueryCacheBuildCount;
                LastEcsRendererQueryCacheHitCount = lastEcsRendererQueryCacheHitCount;
                LastEcsRendererQuerySourceScanCount = lastEcsRendererQuerySourceScanCount;
                LastEcsRendererQueryCachedLineCount = lastEcsRendererQueryCachedLineCount;
                LastEcsRendererLineGroupCacheBuildCount = lastEcsRendererLineGroupCacheBuildCount;
                LastEcsRendererLineGroupCacheHitCount = lastEcsRendererLineGroupCacheHitCount;
                LastEcsRendererLineGroupCacheSourceScanCount = lastEcsRendererLineGroupCacheSourceScanCount;
                EcsLineGroupCount = ecsLineGroupCount;
                EcsLineCount = ecsLineCount;
                EcsMatchedLineCount = ecsMatchedLineCount;
                EcsSkippedLineCount = ecsSkippedLineCount;
                RendererRecordRefCount = rendererRecordRefCount;
                LastInvalidRendererRecordRefCount = lastInvalidRendererRecordRefCount;
                DrawBatchCount = drawBatchCount;
                DrawBatchPoolCount = drawBatchPoolCount;
                LastReusedDrawBatchCount = lastReusedDrawBatchCount;
                LastCreatedDrawBatchCount = lastCreatedDrawBatchCount;
                LastLockCount = lastLockCount;
                LastCopyOperationCount = lastCopyOperationCount;
                LastCopyByteCount = lastCopyByteCount;
                UsesComputeDelta = usesComputeDelta;
                LastDirtyUploadQueueCount = lastDirtyUploadQueueCount;
                LastInvalidDirtyUploadQueueCount = lastInvalidDirtyUploadQueueCount;
                LastDirtyUploadBatchQueueCount = lastDirtyUploadBatchQueueCount;
                LastInvalidDirtyUploadBatchQueueCount = lastInvalidDirtyUploadBatchQueueCount;
                LastUploadRecordWorkCount = lastUploadRecordWorkCount;
                LastUploadBatchWorkCount = lastUploadBatchWorkCount;
                LastGpuBufferInfoCount = lastGpuBufferInfoCount;
                LastRecordCopyDescriptorCount = lastRecordCopyDescriptorCount;
                LastSharedValueBufferInfoCount = lastSharedValueBufferInfoCount;
                LastPerSharpValueBufferInfoCount = lastPerSharpValueBufferInfoCount;
                LastUploadPageWorkCount = lastUploadPageWorkCount;
                LastTransformUploadPageWorkCount = lastTransformUploadPageWorkCount;
                LastColorUploadPageWorkCount = lastColorUploadPageWorkCount;
                LastVelocityStretchUploadPageWorkCount = lastVelocityStretchUploadPageWorkCount;
                LastUVUploadPageWorkCount = lastUVUploadPageWorkCount;
                LastCustomDataUploadPageWorkCount = lastCustomDataUploadPageWorkCount;
                LastMeshIndexUploadPageWorkCount = lastMeshIndexUploadPageWorkCount;
                LastExtraDataUploadPageWorkCount = lastExtraDataUploadPageWorkCount;
                LastSharedDataWorkCount = lastSharedDataWorkCount;
                LastUploadCopyWorkCount = lastUploadCopyWorkCount;
                LastMergedUploadCopyWorkCount = lastMergedUploadCopyWorkCount;
                LastUploadCopySortCount = lastUploadCopySortCount;
                LastUploadColumnMask = lastUploadColumnMask;
                LastUploadDataBits = lastUploadDataBits;
                LastRenderJobModuleFlags = lastRenderJobModuleFlags;
                LastRenderPageJobModuleCount = lastRenderPageJobModuleCount;
                CullingRecordCount = cullingRecordCount;
                CullingPageBoundsCapacity = cullingPageBoundsCapacity;
                LastCullingRecordBuildWorkCount = lastCullingRecordBuildWorkCount;
                HasPendingCullingRecordBuild = hasPendingCullingRecordBuild;
                DrawCommandCount = drawCommandCount;
                DrawRangeCount = drawRangeCount;
                VisibleInstanceCapacity = visibleInstanceCapacity;
                SortingPositionCapacity = sortingPositionCapacity;
                LightDrawCommandCount = lightDrawCommandCount;
                LightDrawRangeCount = lightDrawRangeCount;
                LightVisibleInstanceCapacity = lightVisibleInstanceCapacity;
                PickingDrawCommandCount = pickingDrawCommandCount;
                PickingDrawRangeCount = pickingDrawRangeCount;
                PickingVisibleInstanceCapacity = pickingVisibleInstanceCapacity;
                SelectionDrawCommandCount = selectionDrawCommandCount;
                SelectionDrawRangeCount = selectionDrawRangeCount;
                SelectionVisibleInstanceCapacity = selectionVisibleInstanceCapacity;
                LastCullingSourceDrawCommandCount = lastCullingSourceDrawCommandCount;
                LastCullingSourceDrawRangeCount = lastCullingSourceDrawRangeCount;
                LastCullingSourceVisibleInstanceCount = lastCullingSourceVisibleInstanceCount;
                LastCullingSourceSortingPositionCount = lastCullingSourceSortingPositionCount;
                LastCullingFilteredDrawCommandCount = lastCullingFilteredDrawCommandCount;
                LastCullingFilteredDrawRangeCount = lastCullingFilteredDrawRangeCount;
                LastCullingFilteredVisibleInstanceCount = lastCullingFilteredVisibleInstanceCount;
                LastCullingFilteredSortingPositionCount = lastCullingFilteredSortingPositionCount;
                LastCullingUsedFilteredLayout = lastCullingUsedFilteredLayout != 0;
                LastCullingUsedPickingFilter = lastCullingUsedPickingFilter != 0;
                LastCullingFilterPassCount = lastCullingFilterPassCount;
                LastCullingFilterCommandCount = lastCullingFilterCommandCount;
                CullingScratchSlotCount = cullingScratchSlotCount;
                ActiveCullingScratchSlotCount = activeCullingScratchSlotCount;
                LastCullingScratchSplitCount = lastCullingScratchSplitCount;
                LastCullingScratchPacketCount = lastCullingScratchPacketCount;
                CullingScratchFilteredCommandCapacity = cullingScratchFilteredCommandCapacity;
                CullingScratchFilteredRangeCapacity = cullingScratchFilteredRangeCapacity;
                LastCullingViewType = lastCullingViewType;
                LastBoundsPageWorkCount = lastBoundsPageWorkCount;
                LastBoundsRecordWorkCount = lastBoundsRecordWorkCount;
                LastCullingSingleMeshCacheRecordCount = lastCullingSingleMeshCacheRecordCount;
                LastCullingMultiMeshCacheRecordCount = lastCullingMultiMeshCacheRecordCount;
                LastCullingMeshFallbackRecordCount = lastCullingMeshFallbackRecordCount;
                LastCullingRecordVisibleCacheEntryCount = lastCullingRecordVisibleCacheEntryCount;
                LastCullingBatchVisibleCacheEntryCount = lastCullingBatchVisibleCacheEntryCount;
                LastVisibleInstanceCapacityCacheEntryCount = lastVisibleInstanceCapacityCacheEntryCount;
                LastPickingDrawBuildWorkCount = lastPickingDrawBuildWorkCount;
                LastBatchDrawBuildWorkCount = lastBatchDrawBuildWorkCount;
                MeshVisibleCountWorkCount = meshVisibleCountWorkCount;
                MeshVisibleCountOutputCount = meshVisibleCountOutputCount;
                MeshBatchVisibleCountOutputCount = meshBatchVisibleCountOutputCount;
                LastMeshVisibleBatchReduceWorkCount = lastMeshVisibleBatchReduceWorkCount;
                LastMeshVisibleCountInlineWorkCount = lastMeshVisibleCountInlineWorkCount;
                LastMeshVisibleCountScheduledWorkCount = lastMeshVisibleCountScheduledWorkCount;
            }
        }

        internal readonly struct VividParticleSystemRuntimeStats
        {
            public readonly int ParticleCount;
            public readonly float Time;
            public readonly int PageSize;
            public readonly int StorageCapacity;
            public readonly int StoragePageCount;
            public readonly bool UsesEcsStorage;
            public readonly bool HasPendingSimulation;
            public readonly int PendingJobCount;
            public readonly int LastEmissionInitializeWorkCount;
            public readonly int LastEmissionInitializeInlineWorkCount;
            public readonly int LastEmissionInitializeScheduledWorkCount;

            public VividParticleSystemRuntimeStats(
                int particleCount,
                float time,
                int pageSize,
                int storageCapacity,
                int storagePageCount,
                bool usesEcsStorage,
                bool hasPendingSimulation,
                int pendingJobCount,
                int lastEmissionInitializeWorkCount,
                int lastEmissionInitializeInlineWorkCount,
                int lastEmissionInitializeScheduledWorkCount)
            {
                ParticleCount = particleCount;
                Time = time;
                PageSize = pageSize;
                StorageCapacity = storageCapacity;
                StoragePageCount = storagePageCount;
                UsesEcsStorage = usesEcsStorage;
                HasPendingSimulation = hasPendingSimulation;
                PendingJobCount = pendingJobCount;
                LastEmissionInitializeWorkCount = lastEmissionInitializeWorkCount;
                LastEmissionInitializeInlineWorkCount = lastEmissionInitializeInlineWorkCount;
                LastEmissionInitializeScheduledWorkCount = lastEmissionInitializeScheduledWorkCount;
            }
        }

        internal readonly struct VividParticleSystemManagerStats
        {
            public readonly bool IsInitialized;
            public readonly int Capacity;
            public readonly int LastUploadedCount;
            public readonly int CullingCallCount;
            public readonly int VisibleCullingCallCount;
            public readonly bool LastVisible;
            public readonly BatchCullingViewType LastViewType;
            public readonly int LastDrawCommandCount;
            public readonly int LastVisibleInstanceCount;
            public readonly int PendingJobCount;
            public readonly int ScheduledJobCount;
            public readonly int CompletedJobCount;
            public readonly int LastScheduledFrame;
            public readonly int LastCompletedFrame;
            public readonly int InstanceDataBufferCount;
            public readonly int LastUploadBufferIndex;
            public readonly int LastUploadOperationCount;
            public readonly int LastUploadByteCount;

            public VividParticleSystemManagerStats(
                bool isInitialized,
                int capacity,
                int lastUploadedCount,
                int cullingCallCount,
                int visibleCullingCallCount,
                bool lastVisible,
                BatchCullingViewType lastViewType,
                int lastDrawCommandCount,
                int lastVisibleInstanceCount,
                int pendingJobCount,
                int scheduledJobCount,
                int completedJobCount,
                int lastScheduledFrame,
                int lastCompletedFrame,
                int instanceDataBufferCount,
                int lastUploadBufferIndex,
                int lastUploadOperationCount,
                int lastUploadByteCount)
            {
                IsInitialized = isInitialized;
                Capacity = capacity;
                LastUploadedCount = lastUploadedCount;
                CullingCallCount = cullingCallCount;
                VisibleCullingCallCount = visibleCullingCallCount;
                LastVisible = lastVisible;
                LastViewType = lastViewType;
                LastDrawCommandCount = lastDrawCommandCount;
                LastVisibleInstanceCount = lastVisibleInstanceCount;
                PendingJobCount = pendingJobCount;
                ScheduledJobCount = scheduledJobCount;
                CompletedJobCount = completedJobCount;
                LastScheduledFrame = lastScheduledFrame;
                LastCompletedFrame = lastCompletedFrame;
                InstanceDataBufferCount = instanceDataBufferCount;
                LastUploadBufferIndex = lastUploadBufferIndex;
                LastUploadOperationCount = lastUploadOperationCount;
                LastUploadByteCount = lastUploadByteCount;
            }
        }
    }
}
