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
        internal enum InstanceUploadSegment
        {
            ZeroBlock,
            PositionSize,
            BaseColor,
            Rotation,
            VelocityStretch,
            Scale,
            UV,
            CustomData1,
            CustomData2,
            MeshIndex,
        }

        internal static int GetUploadColumnMask(InstanceUploadSegment segment)
        {
            return segment switch
            {
                InstanceUploadSegment.PositionSize => UploadColumnPositionSizeMask,
                InstanceUploadSegment.BaseColor => UploadColumnBaseColorMask,
                InstanceUploadSegment.Rotation => UploadColumnRotationMask,
                InstanceUploadSegment.VelocityStretch => UploadColumnVelocityStretchMask,
                InstanceUploadSegment.Scale => UploadColumnScaleMask,
                InstanceUploadSegment.UV => UploadColumnUVMask,
                InstanceUploadSegment.CustomData1 => UploadColumnCustomData1Mask,
                InstanceUploadSegment.CustomData2 => UploadColumnCustomData2Mask,
                InstanceUploadSegment.MeshIndex => UploadColumnMeshIndexMask,
                _ => 0,
            };
        }

        internal static bool UploadColumnMaskAffectsBounds(int columnMask)
        {
            const int boundsMask = UploadColumnPositionSizeMask
                | UploadColumnVelocityStretchMask
                | UploadColumnScaleMask;
            return (columnMask & boundsMask) != 0;
        }

        private static ParticleRenderJobFlags GetRenderJobFlagsForUploadColumnMask(int columnMask)
        {
            ParticleRenderJobFlags flags = ParticleRenderJobFlags.None;
            if ((columnMask & UploadColumnTransformMask) != 0)
                flags |= ParticleRenderJobFlags.TransformUpload;

            if ((columnMask & UploadColumnBaseColorMask) != 0)
                flags |= ParticleRenderJobFlags.ColorUpload;

            if ((columnMask & UploadColumnVelocityStretchMask) != 0)
                flags |= ParticleRenderJobFlags.VelocityStretchUpload;

            if ((columnMask & UploadColumnUVMask) != 0)
                flags |= ParticleRenderJobFlags.UVUpload;

            if ((columnMask & UploadColumnCustomDataMask) != 0)
                flags |= ParticleRenderJobFlags.CustomDataUpload;

            if ((columnMask & UploadColumnMeshIndexMask) != 0)
                flags |= ParticleRenderJobFlags.MeshIndexUpload;

            return flags;
        }

        private static int CountRenderPageJobModules(uint renderJobModuleFlags)
        {
            return VividParticleRenderJobPipeline.CountEnabledPageModules(renderJobModuleFlags);
        }

        internal static bool CanMergeUploadCopyOperations(
            int previousSrcOffset,
            int previousDstOffset,
            int previousSize,
            int nextSrcOffset,
            int nextDstOffset)
        {
            return previousSrcOffset + previousSize == nextSrcOffset
                && previousDstOffset + previousSize == nextDstOffset;
        }

        internal static int CompareUploadCopyOperationsForMerge(
            int leftByteOffset,
            int leftByteCount,
            int rightByteOffset,
            int rightByteCount)
        {
            int offsetCompare = leftByteOffset.CompareTo(rightByteOffset);
            return offsetCompare != 0 ? offsetCompare : leftByteCount.CompareTo(rightByteCount);
        }

        internal static bool ShouldCopyGpuDataForUploadWork(
            VividParticleGpuDataCopyDescriptor copyDescriptor,
            bool hasInstanceRange,
            bool hasSpanData,
            bool hasSharedData,
            int columnMask,
            uint sharedDataBits)
        {
            return VividParticleRendererManager.ShouldCopyGpuDataForUploadWork(
                copyDescriptor,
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
            return VividParticleRendererManager.ShouldQueueUploadRecordWorkForTests(
                hasInstanceRange,
                hasSharedData,
                hasSpanData);
        }

        internal static bool ShouldRunMeshVisibleCountInline(int workCount)
        {
            return workCount <= 1;
        }

        internal static bool ShouldRunEmissionInitializeInline(int workCount)
        {
            return workCount <= 1;
        }

        internal enum VividParticleGpuDataId
        {
            SharedData,
            SpanSharedData,
            PositionSize,
            BaseColor,
            Rotation,
            VelocityStretch,
            Scale,
            UV,
            CustomData1,
            CustomData2,
            MeshIndex,
        }

        internal enum VividParticleGpuDataFrequency
        {
            Shared,
            Span,
            PerInstance,
            PerSharp,
        }

        internal enum VividParticleGpuDataRole
        {
            SharedValue,
            SharedDataBlock,
            SpanSharedDataBlock,
            PerInstanceValue,
            PerSharpValue,
        }

        internal enum VividParticleGpuDataCopyRangeKind
        {
            None,
            PerInstanceRange,
            SpanRange,
            PerSharpSingle,
        }

        internal static uint GetGpuDataBit(VividParticleGpuDataId dataId)
        {
            return 1u << (int)dataId;
        }

        internal readonly struct VividParticleGpuDataInfo : IEquatable<VividParticleGpuDataInfo>
        {
            public VividParticleGpuDataInfo(
                VividParticleGpuDataId dataId,
                VividParticleGpuDataFrequency frequency,
                int elementSize,
                InstanceUploadSegment uploadSegment)
            {
                DataId = dataId;
                Frequency = frequency;
                ElementSize = Mathf.Max(1, elementSize);
                UploadSegment = uploadSegment;
                DataBit = GetGpuDataBit(dataId);
                UploadColumnMask = GetUploadColumnMask(uploadSegment);
                RenderJobFlagMask = (uint)GetRenderJobFlagsForUploadColumnMask(UploadColumnMask);
            }

            public VividParticleGpuDataId DataId { get; }

            public VividParticleGpuDataFrequency Frequency { get; }

            public int ElementSize { get; }

            public InstanceUploadSegment UploadSegment { get; }

            public uint DataBit { get; }

            public int UploadColumnMask { get; }

            public uint RenderJobFlagMask { get; }

            public bool IsPerInstance => Frequency == VividParticleGpuDataFrequency.PerInstance;

            public bool UsesInstanceMetadata => Frequency is VividParticleGpuDataFrequency.PerInstance
                or VividParticleGpuDataFrequency.Span;

            public bool HasUploadSegment => UploadSegment != InstanceUploadSegment.ZeroBlock;

            public bool CreatesRecordCopyDescriptor => Frequency is VividParticleGpuDataFrequency.PerInstance
                or VividParticleGpuDataFrequency.PerSharp
                or VividParticleGpuDataFrequency.Span;

            public bool IsSharedValue => Frequency == VividParticleGpuDataFrequency.Shared;

            public bool IsPerSharpValue => Frequency == VividParticleGpuDataFrequency.PerSharp
                && DataId != VividParticleGpuDataId.SharedData;

            public bool IsSharedDataBlock => DataId == VividParticleGpuDataId.SharedData;

            public bool IsSpanSharedDataBlock => DataId == VividParticleGpuDataId.SpanSharedData;

            public VividParticleGpuDataRole Role
            {
                get
                {
                    if (IsSharedDataBlock)
                        return VividParticleGpuDataRole.SharedDataBlock;

                    if (IsSpanSharedDataBlock)
                        return VividParticleGpuDataRole.SpanSharedDataBlock;

                    if (IsSharedValue)
                        return VividParticleGpuDataRole.SharedValue;

                    if (IsPerSharpValue)
                        return VividParticleGpuDataRole.PerSharpValue;

                    return VividParticleGpuDataRole.PerInstanceValue;
                }
            }

            public bool Equals(VividParticleGpuDataInfo other)
            {
                return DataId == other.DataId
                    && Frequency == other.Frequency
                    && ElementSize == other.ElementSize
                    && UploadSegment == other.UploadSegment;
            }

            public override bool Equals(object obj)
            {
                return obj is VividParticleGpuDataInfo other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = (int)DataId;
                    hash = (hash * 397) ^ (int)Frequency;
                    hash = (hash * 397) ^ ElementSize;
                    hash = (hash * 397) ^ (int)UploadSegment;
                    return hash;
                }
            }
        }

        internal readonly struct VividParticleGpuDataLayoutDescriptor : IEquatable<VividParticleGpuDataLayoutDescriptor>
        {
            public VividParticleGpuDataLayoutDescriptor(
                VividParticleRenderMode renderMode,
                VividParticleGpuDataMode colorDataMode,
                VividParticleGpuDataMode rotationDataMode,
                VividParticleGpuDataMode velocityDataMode,
                VividParticleGpuDataMode sizeDataMode,
                VividParticleGpuDataMode uvDataMode,
                bool includeUV,
                bool includeCustomData1,
                bool includeCustomData2,
                bool includeMeshIndex)
                : this(
                    renderMode,
                    colorDataMode,
                    rotationDataMode,
                    velocityDataMode,
                    sizeDataMode,
                    uvDataMode,
                    includeUV,
                    includeCustomData1,
                    includeCustomData2,
                    includeMeshIndex,
                    VividParticleGpuDataMode.Shared,
                    VividParticleGpuDataMode.Shared)
            {
            }

            public VividParticleGpuDataLayoutDescriptor(
                VividParticleRenderMode renderMode,
                VividParticleGpuDataMode colorDataMode,
                VividParticleGpuDataMode rotationDataMode,
                VividParticleGpuDataMode velocityDataMode,
                VividParticleGpuDataMode sizeDataMode,
                VividParticleGpuDataMode uvDataMode,
                bool includeUV,
                bool includeCustomData1,
                bool includeCustomData2,
                bool includeMeshIndex,
                VividParticleGpuDataMode customData1Mode,
                VividParticleGpuDataMode customData2Mode)
            {
                RenderMode = renderMode;
                ColorDataMode = colorDataMode;
                RotationDataMode = rotationDataMode;
                VelocityDataMode = velocityDataMode;
                SizeDataMode = sizeDataMode;
                UVDataMode = uvDataMode;
                IncludeUV = includeUV;
                IncludeCustomData1 = includeCustomData1;
                IncludeCustomData2 = includeCustomData2;
                IncludeMeshIndex = includeMeshIndex;
                CustomData1Mode = customData1Mode;
                CustomData2Mode = customData2Mode;
            }

            public VividParticleRenderMode RenderMode { get; }

            public VividParticleGpuDataMode ColorDataMode { get; }

            public VividParticleGpuDataMode RotationDataMode { get; }

            public VividParticleGpuDataMode VelocityDataMode { get; }

            public VividParticleGpuDataMode SizeDataMode { get; }

            public VividParticleGpuDataMode UVDataMode { get; }

            public bool IncludeUV { get; }

            public bool IncludeCustomData1 { get; }

            public bool IncludeCustomData2 { get; }

            public bool IncludeMeshIndex { get; }

            public VividParticleGpuDataMode CustomData1Mode { get; }

            public VividParticleGpuDataMode CustomData2Mode { get; }

            public bool Equals(VividParticleGpuDataLayoutDescriptor other)
            {
                return RenderMode == other.RenderMode
                    && ColorDataMode == other.ColorDataMode
                    && RotationDataMode == other.RotationDataMode
                    && VelocityDataMode == other.VelocityDataMode
                    && SizeDataMode == other.SizeDataMode
                    && UVDataMode == other.UVDataMode
                    && IncludeUV == other.IncludeUV
                    && IncludeCustomData1 == other.IncludeCustomData1
                    && IncludeCustomData2 == other.IncludeCustomData2
                    && IncludeMeshIndex == other.IncludeMeshIndex
                    && CustomData1Mode == other.CustomData1Mode
                    && CustomData2Mode == other.CustomData2Mode;
            }

            public override bool Equals(object obj)
            {
                return obj is VividParticleGpuDataLayoutDescriptor other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = (int)RenderMode;
                    hash = (hash * 397) ^ (int)ColorDataMode;
                    hash = (hash * 397) ^ (int)RotationDataMode;
                    hash = (hash * 397) ^ (int)VelocityDataMode;
                    hash = (hash * 397) ^ (int)SizeDataMode;
                    hash = (hash * 397) ^ (int)UVDataMode;
                    hash = (hash * 397) ^ (IncludeUV ? 1 : 0);
                    hash = (hash * 397) ^ (IncludeCustomData1 ? 1 : 0);
                    hash = (hash * 397) ^ (IncludeCustomData2 ? 1 : 0);
                    hash = (hash * 397) ^ (IncludeMeshIndex ? 1 : 0);
                    hash = (hash * 397) ^ (int)CustomData1Mode;
                    hash = (hash * 397) ^ (int)CustomData2Mode;
                    return hash;
                }
            }

            public static VividParticleGpuDataLayoutDescriptor Create(VividParticleRenderMode renderMode)
            {
                return new VividParticleGpuDataLayoutDescriptor(
                    renderMode,
                    VividParticleGpuDataMode.Shared,
                    VividParticleGpuDataMode.Shared,
                    VividParticleGpuDataMode.Shared,
                    VividParticleGpuDataMode.Shared,
                    VividParticleGpuDataMode.Shared,
                    includeUV: false,
                    includeCustomData1: false,
                    includeCustomData2: false,
                    includeMeshIndex: false);
            }

            public static VividParticleGpuDataLayoutDescriptor Create(VividParticleRendererModule rendererModule)
            {
                return Create(
                    rendererModule,
                    requiresPerParticleColor: false,
                    requiresPerParticleSize: false);
            }

            public static VividParticleGpuDataLayoutDescriptor Create(
                VividParticleRendererModule rendererModule,
                bool requiresPerParticleColor,
                bool requiresPerParticleSize)
            {
                return Create(
                    rendererModule,
                    requiresPerParticleColor,
                    requiresPerParticleSize,
                    requiresPerParticleRotation: false);
            }

            public static VividParticleGpuDataLayoutDescriptor Create(
                VividParticleRendererModule rendererModule,
                bool requiresPerParticleColor,
                bool requiresPerParticleSize,
                bool requiresPerParticleRotation)
            {
                return Create(
                    rendererModule,
                    requiresPerParticleColor,
                    requiresPerParticleSize,
                    requiresPerParticleRotation,
                    requiresPerParticleVelocity: false,
                    requiresPerParticleUV: false);
            }

            public static VividParticleGpuDataLayoutDescriptor Create(
                VividParticleRendererModule rendererModule,
                bool requiresPerParticleColor,
                bool requiresPerParticleSize,
                bool requiresPerParticleRotation,
                bool requiresPerParticleVelocity)
            {
                return Create(
                    rendererModule,
                    requiresPerParticleColor,
                    requiresPerParticleSize,
                    requiresPerParticleRotation,
                    requiresPerParticleVelocity,
                    requiresPerParticleUV: false);
            }

            public static VividParticleGpuDataLayoutDescriptor Create(
                VividParticleRendererModule rendererModule,
                bool requiresPerParticleColor,
                bool requiresPerParticleSize,
                bool requiresPerParticleRotation,
                bool requiresPerParticleVelocity,
                bool requiresPerParticleUV)
            {
                if (rendererModule == null)
                    return Create(VividParticleRenderMode.Billboard);

                return new VividParticleGpuDataLayoutDescriptor(
                    rendererModule.renderMode,
                    requiresPerParticleColor
                        ? VividParticleGpuDataMode.PerParticle
                        : rendererModule.colorDataMode,
                    requiresPerParticleRotation
                        ? VividParticleGpuDataMode.PerParticle
                        : rendererModule.rotationDataMode,
                    requiresPerParticleVelocity
                        ? VividParticleGpuDataMode.PerParticle
                        : rendererModule.velocityDataMode,
                    requiresPerParticleSize
                        ? VividParticleGpuDataMode.PerParticle
                        : rendererModule.sizeDataMode,
                    requiresPerParticleUV
                        ? VividParticleGpuDataMode.PerParticle
                        : VividParticleGpuDataMode.Shared,
                    rendererModule.uvDataEnabled || requiresPerParticleUV,
                    rendererModule.customData1Enabled,
                    rendererModule.customData2Enabled,
                    rendererModule.meshIndexDataEnabled);
            }

            public static VividParticleGpuDataLayoutDescriptor Create(
                VividParticleRendererModule rendererModule,
                bool requiresPerParticleColor,
                bool requiresPerParticleSize,
                bool requiresPerParticleRotation,
                bool requiresPerParticleVelocity,
                bool requiresPerParticleUV,
                bool includeCustomData1,
                bool includeCustomData2)
            {
                return Create(
                    rendererModule,
                    requiresPerParticleColor,
                    requiresPerParticleSize,
                    requiresPerParticleRotation,
                    requiresPerParticleVelocity,
                    requiresPerParticleUV,
                    includeCustomData1,
                    includeCustomData2,
                    includeCustomData1
                        ? VividParticleGpuDataMode.PerParticle
                        : VividParticleGpuDataMode.Shared,
                    includeCustomData2
                        ? VividParticleGpuDataMode.PerParticle
                        : VividParticleGpuDataMode.Shared);
            }

            public static VividParticleGpuDataLayoutDescriptor Create(
                VividParticleRendererModule rendererModule,
                bool requiresPerParticleColor,
                bool requiresPerParticleSize,
                bool requiresPerParticleRotation,
                bool requiresPerParticleVelocity,
                bool requiresPerParticleUV,
                bool includeCustomData1,
                bool includeCustomData2,
                VividParticleGpuDataMode customData1Mode,
                VividParticleGpuDataMode customData2Mode)
            {
                if (rendererModule == null)
                    return Create(VividParticleRenderMode.Billboard);

                return new VividParticleGpuDataLayoutDescriptor(
                    rendererModule.renderMode,
                    requiresPerParticleColor
                        ? VividParticleGpuDataMode.PerParticle
                        : rendererModule.colorDataMode,
                    requiresPerParticleRotation
                        ? VividParticleGpuDataMode.PerParticle
                        : rendererModule.rotationDataMode,
                    requiresPerParticleVelocity
                        ? VividParticleGpuDataMode.PerParticle
                        : rendererModule.velocityDataMode,
                    requiresPerParticleSize
                        ? VividParticleGpuDataMode.PerParticle
                        : rendererModule.sizeDataMode,
                    requiresPerParticleUV
                        ? VividParticleGpuDataMode.PerParticle
                        : VividParticleGpuDataMode.Shared,
                    rendererModule.uvDataEnabled || requiresPerParticleUV,
                    rendererModule.customData1Enabled || includeCustomData1,
                    rendererModule.customData2Enabled || includeCustomData2,
                    rendererModule.meshIndexDataEnabled,
                    customData1Mode,
                    customData2Mode);
            }
        }

        internal readonly struct VividParticleGpuBufferDataInfo
        {
            public VividParticleGpuBufferDataInfo(
                VividParticleGpuDataInfo dataInfo,
                int byteOffset,
                int elementCapacity)
            {
                DataInfo = dataInfo;
                ByteOffset = byteOffset;
                ElementCapacity = Mathf.Max(1, elementCapacity);
            }

            public VividParticleGpuDataInfo DataInfo { get; }

            public int ByteOffset { get; }

            public int ElementCapacity { get; }

            public int ByteSize => AlignTo16(ElementCapacity * DataInfo.ElementSize);

            public VividParticleGpuDataCopyDescriptor CopyDescriptor =>
                new(
                    DataInfo.DataId,
                    DataInfo.Frequency,
                    DataInfo.Role,
                    ByteOffset,
                    DataInfo.ElementSize,
                    DataInfo.UploadColumnMask,
                    DataInfo.DataBit);
        }

        internal readonly struct VividParticleGpuDataCopyDescriptor
        {
            public VividParticleGpuDataCopyDescriptor(
                VividParticleGpuDataId dataId,
                VividParticleGpuDataFrequency frequency,
                int byteOffset,
                int elementSize,
                int columnMask)
                : this(
                    dataId,
                    frequency,
                    ResolveGpuDataRole(dataId, frequency),
                    byteOffset,
                    elementSize,
                    columnMask,
                    GetGpuDataBit(dataId))
            {
            }

            public VividParticleGpuDataCopyDescriptor(
                VividParticleGpuDataId dataId,
                VividParticleGpuDataFrequency frequency,
                VividParticleGpuDataRole role,
                int byteOffset,
                int elementSize,
                int columnMask,
                uint dataBit)
            {
                DataId = dataId;
                Frequency = frequency;
                Role = role;
                CopyRangeKind = ResolveCopyRangeKind(role);
                ByteOffset = byteOffset;
                ElementSize = Mathf.Max(1, elementSize);
                ColumnMask = columnMask;
                DataBit = dataBit;
            }

            public VividParticleGpuDataId DataId { get; }

            public VividParticleGpuDataFrequency Frequency { get; }

            public VividParticleGpuDataRole Role { get; }

            public VividParticleGpuDataCopyRangeKind CopyRangeKind { get; }

            public int ByteOffset { get; }

            public int ElementSize { get; }

            public int ColumnMask { get; }

            public uint DataBit { get; }

            public bool IsShared => Frequency == VividParticleGpuDataFrequency.Shared;

            public bool IsPerInstanceValue => Role == VividParticleGpuDataRole.PerInstanceValue;

            public bool IsPerInstanceRange => CopyRangeKind == VividParticleGpuDataCopyRangeKind.PerInstanceRange;

            public bool IsPerSharpSingle => CopyRangeKind == VividParticleGpuDataCopyRangeKind.PerSharpSingle;

            public bool IsSpanRange => CopyRangeKind == VividParticleGpuDataCopyRangeKind.SpanRange;

            public void ResolveUploadRequestRange(
                int instanceStartIndex,
                int instanceCount,
                int sharedStartIndex,
                int sharedCount,
                int activeCount,
                out int startIndex,
                out int count)
            {
                switch (CopyRangeKind)
                {
                    case VividParticleGpuDataCopyRangeKind.PerInstanceRange:
                        startIndex = instanceStartIndex;
                        count = instanceCount;
                        break;

                    case VividParticleGpuDataCopyRangeKind.PerSharpSingle:
                        startIndex = sharedStartIndex;
                        count = activeCount;
                        break;

                    case VividParticleGpuDataCopyRangeKind.SpanRange:
                        startIndex = sharedStartIndex;
                        count = sharedCount;
                        break;

                    default:
                        startIndex = 0;
                        count = 0;
                        break;
                }
            }

            public bool ShouldCopyForUploadWork(
                bool hasInstanceRange,
                bool hasSpanData,
                bool hasSharedData,
                int columnMask,
                uint sharedDataBits)
            {
                return CopyRangeKind switch
                {
                    VividParticleGpuDataCopyRangeKind.PerInstanceRange => hasInstanceRange
                        && ColumnMask != 0
                        && (ColumnMask & columnMask) != 0,
                    VividParticleGpuDataCopyRangeKind.SpanRange => hasSpanData,
                    VividParticleGpuDataCopyRangeKind.PerSharpSingle => hasSharedData
                        && (sharedDataBits & DataBit) != 0u,
                    _ => false,
                };
            }

            public bool TryResolveElementCopyRange(
                int activeCount,
                int batchBaseIndex,
                int sharpIndex,
                int spanBaseIndex,
                VividParticleRenderMode renderMode,
                int startIndex,
                int count,
                out int elementStart,
                out int elementCount)
            {
                elementStart = 0;
                elementCount = 0;
                if (count <= 0)
                    return false;

                switch (CopyRangeKind)
                {
                    case VividParticleGpuDataCopyRangeKind.PerInstanceRange:
                        int clampedStart = Mathf.Clamp(startIndex, 0, Mathf.Max(0, activeCount));
                        int clampedEnd = Mathf.Clamp(startIndex + count, clampedStart, Mathf.Max(0, activeCount));
                        elementCount = clampedEnd - clampedStart;
                        if (elementCount <= 0)
                            return false;

                        elementStart = batchBaseIndex + clampedStart;
                        return true;

                    case VividParticleGpuDataCopyRangeKind.PerSharpSingle:
                        elementStart = sharpIndex;
                        elementCount = 1;
                        return true;

                    case VividParticleGpuDataCopyRangeKind.SpanRange:
                        int spanStartIndex = Mathf.Clamp(startIndex, 0, Mathf.Max(0, activeCount));
                        int spanEndIndex = Mathf.Clamp(startIndex + count, spanStartIndex, Mathf.Max(0, activeCount));
                        if (spanEndIndex <= spanStartIndex)
                            return false;

                        if (!UsesPageBillboardRenderMode(renderMode))
                        {
                            elementStart = spanBaseIndex + spanStartIndex;
                            elementCount = spanEndIndex - spanStartIndex;
                            return elementCount > 0;
                        }

                        int firstSpan = spanStartIndex / BillboardPageSize;
                        int spanEnd = (spanEndIndex + BillboardPageSize - 1) / BillboardPageSize;
                        elementCount = Mathf.Max(0, spanEnd - firstSpan);
                        if (elementCount <= 0)
                            return false;

                        elementStart = spanBaseIndex + firstSpan;
                        return true;

                    default:
                        return false;
                }
            }

            private static VividParticleGpuDataRole ResolveGpuDataRole(
                VividParticleGpuDataId dataId,
                VividParticleGpuDataFrequency frequency)
            {
                if (dataId == VividParticleGpuDataId.SharedData)
                    return VividParticleGpuDataRole.SharedDataBlock;

                if (dataId == VividParticleGpuDataId.SpanSharedData)
                    return VividParticleGpuDataRole.SpanSharedDataBlock;

                return frequency switch
                {
                    VividParticleGpuDataFrequency.Shared => VividParticleGpuDataRole.SharedValue,
                    VividParticleGpuDataFrequency.PerSharp => VividParticleGpuDataRole.PerSharpValue,
                    VividParticleGpuDataFrequency.PerInstance => VividParticleGpuDataRole.PerInstanceValue,
                    _ => VividParticleGpuDataRole.PerInstanceValue,
                };
            }

            private static VividParticleGpuDataCopyRangeKind ResolveCopyRangeKind(VividParticleGpuDataRole role)
            {
                return role switch
                {
                    VividParticleGpuDataRole.PerInstanceValue => VividParticleGpuDataCopyRangeKind.PerInstanceRange,
                    VividParticleGpuDataRole.SpanSharedDataBlock => VividParticleGpuDataCopyRangeKind.SpanRange,
                    VividParticleGpuDataRole.SharedDataBlock => VividParticleGpuDataCopyRangeKind.PerSharpSingle,
                    VividParticleGpuDataRole.PerSharpValue => VividParticleGpuDataCopyRangeKind.PerSharpSingle,
                    _ => VividParticleGpuDataCopyRangeKind.None,
                };
            }
        }

        internal readonly struct VividParticleGpuDataLayout
        {
            private static readonly Dictionary<VividParticleGpuDataLayoutDescriptor, VividParticleGpuDataLayout> s_LayoutCache = new();
            private readonly VividParticleGpuDataInfo[] m_DataInfos;

            private VividParticleGpuDataLayout(VividParticleGpuDataInfo[] dataInfos)
            {
                m_DataInfos = dataInfos;
                DataPerSharpBits = ComputeDataPerSharpBits(dataInfos);
                SharedDataBlockBits = ComputeDataBitsForRole(dataInfos, VividParticleGpuDataRole.SharedDataBlock);
                SpanSharedDataBlockBits = ComputeDataBitsForRole(dataInfos, VividParticleGpuDataRole.SpanSharedDataBlock);
                PerSharpValueBits = ComputeDataBitsForRole(dataInfos, VividParticleGpuDataRole.PerSharpValue);
                PerInstanceDataBits = ComputeDataBitsForRole(dataInfos, VividParticleGpuDataRole.PerInstanceValue);
                PerInstanceElementByteSize = ComputePerInstanceElementByteSize(dataInfos);
                PerInstanceUploadColumnMask = ComputePerInstanceUploadColumnMask(dataInfos);
                PerInstanceRenderJobFlagMask = ComputePerInstanceRenderJobFlagMask(dataInfos);
                TransformRenderJobUploadColumnMask =
                    ComputePerInstanceUploadColumnMaskForRenderJobFlag(dataInfos, RenderJobTransformUploadFlag);
                ColorRenderJobUploadColumnMask =
                    ComputePerInstanceUploadColumnMaskForRenderJobFlag(dataInfos, RenderJobColorUploadFlag);
                VelocityStretchRenderJobUploadColumnMask =
                    ComputePerInstanceUploadColumnMaskForRenderJobFlag(dataInfos, RenderJobVelocityStretchUploadFlag);
                ExtraDataRenderJobUploadColumnMask =
                    ComputePerInstanceUploadColumnMaskForRenderJobFlag(dataInfos, RenderJobExtraDataUploadFlag);
                UVRenderJobUploadColumnMask =
                    ComputePerInstanceUploadColumnMaskForDataId(dataInfos, VividParticleGpuDataId.UV);
                CustomDataRenderJobUploadColumnMask =
                    ComputePerInstanceUploadColumnMaskForDataIds(
                        dataInfos,
                        VividParticleGpuDataId.CustomData1,
                        VividParticleGpuDataId.CustomData2);
                MeshIndexRenderJobUploadColumnMask =
                    ComputePerInstanceUploadColumnMaskForDataId(dataInfos, VividParticleGpuDataId.MeshIndex);
                Hash = ComputeHash(dataInfos, DataPerSharpBits);
            }

            public int Count => m_DataInfos?.Length ?? 0;

            public uint DataPerSharpBits { get; }

            public uint SharedDataBlockBits { get; }

            public uint SpanSharedDataBlockBits { get; }

            public uint PerSharpValueBits { get; }

            public uint PerInstanceDataBits { get; }

            public int PerInstanceElementByteSize { get; }

            public int PerInstanceUploadColumnMask { get; }

            public uint PerInstanceRenderJobFlagMask { get; }

            public int TransformRenderJobUploadColumnMask { get; }

            public int ColorRenderJobUploadColumnMask { get; }

            public int VelocityStretchRenderJobUploadColumnMask { get; }

            public int ExtraDataRenderJobUploadColumnMask { get; }

            public int UVRenderJobUploadColumnMask { get; }

            public int CustomDataRenderJobUploadColumnMask { get; }

            public int MeshIndexRenderJobUploadColumnMask { get; }

            public int Hash { get; }

            public VividParticleGpuDataInfo this[int index] => m_DataInfos[index];

            public static VividParticleGpuDataLayout Create(VividParticleRenderMode renderMode)
            {
                return Create(VividParticleGpuDataLayoutDescriptor.Create(renderMode));
            }

            public static VividParticleGpuDataLayout Create(VividParticleRendererModule rendererModule)
            {
                return Create(VividParticleGpuDataLayoutDescriptor.Create(rendererModule));
            }

            public static VividParticleGpuDataLayout Create(VividParticleGpuDataLayoutDescriptor descriptor)
            {
                if (s_LayoutCache.TryGetValue(descriptor, out VividParticleGpuDataLayout layout))
                    return layout;

                layout = CreateUncached(descriptor);
                s_LayoutCache.Add(descriptor, layout);
                return layout;
            }

            private static VividParticleGpuDataLayout CreateUncached(VividParticleGpuDataLayoutDescriptor descriptor)
            {
                int dataInfoCount = 7
                    + (descriptor.IncludeUV ? 1 : 0)
                    + (descriptor.IncludeCustomData1 ? 1 : 0)
                    + (descriptor.IncludeCustomData2 ? 1 : 0)
                    + (descriptor.IncludeMeshIndex ? 1 : 0);
                var dataInfos = new VividParticleGpuDataInfo[dataInfoCount];
                int index = 0;
                dataInfos[index++] = CreateInfo(VividParticleGpuDataId.SharedData, VividParticleGpuDataFrequency.PerSharp);
                dataInfos[index++] = CreateInfo(VividParticleGpuDataId.SpanSharedData, VividParticleGpuDataFrequency.Span);
                dataInfos[index++] = CreateInfo(VividParticleGpuDataId.PositionSize, VividParticleGpuDataFrequency.PerInstance);
                dataInfos[index++] = CreateInfo(
                    VividParticleGpuDataId.BaseColor,
                    ResolveFrequency(descriptor.ColorDataMode, perSharpWhenShared: true));
                dataInfos[index++] = CreateInfo(
                    VividParticleGpuDataId.Scale,
                    ResolveFrequency(descriptor.SizeDataMode, perSharpWhenShared: true));
                dataInfos[index++] = CreateInfo(
                    VividParticleGpuDataId.Rotation,
                    UsesPerInstanceRotationData(descriptor.RotationDataMode)
                        ? VividParticleGpuDataFrequency.PerInstance
                        : VividParticleGpuDataFrequency.PerSharp);
                dataInfos[index++] = CreateInfo(
                    VividParticleGpuDataId.VelocityStretch,
                    UsesPerInstanceVelocityStretchData(descriptor.RenderMode, descriptor.VelocityDataMode)
                        ? VividParticleGpuDataFrequency.PerInstance
                        : VividParticleGpuDataFrequency.PerSharp);

                if (descriptor.IncludeUV)
                {
                    dataInfos[index++] = CreateInfo(
                        VividParticleGpuDataId.UV,
                        ResolveFrequency(descriptor.UVDataMode, perSharpWhenShared: true));
                }

                if (descriptor.IncludeCustomData1)
                    dataInfos[index++] = CreateInfo(
                        VividParticleGpuDataId.CustomData1,
                        ResolveFrequency(descriptor.CustomData1Mode, perSharpWhenShared: true));

                if (descriptor.IncludeCustomData2)
                    dataInfos[index++] = CreateInfo(
                        VividParticleGpuDataId.CustomData2,
                        ResolveFrequency(descriptor.CustomData2Mode, perSharpWhenShared: true));

                if (descriptor.IncludeMeshIndex)
                    dataInfos[index] = CreateInfo(VividParticleGpuDataId.MeshIndex, VividParticleGpuDataFrequency.PerInstance);

                return new VividParticleGpuDataLayout(dataInfos);
            }

            public int CalculateByteSize(int instanceCapacity, int sharpCapacity, int spanCapacity)
            {
                int cursor = ZeroBlockByteSize;
                for (int index = 0; index < Count; index++)
                {
                    VividParticleGpuDataInfo dataInfo = m_DataInfos[index];
                    int elementCapacity = GetElementCapacity(dataInfo.Frequency, instanceCapacity, sharpCapacity, spanCapacity);
                    cursor = AlignTo16(cursor);
                    cursor += AlignTo16(elementCapacity * dataInfo.ElementSize);
                }

                return cursor;
            }

            public VividParticleGpuBufferDataInfo[] CreateBufferInfos(
                int instanceCapacity,
                int sharpCapacity,
                int spanCapacity)
            {
                var bufferInfos = new VividParticleGpuBufferDataInfo[Count];
                FillBufferInfos(bufferInfos, instanceCapacity, sharpCapacity, spanCapacity);
                return bufferInfos;
            }

            public void FillBufferInfos(
                NativeList<VividParticleGpuBufferDataInfo> bufferInfos,
                int instanceCapacity,
                int sharpCapacity,
                int spanCapacity)
            {
                if (!bufferInfos.IsCreated)
                    return;

                if (bufferInfos.Capacity < Count)
                    bufferInfos.Capacity = Count;

                bufferInfos.Clear();
                int cursor = ZeroBlockByteSize;
                for (int index = 0; index < Count; index++)
                {
                    VividParticleGpuDataInfo dataInfo = m_DataInfos[index];
                    int elementCapacity = GetElementCapacity(dataInfo.Frequency, instanceCapacity, sharpCapacity, spanCapacity);
                    cursor = AlignTo16(cursor);
                    bufferInfos.Add(new VividParticleGpuBufferDataInfo(dataInfo, cursor, elementCapacity));
                    cursor += AlignTo16(elementCapacity * dataInfo.ElementSize);
                }
            }

            private void FillBufferInfos(
                VividParticleGpuBufferDataInfo[] bufferInfos,
                int instanceCapacity,
                int sharpCapacity,
                int spanCapacity)
            {
                int cursor = ZeroBlockByteSize;
                for (int index = 0; index < Count; index++)
                {
                    VividParticleGpuDataInfo dataInfo = m_DataInfos[index];
                    int elementCapacity = GetElementCapacity(dataInfo.Frequency, instanceCapacity, sharpCapacity, spanCapacity);
                    cursor = AlignTo16(cursor);
                    bufferInfos[index] = new VividParticleGpuBufferDataInfo(dataInfo, cursor, elementCapacity);
                    cursor += AlignTo16(elementCapacity * dataInfo.ElementSize);
                }
            }

            public bool TryGetDataInfo(
                VividParticleGpuDataId dataId,
                out VividParticleGpuDataInfo dataInfo)
            {
                for (int index = 0; index < Count; index++)
                {
                    dataInfo = m_DataInfos[index];
                    if (dataInfo.DataId == dataId)
                        return true;
                }

                dataInfo = default;
                return false;
            }

            private static VividParticleGpuDataInfo CreateInfo(
                VividParticleGpuDataId dataId,
                VividParticleGpuDataFrequency frequency)
            {
                return new VividParticleGpuDataInfo(
                    dataId,
                    frequency,
                    GetElementSize(dataId),
                    GetUploadSegment(dataId));
            }

            private static VividParticleGpuDataFrequency ResolveFrequency(
                VividParticleGpuDataMode dataMode,
                bool perSharpWhenShared)
            {
                return dataMode == VividParticleGpuDataMode.PerParticle
                    ? VividParticleGpuDataFrequency.PerInstance
                    : perSharpWhenShared
                        ? VividParticleGpuDataFrequency.PerSharp
                        : VividParticleGpuDataFrequency.Shared;
            }

            private static int GetElementSize(VividParticleGpuDataId dataId)
            {
                return dataId switch
                {
                    VividParticleGpuDataId.SharedData => SharedDataByteSize,
                    VividParticleGpuDataId.SpanSharedData => SpanSharedDataByteSize,
                    VividParticleGpuDataId.BaseColor => SizeOfPackedColor,
                    VividParticleGpuDataId.Scale => SizeOfFloat3,
                    VividParticleGpuDataId.VelocityStretch => SizeOfFloat3,
                    _ => SizeOfFloat4,
                };
            }

            private static InstanceUploadSegment GetUploadSegment(VividParticleGpuDataId dataId)
            {
                return dataId switch
                {
                    VividParticleGpuDataId.PositionSize => InstanceUploadSegment.PositionSize,
                    VividParticleGpuDataId.BaseColor => InstanceUploadSegment.BaseColor,
                    VividParticleGpuDataId.Rotation => InstanceUploadSegment.Rotation,
                    VividParticleGpuDataId.VelocityStretch => InstanceUploadSegment.VelocityStretch,
                    VividParticleGpuDataId.Scale => InstanceUploadSegment.Scale,
                    VividParticleGpuDataId.UV => InstanceUploadSegment.UV,
                    VividParticleGpuDataId.CustomData1 => InstanceUploadSegment.CustomData1,
                    VividParticleGpuDataId.CustomData2 => InstanceUploadSegment.CustomData2,
                    VividParticleGpuDataId.MeshIndex => InstanceUploadSegment.MeshIndex,
                    _ => InstanceUploadSegment.ZeroBlock,
                };
            }

            private static int GetElementCapacity(
                VividParticleGpuDataFrequency frequency,
                int instanceCapacity,
                int sharpCapacity,
                int spanCapacity)
            {
                return frequency switch
                {
                    VividParticleGpuDataFrequency.PerInstance => Mathf.Max(1, instanceCapacity),
                    VividParticleGpuDataFrequency.PerSharp => Mathf.Max(1, sharpCapacity),
                    VividParticleGpuDataFrequency.Span => Mathf.Max(1, spanCapacity),
                    _ => 1,
                };
            }

            private static uint ComputeDataPerSharpBits(VividParticleGpuDataInfo[] dataInfos)
            {
                uint bits = 0u;
                for (int index = 0; index < dataInfos.Length; index++)
                {
                    if (dataInfos[index].Frequency == VividParticleGpuDataFrequency.PerSharp)
                        bits |= dataInfos[index].DataBit;
                }

                return bits;
            }

            private static uint ComputeDataBitsForRole(
                VividParticleGpuDataInfo[] dataInfos,
                VividParticleGpuDataRole role)
            {
                uint bits = 0u;
                for (int index = 0; index < dataInfos.Length; index++)
                {
                    if (dataInfos[index].Role == role)
                        bits |= dataInfos[index].DataBit;
                }

                return bits;
            }

            private static int ComputePerInstanceElementByteSize(VividParticleGpuDataInfo[] dataInfos)
            {
                int byteSize = 0;
                for (int index = 0; index < dataInfos.Length; index++)
                {
                    if (dataInfos[index].Frequency == VividParticleGpuDataFrequency.PerInstance)
                        byteSize += dataInfos[index].ElementSize;
                }

                return byteSize;
            }

            private static int ComputePerInstanceUploadColumnMask(VividParticleGpuDataInfo[] dataInfos)
            {
                int columnMask = 0;
                for (int index = 0; index < dataInfos.Length; index++)
                {
                    VividParticleGpuDataInfo dataInfo = dataInfos[index];
                    if (dataInfo.Frequency == VividParticleGpuDataFrequency.PerInstance && dataInfo.HasUploadSegment)
                        columnMask |= dataInfo.UploadColumnMask;
                }

                return columnMask;
            }

            private static uint ComputePerInstanceRenderJobFlagMask(VividParticleGpuDataInfo[] dataInfos)
            {
                uint flags = 0u;
                for (int index = 0; index < dataInfos.Length; index++)
                {
                    VividParticleGpuDataInfo dataInfo = dataInfos[index];
                    if (dataInfo.Frequency == VividParticleGpuDataFrequency.PerInstance)
                        flags |= dataInfo.RenderJobFlagMask;
                }

                return flags;
            }

            private static int ComputePerInstanceUploadColumnMaskForRenderJobFlag(
                VividParticleGpuDataInfo[] dataInfos,
                uint renderJobFlag)
            {
                int columnMask = 0;
                for (int index = 0; index < dataInfos.Length; index++)
                {
                    VividParticleGpuDataInfo dataInfo = dataInfos[index];
                    if (dataInfo.IsPerInstance
                        && dataInfo.HasUploadSegment
                        && (dataInfo.RenderJobFlagMask & renderJobFlag) != 0u)
                    {
                        columnMask |= dataInfo.UploadColumnMask;
                    }
                }

                return columnMask;
            }

            private static int ComputePerInstanceUploadColumnMaskForDataId(
                VividParticleGpuDataInfo[] dataInfos,
                VividParticleGpuDataId dataId)
            {
                int columnMask = 0;
                for (int index = 0; index < dataInfos.Length; index++)
                {
                    VividParticleGpuDataInfo dataInfo = dataInfos[index];
                    if (dataInfo.DataId == dataId
                        && dataInfo.IsPerInstance
                        && dataInfo.HasUploadSegment)
                    {
                        columnMask |= dataInfo.UploadColumnMask;
                    }
                }

                return columnMask;
            }

            private static int ComputePerInstanceUploadColumnMaskForDataIds(
                VividParticleGpuDataInfo[] dataInfos,
                VividParticleGpuDataId firstDataId,
                VividParticleGpuDataId secondDataId)
            {
                int columnMask = 0;
                for (int index = 0; index < dataInfos.Length; index++)
                {
                    VividParticleGpuDataInfo dataInfo = dataInfos[index];
                    if ((dataInfo.DataId == firstDataId || dataInfo.DataId == secondDataId)
                        && dataInfo.IsPerInstance
                        && dataInfo.HasUploadSegment)
                    {
                        columnMask |= dataInfo.UploadColumnMask;
                    }
                }

                return columnMask;
            }

            private static int ComputeHash(VividParticleGpuDataInfo[] dataInfos, uint dataPerSharpBits)
            {
                unchecked
                {
                    int hash = dataInfos.Length;
                    for (int index = 0; index < dataInfos.Length; index++)
                        hash = (hash * 397) ^ dataInfos[index].GetHashCode();

                    hash = (hash * 397) ^ (int)dataPerSharpBits;
                    return hash;
                }
            }
        }

        private readonly struct InstanceUploadOperation
        {
            public InstanceUploadOperation(InstanceUploadSegment segment, int startIndex, int count)
            {
                Segment = segment;
                StartIndex = startIndex;
                Count = count;
            }

            public InstanceUploadSegment Segment { get; }

            public int StartIndex { get; }

            public int Count { get; }

            public int EndIndex => StartIndex + Count;
        }

        private sealed class InstanceUploadDirtyRanges
        {
            private bool m_ZeroBlockDirty;
            private bool m_InstanceRangeDirty;
            private int m_PerInstanceElementByteSize;
            private int m_InstanceColumnMask;
            private int m_InstanceStart;
            private int m_InstanceEnd;

            public int Count
            {
                get
                {
                    int count = m_ZeroBlockDirty ? 1 : 0;
                    count += m_InstanceRangeDirty ? 1 : 0;
                    return count;
                }
            }

            public bool HasPendingData => m_ZeroBlockDirty
                || m_InstanceRangeDirty;

            public InstanceUploadOperation this[int index]
            {
                get
                {
                    if (m_ZeroBlockDirty)
                    {
                        if (index == 0)
                            return new InstanceUploadOperation(InstanceUploadSegment.ZeroBlock, 0, 1);

                        index--;
                    }

                    if (m_InstanceRangeDirty)
                    {
                        if (index == 0)
                            return CreateOperation(InstanceUploadSegment.PositionSize, m_InstanceStart, m_InstanceEnd);
                    }

                    throw new ArgumentOutOfRangeException(nameof(index));
                }
            }

            public void AddZeroBlock()
            {
                m_ZeroBlockDirty = true;
            }

            public void AddInstanceRange(
                int startIndex,
                int count,
                VividParticleGpuDataLayout layout)
            {
                AddInstanceRange(startIndex, count, layout, layout.PerInstanceUploadColumnMask);
            }

            public void AddInstanceRange(
                int startIndex,
                int count,
                VividParticleGpuDataLayout layout,
                int columnMask)
            {
                if (count <= 0)
                    return;

                startIndex = Mathf.Max(0, startIndex);
                columnMask &= layout.PerInstanceUploadColumnMask;
                if (layout.PerInstanceElementByteSize <= 0 || columnMask == 0)
                    return;

                m_PerInstanceElementByteSize = Mathf.Max(
                    m_PerInstanceElementByteSize,
                    layout.PerInstanceElementByteSize);
                m_InstanceColumnMask |= columnMask;
                AddRange(ref m_InstanceRangeDirty, ref m_InstanceStart, ref m_InstanceEnd, startIndex, count);
            }

            public int EstimateUploadByteCount(int activeCount)
            {
                int byteCount = m_ZeroBlockDirty ? ZeroBlockByteSize : 0;
                if (TryGetInstanceRange(activeCount, out _, out int count))
                    byteCount += count * EstimatePerInstanceElementByteSize();

                return byteCount;
            }

            public bool TryGetInstanceRange(int activeCount, out int startIndex, out int count)
            {
                startIndex = 0;
                count = 0;

                if (!m_InstanceRangeDirty)
                    return false;

                startIndex = Mathf.Clamp(m_InstanceStart, 0, Mathf.Max(0, activeCount));
                int clampedEnd = Mathf.Clamp(m_InstanceEnd, startIndex, Mathf.Max(0, activeCount));
                count = clampedEnd - startIndex;
                return count > 0;
            }

            public bool TryGetInstanceRange(
                int activeCount,
                out int startIndex,
                out int count,
                out int columnMask)
            {
                bool hasRange = TryGetInstanceRange(activeCount, out startIndex, out count);
                columnMask = hasRange ? m_InstanceColumnMask : 0;
                return hasRange && columnMask != 0;
            }

            public void Compact()
            {
            }

            public void Clear()
            {
                m_ZeroBlockDirty = false;
                m_InstanceRangeDirty = false;
                m_InstanceStart = 0;
                m_InstanceEnd = 0;
                m_PerInstanceElementByteSize = 0;
                m_InstanceColumnMask = 0;
            }

            private int EstimatePerInstanceElementByteSize()
            {
                int columnCount = 0;
                int mask = m_InstanceColumnMask;
                while (mask != 0)
                {
                    columnCount += mask & 1;
                    mask >>= 1;
                }

                return Mathf.Max(1, columnCount) * SizeOfFloat4;
            }

            private static void AddRange(
                ref bool dirty,
                ref int start,
                ref int end,
                int startIndex,
                int count)
            {
                int endIndex = startIndex + count;
                if (!dirty)
                {
                    dirty = true;
                    start = startIndex;
                    end = endIndex;
                    return;
                }

                start = Mathf.Min(start, startIndex);
                end = Mathf.Max(end, endIndex);
            }

            private static InstanceUploadOperation CreateOperation(
                InstanceUploadSegment segment,
                int start,
                int end)
            {
                return new InstanceUploadOperation(segment, start, end - start);
            }
        }

        private readonly struct ParticleRenderEntry
        {
            public readonly ParticleSystemState State;
            public readonly int IdentityVersion;
            public readonly int EcsLineId;
            public readonly Material Material;
            public readonly Mesh Mesh;
            public readonly Mesh[] Meshes;
            public readonly int MeshCount;
            public readonly VividParticleRenderMode RenderMode;
            public readonly VividParticleGpuDataLayout GpuLayout;
            public readonly VividParticleRendererSharedKey RendererSharedKey;
            public readonly int Layer;
            public readonly ulong SceneCullingMask;
            public readonly int Capacity;
            public readonly int ActiveCount;
            public readonly Matrix4x4 LocalToWorldMatrix;
            public readonly VividParticleSystemSimulationSpace SimulationSpace;
            public readonly Color RendererColor;
            public readonly float SizeScale;
            public readonly float StretchLengthScale;
            public readonly float StretchSpeedScale;
            public readonly Vector3 Pivot;
            public readonly float MinParticleSize;
            public readonly float MaxParticleSize;
            public readonly Vector3 Flip;
            public readonly ShadowCastingMode ShadowCastingMode;
            public readonly MotionVectorGenerationMode MotionMode;
            public readonly uint RenderingLayerMask;
            public readonly bool ReceiveShadows;
            public readonly bool StaticShadowCaster;
            public readonly EntityId PickingEntityId;
            public readonly bool IsEditorSelected;
            public readonly VividParticleSortMode SortMode;
            public readonly int SortingPriority;
            public readonly int BatchLayer;
            public readonly float4 PerSharpBaseColor;
            public readonly float4 PerSharpScale;
            public readonly float4 PerSharpRotation;
            public readonly float4 PerSharpVelocityStretch;
            public readonly float4 PerSharpCustomData1;
            public readonly float4 PerSharpCustomData2;

            public ParticleRenderEntry(
                ParticleSystemState state,
                int identityVersion,
                int ecsLineId,
                Material material,
                Mesh mesh,
                Mesh[] meshes,
                int meshCount,
                VividParticleRenderMode renderMode,
                VividParticleGpuDataLayout gpuLayout,
                VividParticleRendererSharedKey rendererSharedKey,
                int layer,
                ulong sceneCullingMask,
                int capacity,
                int activeCount,
                Matrix4x4 localToWorldMatrix,
                VividParticleSystemSimulationSpace simulationSpace,
                Color rendererColor,
                float sizeScale,
                float stretchLengthScale,
                float stretchSpeedScale,
                Vector3 pivot,
                float minParticleSize,
                float maxParticleSize,
                Vector3 flip,
                ShadowCastingMode shadowCastingMode,
                MotionVectorGenerationMode motionMode,
                uint renderingLayerMask,
                bool receiveShadows,
                bool staticShadowCaster,
                EntityId pickingEntityId,
                bool isEditorSelected,
                VividParticleSortMode sortMode,
                int sortingPriority,
                int batchLayer,
                float4 perSharpBaseColor,
                float4 perSharpScale,
                float4 perSharpRotation,
                float4 perSharpVelocityStretch,
                float4 perSharpCustomData1,
                float4 perSharpCustomData2)
            {
                State = state;
                IdentityVersion = identityVersion;
                EcsLineId = ecsLineId;
                Material = material;
                Mesh = mesh;
                Meshes = meshes ?? Array.Empty<Mesh>();
                MeshCount = Mathf.Clamp(meshCount, 0, Meshes.Length);
                RenderMode = renderMode;
                GpuLayout = gpuLayout;
                RendererSharedKey = rendererSharedKey;
                Layer = layer;
                SceneCullingMask = ResolveParticleSceneCullingMask(sceneCullingMask);
                Capacity = Mathf.Max(1, capacity);
                ActiveCount = Mathf.Clamp(activeCount, 0, Capacity);
                LocalToWorldMatrix = localToWorldMatrix;
                SimulationSpace = simulationSpace;
                RendererColor = rendererColor;
                SizeScale = sizeScale;
                StretchLengthScale = stretchLengthScale;
                StretchSpeedScale = stretchSpeedScale;
                Pivot = pivot;
                MinParticleSize = Mathf.Max(0.0f, minParticleSize);
                MaxParticleSize = Mathf.Max(0.0f, maxParticleSize);
                Flip = new Vector3(Mathf.Clamp01(flip.x), Mathf.Clamp01(flip.y), Mathf.Clamp01(flip.z));
                ShadowCastingMode = shadowCastingMode;
                MotionMode = motionMode;
                RenderingLayerMask = renderingLayerMask;
                ReceiveShadows = receiveShadows;
                StaticShadowCaster = staticShadowCaster;
                PickingEntityId = pickingEntityId;
                IsEditorSelected = isEditorSelected;
                SortMode = sortMode;
                SortingPriority = sortingPriority;
                BatchLayer = ResolveBatchLayer(batchLayer);
                PerSharpBaseColor = perSharpBaseColor;
                PerSharpScale = perSharpScale;
                PerSharpRotation = perSharpRotation;
                PerSharpVelocityStretch = perSharpVelocityStretch;
                PerSharpCustomData1 = perSharpCustomData1;
                PerSharpCustomData2 = perSharpCustomData2;
            }
        }

        private readonly struct ParticleRendererBatchSeed : IVividEcsLineAttachmentData
        {
            public ParticleRendererBatchSeed(ParticleRenderEntry entry)
            {
                Material = entry.Material;
                Mesh = entry.Mesh;
                Meshes = entry.Meshes ?? Array.Empty<Mesh>();
                MeshCount = Mathf.Clamp(entry.MeshCount, 0, Meshes.Length);
                RenderMode = entry.RenderMode;
                GpuLayout = entry.GpuLayout;
                ShadowCastingMode = entry.ShadowCastingMode;
                MotionMode = entry.MotionMode;
                ReceiveShadows = entry.ReceiveShadows;
                StaticShadowCaster = entry.StaticShadowCaster;
                SortingPriority = entry.SortingPriority;
                BatchLayer = entry.BatchLayer;
            }

            public readonly Material Material;
            public readonly Mesh Mesh;
            public readonly Mesh[] Meshes;
            public readonly int MeshCount;
            public readonly VividParticleRenderMode RenderMode;
            public readonly VividParticleGpuDataLayout GpuLayout;
            public readonly ShadowCastingMode ShadowCastingMode;
            public readonly MotionVectorGenerationMode MotionMode;
            public readonly bool ReceiveShadows;
            public readonly bool StaticShadowCaster;
            public readonly int SortingPriority;
            public readonly int BatchLayer;
        }

        private sealed class ParticleRenderRecord
        {
            public ParticleSystemState State;
            public ParticleDrawBatch Batch;
            public int BatchBaseIndex;
            public int SharpIndex;
            public int SpanBaseIndex;
            public int SpanCapacity;
            public int RecordSlot = -1;
            public int RecordVersion;
            public int CullingPageBoundsOffset = -1;
            public int CullingPageBoundsCapacity;

        }

        private sealed class ParticleDrawBatch
        {
            public int RecordRefStart = -1;
            public int RecordRefCount;
            public VividParticleRendererSharedKey Key;
            public Material Material;
            public Mesh Mesh;
            public Mesh[] Meshes = Array.Empty<Mesh>();
            public int MeshCount;
            public BatchID BatchId;
            public BatchMeshID MeshId;
            public BatchMeshID[] MeshIds = Array.Empty<BatchMeshID>();
            public BatchMaterialID MaterialId;
            public ShadowCastingMode ShadowCastingMode;
            public MotionVectorGenerationMode MotionMode;
            public bool ReceiveShadows;
            public bool StaticShadowCaster;
            public int SortingPriority;
            public int BatchLayer;
            public ulong SceneCullingMask;
            public bool UsesPageBillboard;
            public bool RequiresSortingPositions;
            public VividParticleGpuDataLayout GpuLayout;
            public NativeList<VividParticleGpuBufferDataInfo> GpuBufferInfos;
            public VividParticleGpuBufferDataInfo SharedDataBufferInfo;
            public VividParticleGpuBufferDataInfo SpanSharedDataBufferInfo;
            public ParticleRenderUploadColumnLayout UploadColumnLayout;
            public bool HasSharedDataBufferInfo;
            public bool HasSpanSharedDataBufferInfo;
            public int CullingMeshIdOffset = -1;
            public int BatchIndex = -1;
            public int Capacity;
            public int SharpCapacity;
            public int SpanCapacity;
            public int DataOffset;
        }

        private sealed class ParticleDrawBatchSortComparer : IComparer<ParticleDrawBatch>
        {
            public int Compare(ParticleDrawBatch left, ParticleDrawBatch right)
            {
                if (ReferenceEquals(left, right))
                    return 0;
                if (left == null)
                    return 1;
                if (right == null)
                    return -1;

                int priorityCompare = left.SortingPriority.CompareTo(right.SortingPriority);
                if (priorityCompare != 0)
                    return priorityCompare;

                int batchLayerCompare = left.BatchLayer.CompareTo(right.BatchLayer);
                if (batchLayerCompare != 0)
                    return batchLayerCompare;

                int renderingLayerCompare = left.Key.RenderingLayerMask.CompareTo(right.Key.RenderingLayerMask);
                if (renderingLayerCompare != 0)
                    return renderingLayerCompare;

                int layerCompare = left.Key.Layer.CompareTo(right.Key.Layer);
                if (layerCompare != 0)
                    return layerCompare;

                int shadowCompare = ((int)left.ShadowCastingMode).CompareTo((int)right.ShadowCastingMode);
                if (shadowCompare != 0)
                    return shadowCompare;

                int motionCompare = ((int)left.MotionMode).CompareTo((int)right.MotionMode);
                if (motionCompare != 0)
                    return motionCompare;

                int receiveShadowCompare = CompareBool(left.ReceiveShadows, right.ReceiveShadows);
                if (receiveShadowCompare != 0)
                    return receiveShadowCompare;

                int staticShadowCompare = CompareBool(left.StaticShadowCaster, right.StaticShadowCaster);
                if (staticShadowCompare != 0)
                    return staticShadowCompare;

                int sortModeCompare = ((int)left.Key.SortMode).CompareTo((int)right.Key.SortMode);
                if (sortModeCompare != 0)
                    return sortModeCompare;

                int materialCompare = left.Key.MaterialId.CompareTo(right.Key.MaterialId);
                if (materialCompare != 0)
                    return materialCompare;

                int meshCompare = left.Key.MeshId.CompareTo(right.Key.MeshId);
                if (meshCompare != 0)
                    return meshCompare;

                return left.BatchIndex.CompareTo(right.BatchIndex);
            }

            private static int CompareBool(bool left, bool right)
            {
                return (left ? 1 : 0).CompareTo(right ? 1 : 0);
            }
        }

        private struct ParticleUploadRecordRef
        {
            public int RecordSlot;
            public int RecordVersion;
        }

        private struct ParticlePendingUploadRequest
        {
            public int StartIndex;
            public int Count;
            public int ColumnMask;
            public int HasInstanceRange;
            public int HasUploadSource;
            public int HasSharedData;
            public int HasSpanData;
            public uint SharedDataBits;
            public uint SharedDataFloat4Mask;
            public ParticleRenderUploadSource UploadSource;

            public bool HasData => HasInstanceRange != 0 || HasSharedData != 0 || HasSpanData != 0;
        }

        private struct ParticlePendingUploadState
        {
            public int RecordVersion;
            public int IsValid;
            public int IsQueued;
            public int Revision;
            public ParticlePendingUploadRequest Request;
        }

        private struct ParticleRendererRecordRef
        {
            public int RecordSlot;
            public int RecordVersion;
            public int BatchIndex;
        }

        private unsafe struct ParticleRendererDynamicRecord
        {
            public int RecordVersion;
            public int IdentityVersion;
            public int IsValid;
            public int IsRemoveQueued;
            public int IsRenderable;
            public int ActiveCount;
            public int RenderCapacity;
            public int StorageCapacity;
            public int BoundsVersion;
            public int CompletedBoundsVersion;
            public int CachedBoundsActiveCount;
            public int HasCachedWorldBounds;
            public int LastUploadOperationCount;
            public int LastUploadByteCount;
            public int Layer;
            public int SimulationSpace;
            public int IsEditorSelected;
            public int RenderMode;
            public int EcsLineId;
            public VividParticleRendererSharedKey RendererSharedKey;
            public int RendererPriority;
            public int BatchLayer;
            public int ShadowCastingMode;
            public int MotionMode;
            public int ReceiveShadows;
            public int StaticShadowCaster;
            public int SortMode;
            public int BatchIndex;
            public int BatchBaseIndex;
            public int SharpIndex;
            public int SpanBaseIndex;
            public int CullingRecordStart;
            public int CullingRecordCount;
            public int CullingPageBoundsOffset;
            public int CullingPageBoundsCapacity;
            public ulong SceneCullingMask;
            public ulong PickingEntityId;
            public uint RenderingLayerMask;
            [NativeDisableUnsafePtrRestriction]
            public float3* Positions;
            [NativeDisableUnsafePtrRestriction]
            public int* MeshIndices;
            public float4x4 LocalToWorld;
            public float SizeScale;
            public float StretchLengthScale;
            public float StretchSpeedScale;
            public float MinParticleSize;
            public float MaxParticleSize;
            public float3 Pivot;
            public float3 Flip;
            public float4 RendererColor;
            public float4 PerSharpBaseColor;
            public float4 PerSharpScale;
            public float4 PerSharpRotation;
            public float4 PerSharpVelocityStretch;
            public float4 PerSharpCustomData1;
            public float4 PerSharpCustomData2;
            public ParticleBoundsSource BoundsSource;
            public ParticleBoundsData CachedWorldBounds;
        }

        private struct ParticleUploadRecordWork
        {
            public int RecordSlot;
            public int RecordVersion;
            public int BatchIndex;
            public int StartIndex;
            public int Count;
            public int ColumnMask;
            public int HasInstanceRange;
            public int HasUploadSource;
            public int HasSharedData;
            public int HasSpanData;
            public uint SharedDataBits;
            public uint SharedDataFloat4Mask;
            public int UploadRevision;
            public ParticleRenderUploadSource UploadSource;
        }

        private struct ParticleUploadBatchWork
        {
            public int BatchIndex;
        }

        private struct ParticleNativeDrawBatchRecord
        {
            public int IsValid;
            public int OwnerRecordSlot;
            public int OwnerRecordVersion;
            public int Layer;
            public int SortingPriority;
            public int BatchLayer;
            public int ShadowCastingMode;
            public int MotionMode;
            public int ReceiveShadows;
            public int StaticShadowCaster;
            public int UsesPageBillboard;
            public int RequiresSortingPositions;
            public int MeshCommandCount;
            public int DataOffset;
            public ParticleRenderUploadColumnLayout UploadColumnLayout;
            public int RecordCopyDescriptorStart;
            public int RecordCopyDescriptorCount;
            public int SharedValueBufferInfoStart;
            public int SharedValueBufferInfoCount;
            public int PerSharpValueBufferInfoStart;
            public int PerSharpValueBufferInfoCount;
            public VividParticleGpuBufferDataInfo SharedDataBufferInfo;
            public VividParticleGpuBufferDataInfo SpanSharedDataBufferInfo;
            public int HasSharedDataBufferInfo;
            public int HasSpanSharedDataBufferInfo;
            public uint DataPerSharpBits;
            public int RendererRecordRefStart;
            public int RendererRecordRefCount;
            public int CullingRecordStart;
            public int CullingRecordCount;
            public int MeshVisibleCountOffset;
            public int MeshVisibleCountCount;
            public int CullingMeshIdOffset;
            public int SingleMeshVisibleCapacity;
            public uint RenderingLayerMask;
            public ulong SceneCullingMask;
            public BatchID BatchId;
            public BatchMaterialID MaterialId;
            public int ZeroBlockDirty;
            public int SharedValuesDirty;
            public int UploadDirtyQueued;
        }

        private struct ParticleGpuDataCopyWork : IComparable<ParticleGpuDataCopyWork>
        {
            public int OwnerRecordSlot;
            public int OwnerRecordVersion;
            public int ByteOffset;
            public int ByteCount;
            public uint DataBit;

            public int CompareTo(ParticleGpuDataCopyWork other)
            {
                return CompareUploadCopyOperationsForMerge(
                    ByteOffset,
                    ByteCount,
                    other.ByteOffset,
                    other.ByteCount);
            }
        }

        private struct ParticleGpuDataCopyCollectWork
        {
            public ParticleUploadRecordWork UploadWork;
            public ParticleRendererDynamicRecord DynamicRecord;
            public int BatchDataOffset;
            public int DescriptorStart;
            public int DescriptorCount;
            public int InstanceCount;
            public int SharedStartIndex;
            public int SharedCount;
            public int OutputStart;
            public int OutputCapacity;
        }

        private struct ParticleGpuDataCopyCollectResult
        {
            public int OperationCount;
            public int ByteCount;
            public uint SharedDataFloat4Mask;
        }

        private struct ParticleGpuDataCopyCompactResult
        {
            public int ValidCount;
            public int IsSorted;
        }

        private unsafe struct ParticleRenderUploadSource
        {
            [NativeDisableUnsafePtrRestriction]
            public float3* Positions;
            [NativeDisableUnsafePtrRestriction]
            public float3* Velocities;
            [NativeDisableUnsafePtrRestriction]
            public float3* AnimatedVelocities;
            [NativeDisableUnsafePtrRestriction]
            public float* StartLifetimes;
            [NativeDisableUnsafePtrRestriction]
            public float* RemainingLifetimes;
            [NativeDisableUnsafePtrRestriction]
            public float4* Colors;
            [NativeDisableUnsafePtrRestriction]
            public float* Sizes;
            [NativeDisableUnsafePtrRestriction]
            public float* NoiseSizeMultipliers;
            [NativeDisableUnsafePtrRestriction]
            public int* MeshIndices;
            [NativeDisableUnsafePtrRestriction]
            public float3* AccumulatedRotations;
            [NativeDisableUnsafePtrRestriction]
            public byte* BufferBase;
            [NativeDisableUnsafePtrRestriction]
            public float4* ColorOverLifetimeLut;
            [NativeDisableUnsafePtrRestriction]
            public float4* ColorBySpeedLut;
            [NativeDisableUnsafePtrRestriction]
            public float* SizeOverLifetimeLut;
            [NativeDisableUnsafePtrRestriction]
            public float* SizeBySpeedLut;
            [NativeDisableUnsafePtrRestriction]
            public float* RotationOverLifetimeLut;
            [NativeDisableUnsafePtrRestriction]
            public float* TextureSheetFrameOverTimeLut;
            [NativeDisableUnsafePtrRestriction]
            public float4* CustomData1Lut;
            [NativeDisableUnsafePtrRestriction]
            public float4* CustomData2Lut;

            public int StartIndex;
            public int Count;
            public int ActiveCount;
            public int ArchetypeLineId;
            public int BatchBaseIndex;
            public int BatchDataOffset;
            public float SizeScale;
            public int MeshCount;
            public float4 RendererColor;
            public uint RenderKernelFlags;
            public int ColorBySpeedEnabled;
            public int SizeBySpeedEnabled;
            public float2 ColorBySpeedRange;
            public float2 SizeBySpeedRange;
            public int TextureSheetAnimationEnabled;
            public int TextureSheetTilesX;
            public int TextureSheetTilesY;
            public int TextureSheetAnimationType;
            public int TextureSheetRowIndex;
            public float TextureSheetStartFrame;
            public float TextureSheetCycleCount;
            public int CustomData1Mode;
            public int CustomData2Mode;
        }

        private struct ParticleRenderUploadPageWork
        {
            public VividEcsPageInfo Page;
            public ParticleRenderUploadSource Source;
            public int ColumnMask;
            public int PositionSizeByteOffset;
            public int BaseColorByteOffset;
            public int RotationByteOffset;
            public int VelocityStretchByteOffset;
            public int ScaleByteOffset;
            public int UVByteOffset;
            public int CustomData1ByteOffset;
            public int CustomData2ByteOffset;
            public int MeshIndexByteOffset;
        }

        private struct ParticleRenderUploadPageRangeWork
        {
            public ParticleRenderUploadSource Source;
            public ParticleRenderUploadColumnLayout Layout;
            public int StartIndex;
            public int Count;
            public int ColumnMask;
            public int PageCount;
            public int TransformOutputOffset;
            public int ColorOutputOffset;
            public int VelocityStretchOutputOffset;
            public int UVOutputOffset;
            public int CustomDataOutputOffset;
            public int MeshIndexOutputOffset;
        }

        private struct ParticleRenderUploadColumnLayout
        {
            public int ColumnMask;
            public ParticleRenderJobFlags RenderJobFlags;
            public int TransformUploadColumnMask;
            public int ColorUploadColumnMask;
            public int VelocityStretchUploadColumnMask;
            public int ExtraDataUploadColumnMask;
            public int UVUploadColumnMask;
            public int CustomDataUploadColumnMask;
            public int MeshIndexUploadColumnMask;
            public int PositionSizeByteOffset;
            public int BaseColorByteOffset;
            public int RotationByteOffset;
            public int VelocityStretchByteOffset;
            public int ScaleByteOffset;
            public int UVByteOffset;
            public int CustomData1ByteOffset;
            public int CustomData2ByteOffset;
            public int MeshIndexByteOffset;

            public bool HasColumns => ColumnMask != 0;

            public ParticleRenderJobFlags GetRenderJobFlagsForColumnMask(int columnMask)
            {
                ParticleRenderJobFlags flags = ParticleRenderJobFlags.None;
                if ((columnMask & TransformUploadColumnMask) != 0)
                    flags |= ParticleRenderJobFlags.TransformUpload;

                if ((columnMask & ColorUploadColumnMask) != 0)
                    flags |= ParticleRenderJobFlags.ColorUpload;

                if ((columnMask & VelocityStretchUploadColumnMask) != 0)
                    flags |= ParticleRenderJobFlags.VelocityStretchUpload;

                if ((columnMask & UVUploadColumnMask) != 0)
                    flags |= ParticleRenderJobFlags.UVUpload;

                if ((columnMask & CustomDataUploadColumnMask) != 0)
                    flags |= ParticleRenderJobFlags.CustomDataUpload;

                if ((columnMask & MeshIndexUploadColumnMask) != 0)
                    flags |= ParticleRenderJobFlags.MeshIndexUpload;

                return flags;
            }
        }

        private unsafe struct ParticleRenderSharedDataWork
        {
            public VividEcsPageInfo Page;
            public int BatchIndex;

            [NativeDisableUnsafePtrRestriction]
            public byte* BufferBase;

            public int Kind;
            public VividParticleGpuDataId DataId;
            public int ElementSize;
            public int BatchDataOffset;
            public int ColumnByteOffset;
            public int ElementStart;
            public int ElementCount;
            public int SharpIndex;
            public int SpanBaseIndex;
            public int BatchBaseIndex;
            public int ActiveCount;
            public int Capacity;
            public int UsesPageBillboard;
            public int RenderMode;
            public int SimulationSpace;
            public int RendererPriority;
            public int BatchLayer;
            public int ShadowCastingMode;
            public int MotionMode;
            public int ReceiveShadows;
            public int StaticShadowCaster;
            public int SortMode;
            public int Layer;
            public int IsEditorSelected;
            public uint RenderingLayerMask;
            public uint PickingEntityIdLow;
            public uint PickingEntityIdHigh;
            public uint DataPerSharpBits;
            public uint SharedDataFloat4Mask;
            public float SizeScale;
            public float StretchLengthScale;
            public float StretchSpeedScale;
            public float3 Pivot;
            public float MinParticleSize;
            public float MaxParticleSize;
            public float3 Flip;
            public float4 Value;
            public float4x4 LocalToWorld;
            public float4 RendererColor;
        }

        private struct ParticleCullingRecord
        {
            public float3 BoundsCenter;
            public float3 BoundsExtents;
            public int BatchBaseIndex;
            public int SpanBaseIndex;
            public int ActiveCount;
            public int UsesPageBillboard;
            public int IsEditorSelected;
            public ulong SceneCullingMask;
            public int ParticleStart;
            [NativeDisableUnsafePtrRestriction]
            public unsafe int* MeshIndices;
            [NativeDisableUnsafePtrRestriction]
            public unsafe float3* Positions;
            public int PositionCapacity;
            public float4x4 LocalToWorld;
            public int SimulationSpace;
        }

        private struct ParticleBoundsData
        {
            public float3 Center;
            public float3 Extents;
            public int IsValid;
        }

        private unsafe struct ParticleBoundsSource
        {
            [NativeDisableUnsafePtrRestriction]
            public float3* Positions;
            [NativeDisableUnsafePtrRestriction]
            public float3* Velocities;
            [NativeDisableUnsafePtrRestriction]
            public float3* AnimatedVelocities;
            [NativeDisableUnsafePtrRestriction]
            public float* Sizes;
            [NativeDisableUnsafePtrRestriction]
            public float* NoiseSizeMultipliers;

            public int ActiveCount;
            public float4x4 LocalToWorld;
            public int SimulationSpace;
            public int RenderMode;
            public float SizeScale;
            public float StretchLengthScale;
            public float StretchSpeedScale;
            public float MeshExtent;
            public float SizeOverLifetimeMaxMultiplier;
            public int AnimatedVelocityEnabled;
        }

        private struct ParticleBoundsPageWork
        {
            public VividEcsPageInfo Page;
            public ParticleBoundsSource Source;
            public int ResultIndex;
        }

        private struct ParticleBoundsWorkBuildInput
        {
            public ParticleBoundsSource Source;
            public int RecordSlot;
            public int RecordVersion;
            public int BoundsVersion;
            public int EcsLineId;
            public int WorkStart;
            public int PageStart;
            public int PageCount;
            public int ActiveCount;
            public int UsesPageBillboard;
        }

        private struct ParticleBoundsRecordReduceWork
        {
            public int RecordSlot;
            public int RecordVersion;
            public int BoundsVersion;
            public int PageStart;
            public int PageCount;
            public int ActiveCount;
            public int UsesPageBillboard;
        }

        private struct ParticleBoundsRecordResult
        {
            public int RecordSlot;
            public int RecordVersion;
            public int BoundsVersion;
            public ParticleBoundsData WorldBounds;
            public int PageStart;
            public int PageCount;
            public int ActiveCount;
            public int UsesPageBillboard;
        }

        private unsafe struct ParticleCullingRecordBuildWork
        {
            public int PageBoundsOffset;
            public int OutputOffset;
            public int PageCount;
            public int BatchBaseIndex;
            public int SpanBaseIndex;
            public int ActiveCount;
            public int UsesPageBillboard;
            public int IsEditorSelected;
            public ulong SceneCullingMask;
            [NativeDisableUnsafePtrRestriction]
            public int* MeshIndices;
            [NativeDisableUnsafePtrRestriction]
            public float3* Positions;
            public int PositionCapacity;
            public float4x4 LocalToWorld;
            public int SimulationSpace;
            public float3 FallbackBoundsCenter;
        }

        private struct ParticleCullingSplit
        {
            public int PacketOffset;
            public int PacketCount;
        }

        private struct ParticleCullingPlanePacket4
        {
            public float4 NormalX;
            public float4 NormalY;
            public float4 NormalZ;
            public float4 Distance;
        }

        private sealed class ParticleCullingScratchSlot : IDisposable
        {
            public NativeList<float4> ReceiverPlanes;
            public NativeList<int> SplitPlaneCounts;
            public NativeArray<ParticleCullingSplit> Splits;
            public NativeArray<ParticleCullingPlanePacket4> PlanePackets;
            public NativeArray<ParticleDrawCommandInput> FilteredCommands;
            public NativeArray<ParticleDrawRangeInput> FilteredRanges;

            public int splitCapacity => Splits.IsCreated ? Splits.Length : 0;

            public int packetCapacity => PlanePackets.IsCreated ? PlanePackets.Length : 0;

            public int filteredCommandCapacity => FilteredCommands.IsCreated ? FilteredCommands.Length : 0;

            public int filteredRangeCapacity => FilteredRanges.IsCreated ? FilteredRanges.Length : 0;

            public void Begin()
            {
                EnsureLists();
            }

            public void EnsureOutputCapacity(int splitCount, int packetCount)
            {
                EnsureSplitCapacity(splitCount);
                EnsurePacketCapacity(packetCount);
            }

            public void EnsureFilteredLayoutCapacity(int commandCount)
            {
                EnsureFilteredCommandCapacity(commandCount);
                EnsureFilteredRangeCapacity(commandCount);
            }

            public void Dispose()
            {
                if (ReceiverPlanes.IsCreated)
                    ReceiverPlanes.Dispose();
                if (SplitPlaneCounts.IsCreated)
                    SplitPlaneCounts.Dispose();
                if (Splits.IsCreated)
                    Splits.Dispose();
                if (PlanePackets.IsCreated)
                    PlanePackets.Dispose();
                if (FilteredCommands.IsCreated)
                    FilteredCommands.Dispose();
                if (FilteredRanges.IsCreated)
                    FilteredRanges.Dispose();

                ReceiverPlanes = default;
                SplitPlaneCounts = default;
                Splits = default;
                PlanePackets = default;
                FilteredCommands = default;
                FilteredRanges = default;
            }

            private void EnsureLists()
            {
                if (!ReceiverPlanes.IsCreated)
                    ReceiverPlanes = new NativeList<float4>(16, Allocator.Persistent);
                else
                    ReceiverPlanes.Clear();

                if (!SplitPlaneCounts.IsCreated)
                    SplitPlaneCounts = new NativeList<int>(8, Allocator.Persistent);
                else
                    SplitPlaneCounts.Clear();
            }

            private void EnsureSplitCapacity(int requiredCount)
            {
                int requiredCapacity = ResolvePersistentScratchCapacity(requiredCount);
                if (Splits.IsCreated && Splits.Length >= requiredCapacity)
                    return;

                if (Splits.IsCreated)
                    Splits.Dispose();
                Splits = new NativeArray<ParticleCullingSplit>(
                    requiredCapacity,
                    Allocator.Persistent,
                    NativeArrayOptions.UninitializedMemory);
            }

            private void EnsurePacketCapacity(int requiredCount)
            {
                int requiredCapacity = ResolvePersistentScratchCapacity(requiredCount);
                if (PlanePackets.IsCreated && PlanePackets.Length >= requiredCapacity)
                    return;

                if (PlanePackets.IsCreated)
                    PlanePackets.Dispose();
                PlanePackets = new NativeArray<ParticleCullingPlanePacket4>(
                    requiredCapacity,
                    Allocator.Persistent,
                    NativeArrayOptions.UninitializedMemory);
            }

            private void EnsureFilteredCommandCapacity(int requiredCount)
            {
                int requiredCapacity = ResolvePersistentScratchCapacity(requiredCount);
                if (FilteredCommands.IsCreated && FilteredCommands.Length >= requiredCapacity)
                    return;

                if (FilteredCommands.IsCreated)
                    FilteredCommands.Dispose();
                FilteredCommands = new NativeArray<ParticleDrawCommandInput>(
                    requiredCapacity,
                    Allocator.Persistent,
                    NativeArrayOptions.UninitializedMemory);
            }

            private void EnsureFilteredRangeCapacity(int requiredCount)
            {
                int requiredCapacity = ResolvePersistentScratchCapacity(requiredCount);
                if (FilteredRanges.IsCreated && FilteredRanges.Length >= requiredCapacity)
                    return;

                if (FilteredRanges.IsCreated)
                    FilteredRanges.Dispose();
                FilteredRanges = new NativeArray<ParticleDrawRangeInput>(
                    requiredCapacity,
                    Allocator.Persistent,
                    NativeArrayOptions.UninitializedMemory);
            }
        }

        private unsafe struct ParticleMeshVisibleCountWork
        {
            public int IsValid;
            [NativeDisableUnsafePtrRestriction]
            public int* MeshIndices;
            public int ActiveCount;
            public int MeshCount;
            public int OutputOffset;
        }

        private struct ParticleMeshVisibleRecordCountRef
        {
            public int IsValid;
            public int CountOffset;
            public int MeshCount;
        }

        private struct ParticleMeshVisibleBatchReduceWork
        {
            public int IsValid;
            public int RecordRefStart;
            public int RecordRefCount;
            public int MeshCount;
            public int OutputOffset;
        }

        private struct ParticleMeshVisibleCollectResult
        {
            public int CountOutputLength;
            public int BatchOutputLength;
            public int ValidCountWorkCount;
            public int ValidReduceWorkCount;
            public int InvalidRecordRefCount;
        }

        private struct ParticlePickingDrawBuildWork
        {
            public int IsValid;
            public ParticleDrawCommandInput CommandTemplate;
            public int MeshIdOffset;
            public int MeshCommandCount;
            public int UsesPageBillboard;
            public int DefaultVisibleCount;
            public int MeshVisibleCountOffset;
            public int MeshVisibleCountCount;
            public int IsEditorSelected;
        }

        private struct ParticleCullingLayoutCollectResult
        {
            public int CullingRecordCount;
            public int ValidCullingWorkCount;
            public int ValidPickingWorkCount;
            public int PickingDrawCommandCapacity;
            public int InvalidRecordRefCount;
            public int SingleMeshRecordCount;
            public int MultiMeshFallbackRecordCount;
            public int VisibleInstanceCapacityCacheEntryCount;
            public int ValidBatchWorkCount;
            public int BatchDrawCommandCapacity;
        }

        private struct ParticlePickingDrawBuildResult
        {
            public int PickingVisibleInstanceCapacity;
            public int SelectionVisibleInstanceCapacity;
            public uint PickingLayerMask;
            public uint SelectionLayerMask;
            public ulong PickingSceneCullingMask;
            public ulong SelectionSceneCullingMask;
            public int AnySelectedRecord;
        }

        private struct ParticleBatchDrawBuildWork
        {
            public int IsValid;
            public ParticleDrawCommandInput CommandTemplate;
            public int MeshIdOffset;
            public int MeshCommandCount;
            public int DefaultVisibleCount;
            public int MeshVisibleCountOffset;
            public int MeshVisibleCountCount;
            public int UsesPageBillboard;
            public int RenderCamera;
            public int RenderLight;
            public int RequiresSortingPositions;
        }

        private struct ParticleBatchDrawBuildResult
        {
            public int CameraVisibleInstanceCapacity;
            public int CameraSortingPositionCapacity;
            public int LightVisibleInstanceCapacity;
            public uint CameraLayerMask;
            public uint LightLayerMask;
            public ulong CameraSceneCullingMask;
            public ulong LightSceneCullingMask;
            public int CameraCommandCount;
            public int AnyShadowCastingBatch;
        }

        private struct ParticleDrawCommandInput
        {
            public int RecordStart;
            public int RecordCount;
            public int VisibleOffset;
            public int MaxVisibleCount;
            public int SortingPositionOffset;
            public int Layer;
            public int SubmeshIndex;
            public int ActiveMeshLod;
            public int RendererPriority;
            public int BatchLayer;
            public uint RenderingLayerMask;
            public ulong SceneCullingMask;
            public BatchDrawCommandFlags DrawFlags;
            public int HasSortingPositions;
            public ShadowCastingMode ShadowCastingMode;
            public MotionVectorGenerationMode MotionMode;
            public int ReceiveShadows;
            public int StaticShadowCaster;
            public int AllDepthSorted;
            public BatchID BatchId;
            public BatchMeshID MeshId;
            public BatchMaterialID MaterialId;
            public EntityId PickingEntityId;
            public uint PickingEntityIdLow;
            public uint PickingEntityIdHigh;
            public int MeshIndexFilter;
            public int MeshCount;
        }

        private unsafe struct ParticlePickingIncludeExcludeFilter
        {
            [NativeDisableUnsafePtrRestriction]
            public EntityId* IncludeRenderers;
            [NativeDisableUnsafePtrRestriction]
            public EntityId* IncludeEntities;
            [NativeDisableUnsafePtrRestriction]
            public EntityId* ExcludeRenderers;
            [NativeDisableUnsafePtrRestriction]
            public EntityId* ExcludeEntities;
            public int IncludeRendererCount;
            public int IncludeEntityCount;
            public int ExcludeRendererCount;
            public int ExcludeEntityCount;
            public int IncludeEnabled;
            public int FilterEnabled;
        }

        private struct ParticlePickingIncludeExcludeFilterScope
        {
            public ParticlePickingIncludeExcludeFilter Filter;
            public NativeArray<EntityId> OwnedIncludeRenderers;
            public NativeArray<EntityId> OwnedIncludeEntities;
            public NativeArray<EntityId> OwnedExcludeRenderers;
            public NativeArray<EntityId> OwnedExcludeEntities;
#if UNITY_EDITOR
            public PickingIncludeExcludeEntityIdList Source;
            public int OwnsSource;
#endif

            public void Dispose()
            {
#if UNITY_EDITOR
                if (OwnsSource != 0)
                    Source.Dispose();
#endif
                if (OwnedIncludeRenderers.IsCreated)
                    OwnedIncludeRenderers.Dispose();
                if (OwnedIncludeEntities.IsCreated)
                    OwnedIncludeEntities.Dispose();
                if (OwnedExcludeRenderers.IsCreated)
                    OwnedExcludeRenderers.Dispose();
                if (OwnedExcludeEntities.IsCreated)
                    OwnedExcludeEntities.Dispose();
            }
        }

        private struct ParticleDrawRangeInput
        {
            public int DrawCommandsBegin;
            public int DrawCommandsCount;
            public int RendererPriority;
            public int BatchLayer;
            public uint RenderingLayerMask;
            public int Layer;
            public ShadowCastingMode ShadowCastingMode;
            public MotionVectorGenerationMode MotionMode;
            public int ReceiveShadows;
            public int StaticShadowCaster;
            public int AllDepthSorted;
            public ulong SceneCullingMask;
        }

        private static unsafe void FillFilteredDrawLayout(
            NativeArray<ParticleDrawCommandInput> sourceCommands,
            uint cullingLayerMask,
            ulong cullingSceneMask,
            BatchCullingViewType viewType,
            ParticlePickingIncludeExcludeFilter pickingFilter,
            NativeArray<ParticleDrawCommandInput> outputCommands,
            NativeArray<ParticleDrawRangeInput> outputRanges,
            out int drawCommandCount,
            out int drawRangeCount,
            out int visibleInstanceCount,
            out int sortingPositionCount)
        {
            int* resultCounts = stackalloc int[4];
            new ParticleFilteredDrawLayoutCompactJob
            {
                SourceCommands = sourceCommands,
                CullingLayerMask = cullingLayerMask,
                CullingSceneMask = cullingSceneMask,
                ViewType = (int)viewType,
                PickingFilter = pickingFilter,
                OutputCommands = outputCommands,
                OutputRanges = outputRanges,
                ResultCounts = resultCounts,
            }.Run();

            drawCommandCount = resultCounts[0];
            drawRangeCount = resultCounts[1];
            visibleInstanceCount = resultCounts[2];
            sortingPositionCount = resultCounts[3];
        }

        private static void CalculateSinglePassFilteredDrawLayoutCounts(
            ParticleDrawCommandInput[] commands,
            uint cullingLayerMask,
            ulong cullingSceneMask,
            BatchCullingViewType viewType,
            ParticlePickingIncludeExcludeFilter pickingFilter,
            out int drawCommandCount,
            out int drawRangeCount,
            out int visibleInstanceCount,
            out int sortingPositionCount)
        {
            int commandCount = commands?.Length ?? 0;
            if (commandCount <= 0)
            {
                drawCommandCount = 0;
                drawRangeCount = 0;
                visibleInstanceCount = 0;
                sortingPositionCount = 0;
                return;
            }

            using var sourceCommands = new NativeArray<ParticleDrawCommandInput>(
                commands,
                Allocator.TempJob);
            using var outputCommands = new NativeArray<ParticleDrawCommandInput>(
                commandCount,
                Allocator.TempJob,
                NativeArrayOptions.UninitializedMemory);
            using var outputRanges = new NativeArray<ParticleDrawRangeInput>(
                commandCount,
                Allocator.TempJob,
                NativeArrayOptions.UninitializedMemory);
            FillFilteredDrawLayout(
                sourceCommands,
                cullingLayerMask,
                cullingSceneMask,
                viewType,
                pickingFilter,
                outputCommands,
                outputRanges,
                out drawCommandCount,
                out drawRangeCount,
                out visibleInstanceCount,
                out sortingPositionCount);
        }

        private static ParticleDrawRangeInput CreateDrawRangeInput(
            ParticleDrawCommandInput command,
            int drawCommandsBegin,
            int drawCommandCount)
        {
            return new ParticleDrawRangeInput
            {
                DrawCommandsBegin = drawCommandsBegin,
                DrawCommandsCount = drawCommandCount,
                RendererPriority = command.RendererPriority,
                BatchLayer = command.BatchLayer,
                RenderingLayerMask = command.RenderingLayerMask,
                Layer = command.Layer,
                ShadowCastingMode = command.ShadowCastingMode,
                MotionMode = command.MotionMode,
                ReceiveShadows = command.ReceiveShadows,
                StaticShadowCaster = command.StaticShadowCaster,
                AllDepthSorted = command.AllDepthSorted,
                SceneCullingMask = command.SceneCullingMask,
            };
        }

        private static bool CanMergeDrawRanges(
            ParticleDrawRangeInput left,
            ParticleDrawRangeInput right,
            int rightCommandIndex)
        {
            return left.DrawCommandsBegin + left.DrawCommandsCount == rightCommandIndex
                && left.RendererPriority == right.RendererPriority
                && left.BatchLayer == right.BatchLayer
                && left.RenderingLayerMask == right.RenderingLayerMask
                && left.Layer == right.Layer
                && left.ShadowCastingMode == right.ShadowCastingMode
                && left.MotionMode == right.MotionMode
                && left.ReceiveShadows == right.ReceiveShadows
                && left.StaticShadowCaster == right.StaticShadowCaster
                && left.AllDepthSorted == right.AllDepthSorted
                && left.SceneCullingMask == right.SceneCullingMask;
        }

        private static unsafe bool DoesPickingCommandPassFilter(
            ParticleDrawCommandInput command,
            BatchCullingViewType viewType,
            ParticlePickingIncludeExcludeFilter filter)
        {
            if (filter.FilterEnabled == 0 || !ShouldWritePickingEntityIdsForView(viewType))
                return true;

            EntityId entityId = EntityId.FromULong(
                ((ulong)command.PickingEntityIdHigh << 32) | command.PickingEntityIdLow);
            if (filter.IncludeEnabled != 0
                && !ContainsEntityId(filter.IncludeRenderers, filter.IncludeRendererCount, entityId)
                && !ContainsEntityId(filter.IncludeEntities, filter.IncludeEntityCount, entityId))
            {
                return false;
            }

            if (ContainsEntityId(filter.ExcludeRenderers, filter.ExcludeRendererCount, entityId)
                || ContainsEntityId(filter.ExcludeEntities, filter.ExcludeEntityCount, entityId))
            {
                return false;
            }

            return true;
        }

        private static unsafe bool ContainsEntityId(EntityId* entityIds, int entityCount, EntityId entityId)
        {
            if (entityIds == null || entityCount <= 0)
                return false;

            for (int index = 0; index < entityCount; index++)
            {
                if (entityIds[index] == entityId)
                    return true;
            }

            return false;
        }

        private static unsafe ParticlePickingIncludeExcludeFilterScope CreatePickingIncludeExcludeFilterForTests(
            bool includeEnabled,
            ulong[] includeRenderers,
            ulong[] includeEntities,
            ulong[] excludeRenderers,
            ulong[] excludeEntities)
        {
            NativeArray<EntityId> includeRendererArray = CopyEntityIdsForTests(includeRenderers);
            NativeArray<EntityId> includeEntityArray = CopyEntityIdsForTests(includeEntities);
            NativeArray<EntityId> excludeRendererArray = CopyEntityIdsForTests(excludeRenderers);
            NativeArray<EntityId> excludeEntityArray = CopyEntityIdsForTests(excludeEntities);
            int includeFlag = includeEnabled
                || includeRendererArray.Length > 0
                || includeEntityArray.Length > 0
                    ? 1
                    : 0;
            return new ParticlePickingIncludeExcludeFilterScope
            {
                OwnedIncludeRenderers = includeRendererArray,
                OwnedIncludeEntities = includeEntityArray,
                OwnedExcludeRenderers = excludeRendererArray,
                OwnedExcludeEntities = excludeEntityArray,
                Filter = CreatePickingIncludeExcludeFilterView(
                    includeRendererArray,
                    includeEntityArray,
                    excludeRendererArray,
                    excludeEntityArray,
                    includeFlag),
            };
        }

        private static NativeArray<EntityId> CopyEntityIdsForTests(ulong[] entityIds)
        {
            if (entityIds == null || entityIds.Length == 0)
                return default;

            var copy = new NativeArray<EntityId>(
                entityIds.Length,
                Allocator.Temp,
                NativeArrayOptions.UninitializedMemory);
            for (int index = 0; index < entityIds.Length; index++)
                copy[index] = EntityId.FromULong(entityIds[index]);

            return copy;
        }

        private static unsafe ParticlePickingIncludeExcludeFilter CreatePickingIncludeExcludeFilterView(
            NativeArray<EntityId> includeRenderers,
            NativeArray<EntityId> includeEntities,
            NativeArray<EntityId> excludeRenderers,
            NativeArray<EntityId> excludeEntities,
            int includeEnabled)
        {
            return new ParticlePickingIncludeExcludeFilter
            {
                IncludeRenderers = includeRenderers.IsCreated
                    ? (EntityId*)includeRenderers.GetUnsafeReadOnlyPtr()
                    : null,
                IncludeEntities = includeEntities.IsCreated
                    ? (EntityId*)includeEntities.GetUnsafeReadOnlyPtr()
                    : null,
                ExcludeRenderers = excludeRenderers.IsCreated
                    ? (EntityId*)excludeRenderers.GetUnsafeReadOnlyPtr()
                    : null,
                ExcludeEntities = excludeEntities.IsCreated
                    ? (EntityId*)excludeEntities.GetUnsafeReadOnlyPtr()
                    : null,
                IncludeRendererCount = includeRenderers.IsCreated ? includeRenderers.Length : 0,
                IncludeEntityCount = includeEntities.IsCreated ? includeEntities.Length : 0,
                ExcludeRendererCount = excludeRenderers.IsCreated ? excludeRenderers.Length : 0,
                ExcludeEntityCount = excludeEntities.IsCreated ? excludeEntities.Length : 0,
                IncludeEnabled = includeEnabled,
                FilterEnabled = includeEnabled != 0
                    || (excludeRenderers.IsCreated && excludeRenderers.Length > 0)
                    || (excludeEntities.IsCreated && excludeEntities.Length > 0)
                        ? 1
                        : 0,
            };
        }

        private readonly struct ParticleMaterialVariantKey : IEquatable<ParticleMaterialVariantKey>
        {
            public readonly ulong SourceMaterialId;
            public readonly int RenderMode;
            public readonly int RenderQueueOffset;

            public ParticleMaterialVariantKey(
                Material sourceMaterial,
                VividParticleRenderMode renderMode,
                int renderQueueOffset)
            {
                SourceMaterialId = sourceMaterial != null
                    ? EntityId.ToULong(sourceMaterial.GetEntityId())
                    : 0UL;
                RenderMode = (int)renderMode;
                RenderQueueOffset = renderQueueOffset;
            }

            public bool Equals(ParticleMaterialVariantKey other)
            {
                return SourceMaterialId == other.SourceMaterialId
                    && RenderMode == other.RenderMode
                    && RenderQueueOffset == other.RenderQueueOffset;
            }

            public override bool Equals(object obj)
            {
                return obj is ParticleMaterialVariantKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = SourceMaterialId.GetHashCode();
                    hash = (hash * 397) ^ RenderMode;
                    return (hash * 397) ^ RenderQueueOffset;
                }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UploadOperation
        {
            public uint SrcOffset;
            public uint DstOffset;
            public uint Size;
        }
    }
}
