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
        private static unsafe ParticleBoundsData CalculateParticleBoundsPage(
            ParticleBoundsSource source,
            int particleStart,
            int particleCount)
        {
            int start = math.clamp(particleStart, 0, source.ActiveCount);
            int end = math.clamp(start + math.max(0, particleCount), start, source.ActiveCount);
            if (start >= end)
                return default;

            float3 min = new(float.MaxValue, float.MaxValue, float.MaxValue);
            float3 max = new(float.MinValue, float.MinValue, float.MinValue);
            for (int index = start; index < end; index++)
            {
                float3 position = source.SimulationSpace == (int)VividParticleSystemSimulationSpace.Local
                    ? math.transform(source.LocalToWorld, source.Positions[index])
                    : source.Positions[index];
                float extent = GetParticleWorldExtent(source, index);
                float3 extent3 = new(extent, extent, extent);
                min = math.min(min, position - extent3);
                max = math.max(max, position + extent3);
            }

            return CreateBoundsData(min, max);
        }

        private static unsafe float GetParticleWorldExtent(ParticleBoundsSource source, int particleIndex)
        {
            float renderSize = math.max(
                VividParticleMainModule.MinimumStartSize,
                source.Sizes[particleIndex]
                * source.SizeScale
                * math.max(0.0f, source.SizeOverLifetimeMaxMultiplier)
                * (source.NoiseSizeMultipliers != null
                    ? math.max(0.0f, source.NoiseSizeMultipliers[particleIndex])
                    : 1.0f));

            if (source.RenderMode == (int)VividParticleRenderMode.Mesh && source.MeshExtent > 0.0f)
                return math.max(VividParticleMainModule.MinimumStartSize, source.MeshExtent * renderSize);

            if (source.RenderMode == (int)VividParticleRenderMode.Stretch)
            {
                float length = math.max(
                    VividParticleMainModule.MinimumStartSize,
                    renderSize * source.StretchLengthScale
                    + math.length(GetBoundsVelocity(source, particleIndex)) * source.StretchSpeedScale);
                return math.max(renderSize, length) * 0.5f;
            }

            return renderSize * 0.5f;
        }

        private static unsafe float3 GetBoundsVelocity(ParticleBoundsSource source, int particleIndex)
        {
            float3 velocity = source.Velocities[particleIndex];
            if (source.AnimatedVelocityEnabled != 0 && source.AnimatedVelocities != null)
                velocity += source.AnimatedVelocities[particleIndex];
            return velocity;
        }

        private static ParticleBoundsData CreateBoundsData(float3 min, float3 max)
        {
            float3 center = (min + max) * 0.5f;
            float3 extents = math.max((max - min) * 0.5f, float3.zero);
            return new ParticleBoundsData
            {
                Center = center,
                Extents = extents,
                IsValid = 1,
            };
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private unsafe struct ParticleBoundsNativeCollectJob : IJob
        {
            [ReadOnly]
            public NativeArray<ParticleRendererRecordRef> RecordRefs;
            [ReadOnly]
            public NativeArray<ParticleRendererDynamicRecord> RendererRecords;

            public NativeList<ParticleBoundsPageWork> PageWorks;

            [WriteOnly]
            public NativeArray<ParticleBoundsRecordReduceWork> RecordWorks;

            [WriteOnly]
            public NativeArray<int> Result;

            public void Execute()
            {
                int recordWorkCount = 0;
                int recordCount = math.min(RecordRefs.Length, RecordWorks.Length);
                for (int recordIndex = 0; recordIndex < recordCount; recordIndex++)
                {
                    RecordWorks[recordIndex] = default;
                    ParticleRendererRecordRef recordRef = RecordRefs[recordIndex];
                    int recordSlot = recordRef.RecordSlot;
                    if ((uint)recordSlot >= (uint)RendererRecords.Length)
                        continue;

                    ParticleRendererDynamicRecord dynamicRecord = RendererRecords[recordSlot];
                    if (dynamicRecord.IsValid == 0
                        || dynamicRecord.RecordVersion != recordRef.RecordVersion
                        || dynamicRecord.IsRenderable == 0)
                    {
                        continue;
                    }

                    int count = math.clamp(
                        dynamicRecord.ActiveCount,
                        0,
                        math.max(0, dynamicRecord.StorageCapacity));
                    if (dynamicRecord.HasCachedWorldBounds != 0
                        && dynamicRecord.CompletedBoundsVersion == dynamicRecord.BoundsVersion
                        && dynamicRecord.CachedBoundsActiveCount == count)
                    {
                        continue;
                    }

                    ParticleBoundsSource source = dynamicRecord.BoundsSource;
                    int pageCount = count > 0 && source.Positions != null
                        ? math.max(1, GetCullingRecordCount(count))
                        : 0;
                    int pageStart = dynamicRecord.CullingPageBoundsOffset;
                    if (pageCount > 0
                        && (pageStart < 0
                            || dynamicRecord.CullingPageBoundsCapacity < pageCount
                            || PageWorks.Length > PageWorks.Capacity - pageCount))
                    {
                        continue;
                    }

                    for (int pageIndex = 0; pageIndex < pageCount; pageIndex++)
                    {
                        int particleStart = pageIndex * BillboardPageSize;
                        PageWorks.AddNoResize(new ParticleBoundsPageWork
                        {
                            Page = new VividEcsPageInfo(
                                dynamicRecord.EcsLineId,
                                pageIndex,
                                particleStart,
                                math.clamp(
                                    count - particleStart,
                                    0,
                                    BillboardPageSize)),
                            Source = source,
                            ResultIndex = pageStart + pageIndex,
                        });
                    }

                    RecordWorks[recordIndex] = new ParticleBoundsRecordReduceWork
                    {
                        RecordSlot = recordSlot,
                        RecordVersion = dynamicRecord.RecordVersion,
                        BoundsVersion = dynamicRecord.BoundsVersion,
                        PageStart = math.max(0, pageStart),
                        PageCount = pageCount,
                        ActiveCount = count,
                        UsesPageBillboard = UsesPageBillboardRenderMode(
                            (VividParticleRenderMode)dynamicRecord.RenderMode) ? 1 : 0,
                    };
                    recordWorkCount++;
                }

                if (Result.Length >= 2)
                {
                    Result[0] = PageWorks.Length;
                    Result[1] = recordWorkCount;
                }
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private struct ParticleBoundsWorkBuildJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<ParticleBoundsWorkBuildInput> Inputs;

            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleBoundsPageWork> PageWorks;

            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleBoundsRecordReduceWork> RecordWorks;

            public void Execute(int index)
            {
                ParticleBoundsWorkBuildInput input = Inputs[index];
                if ((uint)index >= (uint)RecordWorks.Length)
                    return;

                int pageEnd = math.min(input.WorkStart + input.PageCount, PageWorks.Length);
                for (int workIndex = input.WorkStart; workIndex < pageEnd; workIndex++)
                {
                    int pageIndex = workIndex - input.WorkStart;
                    int particleStart = pageIndex * BillboardPageSize;
                    int particleCount = math.clamp(
                        input.ActiveCount - particleStart,
                        0,
                        BillboardPageSize);
                    PageWorks[workIndex] = new ParticleBoundsPageWork
                    {
                        Page = new VividEcsPageInfo(
                            input.EcsLineId,
                            pageIndex,
                            particleStart,
                            particleCount),
                        Source = input.Source,
                        ResultIndex = input.PageStart + pageIndex,
                    };
                }

                RecordWorks[index] = new ParticleBoundsRecordReduceWork
                {
                    RecordSlot = input.RecordSlot,
                    RecordVersion = input.RecordVersion,
                    BoundsVersion = input.BoundsVersion,
                    PageStart = input.PageStart,
                    PageCount = input.PageCount,
                    ActiveCount = input.ActiveCount,
                    UsesPageBillboard = input.UsesPageBillboard,
                };
            }
        }

        [BurstCompile(DisableSafetyChecks = true, FloatMode = FloatMode.Fast, OptimizeFor = OptimizeFor.Performance)]
        private struct ParticleBoundsBatchPageJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<ParticleBoundsPageWork> Works;

            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleBoundsData> PageBounds;

            public void Execute(int index)
            {
                ParticleBoundsPageWork work = Works[index];
                if ((uint)work.ResultIndex >= (uint)PageBounds.Length)
                    return;

                PageBounds[work.ResultIndex] = CalculateParticleBoundsPage(
                    work.Source,
                    work.Page.StartIndex,
                    work.Page.EntryCount);
            }
        }

        [BurstCompile(DisableSafetyChecks = true, FloatMode = FloatMode.Fast, OptimizeFor = OptimizeFor.Performance)]
        private struct ParticleBoundsBatchPageDeferredJob : IJobParallelForDefer
        {
            [ReadOnly]
            public NativeArray<ParticleBoundsPageWork> Works;

            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleBoundsData> PageBounds;

            public void Execute(int index)
            {
                ParticleBoundsPageWork work = Works[index];
                if ((uint)work.ResultIndex >= (uint)PageBounds.Length)
                    return;

                PageBounds[work.ResultIndex] = CalculateParticleBoundsPage(
                    work.Source,
                    work.Page.StartIndex,
                    work.Page.EntryCount);
            }
        }

        [BurstCompile(DisableSafetyChecks = true, FloatMode = FloatMode.Fast, OptimizeFor = OptimizeFor.Performance)]
        private struct ParticleBoundsBatchReduceJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<ParticleBoundsRecordReduceWork> Works;
            [ReadOnly]
            public NativeArray<ParticleBoundsData> PageBounds;

            public NativeArray<ParticleBoundsRecordResult> RecordResults;

            public void Execute(int index)
            {
                ParticleBoundsRecordReduceWork work = Works[index];
                if (work.BoundsVersion <= 0)
                {
                    RecordResults[index] = default;
                    return;
                }

                float3 min = new(float.MaxValue, float.MaxValue, float.MaxValue);
                float3 max = new(float.MinValue, float.MinValue, float.MinValue);
                bool hasBounds = false;
                int pageEnd = math.min(work.PageStart + work.PageCount, PageBounds.Length);
                for (int pageIndex = work.PageStart; pageIndex < pageEnd; pageIndex++)
                {
                    ParticleBoundsData bounds = PageBounds[pageIndex];
                    if (bounds.IsValid == 0)
                        continue;

                    min = math.min(min, bounds.Center - bounds.Extents);
                    max = math.max(max, bounds.Center + bounds.Extents);
                    hasBounds = true;
                }

                RecordResults[index] = new ParticleBoundsRecordResult
                {
                    RecordSlot = work.RecordSlot,
                    RecordVersion = work.RecordVersion,
                    BoundsVersion = work.BoundsVersion,
                    WorldBounds = hasBounds ? CreateBoundsData(min, max) : default,
                    PageStart = work.PageStart,
                    PageCount = work.PageCount,
                    ActiveCount = work.ActiveCount,
                    UsesPageBillboard = work.UsesPageBillboard,
                };
            }
        }

        [BurstCompile(DisableSafetyChecks = true, FloatMode = FloatMode.Fast, OptimizeFor = OptimizeFor.Performance)]
        private struct ParticleCullingLayoutCollectJob : IJob
        {
            [ReadOnly]
            public NativeArray<ParticleRendererRecordRef> RecordRefs;
            [ReadOnly]
            public NativeArray<ParticleMeshVisibleRecordCountRef> MeshVisibleRecordCountRefs;
            public NativeArray<ParticleRendererDynamicRecord> RendererRecords;
            public NativeArray<ParticleNativeDrawBatchRecord> DrawBatches;
            public NativeArray<ParticleCullingRecordBuildWork> CullingWorks;
            public NativeArray<ParticlePickingDrawBuildWork> PickingWorks;
            public NativeArray<ParticleBatchDrawBuildWork> BatchWorks;
            public NativeArray<ParticleCullingLayoutCollectResult> Result;

            public void Execute()
            {
                ParticleCullingLayoutCollectResult result = default;
                for (int batchIndex = 0; batchIndex < DrawBatches.Length; batchIndex++)
                {
                    ParticleNativeDrawBatchRecord nativeBatch = DrawBatches[batchIndex];
                    result.VisibleInstanceCapacityCacheEntryCount +=
                        VividParticleRendererManager.ResetBatchCullingCache(
                        ref nativeBatch,
                        math.max(1, nativeBatch.MeshCommandCount));
                    DrawBatches[batchIndex] = nativeBatch;
                }

                int cullingRecordCount = 0;
                int recordCount = math.min(
                    RecordRefs.Length,
                    math.min(CullingWorks.Length, PickingWorks.Length));
                for (int recordIndex = 0; recordIndex < recordCount; recordIndex++)
                {
                    CullingWorks[recordIndex] = default;
                    PickingWorks[recordIndex] = default;
                    ParticleRendererRecordRef recordRef = RecordRefs[recordIndex];
                    if ((uint)recordRef.RecordSlot >= (uint)RendererRecords.Length
                        || (uint)recordRef.BatchIndex >= (uint)DrawBatches.Length)
                    {
                        result.InvalidRecordRefCount++;
                        continue;
                    }

                    ParticleRendererDynamicRecord dynamicRecord =
                        RendererRecords[recordRef.RecordSlot];
                    ParticleNativeDrawBatchRecord nativeBatch =
                        DrawBatches[recordRef.BatchIndex];
                    if (dynamicRecord.IsValid == 0
                        || dynamicRecord.RecordVersion != recordRef.RecordVersion
                        || dynamicRecord.BatchIndex != recordRef.BatchIndex
                        || nativeBatch.IsValid == 0)
                    {
                        result.InvalidRecordRefCount++;
                        continue;
                    }

                    dynamicRecord.CullingRecordStart = -1;
                    dynamicRecord.CullingRecordCount = 0;
                    if (!VividParticleRendererManager.TryCreateCullingRecordBuildWork(
                            dynamicRecord,
                            cullingRecordCount,
                            nativeBatch.UsesPageBillboard != 0,
                            out ParticleCullingRecordBuildWork cullingWork))
                    {
                        RendererRecords[recordRef.RecordSlot] = dynamicRecord;
                        continue;
                    }

                    CullingWorks[recordIndex] = cullingWork;
                    int pageCount = math.max(0, cullingWork.PageCount);
                    dynamicRecord.CullingRecordStart = cullingRecordCount;
                    dynamicRecord.CullingRecordCount = pageCount;
                    VividParticleRendererManager.AddBatchCullingRecordRange(
                        ref nativeBatch,
                        cullingRecordCount,
                        pageCount);
                    cullingRecordCount += pageCount;
                    result.ValidCullingWorkCount++;

                    int meshCommandCount = math.max(1, nativeBatch.MeshCommandCount);
                    ParticleMeshVisibleRecordCountRef meshVisibleRef =
                        (uint)recordIndex < (uint)MeshVisibleRecordCountRefs.Length
                            ? MeshVisibleRecordCountRefs[recordIndex]
                            : default;
                    if (ShouldRenderBatchForView(
                            (ShadowCastingMode)nativeBatch.ShadowCastingMode,
                            BatchCullingViewType.Camera))
                    {
                        int defaultVisibleCount = GetVisibleInstanceCount(
                            (VividParticleRenderMode)dynamicRecord.RenderMode,
                            dynamicRecord.ActiveCount);
                        PickingWorks[recordIndex] = new ParticlePickingDrawBuildWork
                        {
                            IsValid = 1,
                            CommandTemplate = VividParticleRendererManager.CreateDrawCommandInput(
                                nativeBatch,
                                dynamicRecord.CullingRecordStart,
                                dynamicRecord.CullingRecordCount,
                                visibleOffset: 0,
                                maxVisibleCount: 0,
                                sortingPositionOffset: 0,
                                dynamicRecord.Layer,
                                dynamicRecord.SceneCullingMask,
                                EntityId.FromULong(dynamicRecord.PickingEntityId),
                                requiresSortingPositions: false),
                            MeshIdOffset = nativeBatch.CullingMeshIdOffset,
                            MeshCommandCount = meshCommandCount,
                            UsesPageBillboard = nativeBatch.UsesPageBillboard,
                            DefaultVisibleCount = defaultVisibleCount,
                            MeshVisibleCountOffset = meshVisibleRef.IsValid != 0
                                ? meshVisibleRef.CountOffset
                                : -1,
                            MeshVisibleCountCount = meshVisibleRef.IsValid != 0
                                ? meshVisibleRef.MeshCount
                                : 0,
                            IsEditorSelected = dynamicRecord.IsEditorSelected,
                        };
                        result.ValidPickingWorkCount++;
                        result.PickingDrawCommandCapacity += meshCommandCount;
                    }

                    if (meshCommandCount <= 1)
                    {
                        nativeBatch.SingleMeshVisibleCapacity += GetVisibleInstanceCount(
                            (VividParticleRenderMode)dynamicRecord.RenderMode,
                            dynamicRecord.ActiveCount);
                        result.SingleMeshRecordCount++;
                    }
                    else if (meshVisibleRef.IsValid == 0
                        || meshVisibleRef.CountOffset < 0
                        || meshVisibleRef.MeshCount < meshCommandCount)
                    {
                        result.MultiMeshFallbackRecordCount++;
                    }

                    DrawBatches[recordRef.BatchIndex] = nativeBatch;
                    RendererRecords[recordRef.RecordSlot] = dynamicRecord;
                }

                int batchWorkCount = math.min(DrawBatches.Length, BatchWorks.Length);
                for (int batchIndex = 0; batchIndex < batchWorkCount; batchIndex++)
                {
                    BatchWorks[batchIndex] = default;
                    ParticleNativeDrawBatchRecord nativeBatch = DrawBatches[batchIndex];
                    int recordStart = nativeBatch.CullingRecordStart;
                    int batchRecordCount = nativeBatch.CullingRecordCount;
                    if (nativeBatch.IsValid == 0 || recordStart < 0 || batchRecordCount <= 0)
                        continue;

                    bool renderCamera = ShouldRenderBatchForView(
                        (ShadowCastingMode)nativeBatch.ShadowCastingMode,
                        BatchCullingViewType.Camera);
                    bool renderLight = nativeBatch.ShadowCastingMode != (int)ShadowCastingMode.Off;
                    if (!renderCamera && !renderLight)
                        continue;

                    int meshCommandCount = math.max(1, nativeBatch.MeshCommandCount);
                    BatchWorks[batchIndex] = new ParticleBatchDrawBuildWork
                    {
                        IsValid = 1,
                        CommandTemplate = VividParticleRendererManager.CreateDrawCommandInput(
                            nativeBatch,
                            recordStart,
                            batchRecordCount,
                            visibleOffset: 0,
                            maxVisibleCount: 0,
                            sortingPositionOffset: 0,
                            layer: math.clamp(nativeBatch.Layer, 0, 31),
                            sceneCullingMask: nativeBatch.SceneCullingMask,
                            pickingEntityId: EntityId.None,
                            requiresSortingPositions: nativeBatch.RequiresSortingPositions != 0),
                        MeshIdOffset = nativeBatch.CullingMeshIdOffset,
                        MeshCommandCount = meshCommandCount,
                        DefaultVisibleCount = nativeBatch.SingleMeshVisibleCapacity,
                        MeshVisibleCountOffset = nativeBatch.MeshVisibleCountOffset,
                        MeshVisibleCountCount = nativeBatch.MeshVisibleCountCount,
                        UsesPageBillboard = nativeBatch.UsesPageBillboard,
                        RenderCamera = renderCamera ? 1 : 0,
                        RenderLight = renderLight ? 1 : 0,
                        RequiresSortingPositions = nativeBatch.RequiresSortingPositions,
                    };
                    result.ValidBatchWorkCount++;
                    result.BatchDrawCommandCapacity += meshCommandCount;
                }

                result.CullingRecordCount = cullingRecordCount;
                Result[0] = result;
            }
        }

        [BurstCompile(DisableSafetyChecks = true, FloatMode = FloatMode.Fast, OptimizeFor = OptimizeFor.Performance)]
        private unsafe struct ParticleCullingRecordBuildJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<ParticleCullingRecordBuildWork> Works;
            [ReadOnly]
            public NativeArray<ParticleBoundsData> PageBounds;

            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleCullingRecord> Records;

            public void Execute(int workIndex)
            {
                ParticleCullingRecordBuildWork work = Works[workIndex];
                int particleStart = 0;
                for (int pageIndex = 0; pageIndex < work.PageCount; pageIndex++)
                {
                    int boundsIndex = work.PageBoundsOffset + pageIndex;
                    int outputIndex = work.OutputOffset + pageIndex;
                    if ((uint)boundsIndex >= (uint)PageBounds.Length
                        || (uint)outputIndex >= (uint)Records.Length)
                    {
                        return;
                    }

                    int pageParticleCount = math.clamp(
                        work.ActiveCount - particleStart,
                        0,
                        BillboardPageSize);
                    ParticleBoundsData bounds = PageBounds[boundsIndex];
                    Records[outputIndex] = new ParticleCullingRecord
                    {
                        BoundsCenter = bounds.IsValid != 0 ? bounds.Center : work.FallbackBoundsCenter,
                        BoundsExtents = bounds.IsValid != 0 ? bounds.Extents : float3.zero,
                        BatchBaseIndex = work.BatchBaseIndex + particleStart,
                        SpanBaseIndex = work.UsesPageBillboard != 0
                            ? work.SpanBaseIndex + pageIndex
                            : work.SpanBaseIndex,
                        ActiveCount = pageParticleCount,
                        UsesPageBillboard = work.UsesPageBillboard,
                        IsEditorSelected = work.IsEditorSelected,
                        SceneCullingMask = work.SceneCullingMask,
                        ParticleStart = particleStart,
                        MeshIndices = work.MeshIndices,
                        Positions = work.Positions,
                        PositionCapacity = work.PositionCapacity,
                        LocalToWorld = work.LocalToWorld,
                        SimulationSpace = work.SimulationSpace,
                    };
                    particleStart += BillboardPageSize;
                }
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private struct ParticleMeshVisibleCollectJob : IJob
        {
            [ReadOnly]
            public NativeArray<ParticleRendererRecordRef> RecordRefs;
            [ReadOnly]
            public NativeArray<ParticleRendererDynamicRecord> RendererRecords;
            public NativeArray<ParticleNativeDrawBatchRecord> DrawBatches;
            public NativeArray<ParticleMeshVisibleCountWork> CountWorks;
            public NativeArray<ParticleMeshVisibleRecordCountRef> RecordCountRefs;
            public NativeArray<ParticleMeshVisibleBatchReduceWork> ReduceWorks;
            public NativeArray<ParticleMeshVisibleCollectResult> Result;

            public void Execute()
            {
                ParticleMeshVisibleCollectResult result = default;
                int batchCount = math.min(DrawBatches.Length, ReduceWorks.Length);
                for (int batchIndex = 0; batchIndex < batchCount; batchIndex++)
                {
                    ReduceWorks[batchIndex] = default;
                    ParticleNativeDrawBatchRecord nativeBatch = DrawBatches[batchIndex];
                    nativeBatch.MeshVisibleCountOffset = -1;
                    nativeBatch.MeshVisibleCountCount = 0;
                    int meshCommandCount = math.max(1, nativeBatch.MeshCommandCount);
                    if (nativeBatch.IsValid != 0
                        && meshCommandCount > 1
                        && nativeBatch.RendererRecordRefCount > 0)
                    {
                        nativeBatch.MeshVisibleCountOffset = result.BatchOutputLength;
                        nativeBatch.MeshVisibleCountCount = meshCommandCount;
                        ReduceWorks[batchIndex] = new ParticleMeshVisibleBatchReduceWork
                        {
                            IsValid = 1,
                            RecordRefStart = nativeBatch.RendererRecordRefStart,
                            RecordRefCount = nativeBatch.RendererRecordRefCount,
                            MeshCount = meshCommandCount,
                            OutputOffset = result.BatchOutputLength,
                        };
                        result.BatchOutputLength += meshCommandCount;
                        result.ValidReduceWorkCount++;
                    }

                    DrawBatches[batchIndex] = nativeBatch;
                }

                int recordCount = math.min(
                    RecordRefs.Length,
                    math.min(CountWorks.Length, RecordCountRefs.Length));
                for (int recordIndex = 0; recordIndex < recordCount; recordIndex++)
                {
                    CountWorks[recordIndex] = default;
                    RecordCountRefs[recordIndex] = default;
                    ParticleRendererRecordRef recordRef = RecordRefs[recordIndex];
                    if ((uint)recordRef.RecordSlot >= (uint)RendererRecords.Length
                        || (uint)recordRef.BatchIndex >= (uint)DrawBatches.Length)
                    {
                        result.InvalidRecordRefCount++;
                        continue;
                    }

                    ParticleRendererDynamicRecord dynamicRecord =
                        RendererRecords[recordRef.RecordSlot];
                    ParticleNativeDrawBatchRecord nativeBatch =
                        DrawBatches[recordRef.BatchIndex];
                    if (dynamicRecord.IsValid == 0
                        || dynamicRecord.RecordVersion != recordRef.RecordVersion
                        || dynamicRecord.BatchIndex != recordRef.BatchIndex
                        || nativeBatch.IsValid == 0)
                    {
                        result.InvalidRecordRefCount++;
                        continue;
                    }

                    int meshCommandCount = math.max(1, nativeBatch.MeshCommandCount);
                    if (meshCommandCount > 1
                        && VividParticleRendererManager.TryCreateMeshVisibleCountWork(
                            dynamicRecord,
                            (VividParticleRenderMode)dynamicRecord.RenderMode,
                            meshCommandCount,
                            result.CountOutputLength,
                            out ParticleMeshVisibleCountWork countWork))
                    {
                        CountWorks[recordIndex] = countWork;
                        RecordCountRefs[recordIndex] = new ParticleMeshVisibleRecordCountRef
                        {
                            IsValid = 1,
                            CountOffset = result.CountOutputLength,
                            MeshCount = meshCommandCount,
                        };
                        result.CountOutputLength += meshCommandCount;
                        result.ValidCountWorkCount++;
                    }

                }

                Result[0] = result;
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private unsafe struct ParticleMeshVisibleCountJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<ParticleMeshVisibleCountWork> Works;

            [NativeDisableParallelForRestriction]
            public NativeArray<int> MeshVisibleCounts;

            public void Execute(int workIndex)
            {
                ParticleMeshVisibleCountWork work = Works[workIndex];
                if (work.IsValid == 0)
                    return;

                int meshCount = math.max(1, work.MeshCount);
                int outputOffset = math.max(0, work.OutputOffset);
                for (int meshIndex = 0; meshIndex < meshCount; meshIndex++)
                    MeshVisibleCounts[outputOffset + meshIndex] = 0;

                int activeCount = math.max(0, work.ActiveCount);
                if (work.MeshIndices == null)
                {
                    MeshVisibleCounts[outputOffset] = activeCount;
                    return;
                }

                for (int particleIndex = 0; particleIndex < activeCount; particleIndex++)
                {
                    int meshIndex = ResolveMeshIndexSlot(work.MeshIndices[particleIndex], meshCount);
                    MeshVisibleCounts[outputOffset + meshIndex]++;
                }
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private struct ParticleMeshVisibleBatchReduceJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<ParticleMeshVisibleBatchReduceWork> Works;
            [ReadOnly]
            public NativeArray<ParticleMeshVisibleRecordCountRef> RecordRefs;
            [ReadOnly]
            public NativeArray<int> RecordCounts;

            [NativeDisableParallelForRestriction]
            public NativeArray<int> BatchCounts;

            public void Execute(int workIndex)
            {
                ParticleMeshVisibleBatchReduceWork work = Works[workIndex];
                if (work.IsValid == 0)
                    return;

                int meshCount = math.max(1, work.MeshCount);
                for (int meshIndex = 0; meshIndex < meshCount; meshIndex++)
                {
                    int total = 0;
                    int recordEnd = math.min(
                        work.RecordRefStart + math.max(0, work.RecordRefCount),
                        RecordRefs.Length);
                    for (int recordIndex = work.RecordRefStart; recordIndex < recordEnd; recordIndex++)
                    {
                        ParticleMeshVisibleRecordCountRef recordRef = RecordRefs[recordIndex];
                        if (recordRef.IsValid == 0)
                            continue;

                        if (meshIndex >= recordRef.MeshCount)
                            continue;

                        int countIndex = recordRef.CountOffset + meshIndex;
                        if ((uint)countIndex < (uint)RecordCounts.Length)
                            total += RecordCounts[countIndex];
                    }

                    int outputIndex = work.OutputOffset + meshIndex;
                    if ((uint)outputIndex < (uint)BatchCounts.Length)
                        BatchCounts[outputIndex] = total;
                }
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private unsafe struct ParticleFilteredDrawLayoutCompactJob : IJob
        {
            [ReadOnly]
            public NativeArray<ParticleDrawCommandInput> SourceCommands;
            public uint CullingLayerMask;
            public ulong CullingSceneMask;
            public int ViewType;
            public ParticlePickingIncludeExcludeFilter PickingFilter;
            public NativeArray<ParticleDrawCommandInput> OutputCommands;
            public NativeArray<ParticleDrawRangeInput> OutputRanges;
            [NativeDisableUnsafePtrRestriction]
            public int* ResultCounts;

            public void Execute()
            {
                int commandIndex = 0;
                int rangeIndex = 0;
                int visibleOffset = 0;
                int sortingPositionOffset = 0;
                ParticleDrawRangeInput lastRange = default;
                BatchCullingViewType viewType = (BatchCullingViewType)ViewType;
                for (int sourceIndex = 0; sourceIndex < SourceCommands.Length; sourceIndex++)
                {
                    ParticleDrawCommandInput command = SourceCommands[sourceIndex];
                    if (!ShouldKeepDrawCommandForCulling(
                            CullingLayerMask,
                            CullingSceneMask,
                            command.Layer,
                            command.SceneCullingMask,
                            command.RecordCount,
                            command.MaxVisibleCount,
                            command.ShadowCastingMode,
                            viewType))
                    {
                        continue;
                    }

                    if (!DoesPickingCommandPassFilter(command, viewType, PickingFilter))
                        continue;

                    command.VisibleOffset = visibleOffset;
                    command.SortingPositionOffset = command.HasSortingPositions != 0
                        ? sortingPositionOffset
                        : 0;
                    OutputCommands[commandIndex] = command;

                    ParticleDrawRangeInput nextRange = CreateDrawRangeInput(
                        command,
                        commandIndex,
                        drawCommandCount: 1);
                    if (rangeIndex > 0 && CanMergeDrawRanges(lastRange, nextRange, commandIndex))
                    {
                        lastRange.DrawCommandsCount++;
                        OutputRanges[rangeIndex - 1] = lastRange;
                    }
                    else
                    {
                        lastRange = nextRange;
                        OutputRanges[rangeIndex++] = nextRange;
                    }

                    visibleOffset += command.MaxVisibleCount;
                    if (command.HasSortingPositions != 0)
                        sortingPositionOffset += command.MaxVisibleCount;

                    commandIndex++;
                }

                ResultCounts[0] = commandIndex;
                ResultCounts[1] = rangeIndex;
                ResultCounts[2] = visibleOffset;
                ResultCounts[3] = sortingPositionOffset;
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private struct ParticlePickingDrawCommandBuildJob : IJob
        {
            [ReadOnly]
            public NativeArray<ParticlePickingDrawBuildWork> Works;
            [ReadOnly]
            public NativeArray<BatchMeshID> MeshIds;
            [ReadOnly]
            public NativeArray<int> MeshVisibleCounts;

            public NativeList<ParticleDrawCommandInput> PickingCommands;
            public NativeList<ParticleDrawRangeInput> PickingRanges;
            public NativeList<ParticleDrawCommandInput> SelectionCommands;
            public NativeList<ParticleDrawRangeInput> SelectionRanges;
            public NativeArray<ParticlePickingDrawBuildResult> Result;

            public void Execute()
            {
                ParticlePickingDrawBuildResult result = default;
                for (int workIndex = 0; workIndex < Works.Length; workIndex++)
                {
                    ParticlePickingDrawBuildWork work = Works[workIndex];
                    if (work.IsValid == 0)
                        continue;

                    int meshCommandCount = math.max(1, work.MeshCommandCount);
                    for (int meshCommandIndex = 0; meshCommandIndex < meshCommandCount; meshCommandIndex++)
                    {
                        int visibleCount = ResolveVisibleCount(work, meshCommandIndex, meshCommandCount);
                        if (visibleCount <= 0)
                            continue;

                        ParticleDrawCommandInput command = work.CommandTemplate;
                        command.VisibleOffset = result.PickingVisibleInstanceCapacity;
                        command.MaxVisibleCount = visibleCount;
                        command.MeshIndexFilter = work.UsesPageBillboard != 0 ? -1 : meshCommandIndex;
                        command.MeshCount = meshCommandCount;
                        int meshIdIndex = work.MeshIdOffset + meshCommandIndex;
                        if ((uint)meshIdIndex < (uint)MeshIds.Length)
                            command.MeshId = MeshIds[meshIdIndex];

                        AddCommand(PickingCommands, PickingRanges, command);
                        result.PickingVisibleInstanceCapacity += visibleCount;
                        result.PickingLayerMask |= 1u << math.clamp(command.Layer, 0, 31);
                        result.PickingSceneCullingMask |= command.SceneCullingMask;

                        if (work.IsEditorSelected == 0)
                            continue;

                        command.VisibleOffset = result.SelectionVisibleInstanceCapacity;
                        AddCommand(SelectionCommands, SelectionRanges, command);
                        result.SelectionVisibleInstanceCapacity += visibleCount;
                        result.SelectionLayerMask |= 1u << math.clamp(command.Layer, 0, 31);
                        result.SelectionSceneCullingMask |= command.SceneCullingMask;
                        result.AnySelectedRecord = 1;
                    }
                }

                Result[0] = result;
            }

            private int ResolveVisibleCount(
                ParticlePickingDrawBuildWork work,
                int meshCommandIndex,
                int meshCommandCount)
            {
                if (meshCommandCount <= 1)
                    return math.max(0, work.DefaultVisibleCount);

                int countIndex = work.MeshVisibleCountOffset + meshCommandIndex;
                if (work.MeshVisibleCountOffset < 0
                    || meshCommandIndex >= work.MeshVisibleCountCount
                    || (uint)countIndex >= (uint)MeshVisibleCounts.Length)
                {
                    return meshCommandIndex == 0 ? math.max(0, work.DefaultVisibleCount) : 0;
                }

                return math.max(0, MeshVisibleCounts[countIndex]);
            }

            private static void AddCommand(
                NativeList<ParticleDrawCommandInput> commands,
                NativeList<ParticleDrawRangeInput> ranges,
                ParticleDrawCommandInput command)
            {
                int commandIndex = commands.Length;
                commands.AddNoResize(command);
                ParticleDrawRangeInput nextRange = CreateDrawRangeInput(
                    command,
                    commandIndex,
                    drawCommandCount: 1);
                if (ranges.Length > 0)
                {
                    int lastRangeIndex = ranges.Length - 1;
                    ParticleDrawRangeInput lastRange = ranges[lastRangeIndex];
                    if (CanMergeDrawRanges(lastRange, nextRange, commandIndex))
                    {
                        lastRange.DrawCommandsCount++;
                        ranges[lastRangeIndex] = lastRange;
                        return;
                    }
                }

                ranges.AddNoResize(nextRange);
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private struct ParticleBatchDrawCommandBuildJob : IJob
        {
            [ReadOnly]
            public NativeArray<ParticleBatchDrawBuildWork> Works;
            [ReadOnly]
            public NativeArray<BatchMeshID> MeshIds;
            [ReadOnly]
            public NativeArray<int> MeshVisibleCounts;

            public NativeList<ParticleDrawCommandInput> CameraCommands;
            public NativeList<ParticleDrawRangeInput> CameraRanges;
            public NativeList<ParticleDrawCommandInput> LightCommands;
            public NativeList<ParticleDrawRangeInput> LightRanges;
            public NativeArray<ParticleBatchDrawBuildResult> Result;

            public void Execute()
            {
                ParticleBatchDrawBuildResult result = default;
                for (int workIndex = 0; workIndex < Works.Length; workIndex++)
                {
                    ParticleBatchDrawBuildWork work = Works[workIndex];
                    if (work.IsValid == 0)
                        continue;

                    int meshCommandCount = math.max(1, work.MeshCommandCount);
                    for (int meshCommandIndex = 0; meshCommandIndex < meshCommandCount; meshCommandIndex++)
                    {
                        int visibleCount = ResolveVisibleCount(work, meshCommandIndex, meshCommandCount);
                        if (visibleCount <= 0)
                            continue;

                        ParticleDrawCommandInput command = work.CommandTemplate;
                        command.MaxVisibleCount = visibleCount;
                        command.MeshIndexFilter = work.UsesPageBillboard != 0 ? -1 : meshCommandIndex;
                        command.MeshCount = meshCommandCount;
                        int meshIdIndex = work.MeshIdOffset + meshCommandIndex;
                        if ((uint)meshIdIndex < (uint)MeshIds.Length)
                            command.MeshId = MeshIds[meshIdIndex];

                        if (work.RenderCamera != 0)
                        {
                            command.VisibleOffset = result.CameraVisibleInstanceCapacity;
                            command.SortingPositionOffset = work.RequiresSortingPositions != 0
                                ? result.CameraSortingPositionCapacity
                                : 0;
                            AddCommand(CameraCommands, CameraRanges, command);
                            result.CameraVisibleInstanceCapacity += visibleCount;
                            if (work.RequiresSortingPositions != 0)
                                result.CameraSortingPositionCapacity += visibleCount;
                            result.CameraLayerMask |= 1u << math.clamp(command.Layer, 0, 31);
                            result.CameraSceneCullingMask |= command.SceneCullingMask;
                            result.CameraCommandCount++;
                        }

                        if (work.RenderLight == 0)
                            continue;

                        ParticleDrawCommandInput lightCommand = command;
                        lightCommand.VisibleOffset = result.LightVisibleInstanceCapacity;
                        lightCommand.SortingPositionOffset = 0;
                        lightCommand.DrawFlags &= ~BatchDrawCommandFlags.HasSortingPosition;
                        lightCommand.HasSortingPositions = 0;
                        lightCommand.AllDepthSorted = 0;
                        AddCommand(LightCommands, LightRanges, lightCommand);
                        result.LightVisibleInstanceCapacity += visibleCount;
                        result.LightLayerMask |= 1u << math.clamp(lightCommand.Layer, 0, 31);
                        result.LightSceneCullingMask |= lightCommand.SceneCullingMask;
                        result.AnyShadowCastingBatch = 1;
                    }
                }

                Result[0] = result;
            }

            private int ResolveVisibleCount(
                ParticleBatchDrawBuildWork work,
                int meshCommandIndex,
                int meshCommandCount)
            {
                if (meshCommandCount <= 1)
                    return math.max(0, work.DefaultVisibleCount);

                int countIndex = work.MeshVisibleCountOffset + meshCommandIndex;
                if (work.MeshVisibleCountOffset < 0
                    || meshCommandIndex >= work.MeshVisibleCountCount
                    || (uint)countIndex >= (uint)MeshVisibleCounts.Length)
                {
                    return 0;
                }

                return math.max(0, MeshVisibleCounts[countIndex]);
            }

            private static void AddCommand(
                NativeList<ParticleDrawCommandInput> commands,
                NativeList<ParticleDrawRangeInput> ranges,
                ParticleDrawCommandInput command)
            {
                int commandIndex = commands.Length;
                commands.AddNoResize(command);
                ParticleDrawRangeInput nextRange = CreateDrawRangeInput(
                    command,
                    commandIndex,
                    drawCommandCount: 1);
                if (ranges.Length > 0)
                {
                    int lastRangeIndex = ranges.Length - 1;
                    ParticleDrawRangeInput lastRange = ranges[lastRangeIndex];
                    if (CanMergeDrawRanges(lastRange, nextRange, commandIndex))
                    {
                        lastRange.DrawCommandsCount++;
                        ranges[lastRangeIndex] = lastRange;
                        return;
                    }
                }

                ranges.AddNoResize(nextRange);
            }
        }

        [BurstCompile(DisableSafetyChecks = true, FloatMode = FloatMode.Fast, OptimizeFor = OptimizeFor.Performance)]
        private unsafe struct ParticleDrawCommandOutputJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<ParticleDrawCommandInput> Commands;
            [ReadOnly]
            public NativeArray<ParticleDrawRangeInput> Ranges;
            [ReadOnly]
            public NativeArray<ParticleCullingRecord> CullingRecords;
            [ReadOnly]
            public NativeArray<ParticleCullingPlanePacket4> CullingPlanePackets;
            [ReadOnly]
            public NativeArray<ParticleCullingSplit> CullingSplits;

            public uint CullingLayerMask;
            public ulong SceneCullingMask;
            public int SplitExclusionMask;
            public int ViewType;
            [NativeDisableUnsafePtrRestriction]
            public BatchDrawCommand* DrawCommands;
            [NativeDisableUnsafePtrRestriction]
            public BatchDrawRange* DrawRanges;
            [NativeDisableUnsafePtrRestriction]
            public int* VisibleInstances;
            [NativeDisableUnsafePtrRestriction]
            public float* InstanceSortingPositions;
            [NativeDisableUnsafePtrRestriction]
            public EntityId* DrawCommandPickingEntityIds;
            [NativeDisableUnsafePtrRestriction]
            public int* ParticleVisitCount;

            public void Execute(int commandIndex)
            {
                ParticleDrawCommandInput command = Commands[commandIndex];
                if (TryResolveMultiMeshGroup(
                        commandIndex,
                        command,
                        out int groupStart,
                        out int groupCount))
                {
                    if (groupStart != commandIndex)
                        return;

                    for (int meshIndex = 0; meshIndex < groupCount; meshIndex++)
                        WriteCommandHeader(groupStart + meshIndex);
                    WriteMultiMeshVisibleInstances(groupStart, groupCount);
                    return;
                }

                WriteCommandHeader(commandIndex);
                WriteVisibleOutput(commandIndex, command);
            }

            private void WriteCommandHeader(int commandIndex)
            {
                ParticleDrawCommandInput command = Commands[commandIndex];
                bool writesSortingPositions = InstanceSortingPositions != null && command.HasSortingPositions != 0;
                BatchDrawCommandFlags drawFlags = writesSortingPositions
                    ? command.DrawFlags
                    : command.DrawFlags & ~BatchDrawCommandFlags.HasSortingPosition;

                DrawCommands[commandIndex] = new BatchDrawCommand
                {
                    visibleOffset = (uint)command.VisibleOffset,
                    visibleCount = 0,
                    batchID = command.BatchId,
                    materialID = command.MaterialId,
                    meshID = command.MeshId,
                    submeshIndex = (ushort)math.clamp(command.SubmeshIndex, 0, ushort.MaxValue),
                    activeMeshLod = (ushort)math.clamp(command.ActiveMeshLod, 0, ushort.MaxValue),
                    splitVisibilityMask = 0,
                    flags = drawFlags,
                    sortingPosition = writesSortingPositions ? command.SortingPositionOffset * 3 : 0,
                };
                if (DrawCommandPickingEntityIds != null)
                    DrawCommandPickingEntityIds[commandIndex] = command.PickingEntityId;

                if (commandIndex < Ranges.Length)
                    DrawRanges[commandIndex] = CreateDrawRange(Ranges[commandIndex]);
            }

            private void WriteVisibleOutput(
                int commandIndex,
                ParticleDrawCommandInput command)
            {
                int splitVisibilityMask = 0;
                int visibleCount = ShouldRenderCommand(command)
                    ? WriteVisibleInstances(command, out splitVisibilityMask)
                    : 0;
                BatchDrawCommand drawCommand = DrawCommands[commandIndex];
                drawCommand.visibleCount = (uint)visibleCount;
                drawCommand.splitVisibilityMask =
                    (byte)ResolveSplitVisibilityMask(splitVisibilityMask);
                DrawCommands[commandIndex] = drawCommand;
            }

            private BatchDrawRange CreateDrawRange(ParticleDrawRangeInput range)
            {
                return new BatchDrawRange
                {
                    drawCommandsBegin = (uint)math.max(0, range.DrawCommandsBegin),
                    drawCommandsCount = (uint)math.max(0, range.DrawCommandsCount),
                    drawCommandsType = BatchDrawCommandType.Direct,
                    filterSettings = new BatchFilterSettings
                    {
                        renderingLayerMask = range.RenderingLayerMask,
                        rendererPriority = range.RendererPriority,
                        batchLayer = (byte)math.clamp(range.BatchLayer, 0, byte.MaxValue),
                        layer = (byte)math.clamp(range.Layer, 0, 31),
                        shadowCastingMode = range.ShadowCastingMode,
                        receiveShadows = range.ReceiveShadows != 0,
                        motionMode = range.MotionMode,
                        staticShadowCaster = range.StaticShadowCaster != 0,
                        allDepthSorted = range.AllDepthSorted != 0 && InstanceSortingPositions != null,
                        sceneCullingMask = range.SceneCullingMask,
                    },
                };
            }

            private bool ShouldRenderCommand(ParticleDrawCommandInput command)
            {
                if (!IsLayerVisible(command.Layer))
                    return false;

                if (!IsSceneVisibleInCullingMask(SceneCullingMask, command.SceneCullingMask))
                    return false;

                if (!ShouldRenderBatchForView(command.ShadowCastingMode, (BatchCullingViewType)ViewType))
                    return false;

                return command.RecordCount > 0 && command.MaxVisibleCount > 0;
            }

            private bool IsLayerVisible(int layer)
            {
                layer = math.clamp(layer, 0, 31);
                return (CullingLayerMask & (1u << layer)) != 0u;
            }

            private bool TryResolveMultiMeshGroup(
                int commandIndex,
                ParticleDrawCommandInput command,
                out int groupStart,
                out int groupCount)
            {
                groupStart = commandIndex;
                groupCount = 1;
                if (command.MeshCount <= 1 || command.MeshIndexFilter < 0)
                    return false;

                groupStart = commandIndex - command.MeshIndexFilter;
                groupCount = command.MeshCount;
                if (groupStart < 0 || groupStart + groupCount > Commands.Length)
                    return false;

                ParticleDrawCommandInput first = Commands[groupStart];
                if (first.MeshIndexFilter != 0
                    || first.MeshCount != groupCount
                    || first.RecordStart != command.RecordStart
                    || first.RecordCount != command.RecordCount
                    || first.PickingEntityIdLow != command.PickingEntityIdLow
                    || first.PickingEntityIdHigh != command.PickingEntityIdHigh)
                {
                    return false;
                }

                for (int meshIndex = 0; meshIndex < groupCount; meshIndex++)
                {
                    ParticleDrawCommandInput member = Commands[groupStart + meshIndex];
                    if (member.MeshIndexFilter != meshIndex
                        || member.MeshCount != groupCount
                        || member.RecordStart != first.RecordStart
                        || member.RecordCount != first.RecordCount
                        || member.PickingEntityIdLow != first.PickingEntityIdLow
                        || member.PickingEntityIdHigh != first.PickingEntityIdHigh)
                    {
                        return false;
                    }
                }

                return true;
            }

            private void WriteMultiMeshVisibleInstances(int groupStart, int meshCount)
            {
                ParticleDrawCommandInput firstCommand = Commands[groupStart];
                if (!ShouldRenderMultiMeshGroup(groupStart, meshCount, firstCommand))
                    return;

                int recordEnd = firstCommand.RecordStart + firstCommand.RecordCount;
                for (int recordIndex = firstCommand.RecordStart; recordIndex < recordEnd; recordIndex++)
                {
                    ParticleCullingRecord record = CullingRecords[recordIndex];
                    int rawSplitVisibilityMask = GetRecordSplitVisibilityMask(record);
                    if (!ShouldRenderRecord(record) || rawSplitVisibilityMask == 0)
                        continue;

                    int recordSplitVisibilityMask = ResolveSplitVisibilityMask(rawSplitVisibilityMask);
                    if (recordSplitVisibilityMask == 0)
                        continue;

                    for (int localParticleIndex = 0;
                         localParticleIndex < record.ActiveCount;
                         localParticleIndex++)
                    {
                        if (ParticleVisitCount != null)
                            (*ParticleVisitCount)++;
                        int meshIndex = ResolveRecordMeshIndex(
                            record,
                            localParticleIndex,
                            meshCount);
                        int targetCommandIndex = groupStart + meshIndex;
                        ParticleDrawCommandInput targetCommand = Commands[targetCommandIndex];
                        BatchDrawCommand targetDrawCommand = DrawCommands[targetCommandIndex];
                        int targetVisibleCount = (int)targetDrawCommand.visibleCount;
                        if (targetVisibleCount >= targetCommand.MaxVisibleCount)
                            continue;

                        int targetVisibleIndex = targetCommand.VisibleOffset + targetVisibleCount;
                        VisibleInstances[targetVisibleIndex] =
                            record.BatchBaseIndex + localParticleIndex;
                        if (InstanceSortingPositions != null
                            && targetCommand.HasSortingPositions != 0)
                        {
                            WriteSortingPosition(
                                targetCommand.SortingPositionOffset + targetVisibleCount,
                                GetParticleSortingPosition(record, localParticleIndex));
                        }

                        targetDrawCommand.visibleCount = (uint)(targetVisibleCount + 1);
                        targetDrawCommand.splitVisibilityMask = (byte)(
                            targetDrawCommand.splitVisibilityMask
                            | recordSplitVisibilityMask);
                        DrawCommands[targetCommandIndex] = targetDrawCommand;
                    }
                }
            }

            private bool ShouldRenderMultiMeshGroup(
                int groupStart,
                int meshCount,
                ParticleDrawCommandInput firstCommand)
            {
                if (!IsLayerVisible(firstCommand.Layer)
                    || !IsSceneVisibleInCullingMask(
                        SceneCullingMask,
                        firstCommand.SceneCullingMask)
                    || !ShouldRenderBatchForView(
                        firstCommand.ShadowCastingMode,
                        (BatchCullingViewType)ViewType)
                    || firstCommand.RecordCount <= 0)
                {
                    return false;
                }

                for (int meshIndex = 0; meshIndex < meshCount; meshIndex++)
                {
                    if (Commands[groupStart + meshIndex].MaxVisibleCount > 0)
                        return true;
                }

                return false;
            }

            private static int ResolveRecordMeshIndex(
                ParticleCullingRecord record,
                int localParticleIndex,
                int meshCount)
            {
                if (record.MeshIndices == null)
                    return 0;

                int particleIndex = record.ParticleStart + localParticleIndex;
                return ResolveMeshIndexSlot(record.MeshIndices[particleIndex], meshCount);
            }

            private int WriteVisibleInstances(
                ParticleDrawCommandInput command,
                out int splitVisibilityMask)
            {
                splitVisibilityMask = 0;
                int visibleOffset = command.VisibleOffset;
                int startOffset = visibleOffset;
                int sortingOffset = command.SortingPositionOffset;
                bool writesSortingPositions = InstanceSortingPositions != null && command.HasSortingPositions != 0;
                int recordEnd = command.RecordStart + command.RecordCount;
                for (int recordIndex = command.RecordStart; recordIndex < recordEnd; recordIndex++)
                {
                    ParticleCullingRecord record = CullingRecords[recordIndex];
                    int rawSplitVisibilityMask = GetRecordSplitVisibilityMask(record);
                    if (!ShouldRenderRecord(record) || rawSplitVisibilityMask == 0)
                        continue;

                    int recordSplitVisibilityMask = ResolveSplitVisibilityMask(rawSplitVisibilityMask);
                    if (recordSplitVisibilityMask == 0)
                        continue;

                    splitVisibilityMask |= recordSplitVisibilityMask;
                    if (record.UsesPageBillboard != 0)
                    {
                        int remaining = record.ActiveCount;
                        int pageIndex = 0;
                        while (remaining > 0 && visibleOffset - startOffset < command.MaxVisibleCount)
                        {
                            if (writesSortingPositions)
                                WriteSortingPosition(sortingOffset++, GetPageSortingPosition(record));

                            VisibleInstances[visibleOffset++] = record.SpanBaseIndex + pageIndex;
                            remaining -= BillboardPageSize;
                            pageIndex++;
                        }
                    }
                    else
                    {
                        for (int particleIndex = 0;
                             particleIndex < record.ActiveCount && visibleOffset - startOffset < command.MaxVisibleCount;
                             particleIndex++)
                        {
                            if (ParticleVisitCount != null)
                                (*ParticleVisitCount)++;
                            if (!MatchesMeshIndexFilter(command, record, particleIndex))
                                continue;

                            if (writesSortingPositions)
                                WriteSortingPosition(
                                    sortingOffset++,
                                    GetParticleSortingPosition(record, particleIndex));

                            VisibleInstances[visibleOffset++] = record.BatchBaseIndex + particleIndex;
                        }
                    }
                }

                return visibleOffset - startOffset;
            }

            private static float3 GetPageSortingPosition(ParticleCullingRecord record)
            {
                return ResolvePageSortingPosition(record.BoundsCenter);
            }

            private static unsafe float3 GetParticleSortingPosition(
                ParticleCullingRecord record,
                int localParticleIndex)
            {
                int particleIndex = record.ParticleStart + localParticleIndex;
                if (record.Positions == null
                    || particleIndex < 0
                    || particleIndex >= record.PositionCapacity)
                {
                    return record.BoundsCenter;
                }

                return ResolveParticleSortingPosition(
                    record.Positions[particleIndex],
                    record.LocalToWorld,
                    record.SimulationSpace);
            }

            private static bool MatchesMeshIndexFilter(
                ParticleDrawCommandInput command,
                ParticleCullingRecord record,
                int localParticleIndex)
            {
                if (command.MeshIndexFilter < 0)
                    return true;

                if (record.MeshIndices == null)
                    return command.MeshIndexFilter == 0;

                int particleIndex = record.ParticleStart + localParticleIndex;
                int meshIndex = ResolveMeshIndexSlot(record.MeshIndices[particleIndex], command.MeshCount);
                return meshIndex == command.MeshIndexFilter;
            }

            private bool ShouldRenderRecord(ParticleCullingRecord record)
            {
                return IsSceneVisibleInCullingMask(SceneCullingMask, record.SceneCullingMask)
                    && (ViewType != (int)BatchCullingViewType.SelectionOutline || record.IsEditorSelected != 0);
            }

            private void WriteSortingPosition(int visibleIndex, float3 position)
            {
                if (InstanceSortingPositions == null)
                    return;

                int positionOffset = visibleIndex * 3;
                InstanceSortingPositions[positionOffset] = position.x;
                InstanceSortingPositions[positionOffset + 1] = position.y;
                InstanceSortingPositions[positionOffset + 2] = position.z;
            }

            private int ResolveSplitVisibilityMask(int splitVisibilityMask)
            {
                return VividParticleSystemManager.ResolveSplitVisibilityMaskForView(
                    (BatchCullingViewType)ViewType,
                    splitVisibilityMask,
                    CullingSplits.Length,
                    SplitExclusionMask);
            }

            private int GetRecordSplitVisibilityMask(ParticleCullingRecord record)
            {
                if (record.ActiveCount <= 0)
                    return 0;

                if (CullingPlanePackets.Length == 0 || CullingSplits.Length == 0)
                    return 0xff;

                int splitVisibilityMask = 0;
                for (int splitIndex = 0; splitIndex < CullingSplits.Length; splitIndex++)
                {
                    ParticleCullingSplit split = CullingSplits[splitIndex];
                    if (split.PacketCount <= 0)
                        return 0xff;

                    if (IntersectsPlanePackets(record, split.PacketOffset, split.PacketCount))
                        splitVisibilityMask |= GetSplitVisibilityBit(splitIndex);
                }

                return splitVisibilityMask;
            }

            private static int GetSplitVisibilityBit(int splitIndex)
            {
                return splitIndex < 0 || splitIndex >= 8 ? 0xff : 1 << splitIndex;
            }

            private bool IntersectsPlanePackets(ParticleCullingRecord record, int packetOffset, int packetCount)
            {
                int packetEnd = math.min(CullingPlanePackets.Length, packetOffset + packetCount);
                for (int packetIndex = math.max(0, packetOffset); packetIndex < packetEnd; packetIndex++)
                {
                    ParticleCullingPlanePacket4 packet = CullingPlanePackets[packetIndex];
                    float4 positiveX = math.select(
                        new float4(record.BoundsCenter.x - record.BoundsExtents.x),
                        new float4(record.BoundsCenter.x + record.BoundsExtents.x),
                        packet.NormalX >= 0.0f);
                    float4 positiveY = math.select(
                        new float4(record.BoundsCenter.y - record.BoundsExtents.y),
                        new float4(record.BoundsCenter.y + record.BoundsExtents.y),
                        packet.NormalY >= 0.0f);
                    float4 positiveZ = math.select(
                        new float4(record.BoundsCenter.z - record.BoundsExtents.z),
                        new float4(record.BoundsCenter.z + record.BoundsExtents.z),
                        packet.NormalZ >= 0.0f);
                    float4 distances = packet.NormalX * positiveX
                        + packet.NormalY * positiveY
                        + packet.NormalZ * positiveZ
                        + packet.Distance;
                    if (math.any(distances < 0.0f))
                        return false;
                }

                return true;
            }
        }
    }
}
