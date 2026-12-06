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
        private static class VividParticleRenderJobPipeline
        {
            private static readonly ParticleRenderPageJobDescriptor[] s_PageJobDescriptors =
                CreatePageJobDescriptors();

            private static readonly VividEcsManagerJobRegistry<ParticleRenderJobContext> s_RenderJobRegistry =
                CreateRenderJobRegistry();

            public static int registeredJobCount => s_RenderJobRegistry.count;

            public static int pageJobDescriptorCount => s_PageJobDescriptors.Length;

            public static uint pageJobDescriptorFlags
            {
                get
                {
                    uint flags = 0u;
                    for (int index = 0; index < s_PageJobDescriptors.Length; index++)
                        flags |= (uint)s_PageJobDescriptors[index].Flag;

                    return flags;
                }
            }

            public static int pageJobDescriptorColumnMask
            {
                get
                {
                    int columnMask = 0;
                    for (int index = 0; index < s_PageJobDescriptors.Length; index++)
                        columnMask |= s_PageJobDescriptors[index].ColumnMask;

                    return columnMask;
                }
            }

            public static JobHandle Schedule(
                ParticleRenderPageJobWorkSet pageWorks,
                NativeArray<ParticleRenderSharedDataWork> sharedDataWorks,
                NativeSlice<VividEcsPageInfo> sharedDataPages,
                NativeArray<int2> sharedDataWorkGroups,
                uint enabledModuleFlags,
                JobHandle dependency = default)
            {
                enabledModuleFlags = FilterEnabledFlags(
                    pageWorks,
                    sharedDataWorks.IsCreated
                        && sharedDataWorks.Length > 0
                        && sharedDataPages.Length > 0
                        && sharedDataWorkGroups.IsCreated
                        && sharedDataWorkGroups.Length > 0,
                    enabledModuleFlags);
                if (enabledModuleFlags == 0u)
                    return default;

                var context = new ParticleRenderJobContext(
                    pageWorks,
                    sharedDataWorks,
                    sharedDataPages,
                    sharedDataWorkGroups,
                    enabledModuleFlags);
                return s_RenderJobRegistry.ScheduleEnabledParallel(
                    context,
                    context.EnabledModuleFlags,
                    dependency);
            }

            public static uint FilterEnabledFlags(
                bool hasTransformPageWorks,
                bool hasColorPageWorks,
                bool hasVelocityStretchPageWorks,
                bool hasUVPageWorks,
                bool hasCustomDataPageWorks,
                bool hasMeshIndexPageWorks,
                bool hasSharedDataWorks,
                uint enabledModuleFlags)
            {
                return FilterEnabledFlags(
                    new ParticleRenderPageJobAvailability(
                        hasTransformPageWorks,
                        hasColorPageWorks,
                        hasVelocityStretchPageWorks,
                        hasUVPageWorks,
                        hasCustomDataPageWorks,
                        hasMeshIndexPageWorks),
                    hasSharedDataWorks,
                    enabledModuleFlags);
            }

            public static uint FilterEnabledFlags(
                ParticleRenderPageJobWorkSet pageWorks,
                bool hasSharedDataWorks,
                uint enabledModuleFlags)
            {
                for (int index = 0; index < s_PageJobDescriptors.Length; index++)
                {
                    ParticleRenderPageJobDescriptor descriptor = s_PageJobDescriptors[index];
                    if (!pageWorks.HasWork(descriptor.Module))
                        enabledModuleFlags &= ~(uint)descriptor.Flag;
                }

                if (!hasSharedDataWorks)
                    enabledModuleFlags &= ~(uint)ParticleRenderJobFlags.SharedData;

                return enabledModuleFlags;
            }

            public static int CountEnabledPageModules(uint enabledModuleFlags)
            {
                int count = 0;
                for (int index = 0; index < s_PageJobDescriptors.Length; index++)
                {
                    if ((enabledModuleFlags & (uint)s_PageJobDescriptors[index].Flag) != 0u)
                        count++;
                }

                return count;
            }

            public static ParticleRenderPageJobDescriptor GetPageJobDescriptor(int index)
            {
                return s_PageJobDescriptors[index];
            }

            private static uint FilterEnabledFlags(
                ParticleRenderPageJobAvailability pageAvailability,
                bool hasSharedDataWorks,
                uint enabledModuleFlags)
            {
                for (int index = 0; index < s_PageJobDescriptors.Length; index++)
                {
                    ParticleRenderPageJobDescriptor descriptor = s_PageJobDescriptors[index];
                    if (!pageAvailability.HasWork(descriptor.Module))
                        enabledModuleFlags &= ~(uint)descriptor.Flag;
                }

                if (!hasSharedDataWorks)
                    enabledModuleFlags &= ~(uint)ParticleRenderJobFlags.SharedData;

                return enabledModuleFlags;
            }

            private static ParticleRenderPageJobDescriptor[] CreatePageJobDescriptors()
            {
                return new[]
                {
                    new ParticleRenderPageJobDescriptor(
                        ParticleRenderPageJobModule.Transform,
                        "VividParticle.Render.Transform",
                        0,
                        ParticleRenderJobFlags.TransformUpload,
                        UploadColumnTransformMask),
                    new ParticleRenderPageJobDescriptor(
                        ParticleRenderPageJobModule.Color,
                        "VividParticle.Render.Color",
                        10,
                        ParticleRenderJobFlags.ColorUpload,
                        UploadColumnBaseColorMask),
                    new ParticleRenderPageJobDescriptor(
                        ParticleRenderPageJobModule.VelocityStretch,
                        "VividParticle.Render.VelocityStretch",
                        20,
                        ParticleRenderJobFlags.VelocityStretchUpload,
                        UploadColumnVelocityStretchMask),
                    new ParticleRenderPageJobDescriptor(
                        ParticleRenderPageJobModule.UV,
                        "VividParticle.Render.UV",
                        30,
                        ParticleRenderJobFlags.UVUpload,
                        UploadColumnUVMask),
                    new ParticleRenderPageJobDescriptor(
                        ParticleRenderPageJobModule.CustomData,
                        "VividParticle.Render.CustomData",
                        40,
                        ParticleRenderJobFlags.CustomDataUpload,
                        UploadColumnCustomDataMask),
                    new ParticleRenderPageJobDescriptor(
                        ParticleRenderPageJobModule.MeshIndex,
                        "VividParticle.Render.MeshIndex",
                        50,
                        ParticleRenderJobFlags.MeshIndexUpload,
                        UploadColumnMeshIndexMask),
                };
            }

            private static VividEcsManagerJobRegistry<ParticleRenderJobContext> CreateRenderJobRegistry()
            {
                var registry = new VividEcsManagerJobRegistry<ParticleRenderJobContext>();
                for (int index = 0; index < s_PageJobDescriptors.Length; index++)
                {
                    ParticleRenderPageJobDescriptor descriptor = s_PageJobDescriptors[index];
                    registry.RegisterModule(
                        descriptor.Name,
                        descriptor.Order,
                        (uint)descriptor.Flag,
                        (context, dependency) => SchedulePageUploadJob(context, descriptor, dependency));
                }

                registry.RegisterModule(
                    "VividParticle.Render.SharedData",
                    60,
                    (uint)ParticleRenderJobFlags.SharedData,
                    ScheduleSharedDataJob);
                return registry;
            }

            private static JobHandle SchedulePageUploadJob(
                ParticleRenderJobContext context,
                ParticleRenderPageJobDescriptor descriptor,
                JobHandle dependency)
            {
                NativeArray<ParticleRenderUploadPageWork> works = context.PageWorks.GetWorks(descriptor.Module);
                if (!works.IsCreated || works.Length <= 0)
                    return dependency;

                NativeSlice<VividEcsPageInfo> pages = context.PageWorks.GetPages(descriptor.Module);
                return new VividParticlePageUploadRenderJob
                {
                    Works = works,
                    ColumnMask = descriptor.ColumnMask,
                }.ScheduleParallelSlice(
                    pages,
                    dependency: dependency,
                    innerloopBatchCount: 32,
                    dispatchMode: VividEcsPageDispatchMode.Dynamic);
            }

            private static JobHandle ScheduleSharedDataJob(ParticleRenderJobContext context, JobHandle dependency)
            {
                if (!context.HasSharedDataWorks)
                    return dependency;

                return new VividParticleSharedDataRenderJob
                {
                    Works = context.SharedDataWorks,
                }.ScheduleParallelSlice(
                    context.SharedDataPages,
                    context.SharedDataWorkGroups,
                    dependency,
                    innerloopBatchCount: 1,
                    dispatchMode: VividEcsPageDispatchMode.Dynamic);
            }
        }

        [Flags]
        internal enum ParticleRenderJobFlags : uint
        {
            None = 0u,
            TransformUpload = RenderJobTransformUploadFlag,
            ColorUpload = RenderJobColorUploadFlag,
            VelocityStretchUpload = RenderJobVelocityStretchUploadFlag,
            UVUpload = RenderJobUVUploadFlag,
            CustomDataUpload = RenderJobCustomDataUploadFlag,
            MeshIndexUpload = RenderJobMeshIndexUploadFlag,
            ExtraDataUpload = RenderJobExtraDataUploadFlag,
            SharedData = RenderJobSharedDataFlag,
            AllPageUpload = RenderJobAllPageUploadFlags,
        }

        internal enum ParticleRenderPageJobModule
        {
            Transform,
            Color,
            VelocityStretch,
            UV,
            CustomData,
            MeshIndex,
        }

        internal readonly struct ParticleRenderPageJobDescriptor
        {
            public ParticleRenderPageJobDescriptor(
                ParticleRenderPageJobModule module,
                string name,
                int order,
                ParticleRenderJobFlags flag,
                int columnMask)
            {
                Module = module;
                Name = name;
                Order = order;
                Flag = flag;
                ColumnMask = columnMask;
            }

            public ParticleRenderPageJobModule Module { get; }

            public string Name { get; }

            public int Order { get; }

            public ParticleRenderJobFlags Flag { get; }

            public int ColumnMask { get; }
        }

        private readonly struct ParticleRenderPageJobAvailability
        {
            public ParticleRenderPageJobAvailability(
                bool hasTransformPageWorks,
                bool hasColorPageWorks,
                bool hasVelocityStretchPageWorks,
                bool hasUVPageWorks,
                bool hasCustomDataPageWorks,
                bool hasMeshIndexPageWorks)
            {
                HasTransformPageWorks = hasTransformPageWorks;
                HasColorPageWorks = hasColorPageWorks;
                HasVelocityStretchPageWorks = hasVelocityStretchPageWorks;
                HasUVPageWorks = hasUVPageWorks;
                HasCustomDataPageWorks = hasCustomDataPageWorks;
                HasMeshIndexPageWorks = hasMeshIndexPageWorks;
            }

            public bool HasTransformPageWorks { get; }

            public bool HasColorPageWorks { get; }

            public bool HasVelocityStretchPageWorks { get; }

            public bool HasUVPageWorks { get; }

            public bool HasCustomDataPageWorks { get; }

            public bool HasMeshIndexPageWorks { get; }

            public bool HasWork(ParticleRenderPageJobModule module)
            {
                return module switch
                {
                    ParticleRenderPageJobModule.Transform => HasTransformPageWorks,
                    ParticleRenderPageJobModule.Color => HasColorPageWorks,
                    ParticleRenderPageJobModule.VelocityStretch => HasVelocityStretchPageWorks,
                    ParticleRenderPageJobModule.UV => HasUVPageWorks,
                    ParticleRenderPageJobModule.CustomData => HasCustomDataPageWorks,
                    ParticleRenderPageJobModule.MeshIndex => HasMeshIndexPageWorks,
                    _ => false,
                };
            }
        }

        private readonly struct ParticleRenderPageJobWorkSet
        {
            public ParticleRenderPageJobWorkSet(
                NativeArray<ParticleRenderUploadPageWork> transformPageWorks,
                NativeArray<ParticleRenderUploadPageWork> colorPageWorks,
                NativeArray<ParticleRenderUploadPageWork> velocityStretchPageWorks,
                NativeArray<ParticleRenderUploadPageWork> uvPageWorks,
                NativeArray<ParticleRenderUploadPageWork> customDataPageWorks,
                NativeArray<ParticleRenderUploadPageWork> meshIndexPageWorks)
            {
                TransformPageWorks = transformPageWorks;
                ColorPageWorks = colorPageWorks;
                VelocityStretchPageWorks = velocityStretchPageWorks;
                UVPageWorks = uvPageWorks;
                CustomDataPageWorks = customDataPageWorks;
                MeshIndexPageWorks = meshIndexPageWorks;
                TransformPages = VividEcsPageJobExtensions.CreateEmbeddedPageSlice(transformPageWorks, 0);
                ColorPages = VividEcsPageJobExtensions.CreateEmbeddedPageSlice(colorPageWorks, 0);
                VelocityStretchPages = VividEcsPageJobExtensions.CreateEmbeddedPageSlice(
                    velocityStretchPageWorks,
                    0);
                UVPages = VividEcsPageJobExtensions.CreateEmbeddedPageSlice(uvPageWorks, 0);
                CustomDataPages = VividEcsPageJobExtensions.CreateEmbeddedPageSlice(customDataPageWorks, 0);
                MeshIndexPages = VividEcsPageJobExtensions.CreateEmbeddedPageSlice(meshIndexPageWorks, 0);
            }

            public readonly NativeArray<ParticleRenderUploadPageWork> TransformPageWorks;

            public readonly NativeArray<ParticleRenderUploadPageWork> ColorPageWorks;

            public readonly NativeArray<ParticleRenderUploadPageWork> VelocityStretchPageWorks;

            public readonly NativeArray<ParticleRenderUploadPageWork> UVPageWorks;

            public readonly NativeArray<ParticleRenderUploadPageWork> CustomDataPageWorks;

            public readonly NativeArray<ParticleRenderUploadPageWork> MeshIndexPageWorks;

            public readonly NativeSlice<VividEcsPageInfo> TransformPages;

            public readonly NativeSlice<VividEcsPageInfo> ColorPages;

            public readonly NativeSlice<VividEcsPageInfo> VelocityStretchPages;

            public readonly NativeSlice<VividEcsPageInfo> UVPages;

            public readonly NativeSlice<VividEcsPageInfo> CustomDataPages;

            public readonly NativeSlice<VividEcsPageInfo> MeshIndexPages;

            public ParticleRenderPageJobAvailability GetAvailability()
            {
                return new ParticleRenderPageJobAvailability(
                    HasWork(ParticleRenderPageJobModule.Transform),
                    HasWork(ParticleRenderPageJobModule.Color),
                    HasWork(ParticleRenderPageJobModule.VelocityStretch),
                    HasWork(ParticleRenderPageJobModule.UV),
                    HasWork(ParticleRenderPageJobModule.CustomData),
                    HasWork(ParticleRenderPageJobModule.MeshIndex));
            }

            public bool HasWork(ParticleRenderPageJobModule module)
            {
                NativeArray<ParticleRenderUploadPageWork> works = GetWorks(module);
                return works.IsCreated && works.Length > 0;
            }

            public NativeArray<ParticleRenderUploadPageWork> GetWorks(ParticleRenderPageJobModule module)
            {
                return module switch
                {
                    ParticleRenderPageJobModule.Transform => TransformPageWorks,
                    ParticleRenderPageJobModule.Color => ColorPageWorks,
                    ParticleRenderPageJobModule.VelocityStretch => VelocityStretchPageWorks,
                    ParticleRenderPageJobModule.UV => UVPageWorks,
                    ParticleRenderPageJobModule.CustomData => CustomDataPageWorks,
                    ParticleRenderPageJobModule.MeshIndex => MeshIndexPageWorks,
                    _ => default,
                };
            }

            public NativeSlice<VividEcsPageInfo> GetPages(ParticleRenderPageJobModule module)
            {
                return module switch
                {
                    ParticleRenderPageJobModule.Transform => TransformPages,
                    ParticleRenderPageJobModule.Color => ColorPages,
                    ParticleRenderPageJobModule.VelocityStretch => VelocityStretchPages,
                    ParticleRenderPageJobModule.UV => UVPages,
                    ParticleRenderPageJobModule.CustomData => CustomDataPages,
                    ParticleRenderPageJobModule.MeshIndex => MeshIndexPages,
                    _ => default,
                };
            }
        }

        private readonly struct ParticleRenderJobContext : IVividEcsManagerJobModuleFlags
        {
            public ParticleRenderJobContext(
                ParticleRenderPageJobWorkSet pageWorks,
                NativeArray<ParticleRenderSharedDataWork> sharedDataWorks,
                NativeSlice<VividEcsPageInfo> sharedDataPages,
                NativeArray<int2> sharedDataWorkGroups,
                uint enabledModuleFlags)
            {
                PageWorks = pageWorks;
                SharedDataWorks = sharedDataWorks;
                SharedDataPages = sharedDataPages;
                SharedDataWorkGroups = sharedDataWorkGroups;
                EnabledModuleFlags = enabledModuleFlags;
            }

            public readonly ParticleRenderPageJobWorkSet PageWorks;

            public readonly NativeArray<ParticleRenderSharedDataWork> SharedDataWorks;

            public readonly NativeSlice<VividEcsPageInfo> SharedDataPages;

            public readonly NativeArray<int2> SharedDataWorkGroups;

            public bool HasSharedDataWorks => SharedDataWorks.IsCreated
                && SharedDataWorks.Length > 0
                && SharedDataPages.Length > 0
                && SharedDataWorkGroups.IsCreated
                && SharedDataWorkGroups.Length > 0;

            public uint EnabledModuleFlags { get; }

        }

        [BurstCompile(OptimizeFor = OptimizeFor.Performance)]
        private struct ParticleSharedDataWorkGroupBuildJob : IJob
        {
            [ReadOnly]
            public NativeArray<ParticleRenderSharedDataWork> SourceWorks;

            [WriteOnly]
            public NativeArray<ParticleRenderSharedDataWork> GroupedWorks;

            public NativeArray<int2> Groups;
            public NativeArray<int> BatchCursors;
            public NativeArray<int> Result;

            public void Execute()
            {
                int batchCount = math.min(Groups.Length, BatchCursors.Length);
                for (int batchIndex = 0; batchIndex < batchCount; batchIndex++)
                {
                    BatchCursors[batchIndex] = 0;
                    Groups[batchIndex] = default;
                }

                for (int workIndex = 0; workIndex < SourceWorks.Length; workIndex++)
                {
                    int batchIndex = SourceWorks[workIndex].BatchIndex;
                    if ((uint)batchIndex < (uint)batchCount)
                        BatchCursors[batchIndex]++;
                }

                int outputOffset = 0;
                int groupCount = 0;
                for (int batchIndex = 0; batchIndex < batchCount; batchIndex++)
                {
                    int count = BatchCursors[batchIndex];
                    if (count <= 0)
                        continue;

                    Groups[batchIndex] = new int2(outputOffset, count);
                    BatchCursors[batchIndex] = outputOffset;
                    outputOffset += count;
                    groupCount++;
                }

                for (int workIndex = 0; workIndex < SourceWorks.Length; workIndex++)
                {
                    ParticleRenderSharedDataWork work = SourceWorks[workIndex];
                    int batchIndex = work.BatchIndex;
                    if ((uint)batchIndex >= (uint)batchCount)
                        continue;

                    int outputIndex = BatchCursors[batchIndex]++;
                    if ((uint)outputIndex < (uint)GroupedWorks.Length)
                        GroupedWorks[outputIndex] = work;
                }

                Result[0] = groupCount;
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private struct ParticleGpuDataCopyCollectJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<ParticleGpuDataCopyCollectWork> Works;
            [ReadOnly]
            public NativeArray<VividParticleGpuDataCopyDescriptor> CopyDescriptors;

            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleGpuDataCopyWork> CopyWorks;
            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleGpuDataCopyCollectResult> Results;

            public void Execute(int workIndex)
            {
                ParticleGpuDataCopyCollectWork work = Works[workIndex];
                int outputEnd = math.min(
                    work.OutputStart + work.OutputCapacity,
                    CopyWorks.Length);
                for (int outputIndex = math.max(0, work.OutputStart);
                    outputIndex < outputEnd;
                    outputIndex++)
                {
                    CopyWorks[outputIndex] = default;
                }

                ParticleGpuDataCopyCollectResult result = default;
                int descriptorEnd = math.min(
                    work.DescriptorStart + work.DescriptorCount,
                    CopyDescriptors.Length);
                if (work.DescriptorStart < 0
                    || work.OutputStart < 0
                    || work.DescriptorStart >= descriptorEnd)
                {
                    Results[workIndex] = result;
                    return;
                }

                bool hasInstanceRange = work.UploadWork.HasInstanceRange != 0
                    && work.InstanceCount > 0;
                bool hasSpanData = work.UploadWork.HasSpanData != 0;
                bool hasSharedData = work.UploadWork.HasSharedData != 0;
                for (int descriptorIndex = work.DescriptorStart;
                    descriptorIndex < descriptorEnd;
                    descriptorIndex++)
                {
                    VividParticleGpuDataCopyDescriptor descriptor =
                        CopyDescriptors[descriptorIndex];
                    if (!descriptor.ShouldCopyForUploadWork(
                            hasInstanceRange,
                            hasSpanData,
                            hasSharedData,
                            work.UploadWork.ColumnMask,
                            work.UploadWork.SharedDataBits))
                    {
                        continue;
                    }

                    int descriptorOutputStart = work.OutputStart
                        + (descriptorIndex - work.DescriptorStart) * MaxSharedDataCopyRangeCount;
                    if (descriptor.DataId == VividParticleGpuDataId.SharedData)
                    {
                        WriteSharedDataRanges(
                            work,
                            descriptor,
                            descriptorOutputStart,
                            ref result);
                        continue;
                    }

                    descriptor.ResolveUploadRequestRange(
                        work.UploadWork.StartIndex,
                        work.InstanceCount,
                        work.SharedStartIndex,
                        work.SharedCount,
                        work.DynamicRecord.ActiveCount,
                        out int startIndex,
                        out int count);
                    if (!descriptor.TryResolveElementCopyRange(
                            work.DynamicRecord.ActiveCount,
                            work.DynamicRecord.BatchBaseIndex,
                            work.DynamicRecord.SharpIndex,
                            work.DynamicRecord.SpanBaseIndex,
                            (VividParticleRenderMode)work.DynamicRecord.RenderMode,
                            startIndex,
                            count,
                            out int elementStart,
                            out int elementCount))
                    {
                        continue;
                    }

                    WriteCopyWork(
                        work,
                        descriptor,
                        descriptorOutputStart,
                        elementStart,
                        elementCount,
                        ref result);
                }

                Results[workIndex] = result;
            }

            private void WriteSharedDataRanges(
                ParticleGpuDataCopyCollectWork work,
                VividParticleGpuDataCopyDescriptor descriptor,
                int outputStart,
                ref ParticleGpuDataCopyCollectResult result)
            {
                uint mask = work.UploadWork.SharedDataFloat4Mask & SharedDataAllFloat4Mask;
                if (mask == 0u)
                    mask = SharedDataAllFloat4Mask;
                result.SharedDataFloat4Mask |= mask;

                int blockByteOffset = work.BatchDataOffset
                    + descriptor.ByteOffset
                    + math.max(0, work.DynamicRecord.SharpIndex) * descriptor.ElementSize;
                int slotIndex = 0;
                int rangeIndex = 0;
                while (slotIndex < SharedDataFloat4Count
                    && rangeIndex < MaxSharedDataCopyRangeCount)
                {
                    while (slotIndex < SharedDataFloat4Count
                        && (mask & (1u << slotIndex)) == 0u)
                    {
                        slotIndex++;
                    }

                    if (slotIndex >= SharedDataFloat4Count)
                        break;

                    int rangeStart = slotIndex;
                    while (slotIndex < SharedDataFloat4Count
                        && (mask & (1u << slotIndex)) != 0u)
                    {
                        slotIndex++;
                    }

                    int byteCount = (slotIndex - rangeStart) * SizeOfFloat4;
                    WriteCopyWork(
                        work,
                        descriptor.DataBit,
                        outputStart + rangeIndex,
                        blockByteOffset + rangeStart * SizeOfFloat4,
                        byteCount,
                        ref result);
                    rangeIndex++;
                }
            }

            private void WriteCopyWork(
                ParticleGpuDataCopyCollectWork work,
                VividParticleGpuDataCopyDescriptor descriptor,
                int outputIndex,
                int elementStart,
                int elementCount,
                ref ParticleGpuDataCopyCollectResult result)
            {
                int byteCount = elementCount * descriptor.ElementSize;
                int byteOffset = work.BatchDataOffset
                    + descriptor.ByteOffset
                    + elementStart * descriptor.ElementSize;
                WriteCopyWork(
                    work,
                    descriptor.DataBit,
                    outputIndex,
                    byteOffset,
                    byteCount,
                    ref result);
            }

            private void WriteCopyWork(
                ParticleGpuDataCopyCollectWork work,
                uint dataBit,
                int outputIndex,
                int byteOffset,
                int byteCount,
                ref ParticleGpuDataCopyCollectResult result)
            {
                if (byteCount <= 0 || (uint)outputIndex >= (uint)CopyWorks.Length)
                    return;

                CopyWorks[outputIndex] = new ParticleGpuDataCopyWork
                {
                    OwnerRecordSlot = work.UploadWork.RecordSlot,
                    OwnerRecordVersion = work.UploadWork.RecordVersion,
                    ByteOffset = byteOffset,
                    ByteCount = byteCount,
                    DataBit = dataBit,
                };
                result.OperationCount++;
                result.ByteCount += byteCount;
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private struct ParticleGpuDataCopyCompactJob : IJob
        {
            public NativeArray<ParticleGpuDataCopyWork> CopyWorks;
            public int InitialIsSorted;
            public NativeArray<ParticleGpuDataCopyCompactResult> Result;

            public void Execute()
            {
                int writeIndex = 0;
                bool isSorted = InitialIsSorted != 0;
                ParticleGpuDataCopyWork previous = default;
                bool hasPrevious = false;
                for (int readIndex = 0; readIndex < CopyWorks.Length; readIndex++)
                {
                    ParticleGpuDataCopyWork work = CopyWorks[readIndex];
                    if (work.ByteCount <= 0)
                        continue;

                    if (hasPrevious && previous.CompareTo(work) > 0)
                        isSorted = false;
                    if (writeIndex != readIndex)
                        CopyWorks[writeIndex] = work;
                    previous = work;
                    hasPrevious = true;
                    writeIndex++;
                }

                Result[0] = new ParticleGpuDataCopyCompactResult
                {
                    ValidCount = writeIndex,
                    IsSorted = isSorted ? 1 : 0,
                };
            }
        }

        [BurstCompile(DisableSafetyChecks = true, OptimizeFor = OptimizeFor.Performance)]
        private struct ParticleBuildRenderUploadPageWorksJob : IJobParallelFor
        {
            [ReadOnly]
            public NativeArray<ParticleRenderUploadPageRangeWork> RangeWorks;

            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleRenderUploadPageWork> TransformWorks;

            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleRenderUploadPageWork> ColorWorks;

            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleRenderUploadPageWork> VelocityStretchWorks;

            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleRenderUploadPageWork> UVWorks;

            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleRenderUploadPageWork> CustomDataWorks;

            [NativeDisableParallelForRestriction]
            public NativeArray<ParticleRenderUploadPageWork> MeshIndexWorks;

            public void Execute(int rangeIndex)
            {
                ParticleRenderUploadPageRangeWork range = RangeWorks[rangeIndex];
                int endIndex = range.StartIndex + range.Count;
                int firstPageIndex = range.StartIndex / BillboardPageSize;
                for (int pageOrdinal = 0; pageOrdinal < range.PageCount; pageOrdinal++)
                {
                    int pageIndex = firstPageIndex + pageOrdinal;
                    int pageStart = math.max(range.StartIndex, pageIndex * BillboardPageSize);
                    int pageEnd = math.min(endIndex, (pageIndex + 1) * BillboardPageSize);
                    ParticleRenderUploadPageWork pageWork = CreatePageWork(
                        range,
                        pageIndex,
                        pageStart,
                        pageEnd - pageStart);
                    WriteModuleWork(
                        TransformWorks,
                        range.TransformOutputOffset,
                        pageOrdinal,
                        pageWork,
                        UploadColumnTransformMask);
                    WriteModuleWork(
                        ColorWorks,
                        range.ColorOutputOffset,
                        pageOrdinal,
                        pageWork,
                        UploadColumnBaseColorMask);
                    WriteModuleWork(
                        VelocityStretchWorks,
                        range.VelocityStretchOutputOffset,
                        pageOrdinal,
                        pageWork,
                        UploadColumnVelocityStretchMask);
                    WriteModuleWork(
                        UVWorks,
                        range.UVOutputOffset,
                        pageOrdinal,
                        pageWork,
                        UploadColumnUVMask);
                    WriteModuleWork(
                        CustomDataWorks,
                        range.CustomDataOutputOffset,
                        pageOrdinal,
                        pageWork,
                        UploadColumnCustomDataMask);
                    WriteModuleWork(
                        MeshIndexWorks,
                        range.MeshIndexOutputOffset,
                        pageOrdinal,
                        pageWork,
                        UploadColumnMeshIndexMask);
                }
            }

            private static ParticleRenderUploadPageWork CreatePageWork(
                ParticleRenderUploadPageRangeWork range,
                int pageIndex,
                int startIndex,
                int count)
            {
                ParticleRenderUploadSource source = range.Source;
                source.StartIndex = startIndex;
                source.Count = count;
                ParticleRenderUploadColumnLayout layout = range.Layout;
                return new ParticleRenderUploadPageWork
                {
                    Page = new VividEcsPageInfo(
                        source.ArchetypeLineId,
                        pageIndex,
                        startIndex,
                        count),
                    Source = source,
                    ColumnMask = layout.ColumnMask & range.ColumnMask,
                    PositionSizeByteOffset = layout.PositionSizeByteOffset,
                    BaseColorByteOffset = layout.BaseColorByteOffset,
                    RotationByteOffset = layout.RotationByteOffset,
                    VelocityStretchByteOffset = layout.VelocityStretchByteOffset,
                    ScaleByteOffset = layout.ScaleByteOffset,
                    UVByteOffset = layout.UVByteOffset,
                    CustomData1ByteOffset = layout.CustomData1ByteOffset,
                    CustomData2ByteOffset = layout.CustomData2ByteOffset,
                    MeshIndexByteOffset = layout.MeshIndexByteOffset,
                };
            }

            private static void WriteModuleWork(
                NativeArray<ParticleRenderUploadPageWork> output,
                int outputOffset,
                int pageOrdinal,
                ParticleRenderUploadPageWork pageWork,
                int columnMask)
            {
                if (outputOffset < 0)
                    return;

                pageWork.ColumnMask &= columnMask;
                output[outputOffset + pageOrdinal] = pageWork;
            }
        }

        [BurstCompile]
        private struct VividParticlePageUploadRenderJob : IVividEcsPageJob
        {
            [ReadOnly]
            [NativeDisableContainerSafetyRestriction]
            public NativeArray<ParticleRenderUploadPageWork> Works;

            public int ColumnMask;

            public void Execute(VividEcsPageInfo page, int workIndex)
            {
                VividParticleRenderJobUtility.WriteParticlePage(Works[workIndex], ColumnMask);
            }
        }

        [BurstCompile]
        private struct VividParticleSharedDataRenderJob : IVividEcsPageGroupJob
        {
            [ReadOnly]
            [NativeDisableContainerSafetyRestriction]
            public NativeArray<ParticleRenderSharedDataWork> Works;

            public void Execute(VividEcsPageGroupInfo pageGroup)
            {
                int endIndex = pageGroup.StartIndex + pageGroup.PageCount;
                for (int workIndex = pageGroup.StartIndex; workIndex < endIndex; workIndex++)
                    VividParticleRenderJobUtility.WriteSharedData(Works[workIndex]);
            }
        }

        private static unsafe class VividParticleRenderJobUtility
        {
            public const int RenderColumnPositionSize = 0;
            public const int RenderColumnColor = 1;
            public const int RenderColumnRotation = 2;
            public const int RenderColumnVelocityStretch = 3;
            public const int RenderColumnScale = 4;
            public const int RenderColumnUV = 5;
            public const int RenderColumnCustomData1 = 6;
            public const int RenderColumnCustomData2 = 7;
            public const int RenderColumnMeshIndex = 8;

            private const int SharedDataWorkKindFloat4 = 0;
            private const int SharedDataWorkKindPerSharp = 1;
            private const int SharedDataWorkKindSpan = 2;

            public static void WriteParticlePage(ParticleRenderUploadPageWork work, int columnMask)
            {
                int activeColumnMask = work.ColumnMask & columnMask;
                if (activeColumnMask == 0)
                    return;

                ParticleRenderUploadSource source = work.Source;
                int endIndex = math.min(source.ActiveCount, source.StartIndex + source.Count);
                if (endIndex <= source.StartIndex)
                    return;

                if ((activeColumnMask & UploadColumnTransformMask) != 0)
                    WriteTransformPage(work, source, activeColumnMask, endIndex);

                if ((activeColumnMask & UploadColumnBaseColorMask) != 0)
                    WriteColorPage(work, source, endIndex);

                if ((activeColumnMask & UploadColumnVelocityStretchMask) != 0)
                    WriteVelocityStretchPage(work, source, endIndex);

                if ((activeColumnMask & UploadColumnExtraDataMask) != 0)
                    WriteExtraDataPage(work, source, activeColumnMask, endIndex);
            }

            private static void WriteTransformPage(
                ParticleRenderUploadPageWork work,
                ParticleRenderUploadSource source,
                int activeColumnMask,
                int endIndex)
            {
                bool writePositionSize = (activeColumnMask & UploadColumnPositionSizeMask) != 0;
                bool writeScale = (activeColumnMask & UploadColumnScaleMask) != 0;
                bool animatedSize = (HasRenderKernelFlag(
                        source,
                        VividParticleModuleFlags.SizeOverLifetime)
                        && source.SizeOverLifetimeLut != null)
                    || (HasRenderKernelFlag(source, VividParticleModuleFlags.SizeBySpeed)
                        && source.SizeBySpeedEnabled != 0
                        && source.SizeBySpeedLut != null)
                    || (HasRenderKernelFlag(source, VividParticleModuleFlags.Noise)
                        && source.NoiseSizeMultipliers != null);
                if (writePositionSize || writeScale)
                {
                    for (int particleIndex = source.StartIndex; particleIndex < endIndex; particleIndex++)
                    {
                        float size = animatedSize
                            ? GetDynamicRenderSize(source, particleIndex)
                            : GetBaseRenderSize(source, particleIndex);
                        if (writePositionSize)
                        {
                            WriteParticleValue(
                                work,
                                particleIndex,
                                work.PositionSizeByteOffset,
                                new float4(source.Positions[particleIndex], size));
                        }

                        if (writeScale)
                        {
                            WriteParticleFloat3(
                                work,
                                particleIndex,
                                work.ScaleByteOffset,
                                new float3(size));
                        }
                    }
                }

                if ((activeColumnMask & UploadColumnRotationMask) == 0)
                    return;

                bool animatedRotation = (HasRenderKernelFlag(
                        source,
                        VividParticleModuleFlags.RotationOverLifetime)
                        && source.RotationOverLifetimeLut != null)
                    || (HasRenderKernelFlag(source, VividParticleModuleFlags.RotationBySpeed)
                        && source.AccumulatedRotations != null)
                    || (HasRenderKernelFlag(source, VividParticleModuleFlags.Noise)
                        && source.AccumulatedRotations != null);
                for (int particleIndex = source.StartIndex; particleIndex < endIndex; particleIndex++)
                {
                    float4 rotation = animatedRotation
                        ? GetAnimatedRotation(source, particleIndex)
                        : new float4(0.0f, 0.0f, 0.0f, 1.0f);
                    WriteParticleValue(work, particleIndex, work.RotationByteOffset, rotation);
                }
            }

            private static void WriteColorPage(
                ParticleRenderUploadPageWork work,
                ParticleRenderUploadSource source,
                int endIndex)
            {
                bool animatedColor = (HasRenderKernelFlag(
                        source,
                        VividParticleModuleFlags.ColorOverLifetime)
                        && source.ColorOverLifetimeLut != null)
                    || (HasRenderKernelFlag(source, VividParticleModuleFlags.ColorBySpeed)
                        && source.ColorBySpeedEnabled != 0
                        && source.ColorBySpeedLut != null);
                for (int particleIndex = source.StartIndex; particleIndex < endIndex; particleIndex++)
                {
                    float4 color = animatedColor
                        ? GetAnimatedRenderColor(source, particleIndex)
                        : GetBaseRenderColor(source, particleIndex);
                    WriteParticleColor(work, particleIndex, color);
                }
            }

            private static void WriteVelocityStretchPage(
                ParticleRenderUploadPageWork work,
                ParticleRenderUploadSource source,
                int endIndex)
            {
                bool animatedVelocity = (HasRenderKernelFlag(
                        source,
                        VividParticleModuleFlags.VelocityOverLifetime)
                        || HasRenderKernelFlag(source, VividParticleModuleFlags.InheritVelocity)
                        || HasRenderKernelFlag(source, VividParticleModuleFlags.Noise))
                    && source.AnimatedVelocities != null;
                for (int particleIndex = source.StartIndex; particleIndex < endIndex; particleIndex++)
                {
                    float3 velocity = source.Velocities[particleIndex];
                    if (animatedVelocity)
                        velocity += source.AnimatedVelocities[particleIndex];
                    WriteParticleFloat3(
                        work,
                        particleIndex,
                        work.VelocityStretchByteOffset,
                        velocity);
                }
            }

            private static void WriteExtraDataPage(
                ParticleRenderUploadPageWork work,
                ParticleRenderUploadSource source,
                int activeColumnMask,
                int endIndex)
            {
                for (int particleIndex = source.StartIndex; particleIndex < endIndex; particleIndex++)
                {
                    if ((activeColumnMask & UploadColumnUVMask) != 0)
                        WriteParticleValue(
                            work,
                            particleIndex,
                            work.UVByteOffset,
                            GetTextureSheetAnimationUV(source, particleIndex));

                    if ((activeColumnMask & UploadColumnCustomData1Mask) != 0)
                        WriteParticleValue(
                            work,
                            particleIndex,
                            work.CustomData1ByteOffset,
                            GetCustomData(source, particleIndex, streamIndex: 0));

                    if ((activeColumnMask & UploadColumnCustomData2Mask) != 0)
                        WriteParticleValue(
                            work,
                            particleIndex,
                            work.CustomData2ByteOffset,
                            GetCustomData(source, particleIndex, streamIndex: 1));

                    if ((activeColumnMask & UploadColumnMeshIndexMask) != 0)
                        WriteParticleValue(work, particleIndex, work.MeshIndexByteOffset, GetMeshIndex(source, particleIndex));
                }
            }

            public static void WriteSharedData(ParticleRenderSharedDataWork work)
            {
                switch (work.Kind)
                {
                    case SharedDataWorkKindFloat4:
                        WriteSharedFloat4(work);
                        break;
                    case SharedDataWorkKindPerSharp:
                        WritePerSharpSharedData(work);
                        break;
                    case SharedDataWorkKindSpan:
                        WriteSpanSharedData(work);
                        break;
                }
            }

            private static void WriteParticleValue(
                ParticleRenderUploadPageWork work,
                int particleIndex,
                int columnByteOffset,
                float4 value)
            {
                ParticleRenderUploadSource source = work.Source;
                int batchIndex = source.BatchBaseIndex + particleIndex;
                UnsafeUtility.WriteArrayElement(
                    source.BufferBase + source.BatchDataOffset + columnByteOffset,
                    batchIndex,
                    value);
            }

            private static void WriteParticleColor(
                ParticleRenderUploadPageWork work,
                int particleIndex,
                float4 value)
            {
                ParticleRenderUploadSource source = work.Source;
                int batchIndex = source.BatchBaseIndex + particleIndex;
                UnsafeUtility.WriteArrayElement(
                    source.BufferBase
                        + source.BatchDataOffset
                        + work.BaseColorByteOffset,
                    batchIndex,
                    PackParticleColor(value));
            }

            private static void WriteParticleFloat3(
                ParticleRenderUploadPageWork work,
                int particleIndex,
                int columnByteOffset,
                float3 value)
            {
                ParticleRenderUploadSource source = work.Source;
                int batchIndex = source.BatchBaseIndex + particleIndex;
                UnsafeUtility.WriteArrayElement(
                    source.BufferBase + source.BatchDataOffset + columnByteOffset,
                    batchIndex,
                    value);
            }

            private static void WriteSharedFloat4(ParticleRenderSharedDataWork work)
            {
                if (work.DataId == VividParticleGpuDataId.BaseColor
                    && work.ElementSize == SizeOfPackedColor)
                {
                    UnsafeUtility.WriteArrayElement(
                        work.BufferBase + work.BatchDataOffset + work.ColumnByteOffset,
                        work.ElementStart,
                        PackParticleColor(work.Value));
                    return;
                }

                if (work.ElementSize == SizeOfFloat3)
                {
                    UnsafeUtility.WriteArrayElement(
                        work.BufferBase + work.BatchDataOffset + work.ColumnByteOffset,
                        work.ElementStart,
                        work.Value.xyz);
                    return;
                }

                UnsafeUtility.WriteArrayElement(
                    work.BufferBase + work.BatchDataOffset + work.ColumnByteOffset,
                    work.ElementStart,
                    work.Value);
            }

            private static void WritePerSharpSharedData(ParticleRenderSharedDataWork work)
            {
                byte* destination = work.BufferBase
                    + work.BatchDataOffset
                    + work.ColumnByteOffset
                    + work.ElementStart * SharedDataByteSize;
                uint mask = work.SharedDataFloat4Mask & SharedDataAllFloat4Mask;
                if (mask == 0u)
                    mask = SharedDataAllFloat4Mask;

                if (ShouldWriteSharedDataSlot(mask, SharedDataLocalToWorldColumn0Index))
                    UnsafeUtility.WriteArrayElement(destination, SharedDataLocalToWorldColumn0Index, work.LocalToWorld.c0);
                if (ShouldWriteSharedDataSlot(mask, SharedDataLocalToWorldColumn1Index))
                    UnsafeUtility.WriteArrayElement(destination, SharedDataLocalToWorldColumn1Index, work.LocalToWorld.c1);
                if (ShouldWriteSharedDataSlot(mask, SharedDataLocalToWorldColumn2Index))
                    UnsafeUtility.WriteArrayElement(destination, SharedDataLocalToWorldColumn2Index, work.LocalToWorld.c2);
                if (ShouldWriteSharedDataSlot(mask, SharedDataLocalToWorldColumn3Index))
                    UnsafeUtility.WriteArrayElement(destination, SharedDataLocalToWorldColumn3Index, work.LocalToWorld.c3);
                if (ShouldWriteSharedDataSlot(mask, 4))
                    UnsafeUtility.WriteArrayElement(destination, 4, work.RendererColor);
                if (ShouldWriteSharedDataSlot(mask, 5))
                {
                    UnsafeUtility.WriteArrayElement(
                        destination,
                        5,
                        new float4(
                            math.max(VividParticleMainModule.MinimumStartSize, work.SizeScale),
                            math.max(0.0f, work.MinParticleSize),
                            math.max(0.0f, work.MaxParticleSize),
                            work.ActiveCount));
                }

                if (ShouldWriteSharedDataSlot(mask, SharedDataRendererParametersIndex))
                {
                    UnsafeUtility.WriteArrayElement(
                        destination,
                        SharedDataRendererParametersIndex,
                        new float4(
                            work.StretchLengthScale,
                            work.StretchSpeedScale,
                            work.MotionMode,
                            work.RenderMode));
                }

                if (ShouldWriteSharedDataSlot(mask, 7))
                {
                    UnsafeUtility.WriteArrayElement(
                        destination,
                        7,
                        new float4(
                            work.RendererPriority,
                            work.ShadowCastingMode,
                            work.ReceiveShadows,
                            work.SortMode));
                }

                if (ShouldWriteSharedDataSlot(mask, SharedDataVisibilityIndex))
                {
                    UnsafeUtility.WriteArrayElement(
                        destination,
                        SharedDataVisibilityIndex,
                        new float4(
                            work.DataPerSharpBits,
                            work.UsesPageBillboard,
                            work.Capacity,
                            work.ActiveCount));
                }

                if (ShouldWriteSharedDataSlot(mask, SharedDataRuntimeFlagsIndex))
                {
                    UnsafeUtility.WriteArrayElement(
                        destination,
                        SharedDataRuntimeFlagsIndex,
                        new float4(
                            work.SimulationSpace,
                            work.StretchLengthScale,
                            work.StretchSpeedScale,
                            work.StaticShadowCaster));
                }

                if (ShouldWriteSharedDataSlot(mask, SharedDataPickingIndex))
                {
                    UnsafeUtility.WriteArrayElement(
                        destination,
                        SharedDataPickingIndex,
                        new uint4(
                            work.PickingEntityIdLow,
                            work.PickingEntityIdHigh,
                            (uint)math.max(0, work.IsEditorSelected),
                            work.RenderingLayerMask));
                }

                if (ShouldWriteSharedDataSlot(mask, 11))
                {
                    UnsafeUtility.WriteArrayElement(
                        destination,
                        11,
                        new float4(
                            work.SharpIndex,
                            work.SpanBaseIndex,
                            work.BatchBaseIndex,
                            work.Layer));
                }

                if (ShouldWriteSharedDataSlot(mask, SharedDataPivotIndex))
                {
                    UnsafeUtility.WriteArrayElement(
                        destination,
                        SharedDataPivotIndex,
                        new float4(work.Pivot, 0.0f));
                }

                if (ShouldWriteSharedDataSlot(mask, SharedDataFlipIndex))
                {
                    UnsafeUtility.WriteArrayElement(
                        destination,
                        SharedDataFlipIndex,
                        new float4(math.saturate(work.Flip), work.BatchLayer));
                }
            }

            private static bool ShouldWriteSharedDataSlot(uint mask, int slotIndex)
            {
                return (mask & (1u << slotIndex)) != 0u;
            }

            private static void WriteSpanSharedData(ParticleRenderSharedDataWork work)
            {
                byte* destination = work.BufferBase
                    + work.BatchDataOffset
                    + work.ColumnByteOffset
                    + work.ElementStart * SpanSharedDataByteSize;
                for (int localSpanIndex = 0; localSpanIndex < work.ElementCount; localSpanIndex++)
                {
                    int spanIndex = work.ElementStart + localSpanIndex;
                    if (work.UsesPageBillboard != 0)
                    {
                        int pageStart = (spanIndex - work.SpanBaseIndex) * BillboardPageSize;
                        int pageCount = math.clamp(work.ActiveCount - pageStart, 0, BillboardPageSize);
                        uint activeMinusOne = pageCount > 0 ? (uint)(pageCount - 1) : 0u;
                        UnsafeUtility.WriteArrayElement(
                            destination,
                            localSpanIndex,
                            new uint4(
                                (uint)math.max(0, work.SharpIndex),
                                (uint)math.max(0, work.BatchBaseIndex + pageStart),
                                activeMinusOne,
                                (uint)math.max(0, work.ActiveCount)));
                    }
                    else
                    {
                        int particleOffset = spanIndex - work.SpanBaseIndex;
                        UnsafeUtility.WriteArrayElement(
                            destination,
                            localSpanIndex,
                            new uint4(
                                (uint)math.max(0, work.SharpIndex),
                                (uint)math.max(0, work.BatchBaseIndex + particleOffset),
                                0u,
                                (uint)math.max(0, work.ActiveCount)));
                    }
                }
            }

            private static bool HasRenderKernelFlag(
                ParticleRenderUploadSource source,
                VividParticleModuleFlags flag)
            {
                return (source.RenderKernelFlags & (uint)flag) != 0u;
            }

            private static float GetBaseRenderSize(ParticleRenderUploadSource source, int particleIndex)
            {
                return math.max(
                    VividParticleMainModule.MinimumStartSize,
                    source.Sizes[particleIndex] * source.SizeScale);
            }

            private static float GetDynamicRenderSize(
                ParticleRenderUploadSource source,
                int particleIndex)
            {
                float sizeMultiplier = 1.0f;
                if (HasRenderKernelFlag(source, VividParticleModuleFlags.SizeOverLifetime)
                    && source.SizeOverLifetimeLut != null)
                {
                    sizeMultiplier *= math.max(
                        0.0f,
                        SampleLifetimeLut(
                            source.SizeOverLifetimeLut,
                            GetNormalizedLifetime(source, particleIndex)));
                }

                if (HasRenderKernelFlag(source, VividParticleModuleFlags.SizeBySpeed)
                    && source.SizeBySpeedEnabled != 0
                    && source.SizeBySpeedLut != null)
                {
                    sizeMultiplier *= math.max(
                        0.0f,
                        SampleLifetimeLut(
                            source.SizeBySpeedLut,
                            GetNormalizedSpeed(source, particleIndex, source.SizeBySpeedRange)));
                }

                if (HasRenderKernelFlag(source, VividParticleModuleFlags.Noise)
                    && source.NoiseSizeMultipliers != null)
                {
                    sizeMultiplier *= math.max(0.0f, source.NoiseSizeMultipliers[particleIndex]);
                }

                return math.max(
                    VividParticleMainModule.MinimumStartSize,
                    source.Sizes[particleIndex] * source.SizeScale * sizeMultiplier);
            }

            private static float4 GetAnimatedRotation(
                ParticleRenderUploadSource source,
                int particleIndex)
            {
                float3 integratedRadians = float3.zero;
                if (HasRenderKernelFlag(source, VividParticleModuleFlags.RotationOverLifetime)
                    && source.RotationOverLifetimeLut != null)
                {
                    float startLifetime = source.StartLifetimes[particleIndex];
                    integratedRadians.z += SampleLifetimeLut(
                        source.RotationOverLifetimeLut,
                        GetNormalizedLifetime(source, particleIndex)) * math.max(0.0f, startLifetime);
                }

                if ((HasRenderKernelFlag(source, VividParticleModuleFlags.RotationBySpeed)
                        || HasRenderKernelFlag(source, VividParticleModuleFlags.Noise))
                    && source.AccumulatedRotations != null)
                {
                    integratedRadians += source.AccumulatedRotations[particleIndex];
                }

                return quaternion.EulerXYZ(integratedRadians).value;
            }

            private static float4 GetBaseRenderColor(
                ParticleRenderUploadSource source,
                int particleIndex)
            {
                float startLifetime = source.StartLifetimes[particleIndex];
                float lifetimeRatio = startLifetime > 0.0f
                    ? math.saturate(source.RemainingLifetimes[particleIndex] / startLifetime)
                    : 0.0f;
                float4 color = source.Colors[particleIndex] * source.RendererColor;
                color.w *= lifetimeRatio;
                return color;
            }

            private static float4 GetAnimatedRenderColor(
                ParticleRenderUploadSource source,
                int particleIndex)
            {
                float startLifetime = source.StartLifetimes[particleIndex];
                float lifetimeRatio = startLifetime > 0.0f
                    ? math.saturate(source.RemainingLifetimes[particleIndex] / startLifetime)
                    : 0.0f;
                float4 color = source.Colors[particleIndex] * source.RendererColor;
                if (HasRenderKernelFlag(source, VividParticleModuleFlags.ColorOverLifetime)
                    && source.ColorOverLifetimeLut != null)
                {
                    color *= math.max(
                        float4.zero,
                        SampleLifetimeLut(
                            source.ColorOverLifetimeLut,
                            1.0f - lifetimeRatio));
                }

                if (HasRenderKernelFlag(source, VividParticleModuleFlags.ColorBySpeed)
                    && source.ColorBySpeedEnabled != 0
                    && source.ColorBySpeedLut != null)
                {
                    color *= math.max(
                        float4.zero,
                        SampleLifetimeLut(
                            source.ColorBySpeedLut,
                            GetNormalizedSpeed(source, particleIndex, source.ColorBySpeedRange)));
                }

                color.w *= lifetimeRatio;
                return color;
            }

            private static float GetNormalizedSpeed(
                ParticleRenderUploadSource source,
                int particleIndex,
                float2 speedRange)
            {
                float3 velocity = source.Velocities[particleIndex];
                if ((HasRenderKernelFlag(source, VividParticleModuleFlags.VelocityOverLifetime)
                        || HasRenderKernelFlag(source, VividParticleModuleFlags.InheritVelocity)
                        || HasRenderKernelFlag(source, VividParticleModuleFlags.Noise))
                    && source.AnimatedVelocities != null)
                {
                    velocity += source.AnimatedVelocities[particleIndex];
                }

                float rangeLength = math.max(0.000001f, speedRange.y - speedRange.x);
                return math.saturate((math.length(velocity) - speedRange.x) / rangeLength);
            }

            private static float GetNormalizedLifetime(
                ParticleRenderUploadSource source,
                int particleIndex)
            {
                float startLifetime = source.StartLifetimes[particleIndex];
                return startLifetime > 0.0f
                    ? 1.0f - math.saturate(source.RemainingLifetimes[particleIndex] / startLifetime)
                    : 1.0f;
            }

            private static float SampleLifetimeLut(float* lut, float normalizedLifetime)
            {
                float samplePosition = math.saturate(normalizedLifetime)
                    * (VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1);
                int firstIndex = (int)math.floor(samplePosition);
                int secondIndex = math.min(
                    firstIndex + 1,
                    VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1);
                return math.lerp(lut[firstIndex], lut[secondIndex], samplePosition - firstIndex);
            }

            private static float4 SampleLifetimeLut(float4* lut, float normalizedLifetime)
            {
                float samplePosition = math.saturate(normalizedLifetime)
                    * (VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1);
                int firstIndex = (int)math.floor(samplePosition);
                int secondIndex = math.min(
                    firstIndex + 1,
                    VividParticleNativeRenderModuleConfig.LifetimeLutResolution - 1);
                return math.lerp(lut[firstIndex], lut[secondIndex], samplePosition - firstIndex);
            }

            private static float4 GetMeshIndex(ParticleRenderUploadSource source, int particleIndex)
            {
                int meshCount = math.max(1, source.MeshCount);
                int meshIndex = ResolveMeshIndexSlot(source.MeshIndices[particleIndex], meshCount);
                return new float4(meshIndex, meshCount, 0.0f, 0.0f);
            }

            private static float4 GetTextureSheetAnimationUV(
                ParticleRenderUploadSource source,
                int particleIndex)
            {
                if (source.TextureSheetAnimationEnabled == 0
                    || source.TextureSheetFrameOverTimeLut == null)
                {
                    return new float4(0.0f, 0.0f, 1.0f, 1.0f);
                }

                float normalizedLifetime = GetNormalizedLifetime(source, particleIndex);
                return ResolveTextureSheetAnimationUV(
                    source.TextureSheetTilesX,
                    source.TextureSheetTilesY,
                    (VividParticleTextureSheetAnimationType)source.TextureSheetAnimationType,
                    source.TextureSheetRowIndex,
                    source.TextureSheetStartFrame,
                    source.TextureSheetCycleCount,
                    SampleLifetimeLut(source.TextureSheetFrameOverTimeLut, normalizedLifetime));
            }

            private static float4 GetCustomData(
                ParticleRenderUploadSource source,
                int particleIndex,
                int streamIndex)
            {
                float4* lut = streamIndex == 0 ? source.CustomData1Lut : source.CustomData2Lut;
                int mode = streamIndex == 0 ? source.CustomData1Mode : source.CustomData2Mode;
                if (mode == (int)VividParticleCustomDataMode.Disabled || lut == null)
                    return float4.zero;

                return SampleLifetimeLut(lut, GetNormalizedLifetime(source, particleIndex));
            }
        }
    }
}
